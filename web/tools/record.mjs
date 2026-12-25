// 動画を 1 フレームずつ認識にかけ、生の結果を JSON に保存する（計測用）。
// 使い方: node tools/record.mjs <動画> <出力.json> [最大フレーム数] [ffmpeg の映像フィルタ]
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { chromium } from 'playwright-core';
import { createServer } from 'vite';

const [video, out, limit = '600', filter = 'fps=30,scale=1280:-2'] = process.argv.slice(2);
if (!video || !out) throw new Error('動画と出力先を指定してください');
const dir = mkdtempSync(join(tmpdir(), 'vt-frames-'));
const server = await createServer({ server: { port: 0 }, logLevel: 'warn' });
let browser;
try {
  execFileSync('ffmpeg', ['-v', 'error', '-i', video, '-vf', filter, '-frames:v', limit, '-q:v', '2', join(dir, '%05d.jpg')]);
  const frames = readdirSync(dir).sort();
  await server.listen();
  const url = server.resolvedUrls.local[0];
  browser = await chromium.launch({ channel: 'chrome', headless: true, args: ['--use-angle=metal', '--enable-gpu'] });
  const page = await browser.newPage();
  page.on('pageerror', (e) => console.error('ページのエラー:', e.message));
  await page.route('**/frames/*', (r) => r.fulfill({ body: readFileSync(join(dir, r.request().url().split('/').pop())), contentType: 'image/jpeg' }));
  await page.route('**/blank', (r) => r.fulfill({ body: '<!doctype html><body></body>', contentType: 'text/html' }));
  await page.goto(`${url}blank`);
  const result = await page.evaluate(async ({ frames, base }) => {
    const { createEngine } = await import('/src/tracking/engine.ts');
    const { engineInit } = await import('/src/tracking/assets.ts');
    const face = await createEngine(await engineInit('face', 'full', base, false));
    const body = await createEngine(await engineInit('body', 'full', base, false));
    const plain = (o) => JSON.parse(JSON.stringify(o, (_, v) => (v instanceof Float32Array ? Array.from(v, (x) => Math.round(x * 1e6) / 1e6) : v)));
    const rows = [];
    for (let i = 0; i < frames.length; i++) {
      const img = new Image();
      img.src = `/frames/${frames[i]}`;
      await img.decode();
      const bmp = await window.createImageBitmap(img);
      const t = (i * 1000) / 30 + 1;
      const f = face.process(bmp, bmp.width, bmp.height, t, { gain: 0, pose: false, hands: false });
      const b = body.process(bmp, bmp.width, bmp.height, t, { gain: f.gain, pose: true, hands: true });
      bmp.close();
      rows.push(plain({ face: f, body: b }));
    }
    return rows;
  }, { frames, base: url });
  writeFileSync(out, JSON.stringify(result));
  const mean = (k) => (result.reduce((s, r) => s + r[k].processMs, 0) / result.length).toFixed(1);
  console.log(`${result.length} フレーム / 顔 ${result.filter((r) => r.face.found).length} / 体 ${result.filter((r) => r.body.poseFound).length}`
    + ` / 手 ${result.filter((r) => r.body.hands.length > 0).length} / 処理 顔 ${mean('face')} ms 体と手 ${mean('body')} ms`);
} finally {
  await browser?.close();
  await server.close();
  rmSync(dir, { recursive: true, force: true });
}
