import { describe, expect, it } from 'vitest';
import { frameSubject, type Insets } from '../src/avatar/framing';

const subject = { top: 1.62, bottom: 0.9, halfWidth: 0.25 };
const auto = { viewFov: 22, viewZoom: 1, viewHeight: 0, viewOffsetX: 0 };
const none = { top: 0, bottom: 0 };

/** 高さ y の点が、画面の上から何割の所に映るか。 */
const at = (y: number, aspect: number, insets: Insets, view = auto): number => {
  const f = frameSubject(subject, aspect, insets, view);
  return 0.5 - (y - f.y) / f.visibleHeight;
};

describe('自動の枠', () => {
  it('どの形の画面でも、頭から腰と腕の幅が、隠れない所に収まる', () => {
    for (const aspect of [390 / 844, 0.75, 1, 16 / 10, 21 / 9])
      for (const insets of [none, { top: 0.05, bottom: 0.1 }]) {
        expect(at(subject.top, aspect, insets)).toBeGreaterThan(insets.top + 0.02);
        expect(at(subject.bottom, aspect, insets)).toBeLessThanOrEqual(1 - insets.bottom + 1e-9);
        const f = frameSubject(subject, aspect, insets, auto);
        expect(f.visibleHeight * aspect).toBeGreaterThanOrEqual(2 * subject.halfWidth - 1e-9);
      }
  });

  it('縦長の画面でも、頭の上が大きく空かない', () => {
    expect(at(subject.top, 390 / 844, { top: 0.05, bottom: 0.1 })).toBeLessThan(0.1);
  });

  it('横長では高さ、縦長では幅のどちらかがちょうどになる', () => {
    expect(at(subject.bottom, 16 / 10, none)).toBeCloseTo(1);
    const f = frameSubject(subject, 390 / 844, none, auto);
    expect((f.visibleHeight * 390) / 844).toBeCloseTo(2 * subject.halfWidth);
  });

  it('拡大すると、中心を保ったまま映る範囲が狭くなる', () => {
    const a = frameSubject(subject, 1.6, none, auto), b = frameSubject(subject, 1.6, none, { ...auto, viewZoom: 2 });
    expect(b.visibleHeight).toBeCloseTo(a.visibleHeight / 2);
    expect(b.y).toBeCloseTo(a.y);
  });
});
