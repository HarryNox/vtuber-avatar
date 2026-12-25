import { describe, expect, it } from 'vitest';
import { SmoothDamp, deltaAngle, softClamp } from '../src/tracking/math';
import { OneEuroFilter } from '../src/tracking/oneEuro';
import { gaussian, std } from './helpers';

const dt = 1 / 30;

describe('OneEuroFilter', () => {
  it('最初の値をそのまま返す', () => {
    expect(new OneEuroFilter(1, 0).filter(5, dt)).toBe(5);
  });

  it('止まっているときのノイズを 1/3 以下にする', () => {
    const noise = gaussian(1), f = new OneEuroFilter(1, 0.02);
    const input: number[] = [], output: number[] = [];
    for (let i = 0; i < 600; i++) {
      const x = noise() * 0.5;
      input.push(x);
      output.push(f.filter(x, dt));
    }
    expect(std(output.slice(60))).toBeLessThan(std(input.slice(60)) / 3);
  });

  it('速い動きでは、固定の平滑化より遅れが小さい', () => {
    const adaptive = new OneEuroFilter(1, 0.05), fixed = new OneEuroFilter(1, 0);
    let a = 0, b = 0;
    for (let i = 0; i < 30; i++) {
      a = adaptive.filter(i * 5, dt);
      b = fixed.filter(i * 5, dt);
    }
    expect(145 - a).toBeLessThan((145 - b) / 3);
  });

  it('信頼度が低い値にはあまり動かされない', () => {
    const low = new OneEuroFilter(2, 0), high = new OneEuroFilter(2, 0);
    for (const f of [low, high]) f.reset(0);
    expect(low.filter(10, dt, 0.25)).toBeCloseTo(high.filter(10, dt, 1) / 4, 5);
  });

  it('数値でない入力や時間が進まない呼び出しで壊れない', () => {
    const f = new OneEuroFilter(1, 0.1);
    f.reset(3);
    expect(f.filter(NaN, dt)).toBe(3);
    expect(f.filter(9, 0)).toBe(3);
  });
});

describe('補助の計算', () => {
  it('角度の差は 180 度をまたいでも最短になる', () => {
    expect(deltaAngle(170, -170)).toBeCloseTo(20);
    expect(deltaAngle(-170, 170)).toBeCloseTo(-20);
  });

  it('softClamp は小さい値を変えず、上限を超えない', () => {
    expect(softClamp(20, 60)).toBe(20);
    expect(softClamp(500, 60)).toBeLessThanOrEqual(60);
    expect(softClamp(-50, 60)).toBeCloseTo(-softClamp(50, 60));
  });

  it('SmoothDamp は行き過ぎずに目標へ着く', () => {
    const d = new SmoothDamp(0.05);
    let max = 0;
    for (let i = 0; i < 120; i++) max = Math.max(max, d.update(10, 1 / 60));
    expect(max).toBeLessThanOrEqual(10);
    expect(d.value).toBeCloseTo(10, 3);
  });
});
