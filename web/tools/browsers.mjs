// Chrome 以外のブラウザエンジンで、起動・モデルの読み込み・認識が動くかを確認する。
// 偽のカメラが使えないため、カメラの代わりに画像を描いた canvas の映像を渡す。
// 使い方: node tools/browsers.mjs <人物の画像> <出力フォルダ> <webkit|firefox> [URL]
import { mkdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { firefox, webkit } from 'playwright-core';
import { canvasCamera, serve, sleep, until } from './browser.mjs';

const [image, output, name, target = 'dist'] = process.argv.slice(2);
mkdirSync(output, { recursive: true });
const server = target.startsWith('http') ? { url: target, close: () => undefined } : await serve(target);
const browser = await { firefox, webkit }[name].launch({ headless: true });
try {
  const page = await browser.newPage({ viewport: { width: 1280, height: 800 }, locale: 'ja-JP' });
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  page.on('console', (m) => {
    if (['error', 'warning'].includes(m.type()) && !/^(INFO|W\d{4}|I\d{4}|WebGL: non-portable|\[JavaScript Warning: "WebGL)/.test(m.text())) errors.push(m.text().slice(0, 400));
  });
  await page.addInitScript(canvasCamera, `data:image/jpeg;base64,${readFileSync(image).toString('base64')}`);
  await page.goto(`${server.url}?debug=1`);
  const read = () => page.evaluate(() => window.vtuber.read());
  await until('アバター', async () => (await read()).avatar);
  await page.click('button.big');
  try {
    await until('認識', async () => (await read()).tracking, 90_000);
    await until('体', async () => (await read()).bodyFound, 90_000);
    await sleep(6000);
  } finally {
    const s = await read();
    await page.screenshot({ path: join(output, `${name}.png`) });
    const gl = await page.evaluate(() => {
      const c = document.createElement('canvas').getContext('webgl2'), e = c?.getExtension('WEBGL_debug_renderer_info');
      return c ? `${c.getParameter(e ? e.UNMASKED_RENDERER_WEBGL : c.RENDERER)}` : 'WebGL2 なし';
    });
    const workers = page.workers().length;
    console.log(`${name} ${browser.version()}: 追跡 ${s.tracking} 体 ${s.bodyFound} 認識 ${s.engine}（ワーカー ${workers}、${gl}、段階 ${s.level}） ${JSON.stringify(s.fps)} ${JSON.stringify(s.ms)} エラー: ${errors.slice(0, 5).join(' | ') || 'なし'}`);
  }
} finally {
  await browser.close();
  server.close();
}
