import type { FaceObservation } from './faceObservation';
import type { FaceRaw } from './raw';

export interface TrackingStats {
  frames: number;
  /** 顔を見失った割合（0〜1）。 */
  lost: number;
  /** 顔の点の、前後のフレームとの揺れ（2 階差分の平均）。両目の間隔に対する %。測れないときは null。 */
  jitter: number | null;
  quality: number;
  brightness: number;
  gain: number;
  noise: number;
}

interface Entry {
  time: number;
  found: boolean;
  jitter: number | null;
  o: FaceObservation;
}

const WINDOW_MS = 30_000;
/** これより大きい跳びは、見つけ直しなどによるもので、揺れではない。 */
const MAX_JITTER = 50;
/** 揺れを測る点（目・鼻・口・輪郭からまんべんなく選んだもの）。 */
const POINTS = [33, 133, 263, 362, 1, 4, 61, 291, 13, 14, 152, 10, 234, 454, 70, 300, 105, 334, 159, 386];

/** 直近 30 秒の認識の状態。 */
export class StatsWindow {
  private entries: Entry[] = [];
  private history: Float32Array[] = [];

  add(raw: FaceRaw, o: FaceObservation): number | null {
    let jitter: number | null = null;
    if (o.found) {
      const p = new Float32Array(POINTS.length * 2);
      POINTS.forEach((i, k) => {
        p[k * 2] = (raw.landmarks[i * 3]! * raw.width) / o.eyeDistancePixels;
        p[k * 2 + 1] = (raw.landmarks[i * 3 + 1]! * raw.height) / o.eyeDistancePixels;
      });
      this.history = [p, ...this.history].slice(0, 3);
      const [a, b, c] = this.history;
      if (a && b && c) {
        let sum = 0;
        for (let k = 0; k < POINTS.length; k++)
          sum += Math.hypot(a[k * 2]! - 2 * b[k * 2]! + c[k * 2]!, a[k * 2 + 1]! - 2 * b[k * 2 + 1]! + c[k * 2 + 1]!);
        jitter = Math.min(MAX_JITTER, (sum / POINTS.length) * 100);
      }
    } else {
      this.history = [];
    }
    this.entries.push({ time: o.time, found: o.found, jitter, o });
    const from = o.time - WINDOW_MS;
    while (this.entries.length > 0 && this.entries[0]!.time < from) this.entries.shift();
    return jitter;
  }

  clear(): void {
    this.entries = [];
    this.history = [];
  }

  summarize(): TrackingStats | null {
    const n = this.entries.length;
    if (n === 0) return null;
    const mean = (v: number[]): number => (v.length === 0 ? 0 : v.reduce((a, b) => a + b, 0) / v.length);
    const found = this.entries.filter((e) => e.found);
    const lit = this.entries.filter((e) => e.o.brightness >= 0);
    const jitter = this.entries.flatMap((e) => (e.jitter === null ? [] : [e.jitter]));
    return {
      frames: n,
      lost: 1 - found.length / n,
      jitter: jitter.length > 0 ? mean(jitter) : null,
      quality: mean(found.map((e) => e.o.quality)),
      brightness: lit.length > 0 ? mean(lit.map((e) => e.o.brightness)) : -1,
      gain: mean(this.entries.map((e) => e.o.gain)),
      noise: mean(this.entries.map((e) => e.o.noise)),
    };
  }
}
