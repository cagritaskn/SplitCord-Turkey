'use strict';

const { logEvent } = require('./log');

// Discord'un yerel RPC sunucularının (isimlendirilmiş boru + 6463-6472 WebSocket) açık
// kaynak bir implementasyonu — arRPC (OpenAsar, MIT). Discord'un web istemcisi (bizim
// sardığımız discord.com/app) tarayıcı içinden yerel bir boru/soket AÇAMAZ, bu yüzden
// Rich Presence normalde yalnızca resmi masaüstü istemcisinde çalışır. arRPC tam olarak bu
// native tarafı (oyunların/uygulamaların bağlandığı sunucuyu) taklit ediyor; karşı tarafta,
// Discord'un kendi web JS paketindeki durumu GERÇEKTEN uygulayan (Flux dispatch) kodu ise
// discordWebviewPreload.js'teki enjekte edilmiş köprü script'i çalıştırıyor (bkz. oradaki
// setupRichPresenceBridge yorumu). Aynı mimariyi ArmCord, Vesktop ve Vencord'un
// "WebRichPresence (arRPC)" eklentisi de kullanıyor — kendi başımıza reverse-engineering
// yapmak yerine bu olgun, üzerinde topluluk testi yapılmış implementasyona dayanıyoruz.
//
// NOT: arRPC "type": "module" (yalnızca ESM) olduğu için CommonJS ana sürecimizden dinamik
// import() ile yükleniyor. Paketin "exports" alanı olmadığından src/bridge.js gibi alt yol
// importları Node tarafından serbestçe çözülüyor.
let started = false;

// arRPC, 127.0.0.1:6463'te Discord masaüstü uygulamasını taklit ettiği için discord.com
// sayfaları (tarayıcıdakiler ve uygulama içindeki popup'lar) davet/şablon bağlantılarını ve
// OAuth2 gibi akışları "masaüstü uygulamasına devretmek" için ona INVITE_BROWSER /
// GUILD_TEMPLATE_BROWSER / DEEP_LINK gönderiyor. arRPC bunları 'invite' / 'guild-template' /
// 'link' olayı olarak yayıp yanıtı bizden bekliyor; eskiden bu olayları hiç dinlemediğimiz
// için yanıt gitmiyor ve sayfa "Redirecting to Discord application..." ekranında sonsuza dek
// kalıyordu (GitHub issue #13: bot ekleme bağlantısı açılmıyor).
const BROWSER_HANDOFF_URLS = {
  invite: 'https://discord.com/invite/',
  'guild-template': 'https://discord.com/template/',
};

function openInApp(url) {
  const { getMainWindow } = require('./window');
  const win = getMainWindow();
  if (!win || win.isDestroyed()) return false;
  if (win.isMinimized()) win.restore();
  win.show();
  win.focus();
  win.webContents.send('app:navigate-to-discord-url', url);
  return true;
}

function registerBrowserHandoffHandlers(server) {
  for (const [event, baseUrl] of Object.entries(BROWSER_HANDOFF_URLS)) {
    server.on(event, (code, callback) => {
      let accepted = typeof code === 'string' && /^[A-Za-z0-9-]{2,64}$/.test(code);
      if (accepted) accepted = openInApp(baseUrl + code);
      logEvent('rpc-browser-handoff', { event, accepted });
      callback(accepted);
    });
  }
  // DEEP_LINK (ör. OAuth2/bot yetkilendirmesi) Discord'un masaüstü istemcisine özgü bir
  // yönlendirme; desteklemediğimizi bildiriyoruz ki sayfa beklemeyi bırakıp web akışıyla
  // (yetkilendirme sayfasını kendisi göstererek) devam etsin.
  server.on('link', (args, callback) => {
    logEvent('rpc-deep-link-declined', { type: args?.type ?? null });
    callback(false);
  });
}

async function startRichPresence() {
  if (started) return;
  started = true;

  // arRPC'nin kendi process taraması `wmic`'e dayanıyor (Windows 11 25H2'de kaldırıldı) ve
  // eski bir oyun listesi kullanıyor. Oyun algılamayı gameActivity.js yapıyor (güncel liste,
  // ayarlardaki anahtara bağlı); ikisi birden açık kalırsa aynı oyun çift bildirilebilir.
  // Burada yalnızca oyunların kendi Rich Presence (IPC/WebSocket) sunucusu kalıyor.
  process.env.ARRPC_NO_PROCESS_SCANNING = '1';

  try {
    const { default: RPCServer } = await import('arrpc/src/server.js');
    const Bridge = await import('arrpc/src/bridge.js');

    const server = await new RPCServer();
    server.on('activity', (data) => Bridge.send(data));
    registerBrowserHandoffHandlers(server);

    logEvent('rich-presence-started', {});
  } catch (err) {
    // arRPC'nin kendisi, boru/port zaten kullanımdaysa (ör. gerçek Discord masaüstü aynı
    // anda açık) sıradakini deneyerek bununla başa çıkıyor — buraya düşen bir hata gerçekten
    // beklenmeyen bir durumdur. Rich Presence olmadan da uygulamanın geri kalanı sorunsuz
    // çalışmaya devam etmeli, bu yüzden hatayı yalnızca logluyoruz.
    started = false;
    logEvent('rich-presence-start-error', { error: err.message });
  }
}

module.exports = { startRichPresence };
