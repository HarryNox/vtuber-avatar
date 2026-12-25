// 動作確認で使う共通の処理: 配信時と同じヘッダーを付けたローカルサーバーと、偽のカメラ・マイクを付けた Chrome（画面には出さない）。
import { createReadStream, existsSync, readFileSync, statSync } from 'node:fs';
import { createServer } from 'node:http';
import { extname, join, normalize } from 'node:path';
import { chromium } from 'playwright-core';

const TYPES = { '.html': 'text/html; charset=utf-8', '.js': 'text/javascript', '.mjs': 'text/javascript', '.css': 'text/css', '.svg': 'image/svg+xml', '.wasm': 'application/wasm', '.txt': 'text/plain' };

/** dist を、_headers の「/*」の内容を付けて配信する。 */
export async function serve(dir) {
  const headers = {};
  let matched = false;
  for (const line of readFileSync(join(dir, '_headers'), 'utf8').split('\n')) {
    if (/^\S/.test(line)) matched = line.trim() === '/*';
    else if (matched && line.includes(':')) headers[line.slice(0, line.indexOf(':')).trim()] = line.slice(line.indexOf(':') + 1).trim();
  }
  const server = createServer((req, res) => {
    const path = normalize(decodeURIComponent(new URL(req.url, 'http://x').pathname));
    const file = join(dir, path.endsWith('/') ? `${path}index.html` : path);
    if (!existsSync(file) || !statSync(file).isFile()) {
      res.writeHead(404).end();
      return;
    }
    res.writeHead(200, { ...headers, 'Content-Type': TYPES[extname(file)] ?? 'application/octet-stream', 'Content-Length': statSync(file).size });
    createReadStream(file).pipe(res);
  });
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  return { url: `http://localhost:${server.address().port}/`, close: () => server.close() };
}

export function launch({ video, audio, args = [], executablePath } = {}) {
  return chromium.launch({
    ...(executablePath ? { executablePath } : { channel: 'chrome' }), headless: true,
    args: ['--use-angle=metal', '--enable-gpu', '--use-fake-device-for-media-stream', ...(video ? [`--use-file-for-fake-video-capture=${video}`] : []),
      ...(audio ? [`--use-file-for-fake-audio-capture=${audio}`] : []), '--autoplay-policy=no-user-gesture-required', ...args],
  });
}

/** ページを開き、エラーと、自サイト以外への通信を記録する。 */
export async function open(browser, url, { allow = ['camera', 'microphone'], query = '?debug=1', hash = '', init, ...options } = {}) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 800 }, locale: 'ja-JP', ...options });
  if (allow.length > 0) await context.grantPermissions(allow, { origin: new URL(url).origin });
  if (init) await context.addInitScript(init);
  const page = await context.newPage();
  const errors = [], external = [];
  page.on('pageerror', (e) => errors.push(e.message));
  page.on('console', (m) => {
    // MediaPipe は普通の経過も console.error に出すため、本当のエラーだけを残す。
    if (m.type() === 'error' && !/^(INFO|W\d{4}|I\d{4})/.test(m.text())) errors.push(m.text());
  });
  context.on('request', (r) => {
    if (!r.url().startsWith(new URL(url).origin) && !/^(blob|data):/.test(r.url())) external.push(r.url());
  });
  await page.goto(url + query + hash);
  return { context, page, errors, external, read: () => page.evaluate(() => window.vtuber.read()) };
}

export async function until(what, check, timeout = 60_000) {
  const start = Date.now();
  for (;;) {
    const v = await check();
    if (v) return v;
    if (Date.now() - start > timeout) throw new Error(`時間切れ: ${what}`);
    await new Promise((r) => setTimeout(r, 150));
  }
}

export const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

/** 偽のカメラが使えないブラウザのページの中で動かす。カメラの代わりに、画像を描いた canvas の映像を渡す。 */
export function canvasCamera(data) {
  const canvas = document.createElement('canvas');
  canvas.width = 1280;
  canvas.height = 720;
  const c = canvas.getContext('2d'), img = new Image();
  img.src = data;
  let t = 0;
  setInterval(() => {
    t += 0.05;
    c.drawImage(img, 20 * Math.sin(t), 0, 1280, 720);
  }, 33);
  const media = { getUserMedia: async (o) => {
    if (!o.video) throw new DOMException('', 'NotFoundError');
    return canvas.captureStream(30);
  }, enumerateDevices: async () => [], addEventListener: () => undefined };
  Object.defineProperty(navigator, 'mediaDevices', { value: media });
}
