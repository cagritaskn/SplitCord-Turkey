# Antivirüs Yazılımları ve WinDivert Çakışması

SplitCord-Turkey'deki **Zapret2**, **Zapret** ve **GoodbyeDPI** motorları, Windows'ta ağ paketlerini müdahale etmek için [WinDivert](https://github.com/basil00/WinDivert) adlı açık kaynaklı bir sürücü kullanır. Bazı antivirüs yazılımları, WinDivert'i (veya onu kullanan araçları) "risk aracı" olarak sınıflandırıp engelliyor — bu durumda SplitCord-Turkey bu üç motoru hiç denemeden otomatik olarak atlayıp **ByeDPI**'ye yönlendirir (İzinler ve Kontroller ekranından bu tespiti görebilir, ana ekranda çıkan uyarı penceresinden de bilgi alabilirsiniz).

---

## Neden engelleniyor

WinDivert, Windows işletim sisteminde ağ paketlerini okuyup değiştirmeye yarayan, açık kaynaklı, meşru bir kütüphanedir. Bu tür düşük seviyeli ağ müdahalesi yapabilen araçlar (proxy yazılımları, güvenlik duvarları, ağ izleme araçları dahil), kötüye kullanılabilme potansiyelleri nedeniyle bazı antivirüs motorları tarafından **"not-a-virus:HEUR:RiskTool"** gibi bir kategoriyle işaretlenir. Bu bir virüs tespiti DEĞİLDİR — yazılımın kendisinin kötü amaçlı olduğu anlamına gelmez, yalnızca "bu tür bir araç kötüye kullanılabilir" uyarısıdır.

Kaspersky ve ESET gibi bazı antivirüs yazılımları, bu sınıflandırmayı kullanarak WinDivert'i etkin bir şekilde bloke eder ve bu üç motorun (Zapret2, Zapret, GoodbyeDPI) çalışmasını engeller. Rus hükümetinin internet özgürlüğü kısıtlamalarına yönelik baskıları nedeniyle Kaspersky'nin bu tür DPI aşım araçlarına karşı özellikle daha temkinli/agresif davrandığı biliniyor; bu, WinDivert'in veya SplitCord-Turkey'in kötü amaçlı olduğu anlamına gelmiyor.

---

## Ses Bağlantıları Neden Çalışmayacak (zorunlu)

> [!WARNING]
> Kaspersky veya ESET kaldırılmadığı ya da istisnalara eklenmediği sürece **sesli kanallara hiç katılamazsınız / sesli kanal bağlantılarınız çalışmaz.** Bu, isteğe bağlı bir iyileştirme değil, sesli konuşmanın çalışabilmesi için zorunlu bir gerekliliktir.

ByeDPI yalnızca metin/HTTPS trafiğini (Discord'un web arayüzünün kendisi dahil) kapsayan bir SOCKS5 proxy'sidir; sesli kanallarda kullanılan WebRTC/UDP trafiğini kapsayamaz. Bu yüzden ByeDPI aktifken, sese destek olması için arka planda otomatik olarak yalnızca UDP portlarını hedefleyen ayrı, küçük bir **Zapret** süreci de devreye alınır — ve bu yardımcı süreç de tıpkı GoodbyeDPI/Zapret motorları gibi WinDivert'e bağımlıdır.

Kaspersky veya ESET, WinDivert'i engellediğinde bu ses yardımcı süreci de **hiç başlatılamaz**. Bu durumda:

- Discord'un metin tarafı (mesajlaşma, sunucular, DM'ler) ByeDPI sayesinde normal şekilde çalışmaya devam eder.
- Ancak sesli bir kanala katılmaya çalıştığınızda bağlantı kurulamaz veya sürekli kopar.

Metin trafiğinin aksine sesli bağlantı için WinDivert'siz bir alternatif **yoktur** — bu yüzden sesli kanalları kullanabilmek için aşağıdaki "Ne yapabilirsiniz" bölümündeki **Seçenek 2** (istisna tanımlama) veya **Seçenek 3**'ü (antivirüsü kaldırma) uygulamanız zorunludur; Seçenek 1 (yalnızca ByeDPI) ses için yeterli değildir.

---

## VirusTotal Sonuçları ve SmartScreen Uyarısı

SplitCord-Turkey tamamen açık kaynak kodludur; tüm kaynak kod [GitHub deposundan](https://github.com/cagritaskn/SplitCord-Turkey) incelenebilir, tercih edilirse kendiniz de derleyebilirsiniz. Programı kullanmak istemeyen ve güvenmeyen kullanıcılar programı kullanmak zorunda değildir, kullanmak tamamen sizin inisiyatifinizdedir.

> [!NOTE]
> **[SplitCord-Turkey 1.0.5 kurulum dosyası VirusTotal sonuçları](https://www.virustotal.com/gui/file-analysis/Y2FjMmYyY2IzMmQ4NTgzOGVmNWM4Y2M0ZWM2MjdlYTg6MTc5NzI3ODA0OA==)** — bu tespitlerin sebebi de yukarıda anlatılan WinDivert sınıflandırmasıdır; kurulum dosyasının kendisi arka planda çalışacak bir Windows Service kaydettiği ve sistem üzerinde değişiklik yaptığı için bazı az kullanılan, güvenilirliği düşük antivirüs motorları tarafından hatalı (false positive) olarak işaretlenebilir. Windows Defender kurulum dosyasını indirirken silerse bkz. [Kurulum Dosyasının Defender Tarafından Silinmesi](#kurulum-dosyasının-defender-tarafından-silinmesi-trojanwin32wacatachml).

> [!NOTE]
> **SmartScreen "Windows kişisel bilgisayarınızı korudu"** uyarısı, imzalanmamış yazılımların tamamında çalıştırmadan önce görünür. Bunun sebebi, yazılımların uluslararası kod imzalama sertifikasına tabi olma zorunluluğudur. Ancak bu imzalama işlemi döviz kuru üzerinden düzenli ödeme gerektirdiğinden ve bağımsız, gelir elde etmeyen bir geliştirici tarafından hazırlandığından dolayı yazılım imzalanamıyor.

> [!IMPORTANT]
> İndirme yapacağınız her zaman önce adres çubuğuna bakıp URL'ye dikkat edin. SplitCord-Turkey'i yalnızca **[resmi GitHub reposundan](https://github.com/cagritaskn/SplitCord-Turkey)** veya doğrudan size uygun **[en güncel kurulum dosyasından](https://github.com/cagritaskn/SplitCord-Turkey/releases/latest)** indirip kullanın.

---

## Ne yapabilirsiniz

### Seçenek 1 — ByeDPI ile devam edin (yalnızca metin/mesajlaşma için yeterli)

SplitCord-Turkey, Kaspersky veya ESET tespit ettiğinde otomatik olarak **ByeDPI**'yi kullanır. ByeDPI, WinDivert kullanmayan, yalnızca bu uygulamanın kendi trafiğini kapsayan bir yerel proxy olduğu için antivirüs yazılımlarıyla çakışmaz ve admin yetkisi de gerektirmez. Discord'u yalnızca mesajlaşmak için kullanan kullanıcılar için ek bir işlem yapmadan bu yeterlidir. ByeDPI Discord'a erişemezse otomatik mod son olarak **TUN** motorunu (yalnızca Windows) dener. TUN da WinDivert kullanmaz, sing-box ile açılan sanal bir ağ bağdaştırıcısı üzerinden yalnızca Discord'un metin/HTTPS trafiğini kapsar; ancak Kaspersky, TUN'un kullandığı sing-box'ı ayrıca işaretleyebilir (bkz. [TUN Motoru (sing-box) ve Kaspersky'nin NetTool Tespiti](#tun-motoru-sing-box-ve-kasperskynin-nettool-tespiti)).

> [!NOTE]
> Bu seçenek **sesli kanalları çalıştırmaz** (yukarıdaki "Ses Bağlantıları Neden Çalışmayacak" bölümüne bakın). Sesli kanalları kullanmak istiyorsanız Seçenek 2 veya Seçenek 3'ü uygulamanız gerekir.

### Seçenek 2 — Antivirüs yazılımınıza istisna tanımlayın

Kaspersky/ESET'in kendi ayarlarından, SplitCord-Turkey'in kurulu olduğu **klasörün tamamına** istisna tanımlayarak Zapret2, Zapret, GoodbyeDPI ve TUN'u da kullanabilirsiniz. Varsayılan kurulum yolu:

- `C:\Program Files\SplitCord-Turkey\`

Kurulum sırasında farklı bir klasör seçtiyseniz, istisnayı o klasör için tanımlamanız gerekir.

İstisna nasıl tanımlanır:

- **Kaspersky:** [İstisna klasörü oluşturma rehberi](https://defkey.com/tr/2023/08/25/kaspersky-anti-virus-istisna-olusturma)
- **ESET:** [İstisna klasörü oluşturma rehberi](https://help.eset.com/elga/tr-TR/exclusion.html)

> [!IMPORTANT]
> İstisnaları tanımladıktan sonra yalnızca uygulamayı yeniden başlatmak yeterli DEĞİLDİR — antivirüs yazılımı, istisna tanımlanmadan ÖNCE karantinaya aldığı veya sildiği dosyaları geri getirmediği için **SplitCord-Turkey'i istisna ekledikten sonra tekrar kurmanız (yeniden yüklemeniz) gerekir.**

### Seçenek 3 — Antivirüs yazılımını kaldırın

Kaspersky/ESET'i sisteminizden tamamen kaldırırsanız, Zapret2, Zapret ve GoodbyeDPI motorları hiçbir kısıtlama olmadan çalışır. Yazılımları kaldırdıktan sonra kurulumu tekrar gerçekleştirmeniz gerekebilir.

---

## TUN Motoru (sing-box) ve Kaspersky'nin NetTool Tespiti

Yalnızca Windows'ta bulunan **TUN** motoru, WinDivert yerine açık kaynaklı [sing-box](https://github.com/SagerNet/sing-box) aracını kullanır. Kaspersky, `sing-box.exe` dosyasını **Not-a-virus:UDS:NetTool.Win64.CloudTunnel.a** olarak işaretleyebilir:

- **Not-a-virus** ön eki, Kaspersky'nin bu dosyayı zararlı yazılım olarak DEĞİL, kötüye kullanılabilecek meşru bir araç olarak sınıflandırdığını gösterir; WinDivert için yukarıda anlatılan "risk aracı" sınıflandırmasıyla aynı türdendir.
- **NetTool** / **CloudTunnel**, aracın ağ tüneli kurabildiğini belirtir. TUN motoru sing-box'ı tam da bunun için kullanır: sanal bir ağ bağdaştırıcısı açıp yalnızca Discord'un adres aralığını bu bağdaştırıcıdan geçirir. **UDS** ise tespitin Kaspersky'nin bulut veritabanından geldiğini gösterir.
- SplitCord-Turkey'deki `sing-box.exe`, sing-box'ın resmi kaynak kodundan değiştirilmeden derlenir (bkz. `scripts/build-singbox.js`). Sürüm, derleme ayarları ve dosyanın SHA256 değeri aynı klasördeki `VERSION.txt` dosyasında yazar; kaynaktan kendiniz derleyip karşılaştırabilirsiniz.

Kaspersky dosyayı engeller veya karantinaya alırsa yalnızca TUN motoru başlatılamaz; diğer motorlar bundan etkilenmez. TUN'u kullanmak istiyorsanız [Seçenek 2](#seçenek-2--antivirüs-yazılımınıza-istisna-tanımlayın)'deki gibi SplitCord-Turkey'in kurulu olduğu klasörün tamamına (ya da yalnızca `C:\Program Files\SplitCord-Turkey\resources\service-installer\bin\singbox\` klasörüne) istisna tanımlayıp kurulumu tekrar çalıştırın; istisna, daha önce karantinaya alınan dosyayı geri getirmez.

---

## Bu WinDivert'in güvenilir olmadığı anlamına mı geliyor

Hayır. WinDivert açık kaynaklıdır ve kaynak kodu [buradan](https://github.com/basil00/WinDivert) incelenebilir. GoodbyeDPI, Zapret ve Zapret2 de açık kaynaklıdır — SplitCord-Turkey'in [kaynak kodundan](https://github.com/cagritaskn/SplitCord-Turkey) bu araçları nasıl çalıştırdığımızı görebilirsiniz. "Risk aracı" sınıflandırması, aracın YAPABİLECEKLERİ hakkında genel bir uyarıdır, bu projenin veya WinDivert'in kötü amaçlı olduğu anlamına gelmez.

---

## SplitCordDpiService'in Yanlış Pozitif (Machine Learning) Tespiti ve ECONNREFUSED Hatası

Yukarıdaki WinDivert sınıflandırmasından **ayrı, farklı bir sorun**: arka planda çalışan DPI aşım hizmetinin kendisi olan **SplitCordService.dll**, her yeni sürümde derleme sonucu farklı bir dosya hash'ine sahip olur ve henüz hiçbir itibar geçmişi taşımaz. Windows Defender'ın makine öğrenmesi tabanlı tespit motoru bu YENİ dosyayı bazen **Trojan:Script/Wacatac.C!ml** gibi genel, davranışsal bir imzayla yanlış pozitif olarak işaretleyip karantinaya alabilir (hatta diskten tamamen silebilir).

Bu durumda hizmet hiç başlayamaz ve SplitCord-Turkey, hizmetin dinlediği yerel adrese (`127.0.0.1:58271`) bağlanmaya çalışırken **ECONNREFUSED** hatası alır; uygulama başlığında **"Eylem Gerekli"** uyarısı belirir.

### Neden korkmamanız/endişelenmemeniz gerekiyor

- Bu tespit, dosyanın **gerçek içeriğine dayanan bir imza eşleşmesi DEĞİL**, "bir sistem hizmeti olarak kaydolma, ağ trafiğine müdahale etme" gibi meşru ama "riskli görünen" DAVRANIŞLARA dayanan istatistiksel bir sezgidir — aynı sınıftan bir yanlış pozitif, WinDivert için yukarıda anlatılan "not-a-virus:HEUR:RiskTool" sınıflandırmasıyla aynı mantığı taşır.
- SplitCord-Turkey tamamen açık kaynaklıdır; SplitCordService'in kaynak kodunu (`service/SplitCordService/`) [GitHub'dan](https://github.com/cagritaskn/SplitCord-Turkey) inceleyebilir, isterseniz kendiniz derleyip karşılaştırabilirsiniz.
- Geliştirici, **her yeni sürüm yayınlandığında** dosya örneğini ve bir yanlış pozitif inceleme talebini doğrudan Microsoft'a gönderir; bu talepler genellikle birkaç gün içinde incelenip onaylanır ve Defender'ın bulut tabanlı veritabanı güncellenir — yani sorun kalıcı değildir, kendiliğinden düzelir.

### Ne yapabilirsiniz

1. **Windows Defender tanım (definition) güncellemelerinin güncel olduğundan emin olun.** Bu yanlış pozitifin en sık görülen sebebi, sistemde Defender'ın virüs tanımı veritabanının otomatik güncellenmemesidir (sınırlı/kesintili internet bağlantısı, otomatik güncellemelerin kapalı olması gibi nedenlerle). Windows Güvenliği > Virüs ve tehdit koruması > Güncellemeleri kontrol et yoluyla elle tetikleyebilir, ya da doğrudan **[Microsoft'un tanım güncellemeleri sayfasından](https://www.microsoft.com/en-us/wdsi/defenderupdates)** en güncel tanım paketini indirip manuel olarak kurabilirsiniz. Microsoft'a gönderilen yanlış pozitif itirazı onaylandıktan sonra bu güncel tanımlar sorunu tamamen ortadan kaldırır.
2. **Uygulama içindeki "Eylem Gerekli" uyarısına tıklayıp Windows Defender istisnası ekleyin.** Bu, tek seferlik bir UAC onayı ister ve yalnızca servis dosyalarının bulunduğu dar klasörü (`resources/service-installer`) Defender taramasından muaf tutar — gelecekteki taramalarda aynı yanlış pozitifin tekrarlanmasını önler.
3. **İstisna eklendikten sonra dosya hâlâ eksikse SplitCord-Turkey kurulum dosyasını (indirdiğiniz `.exe`) tekrar çalıştırın.** İstisna eklemek, Defender'ın DAHA ÖNCE sildiği dosyayı geri getirmez — yalnızca bundan sonra aynısının tekrarlanmasını önler; dosyayı geri getirmenin tek yolu kurulumu (istisna artık devredeyken) tekrar çalıştırmaktır.

---

## Kurulum Dosyasının Defender Tarafından Silinmesi (Trojan:Win32/Wacatac.H!ml)

Windows Defender, kurulum dosyasını (`SplitCord-Turkey-Setup-<sürüm>.exe`) tarayıcıdan indirdiğiniz anda **"Tehdit engellendi — Ciddi — Truva Atı"** uyarısıyla silebilir. Koruma geçmişinde görünen tespit adı genellikle **Trojan:Win32/Wacatac.H!ml** olur.

### Neden oluyor

- Sondaki **`!ml`**, bunun bir **makine öğrenmesi tespiti** olduğunu gösterir. Defender dosyada bilinen bir zararlı bulmaz. Dosyanın ne yaptığına ve kaç kişide görüldüğüne bakarak şüpheli olduğunu tahmin eder. Uyarıdaki "saldırgandan gelen komutları yürütür" ifadesi de bu tür tespitlerde kullanılan genel bir açıklamadır.
- Bu karar indirme sırasında Defender'ın **bulut korumasından** gelir. Bu yüzden aynı dosya VirusTotal'de veya başka bir bilgisayarda temiz çıkarken sizde silinebilir. Aynı dosya için karar kişiden kişiye ve saatten saate değişebilir.
- Kurulum dosyası imzasızdır ve her sürümde yeni bir dosyadır. Yaygınlık geçmişi her sürümde sıfırdan başlar. İçinde bir sistem servisi, WinDivert ve sing-box gibi ağ araçları bulunur. Bunların hepsi meşrudur ama makine öğrenmesi modeli bu birleşimi "riskli" bulabilir.

Bu tespit 1.0.5 kurulum dosyası için Microsoft'a gönderildi. Microsoft dosyayı inceledi, zararlı yazılım veya istenmeyen uygulama kriterlerini karşılamadığını bildirdi ve **tespiti kaldırdı**. Geliştirici, yeni sürümlerde de aynı şekilde Microsoft'a inceleme talebi gönderir.

### Ne yapabilirsiniz

1. **Defender'ın önbelleğe aldığı eski tespiti temizleyin ve tanımları güncelleyin.** Tespit Microsoft tarafında kaldırılmış olsa bile bilgisayarınız eski kararı bir süre hatırlayabilir. Komut İstemi'ni **yönetici olarak** açıp şu komutları sırayla çalıştırın:

   ```
   cd "C:\Program Files\Windows Defender"
   MpCmdRun.exe -removedefinitions -dynamicsignature
   MpCmdRun.exe -SignatureUpdate
   ```

2. **Kurulum dosyasını [en güncel sürüm sayfasından](https://github.com/cagritaskn/SplitCord-Turkey/releases/latest) yeniden indirin.**
3. **İndirdiğiniz dosyanın gerçekten bizim yayınladığımız dosya olduğunu kontrol edin.** PowerShell'de indirdiğiniz klasörde şu komutu çalıştırın:

   ```
   Get-FileHash .\SplitCord-Turkey-Setup-<sürüm>.exe
   ```

   Çıkan değer, sürüm sayfasında dosyanın yanında GitHub'ın gösterdiği **sha256** değeriyle aynı olmalıdır. Örneğin 1.0.5 için bu değer `0FBBA13AB79CD3B7DE12CF48E9DCDB14C86B899BBC66BC1BFBDBFA3A63E49144`'tür.

Dosya yine silinirse ve değer eşleşiyorsa, Windows Güvenliği > Virüs ve tehdit koruması > Koruma geçmişi'nden ilgili kaydı açıp **İzin ver**'i seçebilirsiniz. Değer eşleşmiyorsa dosyayı çalıştırmayın ve yalnızca resmi GitHub sayfasından indirin.
