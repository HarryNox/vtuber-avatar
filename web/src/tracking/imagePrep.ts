import { clamp, lerp } from './math';

type Source = CanvasImageSource & TexImageSource;

const PATCH = 64;
const MAX_GAIN = 3;
const TARGET_BRIGHTNESS = 105;
const DARK_BELOW = 72;
/** これより暗いと信号がほとんど無く、明るくしてもノイズが増えるだけになる。 */
const BLACK_BELOW = 5;
const NOISE_ON = 9;
const NOISE_OFF = 7;
const MEASURE_EVERY = 5;

/** 認識の前処理。顔が暗いときは明るくし、ノイズが多いときは縮小してならす。 */
export class ImagePrep {
  gain = 1;
  brightness = -1;
  noise = 0;
  smoothing = false;

  private face: { x: number; y: number; w: number; h: number } | null = null;
  private count = 0;
  private probe: OffscreenCanvasRenderingContext2D | null = null;
  private work: OffscreenCanvasRenderingContext2D | null = null;
  private readonly available = typeof OffscreenCanvas !== 'undefined';

  setFace(landmarks: Float32Array | null): void {
    if (!landmarks) {
      this.face = null;
      return;
    }
    let x0 = 1, x1 = 0, y0 = 1, y1 = 0;
    for (let i = 0; i < landmarks.length; i += 3) {
      x0 = Math.min(x0, landmarks[i]!);
      x1 = Math.max(x1, landmarks[i]!);
      y0 = Math.min(y0, landmarks[i + 1]!);
      y1 = Math.max(y1, landmarks[i + 1]!);
    }
    x0 = clamp(x0, 0, 1); x1 = clamp(x1, 0, 1); y0 = clamp(y0, 0, 1); y1 = clamp(y1, 0, 1);
    this.face = x1 - x0 > 0.01 && y1 - y0 > 0.01 ? { x: x0, y: y0, w: x1 - x0, h: y1 - y0 } : null;
  }

  /** 顔（見つかっていなければ映像の中央）の明るさとノイズを数フレームに一度だけ測る。 */
  measure(frame: Source, width: number, height: number): void {
    if (!this.available || this.count++ % MEASURE_EVERY !== 0) return;
    this.probe ??= new OffscreenCanvas(PATCH, PATCH).getContext('2d', { willReadFrequently: true });
    const ctx = this.probe;
    if (!ctx) return;
    const f = this.face ?? { x: 0.3, y: 0.15, w: 0.4, h: 0.6 };
    ctx.drawImage(frame, f.x * width, f.y * height, f.w * width, f.h * height, 0, 0, PATCH, PATCH);
    const all = luma(ctx.getImageData(0, 0, PATCH, PATCH).data);
    let sum = 0;
    for (const v of all) sum += v;
    const mean = sum / all.length;
    // ノイズは等倍で切り出した頬のあたりの、隣り合う画素の 2 階差分から見積もる。
    const cx = clamp((f.x + f.w * 0.5) * width - PATCH / 2, 0, Math.max(0, width - PATCH));
    const cy = clamp((f.y + f.h * 0.6) * height - PATCH / 2, 0, Math.max(0, height - PATCH));
    ctx.drawImage(frame, cx, cy, PATCH, PATCH, 0, 0, PATCH, PATCH);
    const noise = estimateNoise(luma(ctx.getImageData(0, 0, PATCH, PATCH).data), PATCH);

    const k = this.brightness < 0 ? 1 : 0.35;
    this.brightness = lerp(Math.max(0, this.brightness), mean, k);
    this.noise = lerp(this.noise, noise, k);
    const wanted = this.brightness >= DARK_BELOW || this.brightness < BLACK_BELOW ? 1 : clamp(TARGET_BRIGHTNESS / this.brightness, 1, MAX_GAIN);
    this.gain = lerp(this.gain, wanted, k);
    if (Math.abs(this.gain - 1) < 0.04) this.gain = 1;
    // 明るくするとノイズも同じ倍率で増える。
    const effective = this.noise * this.gain;
    this.smoothing = effective > (this.smoothing ? NOISE_OFF : NOISE_ON);
  }

  apply<T extends Source>(frame: T, width: number, height: number): T | OffscreenCanvas {
    if (!this.available || (this.gain <= 1 && !this.smoothing)) return frame;
    const scale = this.smoothing && width > 700 ? 0.5 : 1;
    const w = Math.round(width * scale), h = Math.round(height * scale);
    this.work ??= new OffscreenCanvas(w, h).getContext('2d');
    const ctx = this.work;
    if (!ctx) return frame;
    if (ctx.canvas.width !== w || ctx.canvas.height !== h) {
      ctx.canvas.width = w;
      ctx.canvas.height = h;
    }
    ctx.imageSmoothingQuality = 'medium';
    ctx.globalAlpha = 1;
    ctx.globalCompositeOperation = 'copy';
    ctx.drawImage(frame, 0, 0, w, h);
    // 同じ絵を足し重ねて明るくする（filter が使えない Safari でも同じ結果になる）。
    ctx.globalCompositeOperation = 'lighter';
    for (let rest = this.gain - 1; rest > 0.01; rest -= 1) {
      ctx.globalAlpha = Math.min(1, rest);
      ctx.drawImage(frame, 0, 0, w, h);
    }
    return ctx.canvas;
  }
}

function luma(rgba: Uint8ClampedArray): Float32Array {
  const out = new Float32Array(rgba.length / 4);
  for (let i = 0; i < out.length; i++) out[i] = 0.299 * rgba[i * 4]! + 0.587 * rgba[i * 4 + 1]! + 0.114 * rgba[i * 4 + 2]!;
  return out;
}

/** 2 階差分の絶対値の中央値から、画素ノイズの標準偏差を求める（輪郭などの大きな変化に影響されにくい）。 */
export function estimateNoise(y: Float32Array, size: number): number {
  const d: number[] = [];
  for (let r = 0; r < size; r++)
    for (let c = 1; c < size - 1; c++) {
      const i = r * size + c;
      d.push(Math.abs(y[i - 1]! - 2 * y[i]! + y[i + 1]!));
    }
  d.sort((a, b) => a - b);
  return d[d.length >> 1]! / 0.6745 / Math.sqrt(6);
}
