import { describe, expect, it } from 'vitest';
import { defaultSettings } from '../src/app/settings';
import { LipSync } from '../src/audio/lipSync';
import { VowelAnalyzer, inputLength } from '../src/audio/vowelAnalyzer';
import { gaussian } from './helpers';

const FORMANTS: Record<string, number[]> = {
  a: [800, 1300, 2700], i: [310, 2350, 3100], u: [350, 1400, 2500], e: [490, 2050, 2750], o: [500, 900, 2700],
};

/** 声帯のパルス列を、共鳴の 3 つのフィルタに通した合成音声。 */
function synthesize(formants: number[], rate: number, seconds: number, pitch = 180): Float32Array {
  const n = Math.round(rate * seconds), noise = gaussian(9);
  let x = Float64Array.from({ length: n }, (_, i) => (i % Math.round(rate / pitch) === 0 ? 1 : 0) + noise() * 0.002);
  for (const [k, f] of formants.entries()) {
    const bw = [80, 100, 140][k]!, r = Math.exp((-Math.PI * bw) / rate), c = 2 * r * Math.cos((2 * Math.PI * f) / rate);
    const y = new Float64Array(n);
    for (let i = 0; i < n; i++) y[i] = x[i]! + c * (y[i - 1] ?? 0) - r * r * (y[i - 2] ?? 0);
    x = y;
  }
  const peak = x.reduce((m, v) => Math.max(m, Math.abs(v)), 0);
  return Float32Array.from(x, (v) => (v / peak) * 0.4);
}

function analyze(sound: Float32Array, rate: number, a = new VowelAnalyzer()): VowelAnalyzer {
  const length = inputLength(rate), hop = Math.round(rate / 60);
  const quiet = new Float32Array(length);
  for (let i = 0; i < 30; i++) a.analyze(quiet, rate, 1 / 60);
  for (let end = length; end <= sound.length; end += hop) a.analyze(sound.subarray(end - length, end), rate, 1 / 60);
  return a;
}

describe('母音の判定', () => {
  for (const rate of [48000, 44100, 16000])
    it(`合成した「あいうえお」を聞き分ける（${rate} Hz）`, () => {
      const heard = Object.values(FORMANTS).map((f) => {
        const p = Array.from(analyze(synthesize(f, rate, 0.6), rate).probabilities);
        return p.indexOf(Math.max(...p));
      });
      expect(heard).toEqual([0, 1, 2, 3, 4]);
    });

  it('無音では音量が 0 のまま', () => {
    expect(analyze(new Float32Array(48000), 48000).level).toBe(0);
  });

  it('一定の環境音には慣れて、口を動かさない', () => {
    const noise = gaussian(11), a = new VowelAnalyzer(), length = inputLength(48000);
    for (let i = 0; i < 60 * 25; i++) a.analyze(Float32Array.from({ length }, () => noise() * 0.004), 48000, 1 / 60);
    expect(a.level).toBeLessThan(0.05);
  }, 20000);
});

describe('口の形の合成', () => {
  const run = (l: LipSync, mode: 'both' | 'camera' | 'mic', mic: boolean, open: number, wide: number): number[] => {
    const s = defaultSettings();
    s.lipSyncMode = mode;
    for (let i = 0; i < 60; i++) l.mix(s, mic, open, wide, 1 / 60);
    return Array.from(l.weights);
  };

  it('カメラだけでも、開き方と横幅で形が変わる', () => {
    expect(run(new LipSync(), 'camera', false, 0.9, 0)[0]).toBeGreaterThan(0.8);
    const round = run(new LipSync(), 'camera', false, 0.8, -1);
    expect(round[4]).toBeGreaterThan(round[0]!);
  });

  it('マイクが使えないときは、両方の設定でもカメラで十分に動く', () => {
    expect(run(new LipSync(), 'both', false, 0.9, 0)[0]).toBeGreaterThan(0.8);
  });

  it('マイクのみの設定では、カメラの口を無視する', () => {
    expect(Math.max(...run(new LipSync(), 'mic', true, 1, 0))).toBeLessThan(0.01);
  });
});
