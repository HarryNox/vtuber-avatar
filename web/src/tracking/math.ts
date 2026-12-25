export const DEG = Math.PI / 180;
export const RAD = 180 / Math.PI;

export const clamp = (x: number, lo: number, hi: number): number => Math.min(hi, Math.max(lo, x));
export const clamp01 = (x: number): number => clamp(x, 0, 1);
export const lerp = (a: number, b: number, t: number): number => a + (b - a) * t;
export const inverseLerp = (a: number, b: number, x: number): number => clamp01((x - a) / (b - a));
export const smooth01 = (x: number): number => x * x * (3 - 2 * x);

export function moveTowards(value: number, target: number, step: number): number {
  return Math.abs(target - value) <= step ? target : value + Math.sign(target - value) * step;
}

/** a から b への角度の差（度）。-180〜180。 */
export function deltaAngle(a: number, b: number): number {
  const d = (((b - a) % 360) + 360) % 360;
  return d > 180 ? d - 360 : d;
}

/** 0 の付近は元の値のまま、上限に近づくほどなめらかに抑える。 */
export function softClamp(x: number, limit: number): number {
  const knee = limit * 0.7;
  const a = Math.abs(x);
  if (a <= knee) return x;
  const over = (a - knee) / (limit - knee);
  return Math.sign(x) * (knee + (limit - knee) * (1 - Math.exp(-over)));
}

/** 0 を中心に zone の幅だけ動きを無視する。 */
export const deadZone = (x: number, zone: number): number => Math.sign(x) * Math.max(0, Math.abs(x) - zone);

/** 臨界減衰のばね。目標へなめらかに近づき、行き過ぎない。 */
export class SmoothDamp {
  value = 0;
  private velocity = 0;

  constructor(private readonly smoothTime: number) {}

  update(target: number, dt: number): number {
    if (dt <= 0) return this.value;
    const omega = 2 / this.smoothTime;
    const x = omega * dt;
    const exp = 1 / (1 + x + 0.48 * x * x + 0.235 * x * x * x);
    const change = this.value - target;
    const temp = (this.velocity + omega * change) * dt;
    this.velocity = (this.velocity - omega * temp) * exp;
    let out = target + (change + temp) * exp;
    if (target - this.value > 0 === out > target) {
      out = target;
      this.velocity = 0;
    }
    this.value = out;
    return out;
  }
}
