import { clamp, clamp01, lerp } from '../tracking/math';

// 音声の大きさと、日本語の 5 母音（あいうえお）の確からしさを求める。
// LPC で声の通り道の共鳴（スペクトル包絡）を取り出し、フォルマントの型と、声の高さの幅を持たせて照合する。

export const VOWELS = 5;

const TARGET_RATE = 12000;
const FRAME = 512;
const ORDER = 14;
const MIN_FREQ = 200, MAX_FREQ = 3600, FREQ_STEP = 25;
const BINS = (MAX_FREQ - MIN_FREQ) / FREQ_STEP + 1;

const FORMANTS = [
  [760, 1220, 2600],
  [300, 2250, 3000],
  [340, 1350, 2400],
  [470, 1950, 2650],
  [480, 860, 2600],
];
const BANDWIDTHS = [90, 110, 160];
const SCALES = [0.85, 0.9, 0.95, 1, 1.05, 1.1, 1.15, 1.2, 1.25, 1.3, 1.35, 1.4];

/** 1 回の解析に使う入力の長さ（サンプル数）。低域フィルタが落ち着くまでの分を足してある。 */
export const inputLength = (rate: number): number => Math.ceil(FRAME * decimationFor(rate) * 1.25);

const decimationFor = (rate: number): number => Math.max(1, Math.round(rate / TARGET_RATE));

export class VowelAnalyzer {
  level = 0;
  db = -120;
  noiseFloorDb = -60;
  readonly probabilities = new Float32Array(VOWELS).fill(1 / VOWELS);

  formantScale = 1.1;
  noiseGate = 0.3;
  gain = 1;

  private readonly window = Float32Array.from({ length: FRAME }, (_, i) => 0.54 - 0.46 * Math.cos((2 * Math.PI * i) / (FRAME - 1)));
  private readonly frame = new Float32Array(FRAME);
  private readonly envelope = new Float64Array(BINS);
  private readonly templates = SCALES.map((s) => FORMANTS.map((f) => template(f, s)));
  private cos = new Float64Array(0);
  private sin = new Float64Array(0);
  private tableRate = 0;

  reset(): void {
    this.level = 0;
    this.db = -120;
    this.noiseFloorDb = -60;
    this.probabilities.fill(1 / VOWELS);
  }

  /** samples は最新の音声（inputLength 以上の長さ）。dt は前回からの秒数。 */
  analyze(samples: Float32Array, rate: number, dt: number): void {
    const { signal, rate: actual } = decimate(samples, rate, this.gain);
    if (signal.length < FRAME + 1) return;
    const start = signal.length - FRAME;
    let energy = 0, prev = signal[start - 1]!;
    for (let i = 0; i < FRAME; i++) {
      const x = signal[start + i]!;
      energy += x * x;
      this.frame[i] = (x - 0.97 * prev) * this.window[i]!;
      prev = x;
    }
    this.db = 20 * Math.log10(Math.sqrt(energy / FRAME) + 1e-7);

    // 周りの音の大きさ。静かになればすぐ下げ、うるさくなったときはゆっくり上げる。
    if (this.db < this.noiseFloorDb) this.noiseFloorDb = lerp(this.noiseFloorDb, this.db, clamp01(dt * 8));
    else this.noiseFloorDb += Math.min(this.db - this.noiseFloorDb, dt * 1.5);
    this.noiseFloorDb = clamp(this.noiseFloorDb, -90, -25);

    const gate = lerp(4, 20, this.noiseGate);
    const target = this.db < -70 ? 0 : clamp01((this.db - this.noiseFloorDb - gate) / 24);
    this.level = lerp(this.level, target, clamp01(dt * (target > this.level ? 30 : 12)));
    if (target <= 0.02 || !this.computeEnvelope(actual)) return;

    const distances = new Float64Array(VOWELS).fill(Infinity);
    let best = Infinity;
    SCALES.forEach((scale, s) => {
      if (Math.abs(scale - this.formantScale) > 0.161) return;
      for (let v = 0; v < VOWELS; v++) {
        const t = this.templates[s]![v]!;
        let d = 0;
        for (let b = 0; b < BINS; b++) d += (this.envelope[b]! - t[b]!) ** 2;
        distances[v] = Math.min(distances[v]!, d / BINS);
      }
    });
    for (const d of distances) best = Math.min(best, d);
    const p = distances.map((d) => Math.exp(-(d - best) / 0.06));
    const sum = p.reduce((a, b) => a + b, 0);
    const k = clamp01(dt * 25) * clamp01(target * 3);
    for (let v = 0; v < VOWELS; v++) this.probabilities[v] = lerp(this.probabilities[v]!, p[v]! / sum, k);
  }

  private computeEnvelope(rate: number): boolean {
    const r = new Float64Array(ORDER + 1);
    for (let k = 0; k <= ORDER; k++) for (let i = k; i < FRAME; i++) r[k]! += this.frame[i]! * this.frame[i - k]!;
    if (r[0]! <= 1e-10) return false;
    r[0]! *= 1.0001;

    const a = new Float64Array(ORDER + 1);
    a[0] = 1;
    let error = r[0]!;
    for (let i = 1; i <= ORDER; i++) {
      let acc = r[i]!;
      for (let j = 1; j < i; j++) acc += a[j]! * r[i - j]!;
      const k = -acc / error;
      const old = a.slice();
      for (let j = 1; j < i; j++) a[j] = old[j]! + k * old[i - j]!;
      a[i] = k;
      error *= 1 - k * k;
      if (error <= 0) return false;
    }

    this.prepareTables(rate);
    for (let b = 0; b < BINS; b++) {
      let re = 0, im = 0;
      for (let k = 0; k <= ORDER; k++) {
        re += a[k]! * this.cos[b * (ORDER + 1) + k]!;
        im -= a[k]! * this.sin[b * (ORDER + 1) + k]!;
      }
      this.envelope[b] = -0.5 * Math.log(re * re + im * im + 1e-12);
    }
    normalize(this.envelope);
    return true;
  }

  private prepareTables(rate: number): void {
    if (rate === this.tableRate) return;
    this.tableRate = rate;
    this.cos = new Float64Array(BINS * (ORDER + 1));
    this.sin = new Float64Array(BINS * (ORDER + 1));
    for (let b = 0; b < BINS; b++) {
      const w = (2 * Math.PI * (MIN_FREQ + b * FREQ_STEP)) / rate;
      for (let k = 0; k <= ORDER; k++) {
        this.cos[b * (ORDER + 1) + k] = Math.cos(w * k);
        this.sin[b * (ORDER + 1) + k] = Math.sin(w * k);
      }
    }
  }
}

/** 折り返しを防ぐ低域フィルタを通してから間引く。 */
function decimate(input: Float32Array, rate: number, gain: number): { signal: Float32Array; rate: number } {
  const n = decimationFor(rate);
  const w = (2 * Math.PI * Math.min(5000, (rate * 0.4) / n)) / rate;
  const alpha = Math.sin(w) / (2 * Math.SQRT1_2), cos = Math.cos(w), a0 = 1 + alpha;
  const b0 = (1 - cos) / 2 / a0, b1 = (1 - cos) / a0, a1 = (-2 * cos) / a0, a2 = (1 - alpha) / a0;
  let z1 = 0, z2 = 0;
  const out = new Float32Array(Math.floor(input.length / n));
  for (let i = 0; i < out.length; i++) {
    let sum = 0;
    for (let k = 0; k < n; k++) {
      const x = input[i * n + k]! * gain;
      const y = b0 * x + z1;
      z1 = b1 * x - a1 * y + z2;
      z2 = b0 * x - a2 * y;
      sum += y;
    }
    out[i] = sum / n;
  }
  return { signal: out, rate: rate / n };
}

function template(formants: readonly number[], scale: number): Float64Array {
  const t = new Float64Array(BINS);
  for (let b = 0; b < BINS; b++) {
    const f = MIN_FREQ + b * FREQ_STEP;
    for (let k = 0; k < 3; k++) {
      const fc = formants[k]! * scale, bw = BANDWIDTHS[k]! * scale;
      t[b]! -= 0.5 * Math.log((1 - (f / fc) ** 2) ** 2 + ((f * bw) / (fc * fc)) ** 2);
    }
  }
  normalize(t);
  return t;
}

/** 音量と周波数の傾きを取り除き、分散を 1 にそろえる。 */
function normalize(x: Float64Array): void {
  const n = x.length, mx = (n - 1) / 2;
  let my = 0, sxx = 0, sxy = 0, variance = 0;
  for (const v of x) my += v / n;
  for (let i = 0; i < n; i++) {
    sxx += (i - mx) ** 2;
    sxy += (i - mx) * (x[i]! - my);
  }
  for (let i = 0; i < n; i++) {
    x[i] = x[i]! - my - (sxy / sxx) * (i - mx);
    variance += x[i]! ** 2 / n;
  }
  const inv = 1 / Math.sqrt(variance + 1e-9);
  for (let i = 0; i < n; i++) x[i]! *= inv;
}
