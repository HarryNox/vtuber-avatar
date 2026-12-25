// tools/synth.mjs の結果から、頭の角度の追従（倍率・遅れ・誤差）と、止まっているときの揺れを計算する。
// 使い方: node tools/measure.mjs <synth の出力.json>...
import { readFileSync } from 'node:fs';
import { createServer } from 'vite';

const server = await createServer({ server: { middlewareMode: true }, logLevel: 'warn', appType: 'custom' });
const { FaceSolver } = await server.ssrLoadModule('/src/tracking/faceSolver.ts');
const { observeFace } = await server.ssrLoadModule('/src/tracking/faceObservation.ts');
const { defaultSettings } = await server.ssrLoadModule('/src/app/settings.ts');

const RENDER = 2;
const STILL = (rows) => rows.findLastIndex((r) => r.part === 'still') + 1;
const mean = (v) => v.reduce((a, b) => a + b, 0) / v.length;
const std = (v) => Math.sqrt(mean(v.map((x) => (x - mean(v)) ** 2)));
const shake = (v) => mean(v.slice(2).map((x, i) => Math.abs(x - 2 * v[i + 1] + v[i])));

/** 60 fps の出力と真値を比べ、いちばん合う遅れと倍率を求める。 */
function fit(output, truth) {
  let best = { error: Infinity };
  for (let lag = 0; lag <= 24; lag += 0.25) {
    const at = (i) => {
      const x = i - lag, k = Math.floor(x);
      return truth[k] + (truth[k + 1] - truth[k]) * (x - k);
    };
    const y = output.slice(30), x = y.map((_, i) => at(i + 30));
    const mx = mean(x), my = mean(y);
    const gain = mean(x.map((v, i) => (v - mx) * (y[i] - my))) / mean(x.map((v) => (v - mx) ** 2));
    const error = Math.sqrt(mean(x.map((v, i) => (y[i] - my - gain * (v - mx)) ** 2)));
    if (error < best.error) best = { error, gain, lag: (lag * 1000) / 60, bias: my - mx * gain };
  }
  return { ...best, rmse: Math.sqrt(mean(output.slice(30).map((v, i) => (v - truth[i + 30]) ** 2))) };
}

for (const file of process.argv.slice(2)) {
  const rows = JSON.parse(readFileSync(file, 'utf8'));
  const observed = rows.map((r) => observeFace({ ...r.face, landmarks: Float32Array.from(r.face.landmarks), matrix: Float32Array.from(r.face.matrix), blend: Float32Array.from(r.face.blend) }));
  if (!observed.slice(0, STILL(rows)).some((o) => o.found)) {
    console.log(`${file}: 顔が見つかりません`);
    continue;
  }
  const settings = defaultSettings();
  // 静止している間の角度を正面として登録する（アプリのキャリブレーションと同じ）。
  const c = settings.calibration, still = observed.slice(0, STILL(rows)).filter((o) => o.found);
  for (const k of ['yaw', 'pitch', 'roll', 'faceX', 'faceScale']) c[k] = still.map((o) => o[k]).sort((a, b) => a - b)[still.length >> 1];
  // 固定の強さの平滑化（One Euro の速さへの適応と、信頼度の重みを使わない場合）を比べる相手にする。
  const run = (adaptive) => {
    const solver = new FaceSolver(settings.calibration);
    if (!adaptive) for (const k of ['yaw', 'pitch', 'roll']) Object.defineProperty(solver[k], 'beta', { get: () => 0, set() {} });
    return rows.flatMap((_, i) => {
      solver.observe(adaptive ? observed[i] : { ...observed[i], quality: 1 }, settings);
      return Array.from({ length: RENDER }, () => {
        const p = solver.update(settings, 1 / 30 / RENDER);
        return { yaw: p.headYaw, pitch: p.headPitch, roll: p.headRoll };
      });
    });
  };
  // 描画は認識の 2 倍の速さ。真値は、描画の時刻に合わせて補間する。
  const truth = rows.flatMap((r, i) => {
    const n = rows[i + 1]?.truth ?? r.truth;
    return [r.truth, { yaw: (r.truth.yaw + n.yaw) / 2, pitch: (r.truth.pitch + n.pitch) / 2, roll: (r.truth.roll + n.roll) / 2 }];
  });
  const series = { '生の値': observed.flatMap((o) => Array(RENDER).fill({ yaw: o.yaw - c.yaw, pitch: o.pitch - c.pitch, roll: o.roll - c.roll })), '固定の平滑化': run(false), 'アバター': run(true) };
  console.log(`\n${file}（顔の検出 ${rows.filter((r) => r.face.found).length}/${rows.length}）`);
  for (const [name, v] of Object.entries(series)) {
    console.log(`  ${name}`);
    const calm = v.slice(rows.length > 600 ? 120 : 30, rows.findLastIndex((r) => r.part === 'still') * RENDER).filter((_, i) => i % RENDER === 0);
    console.log(`    静止: ${['yaw', 'pitch', 'roll'].map((k) => `${k} 標準偏差 ${std(calm.map((x) => x[k])).toFixed(3)}° 細かい揺れ ${shake(calm.map((x) => x[k])).toFixed(3)}°`).join(' / ')}`);
    for (const [part, axis] of [['yaw', 'yaw'], ['pitch', 'pitch'], ['roll', 'roll'], ['fast', 'yaw']].filter(([part]) => rows.some((r) => r.part === part))) {
      const from = rows.findIndex((r) => r.part === part) * RENDER, to = (rows.findLastIndex((r) => r.part === part) + 1) * RENDER;
      const r = fit(v.slice(from, to).map((x) => x[axis]), truth.slice(from, to).map((x) => x[axis]));
      console.log(`    ${part.padEnd(5)}: 倍率 ${r.gain.toFixed(2)} 遅れ ${r.lag.toFixed(0)} ms 遅れを除いた誤差 ${r.error.toFixed(2)}° 真値との差 ${r.rmse.toFixed(2)}°`);
    }
  }
  // 真横を向いて見失うときと戻るときに、頭が急に跳ばないか。
  const side = rows.findIndex((r) => r.part === 'turn');
  if (side >= 0) {
    const out = series['アバター'].slice(side * RENDER).map((x) => x.yaw), part = rows.slice(side);
    const speed = Math.max(...out.slice(1).map((x, i) => Math.abs(x - out[i]) * 30 * RENDER));
    const seen = part.filter((r) => r.face.found).map((r) => Math.abs(r.truth.yaw));
    console.log(`  真横まで: 検出 ${seen.length}/${part.length} 検出できた最大の角度 ${Math.max(...seen).toFixed(0)}° アバターの最大の角度 ${Math.max(...out.map(Math.abs)).toFixed(0)}° 最大の速さ ${speed.toFixed(0)}°/秒（真値は ${(85 * 2 * Math.PI * 0.25).toFixed(0)}°/秒）`);
  }
}
await server.close();
