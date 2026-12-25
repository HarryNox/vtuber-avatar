import { describe, expect, it } from 'vitest';
import { Governor } from '../src/app/governor';
import { decodeSettings, defaultSettings, encodeSettings, sanitize } from '../src/app/settings';
import { VrmError, inspectGlb } from '../src/avatar/loadVrm';
import { classifyMediaError } from '../src/tracking/camera';
import { estimateNoise } from '../src/tracking/imagePrep';
import { gaussian } from './helpers';

describe('設定', () => {
  it('壊れた値や範囲の外の値を直す', () => {
    const s = sanitize({ headYawGain: 99, mirror: 'yes', background: 'rainbow', backgroundColor: 'url(x)', eyeCloseEase: NaN, armGain: 1.2, calibration: { valid: true } });
    const d = defaultSettings();
    expect(s.headYawGain).toBe(2);
    expect(s.mirror).toBe(d.mirror);
    expect(s.background).toBe(d.background);
    expect(s.backgroundColor).toBe(d.backgroundColor);
    expect(s.eyeCloseEase).toBe(d.eyeCloseEase);
    expect(s.armGain).toBe(1.2);
    expect(s.calibration.valid).toBe(false);
    expect(sanitize(null)).toEqual(d);
    expect(sanitize([1, 2])).toEqual(d);
  });

  it('保存と読み込みで同じ値になる', () => {
    const s = defaultSettings();
    s.calibration.valid = true;
    s.calibration.yaw = 4.2;
    s.lipSyncMode = 'mic';
    expect(sanitize(JSON.parse(JSON.stringify(s)))).toEqual(s);
  });

  it('URL には変えた項目だけを載せ、機器の ID は載せない', () => {
    const s = defaultSettings();
    s.viewDistance = 2.5;
    s.cameraId = 'secret';
    const text = decodeURIComponent(encodeSettings(s));
    expect(JSON.parse(text)).toEqual({ viewDistance: 2.5 });
    expect(decodeSettings(text).viewDistance).toBe(2.5);
    expect(decodeSettings('{壊れた')).toEqual(defaultSettings());
  });
});

describe('負荷の調整', () => {
  const good = { renderFps: 60, targetFps: 60, faceFps: 30, cameraFps: 30 };

  it('重い状態が続くと段階を下げ、一瞬の重さでは下げない', () => {
    const g = new Governor(0);
    expect(g.sample('auto', { ...good, renderFps: 20 })).toBe(false);
    g.sample('auto', good);
    expect(g.sample('auto', { ...good, renderFps: 20 })).toBe(false);
    expect(g.sample('auto', { ...good, renderFps: 20 })).toBe(true);
    expect(g.level).toBe(1);
  });

  it('余裕が続くと戻すが、すぐ重くなる端末では行き来しない', () => {
    const g = new Governor(0);
    let changes = 0;
    // 段階 0 では重く、段階 1 なら余裕がある端末。
    for (let i = 0; i < 600; i++) if (g.sample('auto', g.level === 0 ? { ...good, renderFps: 25 } : good)) changes++;
    expect(changes).toBeLessThan(18);
    expect(g.level).toBeLessThanOrEqual(1);
  });

  it('カメラ自体が遅いときは、端末のせいにしない', () => {
    const g = new Governor(0);
    for (let i = 0; i < 20; i++) g.sample('auto', { ...good, faceFps: 14.5, cameraFps: 15 });
    expect(g.level).toBe(0);
  });

  it('段階を下げても認識が速くならないときは、画質を元に戻す', () => {
    const g = new Governor(0);
    const levels = Array.from({ length: 60 }, () => {
      g.sample('auto', { ...good, faceFps: 15 });
      return g.level;
    });
    expect(Math.max(...levels)).toBe(1);
    expect(levels.filter((l) => l === 0).length).toBeGreaterThan(50);
  });

  it('下げて認識が速くなれば、その段階を続ける', () => {
    const g = new Governor(0);
    for (let i = 0; i < 9; i++) g.sample('auto', { ...good, faceFps: g.level === 0 ? 14 : 26 });
    expect(g.level).toBe(1);
  });

  it('手動の画質では自動で変わらない', () => {
    const g = new Governor(0);
    g.setQuality('high');
    for (let i = 0; i < 20; i++) g.sample('high', { ...good, renderFps: 5 });
    expect(g.level).toBe(0);
  });
});

describe('ファイルとエラー', () => {
  const glb = (json: string, length = json.length): ArrayBuffer => {
    const bytes = new Uint8Array(20 + json.length), v = new DataView(bytes.buffer);
    v.setUint32(0, 0x46546c67, true);
    v.setUint32(4, 2, true);
    v.setUint32(8, bytes.length, true);
    v.setUint32(12, length, true);
    v.setUint32(16, 0x4e4f534a, true);
    bytes.set(new TextEncoder().encode(json), 20);
    return bytes.buffer;
  };
  const problem = (data: ArrayBuffer): string => {
    try {
      return inspectGlb(data);
    } catch (e) {
      return e instanceof VrmError ? e.problem : 'other';
    }
  };

  it('VRM の版を見分け、違うファイルを断る', () => {
    expect(problem(glb('{"extensions":{"VRM":{}}}'))).toBe('vrm0');
    expect(problem(glb('{"extensions":{"VRMC_vrm":{}}}'))).toBe('vrm1');
    expect(problem(glb('{"asset":{}}'))).toBe('notVrm');
    expect(problem(glb('null'))).toBe('notVrm');
    expect(problem(new ArrayBuffer(4))).toBe('notVrm');
    expect(problem(new TextEncoder().encode('ただのテキストです。VRM ではありません。').buffer as ArrayBuffer)).toBe('notVrm');
    expect(problem(glb('{"extensions":', 14))).toBe('broken');
    expect(problem(glb('{}', 9999))).toBe('broken');
  });

  it('カメラのエラーを、案内できる種類に分ける', () => {
    expect(classifyMediaError(new DOMException('', 'NotAllowedError'))).toBe('denied');
    expect(classifyMediaError(new DOMException('', 'NotFoundError'))).toBe('missing');
    expect(classifyMediaError(new DOMException('', 'NotReadableError'))).toBe('busy');
    expect(classifyMediaError(new TypeError('x'))).toBe('insecure');
    expect(classifyMediaError('?')).toBe('unknown');
  });

  it('画素のノイズの大きさを、模様に影響されずに見積もる', () => {
    const size = 64, noise = gaussian(5);
    const image = Float32Array.from({ length: size * size }, (_, i) => 100 + (i % size) * 0.8 + noise() * 6);
    expect(estimateNoise(image, size)).toBeGreaterThan(5);
    expect(estimateNoise(image, size)).toBeLessThan(7);
  });
});
