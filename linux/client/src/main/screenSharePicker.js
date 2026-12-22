'use strict';

const { app, session, desktopCapturer, BrowserWindow, ipcMain, screen } = require('electron');
const os = require('node:os');
const path = require('node:path');
const { DISCORD_PARTITION, isAllowedOrigin } = require('./permissions');
const dynamicColor = require('./dynamicColor');
const { loadAppIcon } = require('./icon');
const { logEvent } = require('./log');
const { readLocalSettings } = require('./localSettings');

// Seçici penceresinde en son seçilen kalite/FPS — discordWebviewPreload.js bunu
// getDisplayMedia() akışı elde edildikten sonra IPC ile okuyup video track'e
// applyConstraints() ile uyguluyor (Electron'un kendi seçici API'si çözünürlük/FPS
// kısıtlaması geçirmeye izin vermiyor, bu yüzden bu dolaylı yolu kullanıyoruz).
let lastQuality = null;

// GERÇEK BUG (Windows istemcisinde bulundu, buraya da aynen uygulanıyor — bkz.
// client/src/main/screenSharePicker.js): global kısayollardaki bir çift-tetiklenme
// yüzünden (bkz. shortcuts.js'teki genel debounce) Discord'un "Ekranını Paylaş" butonu
// tek bir kullanıcı eyleminde İKİ KEZ tıklanabiliyordu -- bu da
// setDisplayMediaRequestHandler'ı iki kez, dolayısıyla pickSource()'u iki kez çağırıp İKİ
// AYRI seçici PENCERESİ açıyordu (aşağıdaki pickSource()'taki "ender durum" yorumu bunu
// zaten öngörmüştü, ama yalnızca SONUÇ çapraz-kirlenmesine karşı korunuyordu, ikinci
// pencerenin AÇILMASINI engellemiyordu). Sonuç: kullanıcı üstteki (ikinci) pencereyi
// kapatınca/seçince alttaki (ilk, hâlâ açık) pencere ortaya çıkıyor ve "İptal'e/Başlat'a
// basmama rağmen pencere geri geliyor" gibi görünüyordu. shortcuts.js'teki debounce kök
// nedeni (çift tetiklenmeyi) çözüyor, ama bu bayrak yine de ikinci bir savunma katmanı:
// bir seçici zaten açıkken gelen YENİ bir istek anında reddedilir (ikinci bir pencere
// ASLA açılmaz).
let pickerPending = false;

// KULLANICI TALEBİ: GPU sürücü yazılımlarının oyun-içi overlay pencereleri ("AMD DVR
// Overlay", "NVIDIA GeForce Overlay"/"NVIDIA GeForce Overlay DT"/"NVIDIA Overlay")
// Windows'ta gerçek birer üst-düzey pencere olarak listelendiği için paylaşılabilir
// "uygulamalar" arasında görünüyordu, oysa paylaşılacak bir içerikleri yok. Yalnızca
// pencere kaynakları ve YALNIZCA adı tam olarak bu biçimdeki pencereler gizleniyor: ad
// "amd/nvidia/radeon/geforce ile başlayıp overlay ile BİTMELİ" ve arada tire gibi
// noktalama olmamalı -- böylece "NVIDIA overlay rehberi - Google Chrome" gibi gerçek bir
// pencere yanlışlıkla gizlenmiyor. Ekran (screen:) kaynaklarına hiç dokunulmuyor.
const OVERLAY_WINDOW_NAME_REGEX = /^(amd|nvidia|radeon|geforce)\b[\w\s]*\boverlay(\s+dt)?$/i;

// --- Teşhis kayıtları (GitHub issue #22: "yayına başla deyince hiçbir şey olmuyor") ---
// Ekran paylaşımı hataları eskiden yalnızca konsola yazılıyordu, yani kurulu uygulamada
// kayboluyordu. Her adım artık "screen-share-*" etiketiyle günlük dosyasına yazılıyor; tek
// bir denemenin satırları `share` numarasıyla eşleşiyor (sayfa tarafındaki "page-*"
// satırları kendi `attempt` numarasını taşıyor).
// GİZLİLİK: kullanıcılar bu dosyayı herkese açık issue'lara ekliyor -- pencere/ekran
// ADLARI (belge, sohbet, site başlıkları) ve cihaz adları BİLEREK yazılmıyor.
let shareCounter = 0;

function logShare(tag, data) {
  logEvent(`screen-share-${tag}`, data);
}

function describeError(err) {
  return { name: err?.name, message: String(err?.message ?? err).slice(0, 500) };
}

function describeEnvironment() {
  return {
    appVersion: app.getVersion(),
    electron: process.versions.electron,
    chrome: process.versions.chrome,
    platform: process.platform,
    osRelease: os.release(),
    osVersion: os.version(),
    sessionType: process.env.XDG_SESSION_TYPE,
    gpuAcceleration: readLocalSettings().gpuAcceleration,
    displays: screen.getAllDisplays().map((d) => ({
      width: d.size.width,
      height: d.size.height,
      scale: d.scaleFactor,
      hz: d.displayFrequency,
      rotation: d.rotation,
    })),
  };
}

// Sayfadan (Discord'un çalıştığı dünyadan) gelen kayıtlar GÜVENİLMEZ girdi: yalnızca bilinen
// etiketler kabul ediliyor ve boyut sınırlanıyor ki sayfa günlüğe istediğini yazamasın ya da
// dosyayı şişiremesin.
const PAGE_LOG_TAGS = new Set([
  'request', 'busy', 'stream', 'error', 'quality-error', 'check', 'ended',
]);
const PAGE_LOG_MAX_LENGTH = 2000;

function logPageEvent(tag, data) {
  if (!PAGE_LOG_TAGS.has(tag)) return;
  let json;
  try {
    json = JSON.stringify(data ?? {});
  } catch {
    return;
  }
  logShare(`page-${tag}`, json.length > PAGE_LOG_MAX_LENGTH ? { truncated: json.slice(0, PAGE_LOG_MAX_LENGTH) } : JSON.parse(json));
}

function isHiddenOverlayWindow(source) {
  return source.id.startsWith('window:') && OVERLAY_WINDOW_NAME_REGEX.test((source.name || '').trim());
}

/**
 * Electron, tarayıcıların aksine getDisplayMedia() için kendiliğinden bir "hangi ekranı/
 * pencereyi paylaşacaksın" seçici sunmuyor — bunu uygulamanın kendisinin sağlaması
 * gerekiyor (bkz. desktopCapturer). Discord'un web istemcisi ekran paylaşımı isteyince
 * bu handler devreye girer, kaynakları listeler, küçük bir seçim penceresi gösterir.
 */
function registerScreenSharePicker() {
  const discordSession = session.fromPartition(DISCORD_PARTITION);

  discordSession.setDisplayMediaRequestHandler(async (request, callback) => {
    const share = ++shareCounter;
    const startedAt = Date.now();
    // Yalnızca pickerPending'i KENDİSİ kuran istek onu sıfırlamalı: aksi hâlde "seçici zaten
    // açık" diye reddedilen bir istek, hâlâ açık olan ilk seçicinin bayrağını düşürürdü.
    let ownsPicker = false;
    try {
      logShare('request', {
        share,
        videoRequested: request.videoRequested,
        audioRequested: request.audioRequested,
        userGesture: request.userGesture,
        ...describeEnvironment(),
      });

      // GERÇEK BUG (Windows istemcisinde bulundu, buraya da aynen uygulanıyor — bkz.
      // client/src/main/screenSharePicker.js): Electron'un kendi dokümantasyonu reddetmek
      // için `callback({})` (video/audio alanı olmayan bir nesne) çağırmayı öneriyor, ama
      // Electron'un C++ tarafındaki DisplayMediaDeviceChosen (electron_browser_context.cc),
      // `video_requested` true iken (ekran paylaşımında HER ZAMAN true) ve callback'e
      // verilen nesnede "video" alanı YOKSA `ThrowTypeError("Video was requested, but no
      // video stream was provided")` fırlatıyor -- bu senkron try/catch'imizin
      // YAKALAYAMADIĞI bir main-process hatası/reddi olarak yüzeye çıkıyor ve index.js'teki
      // genel uncaughtException/unhandledRejection yakalayıcısı bunu app.exit(1) ile TÜM
      // uygulamayı kapatarak "işliyor" (bkz. electron/electron#45517, #47980). AYNI
      // dosyadaki `DisplayMediaDeviceChosen`'ın BAŞINDA ise `result->IsNullOrUndefined()`
      // kontrolü var -- callback'e `null` (ya da hiç argüman) verilirse bu THROW'A HİÇ
      // GİRMEDEN, sessizce INVALID_DISPLAY_CAPTURE_CONSTRAINTS ile erken dönüyor. Bu yüzden
      // reddetmek için `callback({})` DEĞİL, `callback(null)` kullanılmalı.

      // GÜVENLİK (CVE-2026-70599'a karşı ek savunma katmanı, Windows istemcisinde bulundu
      // — bkz. permissions.js'teki ayrıntılı not): `display-capture` izni permissions.js'te
      // zaten origin'e göre süzülüyor, ama setDisplayMediaRequestHandler AYRI bir Electron
      // API'si -- izin katmanında (Electron'un kendi CVE'si ya da ileride başka bir sürüm
      // hatası yüzünden) bir kaçak olsa bile, ekran paylaşımı seçicisinin KENDİSİ yalnızca
      // discord.com kökenli isteklere açık olsun diye burada AYRICA doğruluyoruz. Sayfa
      // içine gömülü çapraz kökenli bir iframe (ör. üçüncü taraf embed/activity) bu
      // seçiciyi hiç göremeyecek.
      if (!isAllowedOrigin(request.securityOrigin)) {
        logShare('rejected', { share, reason: 'origin', origin: String(request.securityOrigin).slice(0, 200) });
        callback(null);
        return;
      }

      if (pickerPending) {
        // bkz. yukarıdaki pickerPending notu
        logShare('rejected', { share, reason: 'picker-already-open' });
        callback(null);
        return;
      }
      pickerPending = true;
      ownsPicker = true;

      const allSources = await desktopCapturer.getSources({
        types: ['screen', 'window'],
        // picker.html'deki .source-thumb ile aynı 16:9 oranı — kaynağın gerçek en/boy
        // oranı ne olursa olsun (dikey/kare/geniş pencereler dahil) kart görünümünde
        // hep aynı, öngörülebilir bir kırpma yapılsın diye istek oranı görüntülenen
        // kutunun oranıyla eşleştiriliyor.
        thumbnailSize: { width: 480, height: 270 },
        fetchWindowIcons: true,
      });
      const sources = allSources.filter((s) => !isHiddenOverlayWindow(s));
      logShare('sources', {
        share,
        elapsedMs: Date.now() - startedAt,
        screens: sources.filter((s) => s.id.startsWith('screen:')).length,
        windows: sources.filter((s) => s.id.startsWith('window:')).length,
        hiddenOverlays: allSources.length - sources.length,
        // Boş önizleme, yakalamanın bu makinede hiç çalışmadığının erken bir işareti olabilir.
        emptyThumbnails: sources.filter((s) => s.thumbnail.isEmpty()).length,
      });

      const picked = await pickSource(sources);
      if (!picked) {
        logShare('cancelled', { share, elapsedMs: Date.now() - startedAt });
        callback(null);
        return;
      }

      const chosen = sources.find((s) => s.id === picked.id);
      if (!chosen) {
        logShare('rejected', { share, reason: 'source-not-found' });
        callback(null);
        return;
      }

      lastQuality = { width: picked.width, height: picked.height, frameRate: picked.frameRate };

      // Kullanıcı seçici penceresindeki "Ses" anahtarını kapatırsa, Discord ses istemiş
      // olsa bile (request.audioRequested) bilgisayar sesi PAYLAŞILMIYOR — iki koşul da
      // (Discord'un isteği + kullanıcının tercihi) sağlanmalı. ÖNEMLİ: Electron'un
      // setDisplayMediaRequestHandler'ı "audio: undefined" değerini KABUL ETMİYOR
      // ("audio must be a WebFrameMain, 'loopback' or 'loopbackWithMute'" hatasıyla
      // çöküyor) — ses paylaşılmayacaksa alan tamamen ATLANMALI, undefined olarak
      // set edilmemeli.
      const callbackOptions = { video: chosen };
      if (request.audioRequested && picked.sendAudio) callbackOptions.audio = 'loopback';
      logShare('chosen', {
        share,
        elapsedMs: Date.now() - startedAt,
        sourceType: chosen.id.split(':')[0],
        width: picked.width ?? 'source',
        height: picked.height ?? 'source',
        frameRate: picked.frameRate,
        sendAudio: Boolean(picked.sendAudio),
        audio: callbackOptions.audio ?? null,
      });
      callback(callbackOptions);
    } catch (err) {
      logShare('error', { share, elapsedMs: Date.now() - startedAt, ...describeError(err) });
      callback(null);
    } finally {
      if (ownsPicker) pickerPending = false;
    }
  });

  ipcMain.handle('screen-share-picker:get-last-quality', () => lastQuality);

  // Akışın gerçekten başlayıp başlamadığını yalnızca sayfa biliyor (bkz.
  // discordWebviewPreload.js screenShareLog) -- yalnızca Discord webview'inden kabul ediliyor.
  ipcMain.on('screen-share:page-log', (event, tag, data) => {
    if (event.sender.session !== discordSession || !isAllowedOrigin(event.senderFrame?.origin)) return;
    logPageEvent(tag, data);
  });
}

// Paletteki "rgb(r, g, b)" dizesini BrowserWindow.backgroundColor için #rrggbb'ye çevirir.
function rgbStringToHex(rgb) {
  const match = /rgba?\((\d+),\s*(\d+),\s*(\d+)/.exec(rgb || '');
  if (!match) return null;
  return `#${match.slice(1, 4).map((n) => Number(n).toString(16).padStart(2, '0')).join('')}`;
}

/** @returns {Promise<{id: string, width?: number, height?: number, frameRate?: number, sendAudio?: boolean} | null>} */
function pickSource(sources) {
  return new Promise((resolve) => {
    let settled = false;
    const finish = (result) => {
      if (settled) return;
      settled = true;
      cleanup();
      resolve(result);
      if (!picker.isDestroyed()) picker.close();
    };

    // GÜVENLİK/DOĞRULUK (Windows istemcisinde bulundu, buraya da aynen uygulanıyor): bu
    // ipcMain.on dinleyicileri GLOBAL -- bir istek işlenirken (ör. Discord'un aynı anda
    // birden fazla getDisplayMedia() çağrısı yapması gibi ender bir durumda) ikinci bir
    // pickSource() çağrısı da AYNI kanal adlarına kendi dinleyicisini eklerdi; event.sender
    // kontrolü olmadan HER iki dinleyici de ateşlenip birbirinin sonucunu çalardı (yanlış
    // pencereden gelen bir seçim başka bir isteği yanlışlıkla sonuçlandırabilirdi).
    // event.sender'ı bu pickSource() çağrısının KENDİ picker penceresiyle karşılaştırarak
    // yalnızca kendi isteğimize ait mesajları işliyoruz.
    const onChoose = (event, result) => {
      if (event.sender !== picker.webContents) return;
      finish(result);
    };
    const onCancel = (event) => {
      if (event.sender !== picker.webContents) return;
      finish(null);
    };
    const cleanup = () => {
      ipcMain.removeListener('screen-share-picker:choose', onChoose);
      ipcMain.removeListener('screen-share-picker:cancel', onCancel);
    };

    ipcMain.on('screen-share-picker:choose', onChoose);
    ipcMain.on('screen-share-picker:cancel', onCancel);

    // Yeni tasarımda iki sütunlu, büyük önizlemeli bir ızgara var -- küçük ekranlarda
    // (ör. 1366x768) pencere görev çubuğuna taşmasın diye çalışma alanına sığdırılıyor.
    const workArea = screen.getPrimaryDisplay().workAreaSize;
    // Ana pencere/Ayarlar gibi son palete (Ayarlar > Görünüm) sadık arkaplan -- palet henüz
    // yoksa theme.css'teki varsayılanla aynı koyu ton.
    const palette = dynamicColor.getLastPalette();
    const picker = new BrowserWindow({
      width: Math.min(980, workArea.width - 40),
      height: Math.min(720, workArea.height - 40),
      frame: false,
      resizable: false,
      backgroundColor: rgbStringToHex(palette?.primary) || '#313338',
      show: false,
      // GERÇEK BUG (canlı bulundu): icon verilmezse taskbar'da Electron'un varsayılan
      // simgesi görünüyordu -- ana pencere/tray'de kullanılan marka simgesiyle aynısı
      // burada da açıkça set ediliyor.
      icon: loadAppIcon(path.join(__dirname, '..', '..', 'resources', 'icon.png')),
      webPreferences: {
        preload: path.join(__dirname, '..', 'preload', 'screenSharePickerPreload.js'),
        contextIsolation: true,
        nodeIntegration: false,
        sandbox: false,
      },
    });

    picker.on('closed', () => finish(null));

    picker.webContents.once('did-finish-load', () => {
      picker.webContents.send(
        'screen-share-picker:sources',
        sources.map((s) => ({
          id: s.id,
          name: s.name,
          thumbnail: s.thumbnail.isEmpty() ? null : s.thumbnail.toDataURL(),
          appIcon: s.appIcon && !s.appIcon.isEmpty() ? s.appIcon.toDataURL() : null,
        })),
      );
      // Ana pencere/Ayarlar'daki gibi son bilinen renk paletini hemen gönderiyoruz —
      // pencere ilk açılışta theme.css'teki sabit koyu varsayılanla değil, doğru
      // temayla görünsün diye 30sn'lik döngünün bir sonraki turunu beklemiyoruz.
      const palette = dynamicColor.getLastPalette();
      if (palette) picker.webContents.send('app:dynamic-color-sampled', palette);
      picker.show();
    });

    picker.loadFile(path.join(__dirname, '..', 'renderer', 'screen-picker', 'picker.html'));
  });
}

// GERÇEK BUG (Windows istemcisinde bulundu, buraya da aynen uygulanıyor -- bkz.
// client/src/main/screenSharePicker.js): pickerPending bayrağı, aynı web sayfası
// içinden gelen AYNI ANDA (gerçekten eşzamanlı) ikinci bir isteği reddediyordu -- ama
// Discord'un/Chromium'un getDisplayMedia() çağrılarını SIRAYLA işlediği ortaya çıktı:
// kullanıcı "Ekranını Paylaş" butonuna arka arkaya (aralıklı da olsa, her biri kendi
// başına geçerli bir tetiklenme) birden fazla kez bastığında, İKİNCİ istek bizim
// handler'ımıza yalnızca BİRİNCİSİ (callback'i çağırıp) TAMAMEN BİTTİKTEN SONRA
// ulaşıyor -- yani pickerPending o anda çoktan false'a dönmüş oluyor, ikinci pencerenin
// açılmasını hiç engellemiyor. Kullanıcı ilk pencereyi kapatınca (isteği
// sonuçlandırınca) ikincisi "sıradan" çıkıp beliriyordu. Gerçek çözüm bu yüzden burada
// DEĞİL -- voiceState.js'in toggleScreenShare()'i, "Ekranını Paylaş" butonuna TEKRAR
// tıklamadan ÖNCE bu bayrağı kontrol etmeli (bkz. oradaki kullanım). Burada yalnızca
// dışa aktarılıyor.
function isPickerPending() {
  return pickerPending;
}

module.exports = { registerScreenSharePicker, isPickerPending };
