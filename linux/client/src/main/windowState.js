'use strict';

// Ana pencerenin boyut/konum/büyütülmüş durumunu ve Discord içeriğinin yakınlaştırma
// seviyesini local-settings.json'da saklar (GitHub issue #14: "pencere boyut ve konumu
// hatırlanmıyor", "yakınlaştırma yok").

const { screen } = require('electron');
const { readLocalSettings, writeLocalSettings } = require('./localSettings');

const DEFAULT_WIDTH = 1280;
const DEFAULT_HEIGHT = 800;
const MIN_WIDTH = 940;
const MIN_HEIGHT = 600;
const SAVE_DELAY_MS = 500;

// Chromium'un varsayılan yakınlaştırma adımları (%25 ... %500) yerine resmi Discord
// istemcisine yakın, daha dar bir aralık: %50 - %200, %10'luk adımlar.
const ZOOM_FACTORS = [0.5, 0.67, 0.75, 0.8, 0.9, 1, 1.1, 1.25, 1.5, 1.75, 2];

/** Kayıtlı pencere dikdörtgeni hâlâ bağlı bir ekranın görünür alanına düşüyor mu?
 * (Monitör çıkarıldıysa ya da çözünürlük değiştiyse pencere ekran dışında açılmasın.) */
function isVisibleOnSomeDisplay(bounds) {
  return screen.getAllDisplays().some(({ workArea }) => {
    const overlapX = Math.min(bounds.x + bounds.width, workArea.x + workArea.width) - Math.max(bounds.x, workArea.x);
    const overlapY = Math.min(bounds.y + bounds.height, workArea.y + workArea.height) - Math.max(bounds.y, workArea.y);
    return overlapX >= 100 && overlapY >= 50;
  });
}

/** BrowserWindow'a verilecek başlangıç boyutu/konumu ve büyütülmüş olup olmadığı. */
function getInitialWindowState() {
  const saved = readLocalSettings().windowState;
  const result = { width: DEFAULT_WIDTH, height: DEFAULT_HEIGHT, isMaximized: false };
  if (!saved || typeof saved !== 'object') return result;

  const width = Number(saved.width);
  const height = Number(saved.height);
  if (Number.isFinite(width) && Number.isFinite(height)) {
    result.width = Math.max(MIN_WIDTH, Math.round(width));
    result.height = Math.max(MIN_HEIGHT, Math.round(height));
  }

  const x = Number(saved.x);
  const y = Number(saved.y);
  if (Number.isFinite(x) && Number.isFinite(y)) {
    const bounds = { x: Math.round(x), y: Math.round(y), width: result.width, height: result.height };
    if (isVisibleOnSomeDisplay(bounds)) {
      result.x = bounds.x;
      result.y = bounds.y;
    }
  }

  result.isMaximized = saved.isMaximized === true;
  return result;
}

/** Pencere taşındıkça/boyutlandıkça durumu (gecikmeli olarak) kaydeder. */
function trackWindowState(win) {
  let timer = null;

  const save = () => {
    timer = null;
    if (win.isDestroyed() || win.isMinimized() || win.isFullScreen()) return;
    // getNormalBounds: pencere büyütülmüşken de "geri al" yapıldığında döneceği boyutu verir.
    const bounds = win.getNormalBounds();
    writeLocalSettings({
      windowState: {
        x: bounds.x,
        y: bounds.y,
        width: bounds.width,
        height: bounds.height,
        isMaximized: win.isMaximized(),
      },
    });
  };

  const scheduleSave = () => {
    if (timer) clearTimeout(timer);
    timer = setTimeout(save, SAVE_DELAY_MS);
  };

  for (const event of ['resize', 'move', 'maximize', 'unmaximize']) {
    win.on(event, scheduleSave);
  }
  // Kapanırken bekleyen kaydı hemen yaz (pencere tepsiye gizlenirken de çalışır, zararsız).
  win.on('close', () => {
    if (timer) {
      clearTimeout(timer);
      save();
    }
  });
}

function nearestZoomIndex(factor) {
  let best = 0;
  for (let i = 1; i < ZOOM_FACTORS.length; i++) {
    if (Math.abs(ZOOM_FACTORS[i] - factor) < Math.abs(ZOOM_FACTORS[best] - factor)) best = i;
  }
  return best;
}

function getSavedZoomFactor() {
  const saved = Number(readLocalSettings().zoomFactor);
  return Number.isFinite(saved) ? ZOOM_FACTORS[nearestZoomIndex(saved)] : 1;
}

/** Ctrl+Artı / Ctrl+Eksi / Ctrl+0 tuşunu bir yakınlaştırma eylemine çevirir, değilse null.
 * Türkçe Q klavyede "+" ayrı bir tuş, "=" ise Shift+0 -- ikisi de yakınlaştırma sayılıyor. */
function zoomActionForInput(input) {
  if (input.type !== 'keyDown' || !(input.control || input.meta) || input.alt) return null;
  const { key, code } = input;
  if (key === '+' || key === '=' || code === 'NumpadAdd') return 'in';
  if (key === '-' || code === 'NumpadSubtract') return 'out';
  if ((key === '0' && !input.shift) || code === 'Numpad0') return 'reset';
  return null;
}

/**
 * Discord içeriğini (webview) yakınlaştırma kısayollarını bağlar. hostWebContents verilirse
 * odak ana pencerenin kendi başlık çubuğundayken basılan kısayollar da aynı webview'e uygulanır.
 */
function attachZoomControls(webviewContents, hostWebContents) {
  const apply = (factor) => {
    if (webviewContents.isDestroyed()) return;
    webviewContents.setZoomFactor(factor);
  };

  const change = (action) => {
    if (webviewContents.isDestroyed()) return;
    const index = nearestZoomIndex(webviewContents.getZoomFactor());
    let next;
    if (action === 'reset') next = 1;
    else if (action === 'in') next = ZOOM_FACTORS[Math.min(index + 1, ZOOM_FACTORS.length - 1)];
    else next = ZOOM_FACTORS[Math.max(index - 1, 0)];
    apply(next);
    writeLocalSettings({ zoomFactor: next });
  };

  const onInput = (event, input) => {
    const action = zoomActionForInput(input);
    if (!action) return;
    event.preventDefault();
    change(action);
  };

  webviewContents.on('before-input-event', onInput);
  if (hostWebContents) {
    hostWebContents.on('before-input-event', onInput);
    webviewContents.once('destroyed', () => {
      if (!hostWebContents.isDestroyed()) hostWebContents.removeListener('before-input-event', onInput);
    });
  }

  // Sayfa her yüklendiğinde (Discord yeniden yüklenince/yönlendirince) kayıtlı seviyeyi
  // yeniden uygula; Chromium yakınlaştırmayı köken bazında tutup gezinmede sıfırlayabiliyor.
  webviewContents.on('did-finish-load', () => apply(getSavedZoomFactor()));
  apply(getSavedZoomFactor());
}

module.exports = { getInitialWindowState, trackWindowState, attachZoomControls };
