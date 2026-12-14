using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using SplitCord.Service.Config;

namespace SplitCord.Service.Engines;

/// <summary>
/// "TUN" yöntemi (SplitWire-Turkey'deki TUN yönteminin servis içi karşılığı): sing-box ile
/// sanal bir ağ bağdaştırıcısı açılır ve YALNIZCA Discord'un Cloudflare aralığı ile İSS'nin
/// DNS engel sayfası IP'leri bu bağdaştırıcıya yönlendirilir. Bağdaştırıcıya düşen
/// bağlantıların TLS SNI'si okunur, Discord alan adları DoH ile gerçek IP'ye çözülür ve TLS
/// ClientHello bölünerek (TLS kaydı ve/veya TCP parçası) gönderilir. Sistem DNS'i, proxy ayarı
/// ve diğer uygulamaların trafiği değişmez; WinDivert kullanılmaz.
///
/// Otomatik modun eskalasyon zincirinde SON sıradadır (bkz. DpiEngineManager.EscalationChain).
/// "Argüman" olarak bir parçalama stratejisinin adı saklanır (<see cref="Strategies"/>); sing-box
/// yapılandırmasını servis kendisi üretir, kullanıcıdan serbest yapılandırma alınmaz.
/// </summary>
public sealed class TunEngine : IDpiEngine
{
    /// <summary>TLS ClientHello'yu bölme stratejileri, bu sırayla denenir:
    ///  - "record": ClientHello birden çok TLS kaydına bölünür (Türk Telekom'da çalışıyor),
    ///  - "segment": ClientHello birden çok TCP parçasına bölünür (kayıt birleştiren DPI'lar için),
    ///  - "both": ikisi birlikte.</summary>
    public static readonly string[] Strategies = { "record", "segment", "both" };

    // Discord'un Cloudflare üzerindeki adresleri (discord.com, gateway, cdn, media).
    private static readonly string[] DiscordRanges = { "162.159.128.0/17" };

    // Türk Telekom'un engelli alan adları için döndürdüğü IP. Diğer İSS'lerin engel IP'leri
    // başlatma sırasında sistem DNS'i sorgulanarak bulunur (bkz. DetectDnsBlockIps).
    private static readonly string[] KnownDnsBlockIps = { "195.175.254.2" };

    private static readonly string[] DiscordDomains =
    {
        "discord.com", "discord.gg", "discordapp.com", "discordapp.net", "discord.media", "discordcdn.com",
        "discord.dev", "discord.new", "discord.gift", "discordstatus.com", "dis.gd", "discord.co",
    };

    // TUN içindeki DoH sunucusu adayları (IP ile, çünkü sistem DNS'ine güvenilmiyor). Bazı ağlar
    // 1.1.1.1'i engelliyor; o zaman Google'a geçilir. JSON sorgu yolu Cloudflare'de /dns-query,
    // Google'da /resolve; sing-box her ikisinde de RFC 8484 /dns-query kullanır.
    private static readonly (string Ip, string JsonUrl)[] DohCandidates =
    {
        ("1.1.1.1", "https://1.1.1.1/dns-query"),
        ("1.0.0.1", "https://1.0.0.1/dns-query"),
        ("8.8.8.8", "https://8.8.8.8/resolve"),
        ("8.8.4.4", "https://8.8.4.4/resolve"),
    };

    // SplitWire-Turkey'in TUN'u (172.19.0.1/30, "SplitWire-TUN") ile aynı bilgisayarda
    // çakışmaması için farklı ad ve adres.
    private const string InterfaceName = "SplitCord-TUN";
    private const string InterfaceAddress = "172.19.0.5/30";

    private const string ConnectivityProbeUrl = "https://discord.com/app";
    // sing-box'ın bağdaştırıcıyı açıp yolları eklemesi için bekleme (SplitWire'daki ile aynı).
    private static readonly TimeSpan AdapterUpDelay = TimeSpan.FromSeconds(3);
    private const int SavedArgsRetryAttempts = 2;
    private const int ConnectivityTestAttempts = 2;

    private static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SplitCord", "singbox");

    private readonly SettingsStore _settings;
    private readonly ILogger<TunEngine> _logger;
    private readonly LogRingBuffer _logs = new(200);
    private Process? _process;
    private bool _lastProbeFailed;

    public string Id => "tun";
    public string DisplayName => "TUN (sing-box)";
    public bool RequiresSystemWideAccess => true;

    public TunEngine(SettingsStore settings, ILogger<TunEngine> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        if (_process is { HasExited: false }) return;
        _lastProbeFailed = false;

        WarnAboutForeignSingBox();

        var blockIps = DetectDnsBlockIps();
        _logs.Add($"DNS engel IP'leri: {string.Join(", ", blockIps)}");
        var doh = await SelectDohServerAsync(ct);

        var rejected = _settings.Current.TunRejectedArgs;
        _settings.Current.EngineArgs.TryGetValue(Id, out var saved);
        if (!string.IsNullOrWhiteSpace(saved) && Strategies.Contains(saved) && !rejected.Contains(saved))
        {
            for (var attempt = 1; attempt <= SavedArgsRetryAttempts; attempt++)
            {
                if (await TryStrategyAsync(saved, blockIps, doh, $"Kayıtlı strateji deneniyor ({attempt}/{SavedArgsRetryAttempts})", ct)) return;
            }
            _logs.Add("Kayıtlı strateji başarısız oldu, diğer stratejiler deneniyor.");
        }

        foreach (var strategy in Strategies)
        {
            if (strategy == saved) continue;
            if (rejected.Contains(strategy))
            {
                _logs.Add($"Atlanıyor (yasaklandı): {strategy}");
                continue;
            }
            ct.ThrowIfCancellationRequested();
            if (await TryStrategyAsync(strategy, blockIps, doh, "Deneniyor", ct)) return;
        }

        _logger.LogError("TUN: hiçbir strateji Discord'a erişemedi");
        _logs.Add("Denenen hiçbir strateji Discord'a erişemedi.");
        _lastProbeFailed = true;
        throw new AllCandidatesFailedException(Id);
    }

    private async Task<bool> TryStrategyAsync(string strategy, IReadOnlyList<string> blockIps, string doh, string label, CancellationToken ct)
    {
        _logger.LogInformation("TUN stratejisi deneniyor ({Label}): {Strategy}", label, strategy);
        _logs.Add($"{label}: {strategy}");

        try
        {
            await SpawnAsync(strategy, blockIps, doh, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "TUN başlatılamadı: {Strategy}", strategy);
            _logs.Add($"Başlatılamadı: {ex.Message}");
            await StopAsync(CancellationToken.None);
            return false;
        }

        await Task.Delay(AdapterUpDelay, ct);
        if (_process is not { HasExited: false })
        {
            _logs.Add("sing-box başladıktan hemen sonra kapandı (ayrıntılar yukarıdaki satırlarda).");
            await StopAsync(CancellationToken.None);
            return false;
        }

        if (await TestConnectivityAsync(TimeSpan.FromSeconds(12)))
        {
            _logger.LogInformation("TUN stratejisi çalışıyor, kaydediliyor: {Strategy}", strategy);
            _logs.Add("Bu strateji çalışıyor, kaydedildi.");
            _settings.Current.EngineArgs[Id] = strategy;
            _settings.Current.TunVerified = true;
            _settings.Save();
            return true;
        }

        _logs.Add("Bu strateji Discord'a erişemedi.");
        await StopAsync(CancellationToken.None);
        return false;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (_process is { HasExited: false } process)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                // Bağdaştırıcı ve yollar sing-box kapanınca kaldırılıyor; bir sonraki motor
                // (ya da strateji) başlamadan önce gerçekten kapandığından emin oluyoruz.
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch { /* süreç zaten sonlanmış olabilir veya bekleme zaman aşımına uğradı */ }
        }
        _process = null;
    }

    public EngineStatus GetStatus()
    {
        var running = _process is { HasExited: false };
        string detail;
        if (running) detail = "Aktif (yalnızca Discord trafiği)";
        else if (_lastProbeFailed) detail = "Denenen hiçbir strateji Discord'a erişemedi";
        else detail = "Durduruldu";
        return new EngineStatus(Id, DisplayName, running, RequiresSystemWideAccess, null, detail);
    }

    public IReadOnlyList<string> GetRecentLogs() => _logs.Snapshot();
    public void ClearLogs() => _logs.Clear();
    public int? GetOwnProcessId() => _process is { HasExited: false } ? _process.Id : null;

    private async Task SpawnAsync(string strategy, IReadOnlyList<string> blockIps, string doh, CancellationToken ct)
    {
        var exePath = BinaryLocator.Resolve("singbox", "sing-box.exe");
        Directory.CreateDirectory(DataDirectory);
        var configPath = Path.Combine(DataDirectory, "config.json");
        await File.WriteAllTextAsync(configPath, BuildConfig(blockIps, strategy, doh), ct);

        var check = await RunToCompletionAsync(exePath, new[] { "check", "-c", configPath }, TimeSpan.FromSeconds(30), ct);
        if (check.ExitCode != 0)
        {
            throw new InvalidOperationException($"sing-box yapılandırması geçersiz: {check.Output}");
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = DataDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in new[] { "run", "-c", configPath, "-D", DataDirectory }) psi.ArgumentList.Add(arg);

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) _logs.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _logs.Add(e.Data); };
        // bkz. GoodbyeDpiEngine'deki not: servis kapanırken logger dispose edilmiş olabilir.
        process.Exited += (_, _) => { try { _logger.LogWarning("sing-box durdu"); } catch { } };
        try
        {
            process.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }
        _process = process;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _logger.LogInformation("sing-box başlatıldı (strateji: {Strategy}, DoH: {Doh})", strategy, doh);
    }

    /// <summary>Kapsam bilerek dar tutulur: yalnızca Discord alan adları DoH ile çözülür ve
    /// parçalanmış TLS ile gönderilir. Diğer tüm DNS sorguları sistemin kendi DNS sunucusuna
    /// gider ("local"); TUN'a düşen diğer bağlantılar (aynı engel IP'sine ya da aynı Cloudflare
    /// aralığına giden başka siteler) TUN yokmuş gibi doğrudan geçer.</summary>
    internal static string BuildConfig(IEnumerable<string> dnsBlockIps, string strategy, string dohServer)
    {
        var routes = new List<string>(DiscordRanges);
        routes.AddRange(dnsBlockIps.Select(ip => ip + "/32"));

        var fragmentRule = new Dictionary<string, object>
        {
            ["inbound"] = new[] { "tun-in" },
            ["domain_suffix"] = DiscordDomains,
            ["network"] = new[] { "tcp" },
            ["action"] = "route",
            ["outbound"] = "direct",
        };
        if (strategy is "segment" or "both") fragmentRule["tls_fragment"] = true;
        if (strategy != "segment") fragmentRule["tls_record_fragment"] = true;

        var config = new Dictionary<string, object>
        {
            ["log"] = new Dictionary<string, object> { ["level"] = "warn", ["timestamp"] = true },
            ["dns"] = new Dictionary<string, object>
            {
                ["servers"] = new object[]
                {
                    new Dictionary<string, object> { ["type"] = "https", ["tag"] = "doh", ["server"] = dohServer },
                    new Dictionary<string, object> { ["type"] = "local", ["tag"] = "system" },
                },
                ["rules"] = new object[]
                {
                    new Dictionary<string, object> { ["domain_suffix"] = DiscordDomains, ["server"] = "doh" },
                },
                ["final"] = "system",
            },
            ["inbounds"] = new object[]
            {
                new Dictionary<string, object>
                {
                    ["type"] = "tun",
                    ["tag"] = "tun-in",
                    ["interface_name"] = InterfaceName,
                    ["address"] = new[] { InterfaceAddress },
                    ["mtu"] = 1400,
                    ["auto_route"] = true,
                    ["strict_route"] = false,
                    ["route_address"] = routes.ToArray(),
                    ["stack"] = "gvisor",
                },
            },
            ["outbounds"] = new object[]
            {
                new Dictionary<string, object> { ["type"] = "direct", ["tag"] = "direct" },
            },
            ["route"] = new Dictionary<string, object>
            {
                ["auto_detect_interface"] = true,
                ["default_domain_resolver"] = "system",
                ["rules"] = new object[]
                {
                    new Dictionary<string, object> { ["action"] = "sniff" },
                    new Dictionary<string, object> { ["protocol"] = "dns", ["action"] = "hijack-dns" },
                    new Dictionary<string, object> { ["inbound"] = new[] { "tun-in" }, ["domain_suffix"] = DiscordDomains, ["action"] = "resolve", ["server"] = "doh", ["strategy"] = "ipv4_only" },
                    fragmentRule,
                },
                ["final"] = "direct",
            },
        };
        return JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Sistem DNS'inin engelli alan adları için döndürdüğü "engel sayfası" IP'leri:
    /// Discord adları Cloudflare'in 162.159.0.0/16 bloğu dışında bir yere çözülüyorsa o IP
    /// DNS engelidir.</summary>
    private static List<string> DetectDnsBlockIps()
    {
        var result = new List<string>(KnownDnsBlockIps);
        foreach (var host in new[] { "discord.com", "gateway.discord.gg", "discordapp.com" })
        {
            try
            {
                foreach (var ip in System.Net.Dns.GetHostAddresses(host).Where(a => a.AddressFamily == AddressFamily.InterNetwork))
                {
                    var b = ip.GetAddressBytes();
                    var isCloudflare = b[0] == 162 && b[1] == 159;
                    var isPrivateOrLocal = b[0] is 127 or 10 or 0 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31);
                    if (!isCloudflare && !isPrivateOrLocal && !result.Contains(ip.ToString())) result.Add(ip.ToString());
                }
            }
            catch
            {
                // çözülemeyen ad: engel IP'si bulunamadı, bilinenlerle devam
            }
        }
        return result;
    }

    /// <summary>discord.com'u Cloudflare adresine çözebilen ilk DoH sunucusu; hiçbiri yoksa 1.1.1.1.</summary>
    private async Task<string> SelectDohServerAsync(CancellationToken ct)
    {
        foreach (var (ip, url) in DohCandidates)
        {
            ct.ThrowIfCancellationRequested();
            var answers = await ResolveViaDohAsync(url, "discord.com");
            if (answers.Any(a => a.StartsWith("162.159.", StringComparison.Ordinal)))
            {
                _logs.Add($"DoH sunucusu: {ip}");
                return ip;
            }
            _logs.Add($"DoH sunucusu {ip} kullanılamıyor.");
        }
        _logs.Add("Hiçbir DoH sunucusuna ulaşılamadı; 1.1.1.1 ile devam ediliyor.");
        return DohCandidates[0].Ip;
    }

    private static async Task<string[]> ResolveViaDohAsync(string serverUrl, string host)
    {
        try
        {
            using var handler = new HttpClientHandler { UseProxy = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{serverUrl}?name={Uri.EscapeDataString(host)}&type=A");
            req.Headers.Accept.ParseAdd("application/dns-json");
            using var resp = await http.SendAsync(req);
            if (!resp.IsSuccessStatusCode) return Array.Empty<string>();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            if (!doc.RootElement.TryGetProperty("Answer", out var answers)) return Array.Empty<string>();
            return answers.EnumerateArray()
                .Where(a => a.TryGetProperty("type", out var t) && t.GetInt32() == 1)
                .Select(a => a.GetProperty("data").GetString() ?? "")
                .Where(x => x.Length > 0)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>TUN sistem genelinde Discord aralığını kapsadığı için bu sürecin kendi
    /// isteği de bağdaştırıcıdan geçer; herhangi bir HTTP yanıtı "erişilebilir" sayılır.</summary>
    private async Task<bool> TestConnectivityAsync(TimeSpan timeout)
    {
        for (var attempt = 1; attempt <= ConnectivityTestAttempts; attempt++)
        {
            try
            {
                using var client = new HttpClient { Timeout = timeout };
                using var response = await client.GetAsync(ConnectivityProbeUrl);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("TUN bağlantı testi hatası (deneme {Attempt}/{Max}): {Error}", attempt, ConnectivityTestAttempts, ex.Message);
                _logs.Add($"Bağlantı testi hatası (deneme {attempt}/{ConnectivityTestAttempts}): {ex.Message}");
                if (attempt < ConnectivityTestAttempts) await Task.Delay(TimeSpan.FromSeconds(1.5));
            }
        }
        return false;
    }

    /// <summary>Servis beklenmedik şekilde kapandıysa bizim sing-box'ımız sahipsiz kalıp
    /// bağdaştırıcıyı tutuyor olabilir: bundled kopyamızdan çalışan ve bizim yönetmediğimiz
    /// süreçler kapatılır. Başka bir uygulamanın (ör. SplitWire-Turkey'in TUN'u) sing-box'ı
    /// aynı Discord aralığını yönlendiriyor olabilir; ona dokunulmaz, yalnızca günlüğe yazılır.</summary>
    private void WarnAboutForeignSingBox()
    {
        try
        {
            var ownPath = BinaryLocator.Resolve("singbox", "sing-box.exe");
            foreach (var p in Process.GetProcessesByName("sing-box"))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { }
                if (path is not null && string.Equals(path, ownPath, StringComparison.OrdinalIgnoreCase))
                {
                    if (p.Id == _process?.Id) continue;
                    _logs.Add($"Önceki oturumdan kalan sing-box kapatılıyor (PID {p.Id}).");
                    try { p.Kill(entireProcessTree: true); p.WaitForExit(5000); } catch { }
                    continue;
                }
                _logs.Add($"Uyarı: başka bir sing-box çalışıyor (PID {p.Id}{(path is null ? "" : ", " + path)}). Aynı adresleri yönlendiriyorsa TUN düzgün çalışmayabilir.");
            }
        }
        catch { }
    }

    private static async Task<(int ExitCode, string Output)> RunToCompletionAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("sing-box başlatılamadı");
        var stdout = p.StandardOutput.ReadToEndAsync(ct);
        var stderr = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await p.WaitForExitAsync(ct).WaitAsync(timeout, ct);
        }
        catch (TimeoutException)
        {
            try { p.Kill(true); } catch { }
            return (-1, "zaman aşımı");
        }
        return (p.ExitCode, ((await stdout) + "\n" + (await stderr)).Trim());
    }
}
