import { clamp01, lerp } from './math';

/** One Euro Filter。動きが遅いときは強く、速いときは弱く平滑化する。 */
export class OneEuroFilter {
  value = 0;
  initialized = false;
  private derivative = 0;

  constructor(public minCutoff: number, public beta: number, private readonly derivativeCutoff = 1) {}

  reset(value: number): void {
    this.value = value;
    this.derivative = 0;
    this.initialized = true;
  }

  /** weight（0〜1）は値の信頼度。低いほど前の値に留まる。 */
  filter(x: number, dt: number, weight = 1): number {
    if (!Number.isFinite(x)) return this.value;
    if (!this.initialized) this.reset(x);
    if (dt <= 0) return this.value;
    const dx = (x - this.value) / dt;
    this.derivative = lerp(this.derivative, dx, alpha(this.derivativeCutoff, dt));
    const cutoff = this.minCutoff + this.beta * Math.abs(this.derivative);
    this.value = lerp(this.value, x, alpha(cutoff, dt) * clamp01(weight));
    return this.value;
  }
}

function alpha(cutoff: number, dt: number): number {
  const tau = 1 / (2 * Math.PI * Math.max(cutoff, 1e-4));
  return 1 / (1 + tau / dt);
}
