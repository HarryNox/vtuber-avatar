// CG の人（実在の人ではない）を決めた角度だけ回して描画し、その映像を認識にかける。真の角度が分かるので、追従の正確さを測れる。
// 使い方: node tools/synth.mjs <MakeHuman の base.obj> <出力.json> [--noise 4] [--light 1] [--fov 縦の画角] [--distance 距離(10cm)] [--target 顔立ち.target] [--short]
// モデル: https://github.com/makehumancommunity/makehuman の makehuman/data/3dobjs/base.obj（CC0）。アニメ調のモデルは、顔として安定して認識されないため使えない。
import { readFileSync, writeFileSync } from 'node:fs';
import { parseArgs } from 'node:util';
import { chromium } from 'playwright-core';
import { createServer } from 'vite';

const { positionals: [model, out], values: o } = parseArgs({ allowPositionals: true, options: {
  noise: { type: 'string', default: '4' }, light: { type: 'string', default: '1' }, fov: { type: 'string', default: '63' },
  distance: { type: 'string', default: '7' }, target: { type: 'string' }, short: { type: 'boolean', default: false },
} });
if (!model || !out) throw new Error('モデルと出力先を指定してください');
const server = await createServer({ server: { port: 0 }, logLevel: 'warn' });
let browser;
try {
  await server.listen();
  const url = server.resolvedUrls.local[0];
  browser = await chromium.launch({ channel: 'chrome', headless: true, args: ['--use-angle=metal', '--enable-gpu'] });
  const page = await browser.newPage();
  page.on('pageerror', (e) => console.error('ページのエラー:', e.message));
  await page.route('**/model', (r) => r.fulfill({ body: readFileSync(model), contentType: 'application/octet-stream' }));
  await page.route('**/blank', (r) => r.fulfill({ body: '<!doctype html><body></body>', contentType: 'text/html' }));
  await page.goto(`${url}blank`);
  const result = await page.evaluate(async ({ base, noise, light, view }) => {
    const { createEngine } = await import('/src/tracking/engine.ts');
    const { engineInit } = await import('/src/tracking/assets.ts');
    const { load, render, sequence } = await import('/tools/synthScene.ts');
    const options = { gain: 0, pose: false, hands: false };
    const scene = await load('/model', view);
    const engine = await createEngine(await engineInit('face', 'full', base, false));
    const rows = [], shots = [];
    for (const step of sequence(view.short)) {
      const canvas = render(scene, step, noise, light);
      const face = engine.process(canvas, canvas.width, canvas.height, step.time, options);
      rows.push({ part: step.part, truth: { yaw: step.yaw, pitch: step.pitch, roll: step.roll }, face: JSON.parse(JSON.stringify(face, (_, v) => (v instanceof Float32Array ? Array.from(v) : v))) });
      if (rows.length % 40 === 0) shots.push(canvas.toDataURL('image/jpeg', 0.7));
    }
    return { rows, shots };
  }, { base: url, noise: Number(o.noise), light: Number(o.light),
    view: { fov: Number(o.fov), distance: Number(o.distance), target: o.target ? readFileSync(o.target, 'utf8') : '', short: o.short } });
  writeFileSync(out, JSON.stringify(result.rows));
  result.shots.forEach((s, i) => writeFileSync(out.replace(/\.json$/, `_${String(i).padStart(2, '0')}.jpg`), Buffer.from(s.split(',')[1], 'base64')));
  console.log(`${result.rows.length} フレーム / 顔 ${result.rows.filter((r) => r.face.found).length}`);
} finally {
  await browser?.close();
  await server.close();
}
