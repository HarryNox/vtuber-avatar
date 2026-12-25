// ブラウザでの通しの動作確認。
// 使い方: node tools/e2e.mjs <素材フォルダ> <出力フォルダ> [URL（省略時は dist）] [確認の名前,...]
// 素材: person.mjpeg（顔・上半身・手が映った動画）, voice.wav, vrm0.vrm, vrm1.vrm, private.vrm（任意）, dark.mjpeg / edge.mjpeg / gone.mjpeg（任意）
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { loadavg } from 'node:os';
import { join, resolve } from 'node:path';
import { launch, open, serve, sleep, until } from './browser.mjs';

const [materials, output, target = 'dist', only = ''] = process.argv.slice(2);
if (!materials || !output) throw new Error('素材と出力のフォルダを指定してください');
mkdirSync(output, { recursive: true });
const asset = (n) => resolve(materials, n);
const shot = (page, name, o = {}) => page.screenshot({ path: join(output, `${name}.png`), ...o });
const server = target.startsWith('http') ? { url: target, close: () => undefined } : await serve(target);
const results = [];
const check = (name, ok, detail = '') => {
  results.push({ name, ok, detail });
  console.log(`${ok ? '合格' : '不合格'}  ${name}  ${detail}`);
};
const range = (v) => Math.max(...v) - Math.min(...v);
const f = (v, n = 1) => Number(v).toFixed(n);
const START = 'button.big';
const ready = async (p) => {
  let s;
  try {
    return await until('カメラと認識の開始', async () => {
      s = await p.read();
      return s.engine === 'ready' && s.tracking && s.avatar && s;
    });
  } catch (e) {
    await shot(p.page, 'failed');
    throw new Error(`${e.message} ${JSON.stringify({ engine: s.engine, tracking: s.tracking, camera: s.camera, fps: s.fps, ms: s.ms, level: s.level, errors: p.errors })}`, { cause: e });
  }
};
const loaded = (p) => until('アバターの読み込み', async () => {
  const s = await p.read();
  return !s.avatarLoad.busy && (s.avatar || s.avatarLoad.problem) && s;
});
const noTrouble = (name, p) => check(`${name}: エラーと外部への通信が無い`, p.errors.length === 0 && p.external.length === 0, [...p.errors, ...p.external].slice(0, 4).join(' | '));

const TESTS = {
  /** 顔・上半身・手を認識してアバターが動く。声で口が動く。 */
  async track(browser) {
    const p = await open(browser, server.url);
    await loaded(p);
    await shot(p.page, 'pc-start');
    await p.page.click(START);
    await ready(p);
    const samples = [];
    for (let i = 0; i < 120; i++) {
      samples.push(await p.read());
      if (i === 60) await shot(p.page, 'pc-tracking');
      await sleep(100);
    }
    const col = (g) => samples.map(g);
    const found = col((s) => s.tracking).filter(Boolean).length / samples.length;
    check('顔を追跡している', found > 0.9, `${f(found * 100)}%`);
    check('頭が動く', range(col((s) => s.head.yaw)) + range(col((s) => s.head.pitch)) > 4,
      `yaw 幅 ${f(range(col((s) => s.head.yaw)))}° pitch 幅 ${f(range(col((s) => s.head.pitch)))}°`);
    check('まばたきする', Math.max(...col((s) => s.pose.blinkLeft)) > 0.8, `最大 ${f(Math.max(...col((s) => s.pose.blinkLeft)), 2)}`);
    const w = Math.max(...col((s) => Math.max(s.left.weight, s.right.weight)));
    const wrist = Math.max(...['left', 'right'].map((k) => [0, 1].reduce((a, i) => a + range(col((s) => s[k].avatarWrist[i])), 0)));
    check('腕が動く', w > 0.9 && wrist > 0.1, `重み ${f(w, 2)} 手首の移動 腕の長さの ${f(wrist, 2)} 倍`);
    const curl = Math.max(...['left', 'right'].map((k) => Math.max(...[3, 6, 9].map((i) => range(col((s) => s[k].curl[i]))))));
    check('指が動く', Math.max(...col((s) => Math.max(s.left.finger, s.right.finger))) > 0.9 && curl > 15, `曲げの幅 ${f(curl)}°`);
    check('上半身が動く', Math.max(...col((s) => s.torso.weight)) > 0.9, `傾きの幅 ${f(range(col((s) => s.torso.roll)))}°`);
    check('腕が体と頭にめり込まない', Math.min(...col((s) => s.clearance ?? 1)) >= 0, `最小の余裕 ${f(Math.min(...col((s) => s.clearance ?? 1)) * 100)} cm`);
    check('腕の関節が急に跳ばない', Math.max(...col((s) => s.armSpeed ?? 0)) < 1000, `最大 ${f(Math.max(...col((s) => s.armSpeed ?? 0)), 0)}°/秒`);
    check('声で口が動く', samples.at(-1).mic.active && Math.max(...col((s) => s.mic.level)) > 0.3 && Math.max(...col((s) => Math.max(...s.mouth))) > 0.3,
      `音量 最大 ${f(Math.max(...col((s) => s.mic.level)), 2)} 口 最大 ${f(Math.max(...col((s) => Math.max(...s.mouth))), 2)}`);
    check('正面を自動で登録する', samples.at(-1).calibrated);
    const mean = (g) => col(g).reduce((a, b) => a + b, 0) / samples.length;
    console.log(`      描画 ${f(mean((s) => s.fps.render))} 顔 ${f(mean((s) => s.fps.face))} 体と手 ${f(mean((s) => s.fps.body))} カメラ ${f(mean((s) => s.camera.fps))} fps / 段階 ${samples.map((s) => s.level).join('').replace(/(.)\1+/g, '$1')}`);
    for (const tab of ['tabAvatar', 'tabTracking', 'tabBody', 'tabMouth', 'tabLook', 'tabOther']) {
      if (tab === 'tabAvatar') await p.page.click('[data-id=settings]');
      await p.page.click(`#${tab}`);
      await sleep(400);
      await shot(p.page, `pc-${tab}`);
    }
    noTrouble('追跡', p);
    await p.context.close();
  },

  /** 透過の背景では、アバターの無い所のアルファが 0 になる。 */
  async transparent(browser) {
    const p = await open(browser, server.url, { query: '?obs=1&debug=1' });
    await ready(p);
    await sleep(1500);
    await shot(p.page, 'obs-transparent', { omitBackground: true });
    const png = (await p.page.screenshot({ omitBackground: true })).toString('base64');
    const a = await p.page.evaluate(async (png) => {
      const bytes = Uint8Array.from(atob(png), (c) => c.charCodeAt(0));
      const bmp = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
      const c = new OffscreenCanvas(bmp.width, bmp.height).getContext('2d');
      c.drawImage(bmp, 0, 0);
      const d = c.getImageData(0, 0, bmp.width, bmp.height).data;
      const at = (x, y) => d[(Math.floor(y * (bmp.height - 1)) * bmp.width + Math.floor(x * (bmp.width - 1))) * 4 + 3];
      let clear = 0, solid = 0;
      for (let i = 3; i < d.length; i += 4) {
        if (d[i] === 0) clear++;
        if (d[i] === 255) solid++;
      }
      return { corners: [at(0, 0), at(1, 0), at(0.02, 0.5), at(0.98, 0.5)], center: at(0.5, 0.6), clear: clear / (d.length / 4), solid: solid / (d.length / 4) };
    }, png);
    check('透過: 背景のアルファが 0', a.corners.every((v) => v === 0) && a.clear > 0.3 && a.center === 255,
      `四隅と両端 ${a.corners} 中央 ${a.center} / 透明 ${f(a.clear * 100)}% 不透明 ${f(a.solid * 100)}%`);
    noTrouble('透過', p);
    await p.context.close();
  },

  /** 顔と上半身が画面の形に合わせて収まる。拡大と移動ができ、開き直しても残り、元に戻せる。 */
  async frame(browser) {
    // アバターが映っている範囲（画面の高さと幅に対する割合）。描いた直後に読む。
    const bounds = (p) => p.page.evaluate(() => {
      const { app } = window.vtuber, source = app.stage.canvas;
      const c = new OffscreenCanvas(200, 400).getContext('2d', { willReadFrequently: true });
      app.stage.render(app.settings);
      c.drawImage(source, 0, 0, 200, 400);
      const d = c.getImageData(0, 0, 200, 400).data;
      let top = 1, bottom = 0, left = 1, right = 0;
      for (let y = 0; y < 400; y++)
        for (let x = 0; x < 200; x++)
          if (d[(y * 200 + x) * 4 + 3] > 128) {
            top = Math.min(top, y / 400);
            bottom = Math.max(bottom, (y + 1) / 400);
            left = Math.min(left, x / 200);
            right = Math.max(right, (x + 1) / 200);
          }
      return { top, bottom, left, right };
    });
    const text = (b) => `上 ${f(b.top * 100)}% 下 ${f(b.bottom * 100)}% 左 ${f(b.left * 100)}% 右 ${f(b.right * 100)}%`;
    for (const [name, width, height] of [['スマホ縦', 390, 844], ['スマホ横', 844, 390], ['タブレット縦', 820, 1180], ['PC', 1280, 800], ['PC の横に長い窓', 1720, 720]]) {
      const p = await open(browser, server.url, { viewport: { width, height } });
      await loaded(p);
      await p.page.click(START);
      await ready(p);
      await sleep(1000);
      const b = await bounds(p);
      check(`${name}（${width}×${height}）で顔と上半身が収まる`, b.top > 0.02 && b.top < 0.16 && b.bottom > 0.97, text(b));
      await shot(p.page, `frame-${width}x${height}`);
      await p.context.close();
    }

    const p = await open(browser, server.url, { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true });
    await loaded(p);
    await p.page.tap(START);
    await ready(p);
    const cdp = await p.context.newCDPSession(p.page);
    const touch = (type, points) => cdp.send('Input.dispatchTouchEvent', { type, touchPoints: points.map(([x, y], id) => ({ x, y, id })) });
    await touch('touchStart', [[150, 400], [240, 400]]);
    for (let i = 1; i <= 10; i++) await touch('touchMove', [[150 - 6 * i, 400], [240 + 6 * i, 400]]);
    await touch('touchEnd', []);
    const zoomed = (await p.read()).view;
    check('ピンチで拡大する', zoomed.zoom > 1.8 && zoomed.zoom < 2.8, `${f(zoomed.zoom, 2)} 倍`);
    await p.page.mouse.move(195, 400);
    await p.page.mouse.wheel(0, 300);
    await sleep(200);
    const wheeled = (await p.read()).view;
    check('ホイールで縮小する', wheeled.zoom < zoomed.zoom - 0.05, `${f(zoomed.zoom, 2)} → ${f(wheeled.zoom, 2)} 倍`);
    await p.page.mouse.down();
    await p.page.mouse.move(235, 460, { steps: 5 });
    await p.page.mouse.up();
    const moved = (await p.read()).view;
    check('ドラッグで動かす', moved.x < wheeled.x - 0.01 && moved.height > wheeled.height + 0.01, `左右 ${f(moved.x, 3)} 上下 ${f(moved.height, 3)} m`);
    await shot(p.page, 'frame-zoomed');
    await sleep(800);
    await p.page.reload();
    await loaded(p);
    const again = (await p.read()).view;
    check('開き直しても、大きさと位置が残る', Math.abs(again.zoom - moved.zoom) < 0.01 && Math.abs(again.x - moved.x) < 0.001, `${f(again.zoom, 2)} 倍`);
    await p.page.tap(START);
    await ready(p);
    await p.page.tap('[data-id=fit]');
    const reset = (await p.read()).view;
    check('ボタンで元に戻る', reset.zoom === 1 && reset.x === 0 && reset.height === 0 && (await p.page.locator('[data-id=fit]').count()) === 0);
    noTrouble('枠', p);
    await p.context.close();
  },

  /** スマホの縦画面。 */
  async phone(browser) {
    const p = await open(browser, server.url, { viewport: { width: 390, height: 844 }, deviceScaleFactor: 3, isMobile: true, hasTouch: true });
    await loaded(p);
    await shot(p.page, 'phone-start');
    await p.page.tap(START);
    await ready(p);
    await sleep(2500);
    await shot(p.page, 'phone-tracking');
    const overflow = [];
    const measure = async (name) => {
      const w = await p.page.evaluate(() => [...document.querySelectorAll('#app *')].filter((e) => {
        const r = e.getBoundingClientRect();
        return e.checkVisibility({ visibilityProperty: true }) && r.width > 1 && (r.left < -1 || r.right > innerWidth + 1) && !e.closest('.progress b');
      }).map((e) => e.className || e.tagName));
      if (w.length > 0) overflow.push(`${name}: ${w.slice(0, 3)}`);
    };
    await measure('追跡中');
    await p.page.tap('[data-id=settings]');
    for (const tab of ['tabAvatar', 'tabTracking', 'tabBody', 'tabMouth', 'tabLook', 'tabOther']) {
      await p.page.tap(`#${tab}`);
      await sleep(350);
      await measure(tab);
      if (tab !== 'tabBody' && tab !== 'tabMouth') await shot(p.page, `phone-${tab}`);
    }
    await p.page.tap('#tabOther');
    await p.page.getByRole('button', { name: 'English' }).tap();
    await sleep(300);
    await measure('英語');
    await shot(p.page, 'phone-english');
    check('スマホ幅で横にはみ出さない', overflow.length === 0, overflow.join(' / '));
    noTrouble('スマホ', p);
    await p.context.close();
  },

  /** カメラやマイクが使えないときの案内。 */
  async denied(browser) {
    const fail = (name, kind) => `navigator.mediaDevices.getUserMedia = ((o) => async (c) => { if (c.${kind}) throw new DOMException('', '${name}'); return o(c); })(navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices));`;
    for (const [name, option, word] of [
      ['拒否', { allow: [] }, '許可されていません'],
      ['無し', { init: fail('NotFoundError', 'video') }, 'カメラが見つかりません'],
      ['使用中', { init: fail('NotReadableError', 'video') }, 'ほかのアプリ'],
    ]) {
      const p = await open(browser, server.url, option);
      await loaded(p);
      await p.page.click(START);
      const text = await until('案内', () => p.page.locator('.card .problem').textContent({ timeout: 5000 }));
      check(`カメラ${name}の案内`, text.includes(word), text.slice(0, 40));
      await shot(p.page, `camera-${{ 拒否: 'denied', 無し: 'missing', 使用中: 'busy' }[name]}`);
      await p.context.close();
    }
    const p = await open(browser, server.url, { init: fail('NotAllowedError', 'audio') });
    // 案内は決まった時間で消えるので、出ていた文と時間を記録しておく。
    await p.page.evaluate(() => {
      const shown = (window.shown = {}), notice = document.querySelector('.notice');
      setInterval(() => {
        if (notice.matches('.visible')) shown[notice.textContent] = (shown[notice.textContent] ?? 0) + 0.1;
      }, 100);
    });
    await p.page.click(START);
    await until('マイクの案内', () => p.page.evaluate(() => Object.keys(window.shown).some((k) => k.includes('マイク'))), 20_000);
    await shot(p.page, 'mic-denied');
    await ready(p);
    await sleep(6500);
    const s = await p.read(), [text, seconds] = Object.entries(await p.page.evaluate(() => window.shown)).find(([k]) => k.includes('マイク'));
    check('マイク拒否の案内。カメラでは動く', s.mic.problem === 'denied' && seconds > 4 && s.tracking, `${f(seconds)} 秒表示: ${text.slice(0, 30)}`);
    await p.context.close();
  },

  /** VRM 0.x と 1.0、壊れたファイル、大きいファイル。 */
  async vrm(browser) {
    const p = await open(browser, server.url);
    await loaded(p);
    await p.page.click(START);
    await ready(p);
    const pick = async (file) => {
      await p.page.setInputFiles('input[type=file]', file);
      await sleep(200);
      return loaded(p);
    };
    for (const [file, version] of [['vrm0.vrm', '0'], ['vrm1.vrm', '1'], ['private.vrm', '1']]) {
      if (!existsSync(asset(file))) continue;
      const started = Date.now(), s = await pick(asset(file)), ms = Date.now() - started;
      await sleep(1500);
      const a = [];
      for (let i = 0; i < 40; i++) {
        a.push(await p.read());
        await sleep(100);
      }
      await shot(p.page, `vrm-${file.replace('.vrm', '')}`);
      const move = range(a.map((x) => x.head.yaw)) + range(a.map((x) => x.head.pitch));
      check(`${file}（VRM ${version}.x）が動く`, s.avatar?.version === version && !s.avatarLoad.problem && move > 1 && Math.max(...a.map((x) => x.left.weight)) > 0.5,
        `頭の動き ${f(move)}° 読み込み ${ms} ms`);
    }
    const before = (await p.read()).avatar.title;
    const bad = async (name, buffer, problem) => {
      const s = await pick({ name, mimeType: 'application/octet-stream', buffer });
      check(`不正なファイル（${name}）でエラーを出し、前のモデルのまま動く`, s.avatarLoad.problem === problem && s.avatar.title === before && s.tracking, s.avatarLoad.problem);
    };
    await bad('text.vrm', Buffer.from('これは VRM ではありません。'.repeat(20)), 'notVrm');
    await bad('empty.vrm', Buffer.alloc(0), 'notVrm');
    await shot(p.page, 'vrm-bad');
    const good = readFileSync(asset('vrm1.vrm'));
    await bad('cut.vrm', good.subarray(0, Math.floor(good.length / 2)), 'broken');
    noTrouble('VRM', { ...p, errors: p.errors.filter((e) => !e.includes('アバターを読み込めません')) });

    // 選んだモデルは、開き直しても残る。消すと最初のモデルに戻る。
    await pick(asset('vrm0.vrm'));
    await sleep(800);
    const title = (await p.read()).avatar.title;
    await p.page.reload();
    const again = await loaded(p);
    check('開き直しても前のモデルを読み込む', again.avatar.title === title, title);
    await p.context.close();

    // 50 MB を超えるファイル: 中身の最後に、使われないデータを足して大きくする。
    const chunk = 60 * 1024 * 1024, big = Buffer.alloc(good.length + 8 + chunk);
    good.copy(big);
    big.writeUInt32LE(chunk, good.length);
    big.writeUInt32LE(0x46464646, good.length + 4);
    big.writeUInt32LE(big.length, 8);
    const path = join(output, 'big.vrm');
    writeFileSync(path, big);
    const q = await open(browser, server.url);
    await loaded(q);
    await q.page.setInputFiles('input[type=file]', path);
    await sleep(300);
    const s = await loaded(q);
    check('50 MB を超える VRM', !s.avatarLoad.problem && s.avatar !== null, `${f(big.length / 1048576)} MB`);
    await q.context.close();
  },

  /** 認識の準備が一度失敗しても、自動でやり直して動く。 */
  async retry(browser) {
    // 開いた直後の準備から失敗させるため、通信の細工をしてから開く。
    const p = await open(browser, 'about:blank', { allow: [], query: '' });
    await p.context.grantPermissions(['camera', 'microphone'], { origin: new URL(server.url).origin });
    let failed = 0;
    await p.context.route(/face_landmarker|pose_landmarker/, (r) => (failed++ < 4 ? r.abort() : r.continue()));
    await p.page.goto(`${server.url}?debug=1`);
    await loaded(p);
    await p.page.click(START);
    const s = await ready(p);
    await until('体', async () => (await p.read()).bodyFound, 30_000);
    check('認識の準備に失敗しても、やり直して動く', failed > 4 && s.tracking, `失敗させた回数 ${Math.min(failed, 4)}`);
    await p.context.close();

    // 最初の認識に時間がかかっても（混んだ PC では GPU の準備に何十秒もかかる）、止まったと取り違えない。
    const q = await open(browser, 'about:blank', { allow: [], query: '' });
    await q.context.grantPermissions(['camera', 'microphone'], { origin: new URL(server.url).origin });
    await q.context.route(/worker-.*\.js/, async (r) => {
      const response = await r.fetch();
      const block = "let first=true;self.addEventListener('message',(e)=>{if(e.data.type==='frame'&&first){first=false;const t=Date.now();while(Date.now()-t<20000){}}});\n";
      await r.fulfill({ response, body: block + (await response.text()) });
    });
    await q.page.goto(`${server.url}?debug=1`);
    await q.page.click(START);
    await until('認識の準備', async () => (await q.read()).engine === 'ready');
    await sleep(1500);
    const waiting = await q.page.locator('.progress').isVisible();
    const t = await ready(q);
    check('最初の認識に 20 秒かかっても、待っていることを表示して、そのまま動き出す', t.tracking && waiting && !q.errors.some((e) => e.includes('止まりました')), q.errors.slice(0, 2).join(' | '));
    await q.context.close();
  },

  /** 開始を押す前に認識の準備を済ませる。済む前に押されたら、CPU でつないでから GPU に替える。 */
  async prepare(browser) {
    const p = await open(browser, server.url);
    await until('押す前の準備', async () => (await p.read()).prepared, 90_000);
    check('開始を押す前に、認識の準備が済む', !(await p.read()).camera.active && !(await p.page.locator('.progress').isVisible()));
    const started = Date.now();
    await p.page.click(START);
    await ready(p);
    check('準備が済んでいれば、開始してすぐ動く', Date.now() - started < 3000, `${Date.now() - started} ms`);
    noTrouble('先に準備', p);
    await p.context.close();

    // GPU の準備だけを 12 秒遅らせる。
    const q = await open(browser, 'about:blank', { allow: [], query: '' });
    await q.context.grantPermissions(['camera', 'microphone'], { origin: new URL(server.url).origin });
    await q.context.route(/worker-.*\.js/, async (r) => {
      const response = await r.fetch();
      const block = "self.addEventListener('message',(e)=>{if(e.data.type==='init'&&e.data.init.delegate==='GPU'){const t=Date.now();while(Date.now()-t<12000){}}});\n";
      await r.fulfill({ response, body: block + (await response.text()) });
    });
    await q.page.goto(`${server.url}?debug=1`);
    const from = Date.now();
    await q.page.click(START);
    const s = await until('CPU での認識', async () => {
      const v = await q.read();
      return v.tracking && v;
    });
    const seconds = (Date.now() - from) / 1000;
    check('準備が済む前に押しても、CPU で先に動き出す', s.onCpu && seconds < 8, `${f(seconds)} 秒`);
    await until('GPU への切り替え', async () => (await q.read()).prepared, 60_000);
    const lost = [];
    for (let i = 0; i < 20; i++) {
      lost.push((await q.read()).tracking);
      await sleep(100);
    }
    const after = await q.read();
    check('準備が済むと GPU に替わり、追跡は途切れない', !after.onCpu && after.bodyFound && lost.every(Boolean), `顔 ${f(after.fps.face)} 体と手 ${f(after.fps.body)} fps`);
    await q.context.close();
  },

  /** 新しいコマの通知が来なくなっても、追跡が続く。 */
  async frames(browser) {
    const p = await open(browser, server.url, { init: 'HTMLVideoElement.prototype.requestVideoFrameCallback = () => 0;' });
    await loaded(p);
    await p.page.click(START);
    await ready(p);
    await sleep(2500);
    const s = await p.read();
    check('コマの通知が来なくても追跡する', s.tracking && s.fps.face > 20, `カメラ ${f(s.camera.fps)} 顔 ${f(s.fps.face)} fps`);
    await p.context.close();

    // 1 回目に開いたカメラは、最初の数コマだけ届いて止まる。
    const q = await open(browser, server.url, { init: `(() => {
      const original = navigator.mediaDevices.getUserMedia.bind(navigator.mediaDevices);
      let calls = 0;
      window.cameraOpened = [];
      navigator.mediaDevices.getUserMedia = async (c) => {
        if (!c.video) return original(c);
        if (++calls > 1) {
          // 偽のカメラの ID では開けないので、既定のカメラでの開き直しまで含めて結果を残す。
          return original(c).then((v) => (window.cameraOpened.push('成功'), v), (e) => { window.cameraOpened.push(e.name); throw e; });
        }
        const canvas = Object.assign(document.createElement('canvas'), { width: 1280, height: 720 }), g = canvas.getContext('2d');
        let n = 0;
        const timer = setInterval(() => { g.fillRect(n, 0, 9, 9); if (++n > 10) clearInterval(timer); }, 33);
        return canvas.captureStream();
      };
    })();` });
    await loaded(q);
    await q.page.click(START);
    const t = await ready(q);
    const opened = await q.page.evaluate(() => window.cameraOpened);
    check('カメラの映像が止まっても、開き直して追跡する', t.tracking && opened.filter((v) => v === '成功').length === 1, `開き直し: ${opened.join(' → ')}`);
    await q.context.close();
  },

  /** 回線が遅いときに、進み具合を表示する。 */
  async slow(browser) {
    const p = await open(browser, 'about:blank', { allow: [], query: '' });
    await p.context.grantPermissions(['camera', 'microphone'], { origin: new URL(server.url).origin });
    const cdp = await p.context.newCDPSession(p.page);
    await cdp.send('Network.enable');
    await cdp.send('Network.emulateNetworkConditions', { offline: false, latency: 100, downloadThroughput: 1.5e6, uploadThroughput: 1e6 });
    await p.page.goto(`${server.url}?debug=1`);
    await p.page.click(START);
    await sleep(3000);
    const a = await p.page.locator('.progress').textContent();
    await shot(p.page, 'slow-loading');
    await sleep(3000);
    const b = await p.page.locator('.progress').textContent();
    check('遅い回線で進み具合が進む', /\d+%/.test(a) && a !== b, `${a.slice(0, 40)} → ${b.slice(0, 40)}`);
    await p.context.close();
  },

  /** 暗い・画面の端で切れる・途中で人がいなくなる映像。 */
  async conditions() {
    for (const [file, name] of [['dark.mjpeg', '暗い映像'], ['edge.mjpeg', '顔が端で切れる映像'], ['gone.mjpeg', '途中でいなくなる映像']]) {
      if (!existsSync(asset(file))) continue;
      const other = await launch({ video: asset(file), audio: asset('voice.wav') });
      try {
        const p = await open(other, server.url);
        await loaded(p);
        await p.page.click(START);
        await until('認識の開始', async () => (await p.read()).engine === 'ready');
        await until('顔', async () => (await p.read()).tracking, 20_000);
        const a = [];
        for (let i = 0; i < 100; i++) {
          a.push(await p.read());
          await sleep(100);
        }
        await shot(p.page, file.replace('.mjpeg', ''));
        const s = a.at(-1).stats, step = Math.max(...a.slice(1).map((x, i) => Math.abs(x.head.yaw - a[i].head.yaw)));
        const detail = `見失い ${f(s.lost * 100)}% 明るさ ${f(s.brightness, 0)} 補正 ${f(s.gain)} 倍 質 ${f(s.quality, 2)} 0.1 秒の最大の動き ${f(step)}°`;
        if (file === 'gone.mjpeg') {
          const away = a.filter((x) => x.lost > 1.5);
          check(`${name}: 正面へ戻り、また追跡する`, away.length > 0 && away.every((x) => Math.abs(x.pose.headYaw) < 2) && a.some((x) => x.tracking), detail);
        } else {
          check(`${name}でも追跡が続く`, s.lost < 0.1, detail);
        }
        noTrouble(name, p);
      } finally {
        await other.close();
      }
    }
  },

  /** 段階ごとの速さ。ほかの重い処理が動いていないときに測る。 */
  async speed(browser) {
    for (const [quality, cpu = ''] of [['high'], ['high', 'face'], ['high', 'body'], ['high', 'face,body'], ['low'], ['auto']]) {
      const p = await open(browser, server.url, { query: `?debug=1&cpu=${cpu}` });
      await loaded(p);
      await p.page.evaluate((q) => {
        const { app } = window.vtuber;
        app.settings.quality = q;
        app.governor.setQuality(q);
      }, quality);
      await p.page.click(START);
      await ready(p);
      await sleep(quality === 'auto' ? 8000 : 2500);
      const a = [];
      for (let i = 0; i < 6; i++) {
        a.push(await p.read());
        await sleep(1000);
      }
      const mean = (g) => a.reduce((n, s) => n + g(s), 0) / a.length;
      const face = mean((s) => s.fps.face), render = mean((s) => s.fps.render);
      const detail = `描画 ${f(render)} 顔 ${f(face)} 体と手 ${f(mean((s) => s.fps.body))} カメラ ${f(mean((s) => s.camera.fps))} fps / 処理 顔 ${f(mean((s) => s.ms.face))} 体と手 ${f(mean((s) => s.ms.body))} ms / 段階 ${a.at(-1).level} / PC の負荷 ${f(loadavg()[0])}`;
      if (quality === 'auto') check('自動の画質で、顔・体・手を動かしながら 30 fps 以上で描く', render >= 30, detail);
      else console.log(`      ${quality}${cpu && `（CPU: ${cpu}）`}: ${detail}`);
      await p.context.close();
    }
  },
};

const browser = await launch({ video: asset('person.mjpeg'), audio: asset('voice.wav') });
try {
  for (const [name, test] of Object.entries(TESTS)) {
    if (only && !only.split(',').includes(name)) continue;
    const started = Date.now();
    try {
      await test(browser);
    } catch (e) {
      check(name, false, e.message.split('\n')[0]);
    }
    console.log(`      （${name}: ${f((Date.now() - started) / 1000)} 秒）`);
  }
} finally {
  await browser.close();
  server.close();
}
const failed = results.filter((r) => !r.ok);
console.log(`\n${results.length} 件中 ${results.length - failed.length} 件合格`);
process.exitCode = failed.length > 0 ? 1 : 0;
