using System.Text.Json;
using SplitCord.Service.Dns;
using SplitCord.Service.Engines;

namespace SplitCord.Service.Config;

public sealed class ServiceSettings
{
    // Otomatik modun giriş noktası — kullanıcı talebiyle Zapret, Zapret2'nin önüne alındı
    // (bkz. DpiEngineManager.SwitchToAsync'teki eskalasyon: Zapret -> Zapret2 -> ByeDPI ->
    // GoodbyeDPI). Zapret2, ByeDPI ve GoodbyeDPI sırasıyla ikinci, üçüncü ve son çare
    // olarak devrede. NOT: bu yalnızca settings.json HİÇ yoksa (gerçek fresh install)
    // etkili — var olan kurulumlarda kayıtlı ActiveEngineId'ye dokunulmuyor.
    public string ActiveEngineId { get; set; } = "zapret";

    /// <summary>Kapalıyken (varsayılan) ByeDPI yalnızca 9 kişilik kısa/varsayılan aday
    /// listesini tarar. Açıkken bunun ardından ~1000 ek topluluk/fuzzer kaynaklı strateji
    /// de denenir — kapsam artar ama tarama süresi (özellikle hiçbiri çalışmıyorsa) önemli
    /// ölçüde uzayabilir (bkz. ByeDpiEngine.GetCandidateStrategies).</summary>
    public bool ByeDpiUseExtendedCandidates { get; set; } = false;

    /// <summary>true olduğunda ByeDpiEngine, EngineArgs["byedpi"]'nin gerçekten discord.com'a
    /// erişim sağladığı daha önce test edilip doğrulandığını, adaylar arasında yeniden arama
    /// yapmadan doğrudan bu argümanlarla başlayabileceğini bilir. Kullanıcı Ayarlar'dan elle
    /// argüman değiştirdiğinde (bkz. DpiEngineManager.UpdateArgsAsync) tekrar false'a döner.</summary>
    public bool ByeDpiVerified { get; set; } = false;

    /// <summary>ByeDpiVerified ile aynı mantık, GoodbyeDPI için: true olduğunda
    /// EngineArgs["goodbyedpi"]'nin daha önce test edilip gerçekten discord.com'a erişim
    /// sağladığı biliniyor, aday taraması tekrarlanmaz (bkz. GoodbyeDpiEngine.StartAsync).</summary>
    public bool GoodbyeDpiVerified { get; set; } = false;

    /// <summary>ByeDpiVerified ile aynı mantık, Zapret için (bkz. ZapretEngine.StartAsync).</summary>
    public bool ZapretVerified { get; set; } = false;

    /// <summary>ByeDpiVerified ile aynı mantık, Zapret2 için (bkz. Zapret2Engine.StartAsync) —
    /// yalnızca metin/TLS bağlantısının doğrulandığını gösterir, ses için ayrıca bkz.
    /// <see cref="Zapret2VoiceVerified"/>.</summary>
    public bool Zapret2Verified { get; set; } = false;

    /// <summary>Zapret2'nin kayıtlı stratejisiyle STUN Binding Request/Response üzerinden ham
    /// UDP'nin de gerçekten dışarı çıkabildiğinin (Discord sesli kanalının kurulabilir
    /// olduğunun bir göstergesi) doğrulandığını gösterir (bkz. Zapret2Engine.VerifyVoiceAsync).
    /// false ise strateji yalnızca metin/TLS için doğrulanmış demektir, ses belirsizdir.</summary>
    public bool Zapret2VoiceVerified { get; set; } = false;

    /// <summary>Bağlantı testini (kısa HTTP isteği) geçtiği için bir kez "doğrulanmış" sayılıp
    /// sonra gerçek discord.com/app sayfası webview'de yüklenemediği bildirilen argüman
    /// dizileri. Otomatik aday taraması bunları bir daha denemez (bkz. ByeDpiEngine.StartAsync).</summary>
    public List<string> ByeDpiRejectedArgs { get; set; } = new();

    /// <summary>ByeDpiRejectedArgs ile aynı mantık, GoodbyeDPI için (bkz. GoodbyeDpiEngine.StartAsync).</summary>
    public List<string> GoodbyeDpiRejectedArgs { get; set; } = new();

    /// <summary>ByeDpiRejectedArgs ile aynı mantık, Zapret için (bkz. ZapretEngine.StartAsync).</summary>
    public List<string> ZapretRejectedArgs { get; set; } = new();

    /// <summary>ByeDpiRejectedArgs ile aynı mantık, Zapret2 için (bkz. Zapret2Engine.StartAsync).</summary>
    public List<string> Zapret2RejectedArgs { get; set; } = new();

    /// <summary>ByeDpiVerified ile aynı mantık, TUN (sing-box) için (bkz. TunEngine.StartAsync).</summary>
    public bool TunVerified { get; set; } = false;

    /// <summary>ByeDpiRejectedArgs ile aynı mantık, TUN için (bkz. TunEngine.StartAsync).</summary>
    public List<string> TunRejectedArgs { get; set; } = new();

    /// <summary>Motor id'sine göre kalıcı, kullanıcı tarafından Ayarlar ekranından değiştirilebilen
    /// ek komut satırı argümanları. Zapret için boş string, motorun kendi gömülü resmi Discord
    /// stratejisini (bkz. ZapretEngine.BuildDefaultDiscordStrategyArgs) kullanacağı anlamına gelir.</summary>
    public Dictionary<string, string> EngineArgs { get; set; } = new()
    {
        ["byedpi"] = "--split 1+s --disorder 2 --auto=torst",
        // NOT: goodbyedpi-0.2.2.zip release binary'si yalnızca -1..-6 modesetlerini destekliyor
        // (ana branch README'si daha yeni bir geliştirme sürümünün -7..-9/--wrong-chksum
        // seçeneklerini belgeliyor, ama pinlenmiş 0.2.2 release'inde bu seçenekler yok —
        // gerçek binary ile doğrulanmadan sadece dokümantasyona güvenilmemeli).
        // -5, binary'nin kendi --help çıktısında "(this is the default)" olarak işaretli.
        ["goodbyedpi"] = "-5",
        ["zapret"] = "",
        // Zapret2 için boş string, blockcheck2'nin ilk açılışta bir strateji keşfedeceği
        // anlamına gelir (bkz. Zapret2Engine.StartAsync) — Zapret'in kendi boş-string
        // davranışıyla aynı.
        ["zapret2"] = "",
        // TUN motorunun "argümanı" bir TLS parçalama stratejisinin adıdır (bkz. TunEngine.Strategies);
        // boşsa ilk açılışta stratejiler sırayla denenir.
        ["tun"] = "",
    };

    /// <summary>Yerel şifreli DNS yönlendiricisinin (bkz. EncryptedDnsForwarder.cs) sırayla
    /// deneyeceği DNS sağlayıcıları — DoH/DoT/DoQ/DNSCrypt karışık olabilir. Kullanıcı
    /// Ayarlar ekranından değiştirebilir; sırayla denenir, ilk başarılı olan kullanılır.
    /// Boşsa yönlendirici hemen çağıranın kendi sistem çözümleyicisine düşmesine izin verir
    /// (ByeDpiEngine.cs'teki resolve() fallback'i devreye girer).
    /// Varsayılan liste yalnızca bilinen/güvenilir genel DoH sağlayıcıları: Cloudflare
    /// (genelde en hızlısı), Google, Quad9 (güvenlik odaklı), OpenDNS (Cisco), AdGuard'ın
    /// FİLTRESİZ (unfiltered) uç noktası — AdGuard'ın varsayılan uç noktası reklam/izleyici
    /// engelliyor, bu da Discord trafiğini beklenmedik şekilde etkileyebileceğinden
    /// bilinçli olarak filtresiz sürüm seçildi. DoT/DoQ/DNSCrypt sağlayıcılar kullanıcı
    /// tarafından elle eklenebilir.</summary>
    public List<DnsProvider> DnsProviders { get; set; } = new()
    {
        // bkz. DnsDefaultProviderPools.Doh'taki aynı not -- Quad9 canlı testte tutarlı
        // şekilde "505 HTTP Version Not Supported" döndürdüğü için AdGuard'ın arkasına alındı.
        new() { Protocol = DnsProtocol.Doh, Address = "https://dns.google/dns-query" },
        new() { Protocol = DnsProtocol.Doh, Address = "https://cloudflare-dns.com/dns-query" },
        new() { Protocol = DnsProtocol.Doh, Address = "https://doh.opendns.com/dns-query" },
        new() { Protocol = DnsProtocol.Doh, Address = "https://unfiltered.adguard-dns.com/dns-query" },
        new() { Protocol = DnsProtocol.Doh, Address = "https://dns.quad9.net/dns-query" },
        // bkz. DnsDefaultProviderPools.Doh'taki aynı not -- profilsiz/hesapsız, canlı
        // doğrulanmış bir yedek DoH sunucusu.
        new() { Protocol = DnsProtocol.Doh, Address = "https://dns.nextdns.io/" },
        // bkz. DnsProtocolTiers.ApplyTier'daki aynı not -- yukarıdakiyle AYNI hedefe
        // (dns.nextdns.io) bundled nextdns.exe üzerinden, farklı bir istemciyle ulaşan
        // deneysel bir ek yol. Address kullanılmıyor (bkz. NextDnsUpstream).
        new() { Protocol = DnsProtocol.NextDns, Address = "" },
    };

    /// <summary>true olduğunda DnsProtocolScanner'ın (bkz. Dns/DnsProtocolScanner.cs) bu ağda
    /// hangi şifreli DNS protokolünün çalıştığını bir kez keşfedip DnsProviders'ı buna göre
    /// güncellediği biliniyor — bir daha bu tarama yapılmaz (ByeDpiVerified ile aynı mantık).
    /// Kullanıcı Ayarlar'dan DnsProviders'ı elle değiştirirse bu bayrak DOKUNULMAZ (tarama
    /// yalnızca hiç çalışmamışsa devreye girer).</summary>
    public bool DnsProtocolVerified { get; set; } = false;

    /// <summary>DnsProtocolVerified true olduğunda taramayı kazanan protokol — yalnızca
    /// bilgi/tanılama amaçlı (ör. kazanan DoH ise Zapret2Engine bunu blockcheck2'nin kendi
    /// DOH_SERVERS/SECURE_DNS ayarına da yansıtmak için okuyor, bkz. Zapret2Engine.cs).</summary>
    public DnsProtocol? VerifiedDnsProtocol { get; set; } = null;

    /// <summary>Manuel modun Gelişmiş bölümünden kullanıcının elle sabitlediği DNS protokolü —
    /// null ("Otomatik") ise Zapret2/Zapret/ByeDPI kendi DoH→DoT→DoQ→DNSCrypt 4 tier'lik
    /// döngüsünü olduğu gibi çalıştırır. Bir değer sabitlenmişse (yalnızca IsManualActivation
    /// true iken, yani Manuel modda etkili — bkz. IDnsTierAware) motorlar 4 tier'i denemek
    /// yerine YALNIZCA bu protokolü kullanır (bkz. Dns/DnsProtocolTiers.ManualPinnedProtocolTimeout
    /// — Zapret2/blockcheck2 için 15 dakikalık üst sınır, diğer motorlarda sabit aday listesi
    /// zaten kendiliğinden sonlandığı için üst sınıra gerek yok). GoodbyeDPI bu ayardan
    /// etkilenmez (DNS tier döngüsünün tamamen dışında).</summary>
    public DnsProtocol? ManualDnsProtocol { get; set; } = null;

    /// <summary>Kayıtlı EngineArgs[engineId] stratejisinin HANGİ DNS protokolüyle birlikte
    /// doğrulandığı — VerifiedDnsProtocol'den (tek, paylaşılan, "en son hangi motor hangi
    /// protokolü denedi" bilgisini tutan alan) FARKLI olarak, HER MOTOR KENDİ kombosunu ayrı
    /// hatırlıyor. Kullanıcı talebi: kayıtlı bir ayar varsa (ister Otomatik ister Manuel modda)
    /// motor DOĞRUDAN bu ayar+protokol KOMBOSUYLA başlatılmalı — yalnızca argüman string'ini
    /// değil, hangi DnsProviders tier'iyle birlikte doğrulandığını da. Bu alan olmadan, ARADA
    /// başka bir motor (ör. ByeDPI) kendi tier döngüsüyle paylaşılan DnsProviders'ı
    /// DEĞİŞTİRMİŞSE, bu motorun kayıtlı ayarı YANLIŞ bir DNS protokolüyle yeniden denenip
    /// (aslında çalışan bir kombinasyon) haksız yere başarısız sayılabilirdi. StartAsync'teki
    /// kayıtlı-ayar hızlı yolu, denemeden ÖNCE DnsProviders'ı bu alana göre yeniden kuruyor.</summary>
    public DnsProtocol? Zapret2VerifiedProtocol { get; set; } = null;

    /// <summary>Zapret2VerifiedProtocol ile aynı mantık, Zapret için.</summary>
    public DnsProtocol? ZapretVerifiedProtocol { get; set; } = null;

    /// <summary>Zapret2VerifiedProtocol ile aynı mantık, ByeDPI için.</summary>
    public DnsProtocol? ByeDpiVerifiedProtocol { get; set; } = null;

    /// <summary>Zapret2'nin Otomatik moddaki (allowEscalation=true, yani IsManualActivation=false)
    /// DNS protokolü tier döngüsünde HER bir protokolü blockcheck2 ile tarama üst sınırı
    /// (dakika) — kullanıcı talebi: Ayarlar > DPI Aşımı > Gelişmiş'ten 5-60 dakika arasında
    /// özelleştirilebilir bir slider ile ayarlanıyor. Varsayılan 5 (eski sabit değerle aynı).</summary>
    public int Zapret2AutomaticTierTimeoutMinutes { get; set; } = 5;

    /// <summary>Zapret2AutomaticTierTimeoutMinutes ile aynı mantık, Manuel mod
    /// (IsManualActivation=true) için. Varsayılan 10 (eski sabit değerle aynı).</summary>
    public int Zapret2ManualTierTimeoutMinutes { get; set; } = 10;

    /// <summary>KULLANICI TALEBİ: Ayarlar > DPI Aşımı > Dışlamalar — Zapret VE Zapret2'nin
    /// ORTAK kullandığı hostlist-exclude dosyasının repodan (bkz. HostlistManager.RepoRawUrl)
    /// otomatik güncellenip güncellenmeyeceği. Kapalıyken kullanıcının kendi listesi
    /// olduğu gibi kalır, yalnızca repo senkronu devre dışı kalır — dosyanın kendisi motor
    /// başlatmada hâlâ kullanılmaya devam eder.</summary>
    public bool HostlistAutoUpdateEnabled { get; set; } = true;

    /// <summary>HostlistAutoUpdateEnabled açıkken repo kontrolü arasındaki süre (saat).
    /// Varsayılan 2 (kullanıcı talebi). Slider aralığı için bkz. LocalApiEndpoints'teki
    /// Min/MaxHostlistUpdateIntervalHours.</summary>
    public int HostlistUpdateIntervalHours { get; set; } = 2;

    /// <summary>Kullanıcının Dışlamalar penceresindeki "+" diyaloğuyla EKLEDİĞİ domainlerin
    /// izlenen listesi — yalnızca bu yoldan eklenenler (manuel düzenleme kutusuna doğrudan
    /// yazılanlar DAHİL DEĞİL, bkz. HostlistManager.AddDomain). Periyodik repo senkronu bu
    /// listeye HİÇ dokunmaz/silmez; UI'daki "kullanıcı tarafından eklenen domainler" bölümü
    /// doğrudan bunu gösterir.</summary>
    public List<string> HostlistUserAddedDomains { get; set; } = new();

    /// <summary>HostlistManager'ın repodan en son BAŞARIYLA senkronize ettiği zaman (UTC) —
    /// yalnızca tanılama/bilgi amaçlı.</summary>
    public DateTime? HostlistLastSyncUtc { get; set; } = null;
}

/// <summary>JSON tabanlı, %ProgramData%\SplitCord altında kalıcı basit ayar deposu.
/// SYSTEM oturumunda çalışan servis için kullanıcı profiline değil ortak makine
/// dizinine yazmak gerekiyor.</summary>
public sealed class SettingsStore
{
    private static readonly string DefaultFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "SplitCord",
        "service-settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public ServiceSettings Current { get; private set; }

    private readonly object _lock = new();

    private readonly string FilePath;

    public SettingsStore() : this(DefaultFilePath)
    {
    }

    /// <summary>Ayarları belirtilen dosyada tutar. Yalnızca motor geçişlerini gerçek servisin
    /// ayar dosyasına dokunmadan simüle eden testler için.</summary>
    public SettingsStore(string filePath)
    {
        FilePath = filePath;
        Current = Load();
    }

    // Daha önceki sürümlerde diske yazılmış, yalnızca 2 sağlayıcı içeren ÇOK eski varsayılan
    // liste (DohProviders: List<string> şemasındayken).
    private static readonly List<string> LegacyDefaultDohProviders = new()
    {
        "https://dns.google/dns-query",
        "https://dns.quad9.net/dns-query",
    };

    // DohProviders'ın (List<string>) DnsProviders'a (List<DnsProvider>) tipli hale
    // getirilmeden HEMEN ÖNCEKİ 5'li varsayılan listesi — bu da artık "eski" sayılıyor.
    private static readonly List<string> OldDefaultDohProviders = new()
    {
        "https://cloudflare-dns.com/dns-query",
        "https://dns.google/dns-query",
        "https://dns.quad9.net/dns-query",
        "https://doh.opendns.com/dns-query",
        "https://unfiltered.adguard-dns.com/dns-query",
    };

    // DnsProviders varsayılanının GEÇMİŞTEKİ her hâli -- UpgradeDefaultDnsProviderOrder,
    // kullanıcının listesi bunlardan HERHANGİ biriyle birebir eşleşiyorsa (yani hiç elle
    // özelleştirilmemişse) doğrudan GÜNCEL varsayılana yükseltiyor. Yeni bir varsayılan
    // değişikliği yapıldığında buraya BİR ÖNCEKİ hâl (o değişiklikten hemen önceki) eklenmeli,
    // eskiler silinmemeli -- aksi halde birden fazla sürüm atlayarak güncelleyen kullanıcılar
    // yükseltmeyi kaçırır.
    private static readonly List<List<(DnsProtocol Protocol, string Address)>> OldDefaultDnsProviderSnapshots = new()
    {
        // Cloudflare önce, typed şemaya geçildiğinde (dns.nextdns.io'dan ÖNCE).
        new()
        {
            (DnsProtocol.Doh, "https://cloudflare-dns.com/dns-query"),
            (DnsProtocol.Doh, "https://dns.google/dns-query"),
            (DnsProtocol.Doh, "https://dns.quad9.net/dns-query"),
            (DnsProtocol.Doh, "https://doh.opendns.com/dns-query"),
            (DnsProtocol.Doh, "https://unfiltered.adguard-dns.com/dns-query"),
        },
        // Quad9 önce, dns.nextdns.io eklenmeden ÖNCE.
        new()
        {
            (DnsProtocol.Doh, "https://dns.quad9.net/dns-query"),
            (DnsProtocol.Doh, "https://dns.google/dns-query"),
            (DnsProtocol.Doh, "https://cloudflare-dns.com/dns-query"),
            (DnsProtocol.Doh, "https://doh.opendns.com/dns-query"),
            (DnsProtocol.Doh, "https://unfiltered.adguard-dns.com/dns-query"),
        },
        // dns.nextdns.io eklendi, ama nextdns.exe (DnsProtocol.NextDns) girişi eklenmeden ÖNCE.
        new()
        {
            (DnsProtocol.Doh, "https://dns.quad9.net/dns-query"),
            (DnsProtocol.Doh, "https://dns.google/dns-query"),
            (DnsProtocol.Doh, "https://cloudflare-dns.com/dns-query"),
            (DnsProtocol.Doh, "https://doh.opendns.com/dns-query"),
            (DnsProtocol.Doh, "https://unfiltered.adguard-dns.com/dns-query"),
            (DnsProtocol.Doh, "https://dns.nextdns.io/"),
        },
        // Quad9 hâlâ önde, kullanıcı talebiyle AdGuard'ın arkasına alınmadan ÖNCEKİ 7'li liste.
        new()
        {
            (DnsProtocol.Doh, "https://dns.quad9.net/dns-query"),
            (DnsProtocol.Doh, "https://dns.google/dns-query"),
            (DnsProtocol.Doh, "https://cloudflare-dns.com/dns-query"),
            (DnsProtocol.Doh, "https://doh.opendns.com/dns-query"),
            (DnsProtocol.Doh, "https://unfiltered.adguard-dns.com/dns-query"),
            (DnsProtocol.Doh, "https://dns.nextdns.io/"),
            (DnsProtocol.NextDns, ""),
        },
    };

    private ServiceSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<ServiceSettings>(json);
                if (loaded is not null)
                {
                    MigrateLegacyDohProviders(loaded, json);
                    UpgradeDefaultDnsProviderOrder(loaded);
                    SanitizeLoaded(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Bozuk/okunamayan ayar dosyası -> varsayılanlara dön.
        }
        return new ServiceSettings();
    }

    /// <summary>GÜVENLİK: Ayar dosyası diskten okunduğu için (örneğin klasör servisten ÖNCE bir
    /// kullanıcı tarafından oluşturulmuşsa veya eski bir sürümde API üzerinden doğrulanmadan
    /// kaydedilmişse), içindeki motor argümanları ve DNS adresleri API girdileriyle AYNI
    /// kurallara göre yeniden doğrulanır -- bu değerler SYSTEM olarak çalışan motorlara ve
    /// blockcheck2'ye olduğu gibi aktarılır. Geçersiz bir motor argümanı o motorun
    /// varsayılanına sıfırlanır ve "doğrulanmış" işareti kaldırılır (motor bir sonraki
    /// başlatmada yeniden tarama yapar); geçersiz DNS adresleri ise listeden
    /// çıkarılır.</summary>
    private static void SanitizeLoaded(ServiceSettings loaded)
    {
        var defaults = new ServiceSettings();
        foreach (var (engineId, args) in loaded.EngineArgs.ToList())
        {
            if (EngineArgsValidator.GetError(engineId, args ?? "") is null) continue;
            loaded.EngineArgs[engineId] = defaults.EngineArgs.TryGetValue(engineId, out var def) ? def : "";
            switch (engineId)
            {
                case "byedpi": loaded.ByeDpiVerified = false; break;
                case "goodbyedpi": loaded.GoodbyeDpiVerified = false; break;
                case "zapret": loaded.ZapretVerified = false; break;
                case "zapret2": loaded.Zapret2Verified = false; loaded.Zapret2VoiceVerified = false; break;
                case "tun": loaded.TunVerified = false; break;
            }
        }

        loaded.DnsProviders = loaded.DnsProviders
            .Where(p => p.Protocol == DnsProtocol.NextDns || DnsAddressValidator.GetError(p.Protocol, p.Address) is null)
            .ToList();
    }

    /// <summary>Eski şema (List&lt;string&gt; "DohProviders", hepsi https:// URL'i) yeni tipli
    /// şemaya (List&lt;DnsProvider&gt; "DnsProviders") geçmeden önce yazılmış bir ayar dosyası
    /// olabilir. System.Text.Json bilmediği "DohProviders" alanını SESSİZCE yok sayıp
    /// DnsProviders'ı alan başlatıcısındaki (yeni) varsayılanda bırakır — bu da kullanıcının
    /// özelleştirdiği listeyi sessizce KAYBEDER. Bunu önlemek için dosyayı ayrıca ham
    /// JsonDocument olarak da okuyup eski "DohProviders" alanı varsa elle taşıyoruz.</summary>
    private static void MigrateLegacyDohProviders(ServiceSettings loaded, string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("DohProviders", out var legacyProp) || legacyProp.ValueKind != JsonValueKind.Array)
        {
            return; // zaten yeni şema (ya da hiç DohProviders yok) -- yapılacak bir şey yok
        }

        var legacyUrls = legacyProp.EnumerateArray()
            .Select(e => e.GetString())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!)
            .ToList();

        if (legacyUrls.SequenceEqual(LegacyDefaultDohProviders) || legacyUrls.SequenceEqual(OldDefaultDohProviders))
        {
            // Kullanıcı hiç özelleştirmemiş -- yeni tipli varsayılana yükselt.
            loaded.DnsProviders = new ServiceSettings().DnsProviders;
        }
        else
        {
            // Kullanıcı özelleştirmiş -- her URL'i kaybetmeden DoH tipli girişe sarmalıyoruz
            // (eski şema zaten yalnızca https:// URL'lerini kabul ediyordu, bkz.
            // LocalApiEndpoints'teki eski doğrulama).
            loaded.DnsProviders = legacyUrls.Select(u => new DnsProvider { Protocol = DnsProtocol.Doh, Address = u }).ToList();
        }
    }

    /// <summary>MigrateLegacyDohProviders'daki AYNI desen, typed DnsProviders şeması için:
    /// kullanıcı listeyi hiç özelleştirmemişse (hâlâ bilinen ESKİ varsayılanlardan birinde
    /// duruyorsa) GÜNCEL varsayılana yükseltir. Kullanıcı sırayı/listeyi değiştirmişse
    /// DOKUNULMAZ.</summary>
    private static void UpgradeDefaultDnsProviderOrder(ServiceSettings loaded)
    {
        var current = loaded.DnsProviders.Select(p => (p.Protocol, p.Address)).ToList();

        var isKnownOldDefault = OldDefaultDnsProviderSnapshots.Any(snapshot => current.SequenceEqual(snapshot));
        if (isKnownOldDefault)
        {
            loaded.DnsProviders = new ServiceSettings().DnsProviders;
        }
    }

    public void Save()
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, JsonOptions));
        }
    }

    /// <summary>Ayarlar > Hakkında'daki "Tüm Ayarları Sıfırla" için — fabrika varsayılanlarına
    /// döner ve hemen diske yazar (motor durdurma/yeniden aktifleştirme çağıranın, yani
    /// DpiEngineManager.ResetSettingsAsync'in sorumluluğunda).</summary>
    public void Reset()
    {
        lock (_lock)
        {
            Current = new ServiceSettings();
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, JsonOptions));
        }
    }
}
