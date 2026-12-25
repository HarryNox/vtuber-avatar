// まっさらな状態での起動を繰り返し、認識の準備と最初の結果までの時間、失敗したときの記録を残す。
// 使い方: node tools/boot.mjs <素材フォルダ> <dist か URL> [--count 5] [--wait 開始を押すまでの秒数] [--delay 最初の認識を遅らせる秒数]
//   [--browser chrome|firefox|webkit] [--executable ブラウザの実行ファイル]
// GPU のシェーダーの保存が無い状態は、アプリ ID を変えたブラウザのコピーで作れる（macOS はアプリごとに保存する）。
import { readFileSync } from 'node:fs';
import { loadavg } from 'node:os';
import { join } from 'node:path';
import { parseArgs } from 'node:util';
import { firefox, webkit } from 'playwright-core';
import { canvasCamera, launch, serve, sleep } from './browser.mjs';

const { positionals: [materials, target], values: { count, wait, delay, browser: name, executable: executablePath } } = parseArgs({ allowPositionals: true, options: {
  count: { type: 'string', default: '5' }, wait: { type: 'string', default: '0' }, delay: { type: 'string', default: '0' },
  browser: { type: 'string', default: 'chrome' }, executable: { type: 'string' },
} });
const server = target.startsWith('http') ? { url: target, close: () => undefined } : await serve(target);
let failures = 0;
for (let n = 0; n < Number(count); n++) {
  const browser = name === 'chrome' ? await launch({ video: join(materials, 'person.mjpeg'), executablePath }) : await { firefox, webkit }[name].launch({ headless: true, executablePath });
  try {
    const context = await browser.newContext({ locale: 'ja-JP' });
    if (name === 'chrome') await context.grantPermissions(['camera', 'microphone'], { origin: new URL(server.url).origin });
    else await context.addInitScript(canvasCamera, `data:image/jpeg;base64,${readFileSync(join(materials, 'person.jpg')).toString('base64')}`);
    const page = await context.newPage();
    const log = [];
    let start = Date.now();
    const at = () => ((Date.now() - start) / 1000).toFixed(1);
    page.on('worker', (w) => w.on('close', () => log.push(`${at()} ワーカー終了`)));
    page.on('pageerror', (e) => log.push(`${at()} 例外 ${e.message}`));
    page.on('console', (m) => {
      if ((['error', 'warning'].includes(m.type()) || /context/i.test(m.text())) && !/^(INFO|W\d{4}|I\d{4}|WebGL: non-portable|\[JavaScript Warning: "WebGL)/.test(m.text())) log.push(`${at()} ${m.text().slice(0, 300)}`);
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
    await page.waitForSelector('button.big');
    await sleep(Number(wait) * 1000);
    // 描画の止まり（コマの間隔）も記録する。
    await page.evaluate(() => {
      const gaps = (window.gaps = []);
      let last = performance.now();
      const frame = (now) => {
        gaps.push(now - last);
        last = now;
        window.requestAnimationFrame(frame);
      };
      window.requestAnimationFrame(frame);
    });
    start = Date.now();
    await page.click('button.big');
    const marks = {}, rates = [], renders = [];
    const mark = (k, ok) => {
      if (ok) marks[k] ??= at();
    };
    for (const from = Date.now(); Date.now() - from < 60_000 + Number(delay) * 1000;) {
      const s = await page.evaluate(() => {
        const { app } = window.vtuber;
        return { engine: app.engineState, found: app.lastFace?.found === true, body: app.lastBody?.poseFound === true, cpu: app.onCpu === true, camera: app.camera.active,
          final: app.bodyModel !== null, fps: app.faceRate.fps, render: app.renderRate.fps };
      });
      mark('カメラ', s.camera);
      mark('最初の顔', s.found);
      mark('最初の体', s.body);
      mark('失敗', s.engine === 'failed');
      if (s.cpu && s.found) rates.push(s.fps);
      if (s.camera && s.render > 0) renders.push(s.render);
      if ((s.found && s.body && s.final && !s.cpu) || s.engine === 'failed') {
        mark('GPU だけになる', s.engine !== 'failed');
        break;
      }
      await sleep(50);
    }
    if (!marks['最初の顔']) {
      const state = await page.evaluate(() => {
        const { app } = window.vtuber, host = (h) => h && { busy: h.busy, onWorker: h.onWorker, failure: h.failure, errors: h.errors, waited: h.patience?.waited };
        return { engine: app.engineState, preparing: app.preparing, bridging: app.bridging, onCpu: app.onCpu, face: host(app.faceHost), body: host(app.bodyHost), bodyLoading: app.bodyLoading,
          found: app.lastFace?.found, brightness: app.lastFace?.brightness, faceMs: app.lastFace?.processMs, cameraFps: app.camera.fps, video: [app.camera.video.videoWidth, app.camera.video.currentTime], contextLost: app.stage.contextLost, hidden: document.hidden };
      });
      log.push(`状態 ${JSON.stringify(state)}`);
    }
    const yaws = [];
    for (let i = 0; i < 15 && marks['最初の顔']; i++) {
      yaws.push(await page.evaluate(() => window.vtuber.app.face.last?.pitch ?? 0));
      await sleep(100);
    }
    if (yaws.length > 0) marks['そのあと 1.5 秒で違うコマ'] = `${new Set(yaws).size}/15`;
    const gaps = await page.evaluate(() => window.gaps);
    marks['描画の最長の止まり'] = `${Math.max(...gaps).toFixed(0)} ms`;
    if (renders.length > 20) marks['準備中の描画'] = `${renders.sort((a, b) => a - b)[renders.length >> 1].toFixed(0)} fps`;
    if (rates.length > 20) marks['CPU の間の顔'] = `${rates.sort((a, b) => a - b)[rates.length >> 1].toFixed(0)} fps`;
    if (!marks['最初の顔']) failures++;
    console.log(`${n + 1}: ${Object.entries(marks).map(([k, v]) => `${k} ${v}`).join(' / ')} / PC の負荷 ${loadavg()[0].toFixed(1)}${log.length > 0 ? `\n   ${log.slice(0, 8).join('\n   ')}` : ''}`);
  } finally {
    await browser.close();
  }
}
server.close();
console.log(`${name}: ${count} 回中 ${failures} 回失敗`);
