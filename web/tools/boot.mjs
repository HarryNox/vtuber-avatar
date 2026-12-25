// まっさらな状態での起動を繰り返し、認識の準備と最初の結果までの時間、失敗したときの記録を残す。
// 使い方: node tools/boot.mjs <素材フォルダ> <dist か URL> [回数] [最初の認識を遅らせる秒数] [chrome|firefox|webkit] [ブラウザの実行ファイル]
import { readFileSync } from 'node:fs';
import { loadavg } from 'node:os';
import { join } from 'node:path';
import { firefox, webkit } from 'playwright-core';
import { canvasCamera, launch, serve, sleep } from './browser.mjs';

const [materials, target, count = '5', delay = '0', name = 'chrome', executablePath] = process.argv.slice(2);
const server = target.startsWith('http') ? { url: target, close: () => undefined } : await serve(target);
let failures = 0;
for (let n = 0; n < Number(count); n++) {
  const browser = name === 'chrome' ? await launch({ video: join(materials, 'person.mjpeg'), executablePath }) : await { firefox, webkit }[name].launch({ headless: true, executablePath });
  try {
    const context = await browser.newContext({ locale: 'ja-JP' });
    if (name === 'chrome') await context.grantPermissions(['camera', 'microphone'], { origin: new URL(server.url).origin });
    else await context.addInitScript(canvasCamera, `data:image/jpeg;base64,${readFileSync(join(materials, 'person.jpg')).toString('base64')}`);
    const page = await context.newPage();
    const log = [], start = Date.now();
    const at = () => ((Date.now() - start) / 1000).toFixed(1);
    page.on('pageerror', (e) => log.push(`${at()} 例外 ${e.message}`));
    page.on('console', (m) => {
      if (['error', 'warning'].includes(m.type()) && !/^(INFO|W\d{4}|I\d{4}|WebGL: non-portable|\[JavaScript Warning: "WebGL)/.test(m.text())) log.push(`${at()} ${m.text().slice(0, 300)}`);
    });
    if (Number(delay) > 0) {
      await context.route(/worker-.*\.js/, async (r) => {
        const response = await r.fetch();
        // 最初の 1 枚が届いたときだけ、指定した時間だけワーカーをふさぐ。
        const block = `let first=true;self.addEventListener('message',(e)=>{if(e.data.type==='frame'&&first){first=false;const t=Date.now();while(Date.now()-t<${Number(delay) * 1000}){}}});\n`;
        await r.fulfill({ response, body: block + (await response.text()) });
      });
    }
    await page.goto(`${server.url}?debug=1`);
    await page.click('button.big');
    const marks = {};
    const mark = (k, ok) => {
      if (ok) marks[k] ??= at();
    };
    for (const from = Date.now(); Date.now() - from < 60_000 + Number(delay) * 1000;) {
      const s = await page.evaluate(() => {
        const { app } = window.vtuber;
        return { engine: app.engineState, face: app.lastFace !== null, found: app.lastFace?.found === true, body: app.lastBody !== null, faceMs: app.lastFace?.processMs, camera: app.camera.active };
      });
      mark('カメラ', s.camera);
      mark('準備完了', s.engine === 'ready');
      if (s.face && marks['最初の顔'] === undefined) marks['最初の顔の処理'] = `${s.faceMs?.toFixed(0)} ms`;
      mark('最初の顔', s.face);
      mark('顔を発見', s.found);
      mark('最初の体', s.body);
      mark('失敗', s.engine === 'failed');
      if ((s.found && s.body) || s.engine === 'failed') break;
      await sleep(50);
    }
    if (!marks['最初の顔']) failures++;
    console.log(`${n + 1}: ${Object.entries(marks).map(([k, v]) => `${k} ${v}`).join(' / ')} / PC の負荷 ${loadavg()[0].toFixed(1)}${log.length > 0 ? `\n   ${log.slice(0, 8).join('\n   ')}` : ''}`);
  } finally {
    await browser.close();
  }
}
server.close();
console.log(`${name}: ${count} 回中 ${failures} 回失敗`);
