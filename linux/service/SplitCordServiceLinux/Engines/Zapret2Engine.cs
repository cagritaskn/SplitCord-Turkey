using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using SplitCord.ServiceLinux.Config;
using SplitCord.ServiceLinux.Dns;

namespace SplitCord.ServiceLinux.Engines;

/// <summary>
/// Otomatik moddaki ikinci motor (Zapret tükenirse, bkz. PORTING_PLAN.md D-2): bol-van/zapret2'nin
/// NATIVE Linux binary'si (nfqws2 — Windows'taki winws2.exe'nin Cygwin'e bağımlı olmayan asıl
/// hâli). ZapretEngine'in aksine sabit/elle yazılmış bir aday listesi kullanmıyor — Zapret2'nin
/// kendi resmi keşif aracı olan blockcheck2'yi (bkz. linux/resources/bin/zapret2/blockcheck2/
/// blockcheck2.sh) BATCH=1 ile programatik olarak çalıştırıp discord.com için gerçekten çalışan
/// bir nfqws2 stratejisi arıyor. blockcheck2 yalnızca TCP/TLS/HTTP3 test ediyor (UDP/ses'e hiç
/// dokunmuyor) — bu yüzden bulunan strateji ile nfqws2 başlatıldıktan sonra ayrıca bir STUN
/// Binding Request/Response (RFC 5389) ile ham UDP'nin bu strateji altında gerçekten dışarı
/// çıkıp çıkamadığı da test ediliyor (bkz. VerifyVoiceAsync). blockcheck2 hiç strateji
/// bulamazsa (ya da bulduğu hiçbiri gerçek discord.com bağlantısında doğrulanamazsa)
/// AllCandidatesFailedException fırlatılır — DpiEngineManager bunu yakalayıp ByeDPI'ye
/// eskalasyon yapar.
///
/// Windows karşılığının (service/SplitCordService/Engines/Zapret2Engine.cs) portu — ana fark:
/// Windows'taki Cygwin makinesi (bundled bash.exe + cygwin1.dll bağımlılığı, /cygdrive/
/// yol çevirisi, eksik dizin/DLL-bulma iş yükleri) TAMAMEN DÜŞTÜ — native Linux'ta bash zaten
/// sistemde var, nfqws2 native bir ELF binary. Paket YAKALAMA da ZapretEngine'deki gibi
/// iptables/NFQUEUE'ya taşındı (bkz. SpawnAsync). DOĞRULANMADI (bkz. PORTING_PLAN.md §2
/// madde 5, R-4.1/R-4.2/R-4.3 ve aşağıdaki ek notlar): hiç gerçek bir Linux'ta çalıştırılmadı.
/// EN BÜYÜK AÇIK VARSAYIM: blockcheck2.sh'nin native Linux sürümünün KENDİ iç test döngüsü
/// için KENDİ iptables/NFQUEUE kuralını yönettiği varsayılıyor (Windows'ta WinDivert filtresini
/// winws2.exe'nin kendi CLI argümanlarına gömüyordu, bu artık mümkün değil) — bu doğrulanana
/// kadar RunBlockcheck2Async'in kendisi HİÇBİR iptables kuralı KURMUYOR, yalnızca script'i
/// çalıştırıp çıktısını okuyor. Script'in gerçekten kendi kuralını kurmadığı ortaya çıkarsa bu
/// metoda da ZapretEngine.SpawnAsync'teki gibi bir NFQUEUE kurulumu eklenmesi gerekecek.
/// </summary>
public sealed class Zapret2Engine : IDpiEngine, IDnsTierAware
{
    private const string ConnectivityProbeUrl = "https://discord.com/app";

    // blockcheck2'nin "quick" taramasındaki temel HTTP grubu (standard/10-http-basic.sh,
    // curl_test_http fonksiyonu — script kaynağından doğrulandı) YALNIZCA düz HTTP (port 80)
    // trafiğini test ediyor; bulduğu adayın WinDivert filtresi de bu yüzden yalnızca
    // "--wf-tcp-out=80" oluyor, 443'e (HTTPS) hiç dokunmuyor — erken durdurma mekanizmamız
    // (bkz. RunBlockcheck2Async'teki earlyStopCts) ilk "AVAILABLE" sinyalinde durduğu için
    // aynı adayın 443/HTTPS için de geçerli olup olmadığını hiç öğrenmiyoruz. Kayıtlı ayarı
    // yeniden doğrularken (TryCandidateAsync, skipHttpConnectivityCheck=false) sabit olarak
    // https://discord.com/app (443) test ediyorduk — stratejinin ETKİ ETMEDİĞİ bir portu
    // test etmek demekti. Canlı testte doğrulandı: bu yüzden "kayıtlı ayar" hızlı yolu
    // HER ZAMAN (20/20) başarısız oluyordu, oysa AYNI strateji gerçek Discord webview'inde
    // (443/HTTPS) sorunsuz çalışıyordu — muhtemelen bu ağda asıl engel DNS seviyesinde olup
    // DoH ile zaten aşıldığından, 443 bu stratejiye hiç ihtiyaç duymadan geçebiliyor.
    // Adayın GERÇEKTEN filtrelediği porta göre doğru test URL'ini seçiyoruz.
    //
    // GÜNCELLENDİ (2026-09-07, bkz. PreConfiguredCandidates'teki AYNI D-xx düzeltmesi):
    // "--wf-tcp-out=" WinDivert'e özgü bir filtre sözdizimiydi, native Linux nfqws2 bunu
    // TANIMIYOR — gerçek karşılığı "--filter-tcp=" (nfqws2 --help ile doğrulandı). Native
    // Linux'ta blockcheck2.sh'nin "daemon argümanları" satırında port bilgisi hiç geçmeyebilir
    // (port seçimi iptables kuralının işi) — bu durumda bu regex eşleşmez ve
    // BuildConnectivityProbeUrl güvenli varsayılana (HTTPS, ConnectivityProbeUrl) düşer, ki bu
    // zaten doğru/zararsız bir davranış (yalnızca "yalnızca port 80'i test et" optimizasyonu
    // kaybolur, yanlış bir sonuç üretmez).
    private static readonly Regex WfTcpOutRegex = new(@"--filter-tcp=(?<ports>\S+)", RegexOptions.Compiled);

    private static string BuildConnectivityProbeUrl(string candidate)
    {
        var match = WfTcpOutRegex.Match(candidate);
        if (match.Success)
        {
            var ports = match.Groups["ports"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (ports.Contains("80") && !ports.Contains("443"))
            {
                return "http://discord.com/app";
            }
        }
        return ConnectivityProbeUrl;
    }

    // WinDivert sürücüsünün paket filtrelemeye gerçekten başlaması için winws2.exe
    // başlatıldıktan sonra kısa bir bekleme (ZapretEngine/GoodbyeDpiEngine ile aynı yaklaşım).
    private static readonly TimeSpan DriverAttachDelay = TimeSpan.FromSeconds(1.5);

    // İlk açılışta kayıtlı ayarın tek bir geçici aksaklık yüzünden boşa harcanmaması için:
    // blockcheck2 taramasına düşmeden önce kaç kez GERÇEKTEN (spawn + test) denenir. Diğer
    // motorlardan (SavedArgsRetryAttempts=3) daha yüksek: Zapret2'nin (winws2.exe + WinDivert)
    // ilk oturması diğerlerine göre biraz daha uzun sürebiliyor. Canlı testte doğrulandı: bu
    // strateji genelde ilk birkaç denemede WinDivert'in henüz tam oturmamış olması yüzünden
    // "SSL connection could not be established" ile başarısız olup (ExitCode=-1 — bkz.
    // TryCandidateAsync'teki StopAsync çağrısı, winws2.exe'nin kendisi çökmüyor, biz
    // durduruyoruz) sonraki denemelerde çalışıyor — kullanıcı talebiyle 6'dan 20'ye çıkarıldı.
    private const int SavedArgsRetryAttempts = 20;

    // KULLANICI TALEBİ: blockcheck2'nin dakikalarca sürebilen taramasına düşmeden ÖNCE, sabit
    // ve elle seçilmiş bir aday listesi sırayla denenir (Windows istemcisinde bulundu, buraya
    // da aynen uygulanıyor — bkz. client/src/main/../../../service/SplitCordService/Engines/
    // Zapret2Engine.cs'teki asıl gerekçe notu). Gerekçe: Teknosanet (canlı testte Türkiye'deki
    // en agresif engelleme yapan ISP'lerden biri olarak gözlemlendi) üzerinde 3 saatlik bir
    // blockcheck2 taramasıyla bulunup GERÇEKTEN doğrulanan bir strateji + kullanıcının ayrıca
    // derlediği ek adaylar — o ağda çalışan bir strateji, daha az agresif ISP'lerde de büyük
    // olasılıkla çalışır, bu yüzden HERKES için varsayılan ilk deneme kümesi olarak eklendi.
    // SIRA ÖNEMLİ ve KORUNMALI: kullanıcının verdiği sıra (Teknosanet'te doğrulanan strateji
    // ilk sırada, diğerleri onun ardından kullanıcının gönderdiği sırayla). Bu liste
    // blockcheck2'nin YERİNE değil, ÖNÜNE geçiyor — hiçbiri çalışmazsa (ya da hepsi kullanıcı
    // tarafından Ayarlar'dan yasaklanmışsa) normal blockcheck2 taramasına (DNS protokolü tier
    // döngüsü dahil) geçiliyor, hiçbir kapsam kaybı yok.
    // CANLI TESTTE BULUNAN GERÇEK BUG (2026-09-07): bu liste Windows istemcisinden BİREBİR
    // kopyalanmıştı (yukarıdaki not) ama "--wf-l3="/"--wf-tcp-out=" WinDivert'e (winws2.exe)
    // özgü bir filtre sözdizimi -- native Linux nfqws2 binary'si bunu TANIMIYOR. Canlı testte
    // doğrulandı: nfqws2 `--wf-l3=ipv4` görünce "unrecognized option" basıp ANINDA (ExitCode=1)
    // çöküyordu -- 9 önayarın TAMAMI, argümanlarından bağımsız olarak, aynı şekilde başarısız
    // oluyordu (bağlantı testi hatası bunun SONUCUYDU, gerçek sebep hiç nfqws2'nin başlamamasıydı).
    // Düzeltme: nfqws2'nin KENDİ (`--help` çıktısıyla doğrulanan) filtre sözdizimine çevrildi:
    // "--wf-l3=" -> "--filter-l3=", "--wf-tcp-out=" -> "--filter-tcp=".
    private static readonly string[] PreConfiguredCandidates =
    {
        "--filter-l3=ipv4 --filter-tcp=443 --in-range=-s1 --lua-desync=oob:urp=b",
        "--filter-l3=ipv4 --filter-tcp=443 --in-range=-s1 --lua-desync=oob:urp=0",
        "--filter-l3=ipv4 --filter-tcp=80 --in-range=-s1 --lua-desync=oob:urp=0",
        "--filter-l3=ipv4 --filter-tcp=80 --in-range=-s1 --lua-desync=oob:urp=b",
        "--filter-l3=ipv4 --filter-tcp=80 --payload=http_req --lua-desync=http_hostcase:spell=hoSt",
        "--filter-l3=ipv4 --filter-tcp=80 --payload=http_req --lua-desync=multidisorder:pos=midsld:seqovl=midsld-1",
        "--filter-l3=ipv4 --filter-tcp=80 --payload=http_req --lua-desync=multidisorder:pos=method+2,midsld",
        "--filter-l3=ipv4 --filter-tcp=80 --payload=http_req --lua-desync=multidisorder:pos=method+2:seqovl=method+1",
        "--filter-l3=ipv4 --filter-tcp=80 --payload=http_req --lua-desync=multidisorder:pos=method+2:seqovl=method+1:seqovl_pattern=fake_default_http",
    };

    // Her hazır önayar için, WinDivert'in ilk bağlanmada ara sıra başarısız olabilme
    // gerçeğine karşı (bkz. SavedArgsRetryAttempts üstündeki not) küçük bir yeniden deneme
    // payı -- kayıtlı/tek bir ayarınkiyle (20) aynı agresiflikte değil (9 aday × 20 çok yavaş
    // olurdu), diğer motorların kayıtlı-ayar denemesiyle (3) aynı büyüklükte.
    private const int PreConfiguredCandidateRetryAttempts = 3;

    // blockcheck2'nin kendisi (bkz. blockcheck2.sh dokümantasyonu/kaynağı) yalnızca TCP/TLS/
    // HTTP3 engellemesini test ediyor, UDP/ses için hiçbir doğrulama yapmıyor. Discord'un
    // GERÇEK ses/RTP medya sunucuları oturuma özel, bölgeye göre atanan ve her görüşmede
    // değişen sunucular olduğu için sabit bir "Discord STUN sunucusu" hostname'i bulup
    // hardcode etmek pratik bir çözüm değil (hangi sunucuyu seçersek seçelim, gerçek bir
    // görüşmenin kullanacağı sunucudan farklı olacak). Buradaki asıl soru zaten "bu winws2
    // stratejisi altında ham UDP dışarı çıkıp gerçek bir yanıt alabiliyor mu" — bunun için
    // herkese açık, her zaman ayakta genel bir STUN sunucusu teşhis gücü açısından eşdeğer.
    private static readonly (string Host, int Port)[] StunProbeTargets =
    {
        ("stun.l.google.com", 19302),
        ("stun1.l.google.com", 19302),
    };

    private static readonly Regex WorkingStrategyRegex = new(
        @"!!!!!\s+\S+:\s+working strategy found for ipv\d+\s+(?<domain>\S+)\s*:\s*(?<daemon>\S+)\s+(?<strategy>.+?)\s*!!!!!",
        RegexOptions.Compiled);

    // blockcheck2, "working strategy found" özet satırını yalnızca bir test GRUBUNU tamamen
    // bitirdikten SONRA yazıyor — ama her TEK denemenin sonucunu (aday + AVAILABLE/UNAVAILABLE)
    // çok daha erken, iki ayrı satır hâlinde basıyor (Windows tarafında canlı testte doğrulanan
    // format, "winws2" yerine "nfqws2" ile — bkz. DOĞRULANMADI notu):
    //   "- curl_test_http ipv4 discord.com : nfqws2 <strateji argümanları>"
    //   "!!!!! AVAILABLE !!!!!"  (ya da "curl: (NN) ..." + "UNAVAILABLE code=NN")
    // Windows tarafında canlı testte doğrulandı: bu ilk AVAILABLE'a kadar dakikalarca sürebilen
    // aynı grup içinde onlarca varyasyon daha deneniyor — yalnızca özet satırını beklemek,
    // çoktan AVAILABLE çıkmış bir adayı kaçırıp taramayı gereksiz uzatıyordu. Bu yüzden aday
    // satırını (aşağıdaki regex) bir sonraki AVAILABLE ile eşleştirip AYNI erken-durdurma
    // mekanizmasını (earlyStopCts) çok daha erken tetikliyoruz.
    //
    // DOĞRULANMADI: Windows portu blockcheck2 çıktısında daemon adı olarak "winws2" arıyordu
    // (winws2.exe'nin kendi adı) — native Linux binary'sinin adı "nfqws2" olduğu için burada
    // "nfqws2" aranıyor, ama blockcheck2.sh'nin native Linux çıktısının GERÇEKTEN bu ismi
    // kullandığı doğrulanmadı (upstream script farklı bir isim/yol da basıyor olabilir).
    private static readonly Regex CandidateLineRegex = new(
        @"^-\s+curl_test\S*\s+ipv\d+\s+\S+\s*:\s*nfqws2\s+(?<strategy>.+)$",
        RegexOptions.Compiled);
    private static readonly Regex AvailableLineRegex = new(@"^!+\s*AVAILABLE\s*!+$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // blockcheck2, "standard" test dizinindeki tüm yöntemleri (HTTP/HTTPS/QUIC, birden çok
    // desync varyasyonu) sırayla dener — tek bir alan adı için bile birkaç dakika sürebilir.
    // Client tarafındaki LONG_RUNNING_TIMEOUT_MS (20dk) ile tutarlı bir üst sınır.
    private static readonly TimeSpan BlockcheckTimeout = TimeSpan.FromMinutes(20);

    private readonly SettingsStore _settings;
    private readonly ILogger<Zapret2Engine> _logger;
    private readonly LogRingBuffer _logs = new(200);
    private Process? _process;
    // blockcheck2'yi çalıştıran bash.exe süreci — winws2 aday süreci (_process) ile AYNI
    // anda ikisi birden var olmaz (biri keşif aşamasında, diğeri doğrulama aşamasında
    // kullanılıyor), ama StopAsync'in her ikisini de bilmesi/öldürebilmesi gerekiyor
    // (bkz. RunBlockcheck2Async'teki not).
    private Process? _blockcheckProcess;
    private bool _lastProbeFailed;

    // Kayıtlı ayar hızlı yolunun (bkz. StartAsync üstü) hangi denemede olduğu — GetStatus()
    // bunu "Kayıtlı ayar deneniyor (N/M)" olarak Detail'e yansıtıyor ki istemci tarafı bu
    // aşamada motor an be an durup kalkarken (her deneme kendi winws2.exe'sini spawn edip
    // öldürüyor) kullanıcıya yanlışlıkla "Durduruldu" göstermesin (kullanıcı talebi). 0 =
    // şu an bu aşamada değil.
    private volatile int _savedArgsAttempt;

    // Hazır önayar döngüsünün (bkz. StartAsync üstündeki PreConfiguredCandidates notu) hangi
    // aşamada olduğu — GetStatus() bunu _savedArgsAttempt ile AYNI mantıkla Detail'e yansıtıyor:
    // bu aşamada da motor sık sık spawn+kill döngüsüne girdiği için "running" flaşlanabiliyor,
    // GERÇEK durumu (hâlâ deneniyor) bunun önüne alıyoruz. null = şu an bu aşamada değil.
    private volatile string? _preConfiguredCandidateStatus;

    public string Id => "zapret2";
    public string DisplayName => "Zapret2";
    public bool RequiresSystemWideAccess => true;

    /// <summary>DpiEngineManager.SwitchToAsync, hedefe StartAsync çağırmadan hemen önce bunu
    /// allowEscalation'a göre ayarlıyor (true=Otomatik giriş noktası → false, yani
    /// IsManualActivation=false; false=Manuel açık seçim → IsManualActivation=true) — bkz.
    /// oradaki OfType&lt;Zapret2Engine&gt;() deseni. DNS protokol tier döngüsünün (bkz.
    /// Dns/DnsProtocolTiers.cs) tier başına üst sınırını belirlemek için kullanılıyor: Manuel'de
    /// blockcheck2 kullanılırken 10dk, Otomatik'te 5dk (kullanıcı talebi).</summary>
    public bool IsManualActivation { get; set; }

    // KULLANICI TALEBİ (Ayarlar > DPI Aşımı > Dışlamalar, Windows istemcisinde bulundu, buraya
    // da aynen uygulanıyor): Zapret ile PAYLAŞILAN, kullanıcı tarafından düzenlenebilen
    // hostlist-exclude dosyası (bkz. HostlistManager.cs).
    private static string HostlistArgs => $"--hostlist-exclude={HostlistManager.FilePath}";

    public Zapret2Engine(SettingsStore settings, ILogger<Zapret2Engine> logger)
    {
        _settings = settings;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken ct)
    {
        if (_process is { HasExited: false }) return;

        _lastProbeFailed = false;

        var rejected = _settings.Current.Zapret2RejectedArgs;

        // Yalnızca BU StartAsync çağrısı boyunca yaşayan bir hafıza: blockcheck2 SCANLEVEL=quick +
        // erken-durdurma sayesinde deterministik çalışıyor -- aynı ağ koşullarında hep AYNI
        // ilk-uygun adayı buluyor. Bir aday gerçek doğrulamada (TestConnectivityAsync ya da
        // "doğrulama sırasında beklenmedik durdu") başarısız olduğunda, blockcheck2'yi tekrar
        // baştan çalıştırdığımızda YİNE aynı adayı bulup üst sınırın (5-15dk) TAMAMINI bu TEK
        // adayı boşuna denemekle harcıyorduk (canlı testte doğrulandı: aynı aday ~16 saniyede bir
        // art arda 10+ kez denenip her seferinde aynı şekilde başarısız oldu). RunBlockcheck2Async'in
        // erken-durdurma mekanizması bu sette olan bir adayı görürse DURMUYOR, blockcheck2'nin bir
        // SONRAKİ (test dosyasındaki farklı bir) adaya geçmesine izin veriyor.
        //
        // KULLANICI TALEBİ (bu turda bulunan ayrı bir loop bugı): kalıcı olarak reddedilmiş
        // (Zapret2RejectedArgs) bir argüman seti blockcheck2'nin bulduğu İLK aday olduğunda, eskiden
        // bu liste burada DEĞİL, yalnızca aşağıdaki foreach içinde (candidate doğrulamaya hiç
        // girmeden "rejected.Contains" ile) kontrol ediliyordu -- ama RunBlockcheck2Async'in erken
        // durdurma mekanizması bunu BİLMEDİĞİ için blockcheck2'yi TAM OLARAK bu reddedilmiş adayı
        // bulur bulmaz durduruyordu, foreach de onu atlayıp triedAndFailed'a hiç EKLEMİYORDU --
        // sonuç: bir sonraki while turunda blockcheck2 yeniden baştan çalıştırılıp deterministik
        // olarak YİNE aynı reddedilmiş adayı buluyor, sonsuz döngüye giriyordu (zapret2 hiç
        // başlamıyordu). Kalıcı reddedilenler listesini BAŞTAN triedAndFailed'a dahil ederek
        // RunBlockcheck2Async'in erken durdurma mekanizması bu adayları hiç görmüyormuş gibi atlayıp
        // blockcheck2'nin AYNI çalıştırma içinde farklı, reddedilmemiş bir adaya geçmesini sağlıyoruz
        // -- zapret2 yalnızca gerçekten yeni ve reddedilmemiş bir ayar bulunduğunda başlatılıyor.
        var triedAndFailed = new HashSet<string>(rejected, StringComparer.Ordinal);

        // Kayıtlı bir ayar varsa (daha önce belirli bir DNS protokolü aktifken doğrulanmış bir
        // (protokol, strateji) ikilisi — DnsProviders o tier'de bırakıldığı için burada AYRICA
        // bir tier değişikliği yapmıyoruz), blockcheck2 taramasına (dakikalar sürebilir) hiç
        // düşmeden önce onu GERÇEKTEN doğrulayarak art arda SavedArgsRetryAttempts kez dener
        // (bkz. ZapretEngine'deki aynı desen) — ses doğrulaması burada TEKRARLANMIYOR, ilk
        // keşifte belirlenen Zapret2VoiceVerified değeri kalıcı kabul ediliyor (her normal
        // açılışta ekstra bir STUN gidiş-dönüşüyle gecikmemek için).
        _settings.Current.EngineArgs.TryGetValue(Id, out var savedArgs);
        if (!string.IsNullOrWhiteSpace(savedArgs) && !rejected.Contains(savedArgs))
        {
            // Kullanıcı talebi: kayıtlı ayar, DOĞRUDAN doğrulandığı DNS protokolüyle birlikte
            // yeniden denenmeli — ARADA başka bir motor DnsProviders'ı değiştirmiş olsa bile
            // (bkz. SettingsStore.Zapret2VerifiedProtocol'deki not). Kayıt yoksa (ör. eski bir
            // ayar dosyasından yükseltme) mevcut DnsProviders'a olduğu gibi güveniyoruz.
            if (_settings.Current.Zapret2VerifiedProtocol is { } savedProtocol)
            {
                DnsProtocolTiers.ApplyTier(_settings, savedProtocol);
            }

            try
            {
                for (var attempt = 1; attempt <= SavedArgsRetryAttempts; attempt++)
                {
                    _savedArgsAttempt = attempt;
                    var label = $"Kayıtlı ayar deneniyor ({attempt}/{SavedArgsRetryAttempts})";
                    if (await TryCandidateAsync(savedArgs, label, ct, verifyVoice: false)) return;
                }
            }
            finally
            {
                _savedArgsAttempt = 0;
            }
            _logger.LogWarning(
                "Zapret2 kayıtlı ayarı {Max} denemenin tamamında başarısız oldu, DNS protokolü tier taramasına geçiliyor: {Args}",
                SavedArgsRetryAttempts, savedArgs);
            _logs.Add($"Kayıtlı ayar {SavedArgsRetryAttempts} denemenin tamamında başarısız oldu, DNS protokolü tier taramasına geçiliyor.");
        }

        // KULLANICI TALEBİ: blockcheck2'ye düşmeden önce sabit, elle seçilmiş aday listesi
        // sırayla deneniyor (bkz. PreConfiguredCandidates üstündeki gerekçe notu) — artık
        // yalnızca TEK bir DNS protokolüyle değil, DoH VE DNSCrypt ile sırayla (blockcheck2'nin
        // DNS protokolü döngüsüyle tutarlı olsun diye). None/DNS'siz tier'i BİLEREK hariç —
        // hazır önayarlar zaten sabit/statik bir liste, "DNS'siz" denemesi blockcheck2'nin
        // keşif taramasına daha uygun. Her protokol geçişinde DnsProtocolTiers.ApplyTier ile
        // AÇIKÇA o protokole geçiliyor (önceki adımdan kalma belirsiz bir DnsProviders
        // durumuna güvenmek yerine) — deterministik/test edilebilir olsun diye. Zaten
        // yukarıda denenmiş (kayıtlı ayarla aynı) ya da kullanıcı tarafından yasaklanmış
        // adaylar atlanıyor; atlanan/başarısız olan HER aday triedAndFailed'a eklenip
        // blockcheck2'nin erken-durdurma mekanizmasının bunları bir daha bulup boşuna
        // denememesi sağlanıyor (bkz. bu HashSet'in üstündeki asıl gerekçe notu).
        if (PreConfiguredCandidates.Length > 0)
        {
            var preConfiguredProtocols = new[] { DnsProtocol.Doh, DnsProtocol.DnsCrypt };
            foreach (var preConfiguredProtocol in preConfiguredProtocols)
            {
                ct.ThrowIfCancellationRequested();
                DnsProtocolTiers.ApplyTier(_settings, preConfiguredProtocol);
                _logger.LogInformation(
                    "Zapret2: blockcheck2'den önce {Count} hazır önayar deneniyor (DNS protokolü: {Protocol})",
                    PreConfiguredCandidates.Length, preConfiguredProtocol);
                _logs.Add($"Hazır önayarlar deneniyor (DNS protokolü: {preConfiguredProtocol}, {PreConfiguredCandidates.Length} adet)...");

                try
                {
                    for (var i = 0; i < PreConfiguredCandidates.Length; i++)
                    {
                        var candidate = PreConfiguredCandidates[i];
                        ct.ThrowIfCancellationRequested();

                        if (candidate == savedArgs) continue; // yukarıda zaten denendi
                        if (rejected.Contains(candidate))
                        {
                            _logger.LogInformation("Zapret2 hazır önayarı atlanıyor (daha önce reddedildi): {Args}", candidate);
                            triedAndFailed.Add(candidate);
                            continue;
                        }

                        var succeeded = false;
                        for (var attempt = 1; attempt <= PreConfiguredCandidateRetryAttempts; attempt++)
                        {
                            _preConfiguredCandidateStatus = $"Hazır önayar deneniyor ({preConfiguredProtocol}, {i + 1}/{PreConfiguredCandidates.Length}, deneme {attempt}/{PreConfiguredCandidateRetryAttempts})";
                            if (await TryCandidateAsync(candidate, _preConfiguredCandidateStatus, ct, verifyVoice: true))
                            {
                                succeeded = true;
                                break;
                            }
                        }
                        if (succeeded) return;
                        triedAndFailed.Add(candidate);
                    }
                }
                finally
                {
                    _preConfiguredCandidateStatus = null;
                }

                _logger.LogInformation("Zapret2: DNS protokolü {Protocol} ile hiçbir hazır önayar çalışmadı", preConfiguredProtocol);
                _logs.Add($"DNS protokolü {preConfiguredProtocol} ile hiçbir hazır önayar çalışmadı.");
            }

            _logger.LogInformation("Zapret2: hiçbir hazır önayar (DoH/DNSCrypt) çalışmadı, blockcheck2 taramasına geçiliyor");
            _logs.Add("Hiçbir hazır önayar (DoH/DNSCrypt) çalışmadı, blockcheck2 taramasına geçiliyor.");
        }

        // Manuel > Gelişmiş'ten kullanıcı tek bir DNS protokolü sabitlediyse (bkz.
        // SettingsStore.ManualDnsProtocol), 4 tier'lik döngüye hiç girmiyoruz — YALNIZCA o
        // protokolle, sabit 15 dakikalık bir üst sınır içinde blockcheck2 taranıyor (kullanıcı
        // talebi: "yalnızca o DNS protokolü ile 15 dakika boyunca blockcheck2 taraması
        // yapılsın"). Yalnızca Manuel açık seçimde etkili — Otomatik giriş noktasında bu ayar
        // yok sayılır, olağan 4 tier'lik döngü çalışır.
        if (IsManualActivation && _settings.Current.ManualDnsProtocol is { } pinnedProtocol)
        {
            if (await ScanProtocolWithinBudgetAsync(pinnedProtocol, DnsProtocolTiers.ManualPinnedProtocolTimeout, savedArgs, rejected, triedAndFailed, ct))
            {
                // Kullanıcı "DNS'siz" protokolünü sabitlemiş olabilir -- bkz.
                // RestoreDefaultAfterNoneTier'daki not, DnsProviders'ı bilerek boş bırakmıyoruz.
                if (pinnedProtocol == DnsProtocol.None) DnsProtocolTiers.RestoreDefaultAfterNoneTier(_settings);
                return;
            }

            DnsProtocolTiers.RestoreDefaultAfterNoneTier(_settings);
            _logger.LogError("blockcheck2: Manuel modda sabitlenen DNS protokolü {Protocol} ile çalışan bir strateji bulunamadı", pinnedProtocol);
            _logs.Add($"Sabitlenen DNS protokolü ({pinnedProtocol}) ile çalışan bir strateji bulunamadı.");
            _lastProbeFailed = true;
            throw new AllCandidatesFailedException(Id);
        }

        // DoH→DoT→DoQ→DNSCrypt dış döngüsü (kullanıcı talebi — bkz. plan Faz 9 v2): her tier
        // "aktif" yapılıp (ApplyTier: DnsProviders o tier'in havuzuna ayarlanır) blockcheck2 o
        // tier aktifken üst sınır (Otomatik 5dk/Manuel 10dk) dolana kadar TEKRAR TEKRAR baştan
        // çalıştırılır — canlı ağ üzerinden test ettiği için her çalıştırmada bulduğu aday hafif
        // değişebilir, ayrıca gerçek doğrulama adımı (TryCandidateAsync→SelfTestResolver) o
        // tier'in protokolünü kullanır. Bir (protokol, aday) ikilisi doğrulanırsa hemen kaydedip
        // dönülür; 4 tier de tükenirse (hiçbirinde hiçbir ayar bulunamazsa) AllCandidatesFailedException
        // fırlatılır — DpiEngineManager bunu yakalayıp Zapret'e (Zapret2'ye değil) eskalasyon
        // yapar, Zapret de KENDİ DoH→DoT→DoQ→DNSCrypt döngüsünü sıfırdan dener.
        // Kullanıcı talebi: Ayarlar > DPI Aşımı > Gelişmiş'teki slider'dan özelleştirilebilir
        // (5-60dk, bkz. SettingsStore.Zapret2AutomaticTierTimeoutMinutes/Zapret2ManualTierTimeoutMinutes).
        var perTierTimeout = TimeSpan.FromMinutes(IsManualActivation
            ? _settings.Current.Zapret2ManualTierTimeoutMinutes
            : _settings.Current.Zapret2AutomaticTierTimeoutMinutes);
        foreach (var protocol in DnsProtocolTiers.Order)
        {
            if (await ScanProtocolWithinBudgetAsync(protocol, perTierTimeout, savedArgs, rejected, triedAndFailed, ct))
            {
                // "No DNS" tier'i kazandıysa DnsProviders bilerek boş kaldı (bkz.
                // RestoreDefaultAfterNoneTier'daki not) -- kullanıcı talebi: sonraki aşım
                // yöntemleri/motorlar için şifreli DNS tekrar devreye girmeli.
                if (protocol == DnsProtocol.None) DnsProtocolTiers.RestoreDefaultAfterNoneTier(_settings);
                return;
            }
        }

        // 4 gerçek protokol de (ve son çare "DNS'siz" tier'i de) tükendi -- DnsProviders'ı
        // bilerek boş bırakmıyoruz (bkz. RestoreDefaultAfterNoneTier).
        DnsProtocolTiers.RestoreDefaultAfterNoneTier(_settings);

        _logger.LogError("blockcheck2: {Count} DNS protokolü/tier'inin hiçbirinde çalışan bir strateji bulunamadı", DnsProtocolTiers.Order.Length);
        _logs.Add($"{DnsProtocolTiers.Order.Length} DNS protokolü/tier'inin (DoH/DNSCrypt/DoT/DoQ/DNS'siz) hiçbirinde çalışan bir strateji bulunamadı.");
        _lastProbeFailed = true;
        throw new AllCandidatesFailedException(Id);
    }

    /// <summary>Verilen protokolü "aktif" yapıp (ApplyTier) süre dolana kadar blockcheck2'yi
    /// TEKRAR TEKRAR baştan çalıştırır, bulduğu her adayı gerçek doğrulamadan geçirir — bir aday
    /// doğrulanırsa true döner (StartAsync bu durumda hemen return eder), süre dolup hiçbiri
    /// doğrulanmazsa false döner (StartAsync bir sonraki protokole/hataya geçer). Hem 4 tier'lik
    /// döngü hem de Manuel'de sabitlenen tek-protokol yolu tarafından ortak kullanılıyor.</summary>
    private async Task<bool> ScanProtocolWithinBudgetAsync(DnsProtocol protocol, TimeSpan budget, string? savedArgs, List<string> rejected, HashSet<string> triedAndFailed, CancellationToken ct)
    {
        DnsProtocolTiers.ApplyTier(_settings, protocol);
        _logger.LogInformation("Zapret2: DNS protokolü {Protocol} aktifken blockcheck2 taranıyor (üst sınır {Timeout})", protocol, budget);
        _logs.Add($"DNS protokolü {protocol} aktifken taranıyor (üst sınır {budget}).");

        var deadline = DateTime.UtcNow + budget;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();

            // Kalan bütçe RunBlockcheck2Async'e AKTARILIYOR ki tek bir çalıştırma bu tier'in
            // bütçesini aşıp devam edemesin (bkz. RunBlockcheck2Async'teki budgetCts notu —
            // canlı testte bulunan gerçek bug: önceden yalnızca bu while koşulu "bir sonraki
            // deneme başlamadan önce" bakıyordu, çalışmakta olan TEK bir blockcheck2 süreci
            // bu bütçeye hiç bağlı değildi, yalnızca çok daha büyük olan sabit
            // BlockcheckTimeout'a (20dk) tabiydi).
            var remainingBudget = deadline - DateTime.UtcNow;
            if (remainingBudget <= TimeSpan.Zero) break;

            List<string> candidates;
            try
            {
                candidates = await RunBlockcheck2Async(ct, forceDoh: protocol == DnsProtocol.Doh, excludeCandidates: triedAndFailed, remainingBudget: remainingBudget);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "blockcheck2 çalıştırılamadı");
                _logs.Add($"blockcheck2 çalıştırılamadı: {ex.Message}");
                _lastProbeFailed = true;
                throw new AllCandidatesFailedException(Id);
            }

            if (candidates.Count == 0)
            {
                _logger.LogWarning("blockcheck2 ({Protocol}) çalışan bir strateji bulamadı, süre kaldıysa yeniden denenecek", protocol);
                continue;
            }

            foreach (var candidate in candidates)
            {
                if (candidate == savedArgs)
                {
                    // DÜZELTİLDİ (2026-09-04, canlı testte bulunan GERÇEK BUG — bkz.
                    // PORTING_PLAN.md D-34): bu adayı yukarıda ZATEN SavedArgsRetryAttempts
                    // (20) kez deneyip başarısız olmuştuk -- ama triedAndFailed'a EKLEMEDEN
                    // "continue" edince, RunBlockcheck2Async'in excludeCandidates'ı bunu hiç
                    // görmüyordu ve blockcheck2 BİR SONRAKİ çağrıda YİNE AYNI (deterministik)
                    // adayı bulup erken duruyordu -- bu da dış while döngüsünü, tüm bütçe
                    // (5-15dk) tükenene kadar TEK bir (zaten bilinen-başarısız) adayı sonsuza
                    // dek yeniden keşfedip atlayan bir DÖNGÜYE sokuyordu; asla FARKLI bir
                    // aday denenmiyordu. Hemen altındaki `rejected.Contains` dalı BUNU ZATEN
                    // doğru yapıyordu (triedAndFailed.Add + continue) -- aynı düzeltme burada
                    // eksikti, şimdi eklendi.
                    triedAndFailed.Add(candidate);
                    continue;
                }
                if (rejected.Contains(candidate))
                {
                    // Bu tarama BAŞLARKEN triedAndFailed zaten rejected'ın tamamıyla dolduruldu
                    // (bkz. StartAsync'teki not), bu yüzden normalde buraya hiç düşülmemeli --
                    // ama tarama SÜRERKEN kullanıcı ayrı bir uçtan (ör. Ayarlar ekranından) yeni
                    // bir strateji reddettiyse (rejected canlı/paylaşılan liste), o adayı da
                    // burada triedAndFailed'a ekleyip AYNI loop bugının bu geç-reddetme
                    // senaryosunda da oluşmasını engelliyoruz.
                    _logger.LogInformation("Zapret2 stratejisi atlanıyor (daha önce reddedildi): {Args}", candidate);
                    triedAndFailed.Add(candidate);
                    continue;
                }
                ct.ThrowIfCancellationRequested();
                if (await TryCandidateAsync(candidate, "blockcheck2 adayı deneniyor", ct, verifyVoice: true, skipHttpConnectivityCheck: true)) return true;
                // Bu oturumda bir daha aynı adayı bulup boşuna denemeyelim -- bkz. triedAndFailed
                // üstündeki not. RunBlockcheck2Async bunu görünce erken durmayıp bir sonraki
                // adaya geçecek.
                triedAndFailed.Add(candidate);
            }
            // hiçbiri doğrulanmadı -- süre kaldıysa while koşulu blockcheck2'yi aynı protokol
            // altında baştan yeniden dener.
        }

        _logger.LogWarning("Zapret2: DNS protokolü {Protocol} ile üst sınır içinde çalışan bir ayar bulunamadı", protocol);
        _logs.Add($"DNS protokolü {protocol} ile üst sınır içinde çalışan bir ayar bulunamadı.");
        return false;
    }

    /// <summary>blockcheck2.sh'yi (bkz. linux/resources/bin/zapret2/blockcheck2/) SİSTEMİN
    /// KENDİ bash'iyle BATCH=1 (etkileşimli soruları atlar) ve DOMAINS=discord.com ile
    /// çalıştırır, stdout'unu satır satır okuyup "!!!!! ... working strategy found ...
    /// !!!!!" desenindeki, daemon'u nfqws2 olan satırları ayrıştırır.
    ///
    /// Windows karşılığından FARK: bundled Cygwin bash.exe yerine "bash" (PATH üzerinden
    /// çözümlenir — Linux'ta bash neredeyse evrensel olarak /bin/bash'te, ayrıca çoğu
    /// dağıtımda /usr/bin/bash'e sembolik bağlantı). Windows'taki cygwinDir PATH-injection'ı,
    /// eksik dizin (tmp/var/run/...) oluşturma iş yükü ve /cygdrive/ yol çevirisi TAMAMEN
    /// KALKTI — bunların hepsi yalnızca BUNDLED bir Cygwin dağıtımının eksikliklerini
    /// gidermek içindi, sistemin kendi bash'i bu sorunların hiçbirine sahip değil.</summary>
    private async Task<List<string>> RunBlockcheck2Async(CancellationToken ct, bool forceDoh, HashSet<string> excludeCandidates, TimeSpan remainingBudget)
    {
        const string BashCommand = "bash";
        // DOĞRULANDI (2026-09-04, gh api ile bol-van/zapret2 kaynağı incelendi): blockcheck2.sh
        // repo KÖKÜNDE duruyor, "blockcheck2" adında bir alt klasör YOK — nfq2/, lua/, common/
        // vb. hepsi doğrudan zapret2 kökünün altında kardeş dizinler. Önceki bir sürümde burada
        // yanlışlıkla Windows bundle'ının (zapret-win-bundle) kendi sardığı "blockcheck2/" alt
        // klasörü varsayılmıştı — düzeltildi.
        var blockcheck2Dir = BinaryLocator.ToolDir("zapret2");
        if (!File.Exists(Path.Combine(blockcheck2Dir, "blockcheck2.sh")))
        {
            throw new FileNotFoundException("blockcheck2.sh bulunamadı", blockcheck2Dir);
        }

        // Windows'taki AYNI kararlılık önlemi (WinDivert'in "tek işleyici" kısıtlaması NFQUEUE'da
        // "aynı kuyruk numarasına tek bağlanan" kısıtlamasına karşılık geliyor): blockcheck2.sh'nin
        // KENDİ iç test döngüsünden kalma bir nfqws2 hâlâ ayaktaysa, YENİ bir tarama başlamadan
        // önce temizliyoruz. Yalnızca GERÇEKTEN bir şey öldürüldüyse bekliyoruz -- bkz.
        // KillStrayNfqws2Processes'in dönüş değeri üstündeki not.
        if (KillStrayNfqws2Processes()) await Task.Delay(300, ct);

        var psi = new ProcessStartInfo
        {
            FileName = BashCommand,
            WorkingDirectory = blockcheck2Dir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // NOT: -i (etkileşimli) veya --login KULLANMIYORUZ — Windows tarafında canlı testte
        // doğrulanan AYNI gerekçe (yönlendirilmiş stdio ile gerçek bir TTY olmadan sorunlu
        // olabiliyorlar) burada da geçerli sayılıyor; düz (non-interactive, non-login) bash
        // sistemin normal PATH'ini zaten miras alıyor, Windows'taki gibi elle PATH kurmaya
        // gerek YOK (sistemin dirname/grep/uname gibi araçları zaten PATH'te).
        psi.ArgumentList.Add("./blockcheck2.sh");
        // PORT_PLAN_2.md AP-4/Faz 2 (kapsam genişletmesi, 2026-09-09): blockcheck2.sh'nin
        // KENDİSİ iptables/ip6tables/nft'i doğrudan bare komut adıyla çağırıyor (bkz.
        // EmbeddedTools.cs'in üstündeki not, gerçek kaynak satır ~190-210/800-909) -- bunlar
        // sistemde hiç kurulu olmasa bile gömülü kopyaları (varsa) bulabilsin diye PATH'e
        // ekleniyor. Yukarıdaki yorumdaki "sistemin normal PATH'ini zaten miras alıyor, elle PATH
        // kurmaya gerek YOK" notu hâlâ geçerli -- bu YENİ bir dağıtım değil, MEVCUT PATH'in ÖNÜNE
        // ekleme (sistemdeki her şey hâlâ erişilebilir, yalnızca gömülü kopya önceliklendiriliyor).
        psi.Environment["PATH"] = EmbeddedTools.PathWithEmbeddedToolsFirst();
        psi.Environment["BATCH"] = "1";
        psi.Environment["DOMAINS"] = "discord.com";
        psi.Environment["IPVS"] = "4";
        psi.Environment["TEST"] = "standard";
        // "standard" test dizini onlarca desync varyasyonu içeriyor — SCANLEVEL=quick
        // olmadan (yani "standard" tarama derinliğinde) her biri denenip dakikalarca
        // sürebiliyor (canlı testte doğrulandı). "quick", bir test grubunda ÇALIŞAN ilk
        // strateji bulunur bulunmaz o gruptan çıkıyor — otomatik/ilk-açılış taraması için
        // kapsamlılıktan çok hız önemli olduğundan tercih edildi.
        psi.Environment["SCANLEVEL"] = "quick";
        // DNSCHECK_DOM'a discord.com'u EKLİYORUZ (2026-09-04, bkz. PORTING_PLAN.md D-30 — D-25'in
        // maliyetli/pahalı çözümüne göre çok daha ucuz bir alternatif): blockcheck2.sh KENDİ
        // "DNS hijack" tespitini (check_dns(), bkz. script kaynağı satır ~1830) HER çalıştırmada
        // KOŞULSUZ yapıyor — varsayılan kanarya listesi (`pornhub.com ej.ru rutracker.org
        // www.torproject.org bbc.com`) Rusya'ya özgü, discord.com'u HİÇ İÇERMİYOR. D-22'de bulunan
        // gerçek risk şuydu: SEÇİCİ/HEDEFLİ bir DNS zehirlenmesi (yalnızca discord.com'u etkileyen,
        // bu kanaryaları ETKİLEMEYEN) bu sezgiyi hiç tetiklemeden kaçabilirdi. discord.com'u listeye
        // EKLEMEK (var olanı DEĞİŞTİRMEDEN) bu boşluğu KAPATIYOR — check_dns() zaten HER çağrıda
        // çalıştığından (D-25'in aksine) HİÇBİR EK AĞ MALİYETİ YOK, yalnızca zaten yapılan kontrolü
        // asıl ilgilendiğimiz alan adına da genişletiyor. discord.com'da gerçek bir uyuşmazlık
        // bulunursa blockcheck2 KENDİSİ SECURE_DNS=1 yapıp KENDİ bulduğu (yalnızca BİR kez aranan)
        // DoH sunucusuyla devam ediyor — D-25'in "her çağrıda TÜM listeyi dene" maliyetine hiç
        // girmeden aynı güvenliği sağlıyor.
        psi.Environment["DNSCHECK_DOM"] = "discord.com pornhub.com ej.ru rutracker.org www.torproject.org bbc.com";
        // DOH_SERVERS/SECURE_DNS'e genel olarak BİLEREK müdahale ETMİYORUZ: blockcheck2.sh
        // kendi DNS zehirlenmesi tespitini/DoH aramasını (bkz. script çıktısındaki "searching
        // working DoH server") kendi özenle seçilmiş varsayılan sağlayıcı listesiyle ve kendi
        // curl çağrısıyla uyumlu şekilde yapıyor — bunu bizim listemizle zorlamak bu kendi
        // kendine yeten mekanizmayı bozma riski taşıyor. TEK istisna: StartAsync'teki DoH→DoT→
        // DoQ→DNSCrypt dış döngüsü (bkz. Dns/DnsProtocolTiers.cs) şu an DoH tier'ini deniyorsa
        // (forceDoh) — blockcheck2'nin DOH_SERVERS/SECURE_DNS mekanizması yalnızca DoH URL'i
        // kabul ediyor (script kaynağı incelendi, DoT/DoQ/DNSCrypt için hiçbir yerleşik desteği
        // yok), bu yüzden yalnızca bu durumda DnsProviders'taki (zaten DoH tier'ine ayarlı)
        // AYNI adresleri ona da veriyoruz — kullanıcı talebi, ve script'in kendi beklediği
        // formatla (DoH URL listesi) birebir uyumlu olduğu için güvenli. DoT/DoQ/DNSCrypt
        // tier'lerinde blockcheck2 kendi varsayılan DNS'inde kalır (yalnızca bizim gerçek
        // doğrulama adımımız, bkz. Dns/SelfTestResolver.cs/TestConnectivityAsync, o protokolü
        // kullanır — blockcheck2 yine de baştan yeniden çalıştırılıyor, bkz. StartAsync'teki not).
        //
        // GERİ ALINDI (2026-09-04, bkz. PORTING_PLAN.md D-28): D-25'in "HER ÇAĞRIDA koşulsuz
        // SECURE_DNS zorla" değişikliği kullanıcı tarafından BİLEREK geri alınmıştı (bu oturumun
        // başında kayıp sanılıp yanlışlıkla yeniden uygulanmış, kullanıcı fark edip düzeltti) —
        // gerekçe: blockcheck2 her çağrıda (while döngüsünün HER iterasyonunda, aynı tier içinde
        // bile) baştan "çalışan bir DoH sunucusu bul" adımına (doh_find_working, birden çok
        // sunucuyu sırayla dener) zorlanıyor, bu da özellikle DNS zehirlenmesi zaten tespit
        // EDİLMEMİŞ (DNS_IS_SPOOFED=0) durumlarda GEREKSİZ bir gecikme ekleyip orijinal "blockcheck2
        // çok uzun sürüyor/strateji bulamıyor" şikayetini GERİ GETİRDİ. D-25'in çözmeye çalıştığı
        // teorik risk (seçici/hedefli DNS zehirlenmesi) hâlâ geçerli ama bu haliyle bedeli
        // faydasından ağır bastı — daha iyi bir çözüm (ör. yalnızca tier döngüsünün İLK
        // iterasyonunda bir kez zorlamak, ya da SADECE gerçekten DNS_IS_SPOOFED tespit edildiğinde
        // zorlamak) ayrı bir işte ele alınmalı, şimdilik ÖNCEKİ (yalnızca forceDoh/Doh tier'inde
        // zorlayan) davranışa dönüldü.
        if (forceDoh)
        {
            var dohAddresses = _settings.Current.DnsProviders
                .Where(p => p.Protocol == DnsProtocol.Doh && DnsAddressValidator.GetError(DnsProtocol.Doh, p.Address) is null)
                .Select(p => p.Address);
            psi.Environment["SECURE_DNS"] = "1";
            psi.Environment["DOH_SERVERS"] = string.Join(" ", dohAddresses);
        }

        var candidates = new List<string>();
        // blockcheck2.sh "standard" test dizinindeki TÜM script'leri (10-http-basic, 15-misc,
        // 17-oob, 20-multi, ...) sırayla dener — SCANLEVEL=quick yalnızca BİR grup İÇİNDE ilk
        // başarılı denemeden sonra o gruptan çıkıyor, ama bir strateji bulununca TÜM taramayı
        // durdurmuyor; onlarca script'in hepsi bitene kadar dakikalarca sürmeye devam ediyor.
        // Otomatik/ilk-açılış taraması için gerçek darboğaz bu — kapsamlı bir aday LİSTESİ
        // toplamak yerine, İLK çalışan stratejiyi bulur bulmaz (aşağıdaki earlyStopCts ile)
        // süreci öldürüp doğrudan o tek adayın gerçek doğrulamasına (TryCandidateAsync)
        // geçiyoruz. Bu adayın doğrulaması başarısız olursa (candidates.Count==1 tükenirse)
        // AllCandidatesFailedException'a düşülür — o zaman kullanıcı "Tekrar Tara"ya basıp
        // yeniden dener (reddedilen stratejiyi kalıcı olarak dışlama seçeneği ayrı bir işte).
        using var earlyStopCts = new CancellationTokenSource();
        string? pendingCandidate = null;
        void AddCandidateAndStop(string strategy)
        {
            strategy = strategy.Trim();
            if (candidates.Contains(strategy)) return;
            // Bu oturumda bu aday zaten denenip başarısız olduysa (bkz. StartAsync'teki
            // triedAndFailed notu) burada DURMUYORUZ — blockcheck2'nin deterministik davranışı
            // yüzünden aksi hâlde her seferinde AYNI bilinen-kötü adayı bulup üst sınırın
            // tamamını boşa harcardık. Script'in bir sonraki (farklı) adaya geçmesine izin
            // veriyoruz.
            if (excludeCandidates.Contains(strategy))
            {
                _logs.Add($"[blockcheck2] '{strategy}' bu oturumda zaten denenmişti, atlanıyor, taramaya devam ediliyor...");
                return;
            }
            candidates.Add(strategy);
            try { earlyStopCts.Cancel(); } catch { /* zaten iptal edilmiş olabilir */ }
        }
        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            _logs.Add($"[blockcheck2] {e.Data}");

            // Erken sinyal: "- curl_test_http ipvN domain : winws2 <strateji>" satırının hemen
            // ardından gelen "!!!!! AVAILABLE !!!!!" — bkz. CandidateLineRegex/AvailableLineRegex
            // üstündeki not. Bu, özet ("working strategy found") satırından çok daha erken gelir.
            var candidateMatch = CandidateLineRegex.Match(e.Data);
            if (candidateMatch.Success)
            {
                pendingCandidate = candidateMatch.Groups["strategy"].Value;
                return;
            }
            if (pendingCandidate is not null)
            {
                if (AvailableLineRegex.IsMatch(e.Data.Trim()))
                {
                    AddCandidateAndStop(pendingCandidate);
                }
                pendingCandidate = null; // UNAVAILABLE ya da başka bir satır -- sıfırla
            }

            // Yedek sinyal: bir grubun TAMAMI bitince yazılan özet satırı (yukarıdaki erken
            // sinyal her nedense kaçırılırsa diye).
            var match = WorkingStrategyRegex.Match(e.Data);
            if (match.Success && string.Equals(match.Groups["daemon"].Value, "nfqws2", StringComparison.OrdinalIgnoreCase))
            {
                AddCandidateAndStop(match.Groups["strategy"].Value);
            }
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _logs.Add($"[blockcheck2 stderr] {e.Data}"); };

        _logger.LogInformation("blockcheck2 başlatılıyor (discord.com için strateji taraması)");
        _logs.Add("blockcheck2 başlatılıyor, bu birkaç dakika sürebilir...");

        process.Start();
        // KRİTİK: bu süreç (bash.exe + altındaki blockcheck2.sh/winws2.exe) StopAsync'in
        // bildiği tek alan olan _process'e DEĞİL, ayrı bir alana atanıyordu — önceki halinde
        // hiç atanmıyordu, bu yüzden Otomatik'ten Manuel'e geçilip CancelCurrentScan()
        // çağrıldığında (bkz. DpiEngineManager) yalnızca C# tarafındaki WaitForExitAsync
        // beklemesi kesiliyor, ama GERÇEK bash/winws2 süreçleri arka planda ÇALIŞMAYA
        // DEVAM EDİYORDU — bu da bir sonraki taramanın WinDivert'i zaten kilitli bulup
        // hiçbir adayı doğrulayamamasına (kullanıcının bildirdiği "Manuel'e alınca Zapret2
        // tekrar aramaya başlamıyor" sorununa) yol açıyordu. Şimdi _blockcheckProcess'e
        // atanıp StopAsync'in de bunu öldürmesi sağlanıyor.
        _blockcheckProcess = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        try
        {
            // budgetCts: bu ÇALIŞTIRMAYI ScanProtocolWithinBudgetAsync'in kalan tier bütçesine
            // BAĞLIYOR (bkz. oradaki not) — BlockcheckTimeout (20dk) hâlâ ayrı, mutlak bir
            // güvenlik ağı olarak kalıyor (remainingBudget normalde çok daha kısa olduğundan
            // pratikte önce o tetiklenir, BlockcheckTimeout yalnızca beklenmedik şekilde uzun
            // bir bütçe ayarlanırsa devreye girer).
            using var budgetCts = new CancellationTokenSource(remainingBudget);
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct, earlyStopCts.Token, budgetCts.Token);
            timeoutCts.CancelAfter(BlockcheckTimeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                // ct (gerçek kullanıcı iptali), earlyStopCts (ilk çalışan strateji bulundu) ya
                // da yalnızca BlockcheckTimeout'umuz mu tetiklendi fark etmeksizin, süreç
                // GERÇEKTEN sonlandırılmalı — aksi hâlde yukarıdaki yorumda anlatılan sızıntı oluşur.
                // TerminateBlockcheck2GracefullyAsync KULLANILIYOR (Process.Kill DEĞİL) — bkz. o
                // metodun üstündeki not, D-23: SIGKILL blockcheck2.sh'nin kendi nftables temizliğini
                // atlayıp Discord IP'lerini port 80'de düşüren artık tablolar bırakıyordu.
                await TerminateBlockcheck2GracefullyAsync(process);

                if (ct.IsCancellationRequested)
                {
                    // Gerçek kullanıcı iptali — DpiEngineManager.SwitchToAsync'teki
                    // "Tarama kullanıcı tarafından durduruldu" yakalayıcısına ulaşması için
                    // yeniden fırlatılıyor (yoksa sessizce boş bir aday listesi dönüp
                    // AllCandidatesFailedException'a düşülür, ki bu yanlış olurdu).
                    throw;
                }

                if (earlyStopCts.IsCancellationRequested)
                {
                    _logger.LogInformation("blockcheck2 ilk çalışan stratejiyi buldu, tarama erken durduruldu: {Strategy}", candidates.FirstOrDefault());
                    _logs.Add("İlk çalışan strateji bulundu, tarama erken durduruldu.");
                }
                else if (budgetCts.IsCancellationRequested)
                {
                    // Bu tier için ayrılan bütçe doldu (bkz. ScanProtocolWithinBudgetAsync) —
                    // BlockcheckTimeout'un (20dk) mutlak zaman aşımından FARKLI, kasıtlı/normal
                    // bir durdurma. Aday bulunamadan döndürülüyor, çağıran while döngüsü
                    // deadline'ın geçtiğini görüp bu protokolü bırakıp sıradakine geçecek.
                    _logger.LogInformation("blockcheck2: bu protokol için ayrılan süre ({Budget}) doldu, sonuçsuz sonlandırıldı", remainingBudget);
                    _logs.Add("Bu protokol için ayrılan süre doldu, sonraki protokole geçiliyor.");
                }
                else
                {
                    _logger.LogWarning("blockcheck2 zaman aşımına uğradı ({Timeout}), sonlandırıldı", BlockcheckTimeout);
                    _logs.Add("blockcheck2 zaman aşımına uğradı, sonlandırıldı.");
                }
            }
        }
        finally
        {
            _blockcheckProcess = null;
            // bkz. KillStrayNfqws2Processes üstündeki not: blockcheck2.sh'nin KENDİ iç test
            // döngüsünden kalma nfqws2 örnekleri olabilir — bunlar temizlenmeden bir sonraki
            // SpawnAsync kendi NFQUEUE kuyruğuna bağlanamayabilir.
            KillStrayNfqws2Processes();
        }

        _logger.LogInformation("blockcheck2 tamamlandı, {Count} nfqws2 adayı bulundu", candidates.Count);
        _logs.Add($"blockcheck2 tamamlandı, {candidates.Count} aday bulundu.");
        return candidates;
    }

    /// <param name="skipHttpConnectivityCheck">true iken: aday blockcheck2'nin KENDİ curl
    /// tabanlı testinden (gerçek discord.com'a bu strateji altında ulaşılabildiğini zaten
    /// kanıtlayan "!!!!! AVAILABLE !!!!!") geliyor demektir — kullanıcı talebi: blockcheck2
    /// zaten bunu kanıtladığı için burada AYRICA bir HTTP testi TEKRARLANMIYOR (gereksiz
    /// olmasının yanında, her ek HTTP round-trip'i de bir süre boşa harcıyor). false iken
    /// (kayıtlı ayarın yeniden denenmesi — bkz. StartAsync üstü): blockcheck2 az önce
    /// ÇALIŞMADI, bu yüzden GERÇEK bir HTTP testi burada yapılıyor.</param>
    private async Task<bool> TryCandidateAsync(string candidate, string label, CancellationToken ct, bool verifyVoice, bool skipHttpConnectivityCheck = false)
    {
        _logger.LogInformation("Zapret2 stratejisi deneniyor ({Label}): {Args}", label, candidate);
        _logs.Add($"{label}: {candidate}");

        try
        {
            await SpawnAsync(candidate, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Zapret2 stratejisi başlatılamadı: {Args}", candidate);
            _logs.Add($"Başlatılamadı: {ex.Message}");
            return false;
        }

        await Task.Delay(DriverAttachDelay, ct);

        if (skipHttpConnectivityCheck)
        {
            _logs.Add("blockcheck2 zaten discord.com'a ulaşılabildiğini kanıtladı, ayrıca HTTP testi tekrarlanmıyor.");
        }
        else
        {
            var reachable = await TestConnectivityAsync(TimeSpan.FromSeconds(12), BuildConnectivityProbeUrl(candidate), ct);
            if (!reachable)
            {
                _logger.LogWarning("Zapret2 stratejisi Discord'a erişemedi: {Args}", candidate);
                _logs.Add("Bu strateji Discord'a erişemedi.");
                await StopAsync(ct);
                return false;
            }
        }

        // KRİTİK — canlı testte doğrulanan bir yarış: winws2.exe süreci KENDİLİĞİNDEN çok erken
        // sonlanabiliyor, ama WinDivert sürücüsünde kurduğu paket filtresi süreç öldükten SONRA
        // da kısa süre etkili kalmaya devam edebiliyor — bu yüzden yukarıdaki HTTP testi (yapıldıysa)
        // hâlâ başarılı dönebiliyor. Kaydetmeden önce sürecin GERÇEKTEN hâlâ ayakta olduğunu
        // kontrol ediyoruz.
        if (_process is not { HasExited: false })
        {
            _logger.LogWarning("Zapret2 stratejisi doğrulama sırasında beklenmedik şekilde durdu, başarısız sayılıyor: {Args}", candidate);
            _logs.Add("Bu strateji doğrulama sırasında beklenmedik şekilde durdu, başarısız sayıldı.");
            return false;
        }

        var voiceVerified = false;
        if (verifyVoice)
        {
            voiceVerified = await VerifyVoiceAsync();
            _logs.Add(voiceVerified
                ? "Ses (UDP/STUN) doğrulaması BAŞARILI — bu strateji altında ham UDP gidiş-dönüş yapabiliyor."
                : "Ses (UDP/STUN) doğrulaması başarısız — yalnızca metin/TLS için doğrulanmış sayılıyor.");
        }

        // Ses testi sürerken de ölmüş olabilir -- kaydetmeden hemen önce son bir kez daha
        // kontrol ediyoruz.
        if (_process is not { HasExited: false })
        {
            _logger.LogWarning("Zapret2 stratejisi ses doğrulaması sırasında beklenmedik şekilde durdu, başarısız sayılıyor: {Args}", candidate);
            _logs.Add("Bu strateji ses doğrulaması sırasında beklenmedik şekilde durdu, başarısız sayıldı.");
            return false;
        }

        _logger.LogInformation("Zapret2 stratejisi çalışıyor, kaydediliyor: {Args} (ses doğrulandı: {Voice})", candidate, voiceVerified);
        _logs.Add("Bu strateji çalışıyor, kaydedildi.");
        _settings.Current.EngineArgs[Id] = candidate;
        _settings.Current.Zapret2Verified = true;
        // DnsProviders zaten bu adayın doğrulandığı tier'e ayarlı (bkz. StartAsync'teki
        // DnsProtocolTiers.ApplyTier çağrısı) -- burada yalnızca "bir protokol gerçekten
        // doğrulanmış bir ayarla çalışıyor" bilgisini teşhis amaçlı işaretliyoruz.
        _settings.Current.DnsProtocolVerified = true;
        // Bu MOTORA ÖZEL kombo hafızası -- bkz. alan tanımındaki not. VerifiedDnsProtocol
        // paylaşılan/tanılama amaçlı alan, bu ise Zapret2'nin "kayıtlı ayarım şu protokolle
        // doğrulandı" bilgisini KALICI olarak saklıyor.
        _settings.Current.Zapret2VerifiedProtocol = _settings.Current.VerifiedDnsProtocol;
        if (verifyVoice) _settings.Current.Zapret2VoiceVerified = voiceVerified;
        _settings.Save();
        return true;
    }

    /// <summary>candidate stratejisiyle zaten çalışmakta olan winws2.exe altında, RFC 5389
    /// STUN Binding Request/Response ile ham UDP'nin bu strateji altında gerçekten dışarı
    /// çıkıp geçerli bir yanıt alabildiğini doğrular (bkz. sınıf üstü StunProbeTargets
    /// yorumu — neden Discord'a özel bir hostname yerine genel bir STUN sunucusu
    /// kullanıldığı). Herhangi bir hedeften geçerli bir Binding Response alınırsa true.</summary>
    private async Task<bool> VerifyVoiceAsync()
    {
        foreach (var (host, port) in StunProbeTargets)
        {
            try
            {
                if (await SendStunBindingRequestAsync(host, port, TimeSpan.FromSeconds(4)))
                {
                    _logger.LogInformation("STUN ses doğrulaması başarılı: {Host}:{Port}", host, port);
                    return true;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "STUN ses doğrulaması hatası: {Host}:{Port}", host, port);
            }
        }
        return false;
    }

    private static async Task<bool> SendStunBindingRequestAsync(string host, int port, TimeSpan timeout)
    {
        var addresses = await System.Net.Dns.GetHostAddressesAsync(host);
        var address = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addresses.FirstOrDefault();
        if (address is null) return false;

        var transactionId = new byte[12];
        Random.Shared.NextBytes(transactionId);

        // RFC 5389: 20 bayt başlık — tip(2) + uzunluk(2) + magic cookie(4) + transaction id(12).
        var request = new byte[20];
        request[0] = 0x00; request[1] = 0x01; // Binding Request
        request[2] = 0x00; request[3] = 0x00; // uzunluk: 0 (attribute yok)
        request[4] = 0x21; request[5] = 0x12; request[6] = 0xA4; request[7] = 0x42; // magic cookie
        Buffer.BlockCopy(transactionId, 0, request, 8, 12);

        using var udp = new UdpClient();
        udp.Client.ReceiveTimeout = (int)timeout.TotalMilliseconds;
        await udp.SendAsync(request, request.Length, host, port);

        using var timeoutCts = new CancellationTokenSource(timeout);
        UdpReceiveResult result;
        try
        {
            result = await udp.ReceiveAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }

        var response = result.Buffer;
        if (response.Length < 20) return false;
        // Binding Success Response = 0x0101, magic cookie ve transaction id eşleşmeli.
        var isSuccessResponse = response[0] == 0x01 && response[1] == 0x01;
        var cookieMatches = response[4] == 0x21 && response[5] == 0x12 && response[6] == 0xA4 && response[7] == 0x42;
        var transactionMatches = response.AsSpan(8, 12).SequenceEqual(transactionId);
        return isSuccessResponse && cookieMatches && transactionMatches;
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (_process is { HasExited: false } process)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                // Bir sonraki motor/deneme başlamadan önce bu sürecin (ve tuttuğu NFQUEUE
                // kuyruğunun) GERÇEKTEN kapandığından emin olmak için kısa bir süre bekliyoruz
                // (Kill() OS seviyesinde asenkron).
                await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch { /* süreç zaten sonlanmış olabilir veya bekleme zaman aşımına uğradı */ }
        }
        _process = null;
        await RemoveNfQueueRulesAsync();

        // blockcheck2 keşif taraması sürüyorsa (bkz. RunBlockcheck2Async) onu da durduruyoruz
        // — RunBlockcheck2Async kendi içinde de iptal/zaman aşımında bunu öldürüyor, ama
        // DpiEngineManager başka bir motora geçerken StopAsync'i doğrudan çağırdığı için
        // (bkz. SwitchToAsync'teki "TÜM motorları durduruyoruz" adımı) burada da ele
        // alınması gerekiyor.
        if (_blockcheckProcess is { HasExited: false } blockcheckProcess)
        {
            await TerminateBlockcheck2GracefullyAsync(blockcheckProcess);
        }
        _blockcheckProcess = null;

        // Windows tarafındaki AYNI kararlılık önlemi: blockcheck2.sh'nin KENDİ iç test
        // döngüsünden kalma, _process/_blockcheckProcess alanlarımızca hiç TAKİP EDİLMEYEN
        // nfqws2 örnekleri olabilir. Motor durdurulduğunda sistem genelinde GERÇEKTEN sıfır
        // nfqws2 kalmasını garanti ediyoruz.
        KillStrayNfqws2Processes();
    }

    public EngineStatus GetStatus()
    {
        var running = _process is { HasExited: false } || _blockcheckProcess is { HasExited: false };
        string detail;
        // Kayıtlı ayar hızlı yolu her denemede kendi winws2.exe'sini spawn edip (başarısızsa)
        // hemen öldürüyor -- bu yüzden "running" bu aşamada sürekli true/false arasında
        // flaşlanabiliyor. Gerçek durumu ("hâlâ deneniyor", henüz vazgeçilmedi) her ikisinin
        // önüne alarak gösteriyoruz.
        if (_savedArgsAttempt > 0) detail = $"Kayıtlı ayar deneniyor ({_savedArgsAttempt}/{SavedArgsRetryAttempts})";
        else if (_preConfiguredCandidateStatus is { } preConfiguredStatus) detail = preConfiguredStatus;
        else if (running) detail = "Aktif (sistem geneli)";
        else if (_lastProbeFailed) detail = "blockcheck2 çalışan bir strateji bulamadı veya doğrulayamadı";
        else detail = "Durduruldu";

        return new EngineStatus(Id, DisplayName, running, RequiresSystemWideAccess, null, detail);
    }

    public IReadOnlyList<string> GetRecentLogs() => _logs.Snapshot();
    public void ClearLogs() => _logs.Clear();

    public int? GetOwnProcessId() => _process is { HasExited: false } ? _process.Id : null;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);
    private const int SIGTERM = 15;

    /// <summary>blockcheck2.sh (bkz. script kaynağı satır 1908: "trap sigsilent PIPE HUP TERM QUIT")
    /// SIGTERM'İ YAKALAYIP kendi nftables/iptables temizliğini (unprepare_all → ws_kill +
    /// pktws_ipt_unprepare_tcp/udp → "nft delete table inet $NFT_TABLE") yapıyor — kendi PID-bazlı
    /// port-block-test tablosunu (ör. "blockcheck14561") KENDİSİ siliyor. .NET'in Process.Kill()'ı
    /// Linux'ta SIGKILL gönderiyor; SIGKILL YAKALANAMAZ, script'in trap'i HİÇ ÇALIŞMIYOR — canlı
    /// testte DOĞRULANAN gerçek bug (bkz. PORTING_PLAN.md D-23): önceki oturumlarda blockcheck2.sh
    /// SIGKILL ile öldürülünce geride Discord'un test edilen IP'lerini port 80'de (dinleyicisiz
    /// kuyruğa yönlendirerek) DÜŞÜREN artık nftables tabloları kaldı — bu da "0 nfqws2 adayı
    /// bulundu" sonucunun GERÇEK kök nedeniydi, blockcheck2'nin/regex'lerin kendisiyle ilgisi
    /// yoktu. Düzeltme: önce SIGTERM gönderip script'in kendi temizliğini yapması için bir süre
    /// bekleniyor, yalnızca script YANIT VERMEZSE (askıda kalırsa) SIGKILL'e (entireProcessTree)
    /// düşülüyor.
    ///
    /// GÜNCELLEME (2026-09-04, canlı testte D-23'ün İLK düzeltmesi YETERSİZ bulundu — bkz.
    /// PORTING_PLAN.md D-29): 5sn'lik bekleme bazı durumlarda YETERSİZ çıktı — blockcheck2.sh
    /// SIGTERM aldığında MEVCUT bir curl çağrısının bitmesini bekleyip (curl --max-time 2, yani
    /// ~2sn'ye kadar) ANCAK ONDAN SONRA trap'i işleyip unprepare_all()'ı (ws_kill + wait + 3 ayrı
    /// nft/iptables temizlik çağrısı) çalıştırabiliyor — toplamda 5sn'yi bazen aşıyor, bu da SIGKILL'e
    /// düşülüp AYNI tablo sızıntısının (artık "blockcheckPID" tablosu, Discord IP'lerini port 80'de
    /// SESSİZCE düşürüyor) TEKRAR oluşmasına yol açtı. İKİ KATMANLI düzeltme: (1) bekleme süresi
    /// 5sn'den 10sn'ye çıkarıldı (daha geniş güvenlik payı), (2) SIGKILL'e düşülürse (yani script
    /// kendi temizliğini garantili tamamlayamadıysa) blockcheck2.sh'nin KENDİ deterministik PID-bazlı
    /// isimlendirmesini (`NFT_TABLE=blockcheck$$`, `IPT_OUT_CHAIN=blockcheck_output_$$` — script
    /// kaynağından doğrulandı, `$$` blockcheck2.sh'yi çalıştıran bash'in KENDİ PID'i, yani
    /// `process.Id` ile AYNI) kullanarak KENDİMİZ de artık tabloyu/zinciri elle temizliyoruz — bu,
    /// zamanlamaya bağlı olmayan KESİN bir güvenlik ağı, SIGTERM'in ne kadar sürede işlendiğinden
    /// bağımsız olarak sızıntıyı garantili kapatıyor.</summary>
    private static async Task TerminateBlockcheck2GracefullyAsync(Process process)
    {
        var pid = process.Id;
        try
        {
            kill(pid, SIGTERM);
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
            return;
        }
        catch { /* SIGTERM gönderilemedi ya da script 10sn içinde kendi kendini temizleyip çıkmadı */ }

        try { process.Kill(entireProcessTree: true); } catch { /* zaten sonlanmış olabilir */ }
        try { await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* en iyi çaba */ }

        // Buraya düşüldüyse script'in KENDİ temizliği garanti değil -- kendi PID-bazlı
        // tablosunu/zincirini biz de elle (best-effort, sessizce) temizliyoruz.
        await CleanupOrphanedBlockcheck2FirewallStateAsync(pid);
    }

    private static async Task CleanupOrphanedBlockcheck2FirewallStateAsync(int blockcheck2Pid)
    {
        await RunCommandAsync("nft", "delete", "table", "inet", $"blockcheck{blockcheck2Pid}");
        var chain = $"blockcheck_output_{blockcheck2Pid}";
        await RunCommandAsync("iptables", "-t", "mangle", "-D", "OUTPUT", "-j", chain);
        await RunCommandAsync("iptables", "-t", "mangle", "-F", chain);
        await RunCommandAsync("iptables", "-t", "mangle", "-X", chain);
    }

    private static async Task RunCommandAsync(string fileName, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(psi);
            if (process is null) return;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            // Tablo/zincir zaten yoksa (script kendi temizliğini başarmışsa) bu komutlar
            // sessizce başarısız olur -- bu BEKLENEN ve zararsız, ayrıca loglanmıyor.
        }
        catch { /* komut sistemde yoksa/PATH'te değilse -- sessizce geç. */ }
    }

    /// <summary>Windows karşılığının (KillStrayWinws2Processes) portu. NFQUEUE, WinDivert'in
    /// "tek işleyici" kısıtlamasının benzerini taşıyor: aynı kuyruk numarasına aynı anda yalnızca
    /// TEK bir süreç bağlanabilir. blockcheck2.sh KENDİ iç test döngüsünde kısa ömürlü nfqws2
    /// süreçleri başlatıp durduruyor — bunlar _blockcheckProcess/_process alanlarımızca TAKİP
    /// EDİLMİYOR. Adı geçen HER nfqws2 sürecini sistem genelinde zorla sonlandırıp bir sonraki
    /// spawn'ın GERÇEKTEN boş bir kuyrukla başlamasını garanti ediyoruz.
    ///
    /// KULLANICI TALEBİ (Windows karşılığıyla AYNI): gerçekten öldürülen bir şey olup olmadığını
    /// bool olarak döndürüyor — çağıranlar bunu, ardından gelen 300ms'lik "kuyruk serbest
    /// kalsın" beklemesini YALNIZCA gerçekten bir süreç öldürüldüyse yapmak için kullanıyor.
    /// Asıl/yaygın durum (artık nfqws2 YOK) bu sayede beklemeden atlanıyor.</summary>
    private bool KillStrayNfqws2Processes()
    {
        Process[] stray;
        try { stray = Process.GetProcessesByName("nfqws2"); }
        catch { return false; }

        var killedAny = false;
        foreach (var strayProcess in stray)
        {
            using (strayProcess)
            {
                try
                {
                    strayProcess.Kill(entireProcessTree: true);
                    strayProcess.WaitForExit(2000);
                    killedAny = true;
                }
                catch { /* zaten sonlanmış olabilir */ }
            }
        }
        return killedAny;
    }

    // Zapret2'nin doğrudan (blockcheck2 dışında, kazanan stratejiyle) spawn ettiği nfqws2 için
    // NFQUEUE kuyruk numarası — ZapretEngine'in 100/101'inden FARKLI (bkz. ZapretEngine.cs'teki
    // NfQueueNum/UdpCompanionNfQueueNum) ki iki motor arka arkaya denenirken (escalation) kalıntı
    // bir kural çakışmasın.
    private const int NfQueueNum = 102;

    /// <summary>nfqws2'yi verilen argümanlarla, kendi NFQUEUE kuyruğu kurulduktan sonra başlatır
    /// (ZapretEngine.SpawnAsync ile aynı desen — nfqws2 tabanlı motorların CLI argüman yüzeyi
    /// nfqws ile uyumlu).
    ///
    /// Windows karşılığından FARK: cygwin1.dll bulma amaçlı PATH-injection (winws2.exe bir
    /// Cygwin ikiliydi) TAMAMEN KALKTI — nfqws2 native bir ELF binary, hiçbir DLL/PATH
    /// bağımlılığı yok. --lua-init bayrakları KORUNDU (bkz. aşağıdaki not) çünkü bu,
    /// blockcheck2.sh'nin --lua-desync tekniklerini uygulama şekli — platformdan bağımsız bir
    /// zapret2 davranışı, Windows'a özgü bir workaround değil.</summary>
    private async Task SpawnAsync(string args, CancellationToken ct)
    {
        // DOĞRULANDI: bol-van/zapret2'nin blockcheck2.sh'si NFQWS2 ortam değişkeninin
        // varsayılanını "${ZAPRET_BASE}/nfq2/nfqws2" olarak tanımlıyor — "blockcheck2" alt
        // klasörü YOK (bkz. RunBlockcheck2Async'teki aynı düzeltme).
        var exePath = BinaryLocator.Resolve("zapret2", Path.Combine("nfq2", "nfqws2"));
        var binDir = Path.GetDirectoryName(exePath)!;

        // Bu adayı başlatmadan ÖNCE NFQUEUE kuyruğunu tutuyor olabilecek her türlü artık
        // nfqws2'yi (blockcheck2'nin kendi iç testinden ya da önceki bir adaydan kalma)
        // temizliyoruz — bkz. üstteki KillStrayNfqws2Processes notu. Yalnızca GERÇEKTEN bir
        // şey öldürüldüyse bekliyoruz (asıl/yaygın durumda öldürülecek bir artık YOK).
        if (KillStrayNfqws2Processes()) await Task.Delay(300, ct);

        await AddNfQueueRulesAsync();

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = binDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add($"--qnum={NfQueueNum}");

        // blockcheck2.sh nfqws2'yi HER ZAMAN "--lua-init=@zapret-lib.lua --lua-init=@zapret-
        // antidpi.lua" ile başlatıyor (Windows tarafında script kaynağından doğrulandı,
        // blockcheck2.sh:951/954/962 — pktws_start) — bu iki Lua modülü, "--lua-desync=X"
        // adıyla verilen tekniklerin GERÇEK implementasyonlarını içeriyor. blockcheck2'nin
        // bulduğu bir aday bu bayrağı gerektiriyorsa, biz KENDİ SpawnAsync'imizde de (blockcheck2
        // dışında, doğrudan) başlatırken AYNI iki bayrağı eklememiz gerekiyor, yoksa "--lua-
        // desync=X" implementasyonu bulunamaz. DOĞRULANMADI: bu iki .lua dosyasının native Linux
        // paketindeki GERÇEK yolu (blockcheck2Dir/lua/...) — Windows bundle'ındakiyle aynı göreli
        // konumda olduğu VARSAYILIYOR.
        var blockcheck2Dir = Path.GetDirectoryName(binDir)!; // nfq2'nin bir üstü
        var luaLibPath = Path.Combine(blockcheck2Dir, "lua", "zapret-lib.lua");
        var luaAntidpiPath = Path.Combine(blockcheck2Dir, "lua", "zapret-antidpi.lua");
        if (File.Exists(luaLibPath) && File.Exists(luaAntidpiPath))
        {
            psi.ArgumentList.Add($"--lua-init=@{luaLibPath}");
            psi.ArgumentList.Add($"--lua-init=@{luaAntidpiPath}");
        }
        else
        {
            _logger.LogWarning("zapret-lib.lua/zapret-antidpi.lua bulunamadı ({LibPath}), --lua-desync teknikleri çalışmayabilir", luaLibPath);
        }

        foreach (var arg in SplitArgs($"{args} {HostlistArgs}")) psi.ArgumentList.Add(arg);

        _logger.LogInformation("Zapret2 nfqws2 tam komut satırı: {Exe} {Args}", exePath, string.Join(' ', psi.ArgumentList));
        _logs.Add($"[tanı] tam komut satırı: {string.Join(' ', psi.ArgumentList)}");

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) _logs.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _logs.Add(e.Data); };
        // bkz. Dns/DnsProxyToolProcess.cs'teki not: servis kapanışı sırasında EventLog provider'ı
        // dispose edilmişken bu handler tetiklenirse çıplak bir _logger.Log* çağrısı TÜM SERVİSİ
        // çöktürüyor (ThreadPool callback'inde yakalanmayan istisna) — try/catch ile yutuluyor.
        process.Exited += (sender, _) =>
        {
            try
            {
                var exitCode = -1;
                try { exitCode = ((Process)sender!).ExitCode; } catch { /* tanıtıcı zaten kapanmış olabilir */ }
                _logger.LogWarning("Zapret2 (nfqws2) beklenmedik şekilde durdu (ExitCode={ExitCode})", exitCode);
                _logs.Add($"[tanı] nfqws2 durdu, ExitCode={exitCode}");
            }
            catch { /* bkz. yukarıdaki not */ }
        };

        try
        {
            process.Start();
        }
        catch
        {
            process.Dispose();
            await RemoveNfQueueRulesAsync();
            throw;
        }

        _process = process;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _logger.LogInformation("Zapret2 başlatıldı (args: {Args})", args);

        await Task.Delay(50, ct);
    }

    // GoodbyeDPI/Zapret'teki gibi: fake-packet/TTL tabanlı tekniklerde ilk birkaç bağlantı
    // denemesi geçici olarak sıfırlanıp hemen ardından istikrar kazanabiliyor — tek denemeyle
    // gerçekte çalışan bir adayı haksız yere elemek yerine birkaç kez deniyoruz.
    private const int ConnectivityTestAttempts = 2;
    private static readonly TimeSpan ConnectivityRetryDelay = TimeSpan.FromSeconds(1.5);

    /// <summary>DNS çözümlemesi SelfTestResolver ile yapılıyor — ByeDPI'nin (ciadpi) zaten
    /// konuştuğu AYNI yerel EncryptedDnsForwarder'a (bkz. Dns/SelfTestResolver.cs) düz DNS-wire
    /// UDP sorgusu gönderiyor, bu yüzden kullanıcının yapılandırdığı HERHANGİ bir protokolü
    /// (DoH/DoT/DoQ/DNSCrypt) motor-özel kod yazmadan otomatik kullanır. nfqws2 sistem geneli
    /// çalıştığı için bu sürecin kendi DNS isteği de onun paket müdahalesine tabi oluyor.</summary>
    // CANLI TESTTE BULUNAN GERÇEK BUG (2026-09-07): bkz. ZapretEngine.cs'teki AYNI TestConnectivityAsync
    // düzeltmesi -- bu metot da dışarıdan gelen `ct` iptal sinyalini hiç almıyordu, yalnızca
    // kendi 12sn'lik HttpClient.Timeout'unu dinliyordu. Kullanıcı Manuel modda "Kaydet"e basıp
    // yeni bir argüman girdiğinde SwitchToAsync'in _scanCts?.Cancel()'ı bu HTTP çağrısını hiç
    // kesmiyordu -- eski deneme kendi zaman aşımını tam bekleyip BİTENE kadar yeni ayar
    // denenmiyormuş gibi görünüyordu.
    private async Task<bool> TestConnectivityAsync(TimeSpan timeout, string probeUrl, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= ConnectivityTestAttempts; attempt++)
        {
            try
            {
                using var handler = new SocketsHttpHandler
                {
                    ConnectCallback = async (context, cct) =>
                    {
                        var ip = await SelfTestResolver.ResolveAsync(context.DnsEndPoint.Host, cct)
                            ?? throw new InvalidOperationException($"DNS ile {context.DnsEndPoint.Host} çözümlenemedi");
                        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                        try
                        {
                            await socket.ConnectAsync(ip, context.DnsEndPoint.Port, cct);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch
                        {
                            socket.Dispose();
                            throw;
                        }
                    },
                    // KRİTİK — canlı testte bulunan bir bug: "http://discord.com/app" (bkz.
                    // BuildConnectivityProbeUrl) discord.com'un kendisi tarafından HTTPS'e
                    // (301/302) yönlendiriliyor. AllowAutoRedirect varsayılan olarak true
                    // olduğu için HttpClient bu yönlendirmeyi SESSİZCE takip edip AYNI handler
                    // (yani AYNI, yalnızca port 80'i filtreleyen winws2 stratejisi) üzerinden
                    // port 443'e YENİ bir bağlantı deniyordu — bu strateji 443'e hiç
                    // dokunmadığı için o ikinci bağlantı her zaman "SSL connection could not
                    // be established" ile başarısız oluyordu, port 80 testinin KENDİSİ
                    // aslında geçmiş olsa bile. Yönlendirmeyi TAKİP ETMİYORUZ — amaç zaten
                    // yalnızca "bu strateji altında port 80'e normal bir HTTP isteği
                    // atılabiliyor mu" (blockcheck2'nin curl_test_http'sinin sınadığı ile
                    // birebir aynı şey), 3xx de dahil HERHANGİ bir HTTP yanıtı bunu kanıtlar.
                    AllowAutoRedirect = false,
                };
                using var client = new HttpClient(handler) { Timeout = timeout };
                using var response = await client.GetAsync(probeUrl, ct);
                return true;
            }
            catch (Exception ex)
            {
                if (ct.IsCancellationRequested) throw;
                _logger.LogWarning("Zapret2 bağlantı testi hatası (deneme {Attempt}/{Max}): {Error}", attempt, ConnectivityTestAttempts, ex.Message);
                _logs.Add($"Bağlantı testi hatası (deneme {attempt}/{ConnectivityTestAttempts}): {ex.Message}");
                if (attempt < ConnectivityTestAttempts) await Task.Delay(ConnectivityRetryDelay, ct);
                continue;
            }
        }
        return false;
    }

    private static IEnumerable<string> SplitArgs(string args) =>
        args.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>ZapretEngine.cs'teki AYNI desen (bkz. oradaki DOĞRULANMADI notu, PORTING_PLAN.md
    /// R-4.2) — TCP 80/443 ve UDP 443,50000-65535'i SpawnAsync'in NfQueueNum'una (102)
    /// yönlendiren iptables kuralları. Yalnızca bizim KENDİ doğrudan nfqws2 spawn'ımız için —
    /// RunBlockcheck2Async'in kendi iç test döngüsü için (bkz. o metodun DOĞRULANMADI notu)
    /// AYRI/kendi kuralını yönettiği varsayılıyor, bu yüzden burada çağrılmıyor.</summary>
    private static async Task AddNfQueueRulesAsync()
    {
        await RunIptablesAsync("-I", "OUTPUT", "-p", "tcp", "-m", "multiport", "--dports", "80,443",
            "-j", "NFQUEUE", "--queue-num", NfQueueNum.ToString(), "--queue-bypass");
        await RunIptablesAsync("-I", "OUTPUT", "-p", "udp", "-m", "multiport", "--dports", "443,50000:65535",
            "-j", "NFQUEUE", "--queue-num", NfQueueNum.ToString(), "--queue-bypass");
    }

    private static async Task RemoveNfQueueRulesAsync()
    {
        await RunIptablesAsync("-D", "OUTPUT", "-p", "tcp", "-m", "multiport", "--dports", "80,443",
            "-j", "NFQUEUE", "--queue-num", NfQueueNum.ToString(), "--queue-bypass");
        await RunIptablesAsync("-D", "OUTPUT", "-p", "udp", "-m", "multiport", "--dports", "443,50000:65535",
            "-j", "NFQUEUE", "--queue-num", NfQueueNum.ToString(), "--queue-bypass");
    }

    private static async Task RunIptablesAsync(params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "iptables",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        // PORT_PLAN_2.md AP-4/Faz 2 (kapsam genişletmesi): sistemin PATH'inde iptables hiç
        // kurulu olmayabilir (Arch tabanlı dağıtımlarda varsayılan DEĞİL) -- gömülü kopyayı
        // (varsa) önce arıyoruz, bkz. EmbeddedTools.cs.
        psi.Environment["PATH"] = EmbeddedTools.PathWithEmbeddedToolsFirst();
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(psi);
            if (process is null) return;
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            // bkz. ZapretEngine.cs'teki AYNI not: -D başarısızlığı (kural zaten yoksa) ya da -I
            // başarısızlığı (yetki yoksa) burada sessizce yutuluyor -- nfqws2'nin kendi başlatma
            // hatası zaten ayrı bildirilecek.
        }
        catch
        {
            // iptables sistemde yoksa/PATH'te değilse (gömülü kopya da yoksa) -- sessizce geç.
        }
    }
}
