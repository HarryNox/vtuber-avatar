import { describe, expect, it } from 'vitest';
import { Patience } from '../src/tracking/patience';

/** 30 fps の映像が届く間、何秒で止まったとみなすか。 */
function secondsUntilExpired(p: Patience, from = 0): number {
  p.sent(from);
  for (let i = 1; i < 30 * 200; i++) if (p.expired(from + (i * 1000) / 30)) return i / 30;
  return Infinity;
}

describe('認識が止まったかどうかの判断', () => {
  it('最初の認識は、GPU の準備に時間がかかっても待つ', () => {
    const p = new Patience();
    p.answered(false);
    expect(secondsUntilExpired(p)).toBeGreaterThan(60);
  });

  it('一度動いたあとは、20 秒ほどで気づく', () => {
    const p = new Patience();
    p.answered(true);
    expect(secondsUntilExpired(p)).toBeCloseTo(20, 0);
  });

  it('スリープしていた時間は数えない', () => {
    const p = new Patience();
    p.answered(true);
    p.sent(0);
    expect(p.expired(3_600_000)).toBe(false);
  });
});
