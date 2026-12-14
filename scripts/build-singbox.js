'use strict';

/**
 * TUN motoru için sing-box'ı (SagerNet/sing-box) resmi kaynaktan derleyip
 * resources/bin/singbox/sing-box.exe olarak yerleştirir.
 *
 * Neden resmi release yerine kendi derlememiz var: Windows için yayınlanan sürüm tüm
 * özellik etiketleriyle derlenmiş ve ~82 MB. TUN motoru yalnızca gVisor yığınlı TUN
 * girişini, DoH'u, sniff/resolve eylemlerini ve TLS parçalamayı kullanıyor; bunların
 * gVisor dışındakilerin hepsi çekirdekte. Yalnızca "with_gvisor" ile derlemek ~40 MB'lık,
 * bu kullanım için aynı davranan bir dosya veriyor (SplitWire-Turkey'in TUN yöntemiyle
 * aynı derleme; Türk Telekom'da Discord ile test edildi).
 *
 * Etiketin beklenen commit'i gösterdiği doğrulanıyor (taşınmış bir etikete karşı).
 *
 * Gereksinim: PATH'te Go (https://go.dev/dl/) ve git.
 *
 * Kullanım: npm run build-singbox (fetch-binaries.js tarafından da çağrılır)
 */

const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const crypto = require('node:crypto');
const { execFileSync } = require('node:child_process');

const SINGBOX_TAG = 'v1.14.9';
const SINGBOX_COMMIT = '45705f2fd5aaece9b64ee55802b5ec04e658c6a0';
const BUILD_TAGS = 'with_gvisor,badlinkname,tfogo_checklinkname0';
const OUT_DIR = path.join(__dirname, '..', 'resources', 'bin', 'singbox');

function buildSingBox() {
  console.log(`[singbox] sing-box ${SINGBOX_TAG} kaynaktan derleniyor (go)...`);
  const workDir = fs.mkdtempSync(path.join(os.tmpdir(), 'splitcord-singbox-'));
  try {
    execFileSync('git', ['clone', '--quiet', '--depth', '1', '--branch', SINGBOX_TAG, 'https://github.com/SagerNet/sing-box.git', workDir], { stdio: 'inherit' });
    const head = execFileSync('git', ['-C', workDir, 'rev-parse', 'HEAD'], { encoding: 'utf8' }).trim();
    if (head !== SINGBOX_COMMIT) {
      throw new Error(`${SINGBOX_TAG} etiketi ${head} commit'ini gösteriyor, beklenen ${SINGBOX_COMMIT}.`);
    }

    const version = SINGBOX_TAG.replace(/^v/, '');
    const releaseFlags = fs.readFileSync(path.join(workDir, 'release', 'LDFLAGS'), 'utf8').trim();
    const ldflags = `-X 'github.com/sagernet/sing-box/constant.Version=${version}' ${releaseFlags} -s -w -buildid=`;

    fs.mkdirSync(OUT_DIR, { recursive: true });
    const outFile = path.join(OUT_DIR, 'sing-box.exe');
    execFileSync('go', ['build', '-trimpath', '-tags', BUILD_TAGS, '-ldflags', ldflags, '-o', outFile, './cmd/sing-box'], {
      cwd: workDir,
      stdio: 'inherit',
      env: { ...process.env, CGO_ENABLED: '0', GOOS: 'windows', GOARCH: 'amd64' },
    });

    fs.copyFileSync(path.join(workDir, 'LICENSE'), path.join(OUT_DIR, 'LICENSE'));
    const goVersion = execFileSync('go', ['env', 'GOVERSION'], { encoding: 'utf8' }).trim();
    const hash = crypto.createHash('sha256').update(fs.readFileSync(outFile)).digest('hex').toUpperCase();
    fs.writeFileSync(
      path.join(OUT_DIR, 'VERSION.txt'),
      [
        `sing-box ${version} (https://github.com/SagerNet/sing-box/releases/tag/${SINGBOX_TAG}), windows-amd64. GPL-3.0-or-later.`,
        `Built from unmodified upstream source, commit ${SINGBOX_COMMIT}, with ${goVersion} and tags: ${BUILD_TAGS}`,
        'Rebuild: npm run build-singbox',
        `SHA256: ${hash}`,
        '',
      ].join('\n'),
    );
    const sizeMb = (fs.statSync(outFile).size / 1024 / 1024).toFixed(1);
    console.log(`[singbox] tamam -> ${outFile} (${sizeMb} MB, SHA256 ${hash})`);
  } finally {
    fs.rmSync(workDir, { recursive: true, force: true });
  }
}

module.exports = { buildSingBox };

if (require.main === module) {
  try {
    buildSingBox();
  } catch (err) {
    console.error('HATA:', err.message);
    process.exit(1);
  }
}
