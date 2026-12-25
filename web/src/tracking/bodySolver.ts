import { Vector2, Vector3 } from 'three';
import type { Calibration, Settings } from '../app/settings';
import { ArmPose, BodyPose } from '../avatar/pose';
import { reject } from '../avatar/quat';
import { HAND, fingerPoint, type BodyObservation, type HandObservation, type JointName } from './bodyObservation';
import { RAD, clamp, clamp01, deadZone, deltaAngle, lerp, moveTowards, smooth01 } from './math';
import { OneEuroFilter } from './oneEuro';

// 体と手の点を、アバターの上半身の目標値（BodyPose）に直す。長さはすべて肩幅を単位に測るので、
// カメラまでの距離や解像度に左右されない。

/** 使い始めるのに必要な信頼度と、使うのをやめる信頼度（境目での点滅を防ぐ）。 */
const ENTER = 0.5, EXIT = 0.25;
/** 見えなくなった部位は、この時間だけ保ってから待機ポーズへ戻し始める。 */
const HOLD_SECONDS = 0.45;
const FADE_IN = 0.3, FADE_OUT = 0.7;
const GONE = HOLD_SECONDS + FADE_OUT;
const SHOULDER_CONFIDENCE = 0.3;
/** 3D の奥行きの手がかりをどれだけ重く見るか。 */
const DEPTH_TRUST = 0.8;

export class BodySolver {
  readonly pose = new BodyPose();
  last: BodyObservation | null = null;
  bodyFound = false;
  /** 認識した肘・手首の位置（肩の中点が原点、肩幅が 1、アバター基準）。計測用。見えていなければ null。 */
  readonly observed: Record<'left' | 'right', { shoulder: Vector2; elbow: Vector2 | null; wrist: Vector2 | null } | null> = { left: null, right: null };

  private readonly left = new Arm(1);
  private readonly right = new Arm(-1);
  private readonly roll = new OneEuroFilter(1, 0.3);
  private readonly pitch = new OneEuroFilter(0.6, 0.3);
  private readonly yaw = new OneEuroFilter(0.5, 0.02);
  private readonly shrug = new OneEuroFilter(1, 0.5);
  private readonly scale = new OneEuroFilter(1, 0.02);
  private torsoSeen = 999;
  private torsoWeight = 0;
  private lastTime = -1;
  private lastHandTime = -1;
  private lastHands: HandObservation[] = [];

  private reference: { width: number; x: number; roll: number; yaw: number; neck: number } | null = null;
  private calibrated = false;
  private samples: { width: number; x: number; roll: number; yaw: number; neck: number }[] | null = null;

  /** 本人の上腕と前腕の長さ（肩幅が 1）。画像面で最も長く見えたときの長さから学ぶ。 */
  private upperLength = 0.82;
  private foreLength = 0.74;

  get armLengths(): { upper: number; fore: number } {
    return { upper: this.upperLength, fore: this.foreLength };
  }

  resetReference(c: Calibration): void {
    this.calibrated = c.bodyValid;
    this.reference = c.bodyValid
      ? { width: c.shoulderWidth, x: c.shoulderX, roll: c.shoulderRoll, yaw: c.shoulderYaw, neck: c.neckHeight }
      : null;
  }

  startCalibration(): void {
    this.samples = [];
  }

  /** 集めた姿勢を c に書き込む。体が十分に映っていなければ何も書かない。 */
  finishCalibration(c: Calibration | null): void {
    const list = this.samples;
    this.samples = null;
    if (!c || !list || list.length < 5) return;
    const median = (k: 'width' | 'x' | 'roll' | 'yaw' | 'neck'): number => list.map((v) => v[k]).sort((a, b) => a - b)[list.length >> 1]!;
    c.bodyValid = true;
    c.shoulderWidth = median('width');
    c.shoulderX = median('x');
    c.shoulderRoll = median('roll');
    c.shoulderYaw = median('yaw');
    c.neckHeight = median('neck');
    this.resetReference(c);
  }

  observe(o: BodyObservation, s: Settings, headPitch: number): void {
    this.last = o;
    if (o.handsRan) this.lastHands = o.hands;
    const mx = s.mirror ? 1 : -1;
    if (o.poseRan) this.observePose(o, s, mx, headPitch);
    if (o.handsRan) this.observeHands(o, s, mx);
  }

  private observePose(o: BodyObservation, s: Settings, mx: number, headPitch: number): void {
    const dt = this.lastTime < 0 ? 1 / 30 : clamp((o.time - this.lastTime) / 1000, 1 / 120, 0.25);
    this.lastTime = o.time;
    this.observed.left = this.observed.right = null;
    const j = o.joints;
    this.bodyFound = j !== null && j.leftShoulder.confidence > SHOULDER_CONFIDENCE && j.rightShoulder.confidence > SHOULDER_CONFIDENCE;
    if (!j || !this.bodyFound) {
      this.left.missJoints();
      this.right.missJoints();
      return;
    }
    // 肩幅を物差しにする。体をひねると狭く見えるので、最近の値からあまり小さくしない。
    const width = j.leftShoulder.distanceTo(j.rightShoulder);
    if (!this.scale.initialized) this.scale.reset(width);
    this.scale.filter(Math.max(width, this.scale.value * 0.85), dt);
    const scale = Math.max(8, this.scale.value);
    const mid = j.leftShoulder.clone().add(j.rightShoulder).multiplyScalar(0.5);
    this.observeTorso(o, s, mid, scale, mx, headPitch, dt);
    for (const side of ['left', 'right'] as const) {
      // ミラーのときは、本人の右腕がアバターの左腕を動かす。
      const person = (side === 'left') === s.mirror ? 'right' : 'left';
      this.observeArm(side === 'left' ? this.left : this.right, side, o, person, s, mid, scale, mx, dt);
    }
  }

  private observeTorso(o: BodyObservation, s: Settings, mid: Vector2, scale: number, mx: number, headPitch: number, dt: number): void {
    const j = o.joints!, w = o.world!;
    // ミラーの設定に左右されないよう、画像の座標で測る（キャリブレーションの意味が変わらない）。
    const [a, b] = j.leftShoulder.x < j.rightShoulder.x ? [j.leftShoulder, j.rightShoulder] : [j.rightShoulder, j.leftShoulder];
    const rollImage = Math.atan2(b.y - a.y, b.x - a.x) * RAD;
    const widthNorm = scale / o.width, xNorm = mid.x / o.width;
    const yawImage = Math.atan2(w.leftShoulder.z - w.rightShoulder.z, Math.max(0.05, w.leftShoulder.x - w.rightShoulder.x)) * RAD;
    // 肩から目までの高さ。うつむくと目が下がるので、頭の向きの分を戻す。
    let neck: number | null = null;
    if (Math.min(j.leftEye.confidence, j.rightEye.confidence) > 0.3)
      neck = ((j.leftEye.y + j.rightEye.y) / 2 - mid.y) / scale + 0.25 * Math.sin(headPitch / RAD);

    if (this.samples && neck !== null) this.samples.push({ width: widthNorm, x: xNorm, roll: rollImage, yaw: yawImage, neck });
    if (!this.reference) {
      this.reference = { width: widthNorm, x: xNorm, roll: rollImage, yaw: yawImage, neck: neck ?? 0.55 };
    } else if (!this.calibrated) {
      // 未登録のときは、1 分ほどかけて平均の姿勢を基準にしていく。
      const k = dt / 60, r = this.reference;
      r.width = lerp(r.width, widthNorm, k);
      r.x = lerp(r.x, xNorm, k);
      r.roll = lerp(r.roll, rollImage, k);
      r.yaw = lerp(r.yaw, yawImage, k);
      if (neck !== null) r.neck = lerp(r.neck, neck, k);
    }

    const ref = this.reference, gain = s.upperBodyGain;
    const rollLine = deltaAngle(ref.roll, rollImage) * mx;
    const shift = (((xNorm - ref.x) * o.width) / scale) * mx;
    const rollShift = -Math.asin(clamp(shift / 1.4, -0.6, 0.6)) * RAD;
    const roll = clamp((0.65 * rollLine + 0.35 * rollShift) * gain, -25, 25);
    const closer = clamp(widthNorm / Math.max(1e-3, ref.width) - 1, -0.3, 0.4);
    const pitch = clamp(deadZone(closer, 0.04) * 45 * gain, -12, 20);
    const yaw = clamp(-deadZone(deltaAngle(ref.yaw, yawImage), 3) * mx * gain, -30, 30);
    const shrug = neck === null ? this.shrug.value : clamp(deadZone(ref.neck - neck, 0.03) * gain, -0.08, 0.22);

    if (this.torsoSeen > GONE) {
      this.roll.reset(roll);
      this.pitch.reset(pitch);
      this.yaw.reset(yaw);
      this.shrug.reset(shrug);
    }
    const smooth = clamp01(s.bodySmoothing);
    this.roll.minCutoff = this.pitch.minCutoff = lerp(3, 0.4, smooth);
    this.yaw.minCutoff = lerp(1.6, 0.3, smooth);
    this.shrug.minCutoff = lerp(4, 0.6, smooth);
    const q = clamp(Math.min(j.leftShoulder.confidence, j.rightShoulder.confidence), 0.25, 1);
    this.roll.filter(roll, dt, q);
    this.pitch.filter(pitch, dt, q);
    this.yaw.filter(yaw, dt, q);
    this.shrug.filter(shrug, dt, q);
    this.torsoSeen = 0;
  }

  private observeArm(arm: Arm, side: 'left' | 'right', o: BodyObservation, person: 'left' | 'right', s: Settings, mid: Vector2, scale: number, mx: number, dt: number): void {
    const j = o.joints!, w = o.world!;
    // 画像の点をアバター基準（x = アバターの左）に直す。
    const map = (p: Vector2): Vector2 => new Vector2(-(p.x - mid.x) * mx, p.y - mid.y).divideScalar(scale);
    const shoulder = map(j[`${person}Shoulder`]);
    const elbowPoint = j[`${person}Elbow`], wristPoint = j[`${person}Wrist`];
    const ce = elbowPoint.confidence;
    let cw = wristPoint.confidence;
    const elbow = map(elbowPoint), wrist = map(wristPoint);

    // 手がはっきり映っているときは、手の点のほうが手首の位置を正確に示す。
    const hand = matchHand(this.lastHands, o, person, scale);
    if (hand) {
      const hp = map(hand.points[HAND.wrist]!);
      const ch = hand.palmConfidence;
      if (cw > EXIT && hp.distanceTo(wrist) < 0.6) {
        wrist.lerp(hp, (ch * 1.5) / (ch * 1.5 + cw));
        cw = Math.max(cw, ch);
      } else if (ch > cw) {
        wrist.copy(hp);
        cw = ch;
      }
    }
    const e = elbow.clone().sub(shoulder), wr = wrist.clone().sub(shoulder);
    this.observed[side] = { shoulder, elbow: ce > EXIT ? elbow : null, wrist: cw > EXIT ? wrist : null };

    const smooth = clamp01(s.bodySmoothing);
    arm.observeJoints(e, ce, wr, cw, lerp(4, 0.6, smooth), lerp(1.2, 0.25, smooth), dt);
    if (ce > 0.7) this.upperLength = adaptLength(this.upperLength, e.length(), 0.65, 1.3, dt);
    if (ce > 0.7 && cw > 0.7) this.foreLength = adaptLength(this.foreLength, wr.distanceTo(e), 0.55, 1.15, dt);

    const joint = (n: 'Shoulder' | 'Elbow' | 'Wrist'): Vector3 => w[`${person}${n}` as JointName];
    const upper = joint('Elbow').clone().sub(joint('Shoulder')), fore = joint('Wrist').clone().sub(joint('Elbow'));
    if (upper.lengthSq() > 1e-4 && fore.lengthSq() > 1e-4) arm.observeDepth(upper.normalize().z, fore.normalize().z, Math.min(ce, cw), dt);
  }

  private observeHands(o: BodyObservation, s: Settings, mx: number): void {
    const dt = this.lastHandTime < 0 ? 1 / 30 : clamp((o.time - this.lastHandTime) / 1000, 1 / 120, 0.25);
    this.lastHandTime = o.time;
    const scale = this.scale.initialized && this.bodyFound ? this.scale.value : 0.25 * o.width;
    for (const side of ['left', 'right'] as const) {
      const person = (side === 'left') === s.mirror ? 'right' : 'left';
      // 肩が映らないほど手が近いときも、左右の判定だけで指を動かす。
      const hand = o.joints && this.bodyFound ? matchHand(o.hands, o, person, scale) : byChirality(o.hands, person);
      const arm = side === 'left' ? this.left : this.right;
      if (hand && s.fingersEnabled && hand.palmConfidence > 0.3) arm.observeHand(hand, mx, s, dt);
      else arm.missHand();
    }
  }

  update(s: Settings, dt: number): void {
    this.torsoSeen += dt;
    this.torsoWeight = fade(this.torsoWeight, this.torsoSeen <= HOLD_SECONDS && s.upperBodyEnabled, dt);
    const p = this.pose;
    p.torsoWeight = smooth01(this.torsoWeight);
    p.roll = this.roll.value;
    p.pitch = this.pitch.value;
    p.yaw = this.yaw.value;
    p.shrug = this.shrug.value;
    this.left.update(p.left, s, dt, this.upperLength, this.foreLength);
    this.right.update(p.right, s, dt, this.upperLength, this.foreLength);
  }
}

const fade = (w: number, on: boolean, dt: number): number => moveTowards(w, on ? 1 : 0, dt / (on ? FADE_IN : FADE_OUT));

function adaptLength(length: number, value: number, min: number, max: number, dt: number): number {
  const next = value > length && value < length * 1.35 ? length + (value - length) * Math.min(1, dt * 1.5) : length * (1 - 0.008 * dt);
  return clamp(next, min, max);
}

const byChirality = (hands: HandObservation[], person: 'left' | 'right'): HandObservation | null =>
  hands.find((h) => h.chirality === (person === 'left' ? -1 : 1)) ?? null;

/** 検出した手を、手首と肘の位置と左右の判定から本人の腕に割り当てる。 */
export function matchHand(hands: HandObservation[], o: BodyObservation, person: 'left' | 'right', scale: number): HandObservation | null {
  const j = o.joints;
  if (!j || hands.length === 0) return null;
  const cost = (h: HandObservation, side: 'left' | 'right'): number => {
    const p = h.points[HAND.wrist]!, wrist = j[`${side}Wrist`], elbow = j[`${side}Elbow`];
    let c = 0.6;
    if (wrist.confidence > 0.2) c = p.distanceTo(wrist) / scale;
    else if (elbow.confidence > 0.2) c = 0.3 + 0.5 * Math.max(0, p.distanceTo(elbow) / scale - 0.5);
    return h.chirality === (side === 'left' ? -1 : 1) ? c : c + 0.6;
  };
  const max = 1.3;
  const [a, b] = hands;
  if (!a) return null;
  let left: HandObservation | null, right: HandObservation | null;
  if (!b) {
    const toLeft = cost(a, 'left') <= cost(a, 'right');
    left = toLeft ? a : null;
    right = toLeft ? null : a;
  } else {
    const straight = cost(a, 'left') + cost(b, 'right') <= cost(b, 'left') + cost(a, 'right');
    left = straight ? a : b;
    right = straight ? b : a;
  }
  const mine = person === 'left' ? left : right;
  return mine && cost(mine, person) <= max ? mine : null;
}

/** 出たり消えたりをならす。2 回続けて確かに見えたら使い始め、信頼度が低い間は前の値を保つ。 */
class Presence {
  tracked = false;
  seen = 999;
  private enter = 0;

  observe(confidence: number): boolean {
    this.enter = confidence >= ENTER ? this.enter + 1 : 0;
    if (!this.tracked && this.enter >= 2) this.tracked = true;
    if (!this.tracked || confidence < EXIT) return false;
    this.seen = 0;
    return true;
  }

  miss(): void {
    this.enter = 0;
  }

  update(dt: number): void {
    this.seen += dt;
    if (this.seen > HOLD_SECONDS) this.tracked = false;
  }
}

class Arm {
  private readonly ex = new OneEuroFilter(1.5, 0.5);
  private readonly ey = new OneEuroFilter(1.5, 0.5);
  private readonly wx = new OneEuroFilter(1.5, 0.5);
  private readonly wy = new OneEuroFilter(1.5, 0.5);
  private readonly depthUpper = new OneEuroFilter(1, 0.2);
  private readonly depthFore = new OneEuroFilter(1, 0.2);
  private readonly palm = Array.from({ length: 6 }, () => new OneEuroFilter(3, 0.02));
  private readonly curl = Array.from({ length: 15 }, () => new OneEuroFilter(3, 0.02));
  private readonly spread = Array.from({ length: 5 }, () => new OneEuroFilter(2, 0.02));
  private readonly elbow = new Presence();
  private readonly wrist = new Presence();
  private readonly hand = new Presence();
  private weight = 0;
  private elbowWeight = 0;
  private handWeight = 0;
  private fingerWeight = 0;
  private depthSeen = 999;
  private depthWeight = 0;

  /** sign: アバターの左腕 = 1、右腕 = -1。 */
  constructor(private readonly sign: number) {}

  missJoints(): void {
    this.elbow.miss();
    this.wrist.miss();
  }

  missHand(): void {
    this.hand.miss();
  }

  observeJoints(elbow: Vector2, ce: number, wrist: Vector2, cw: number, minCutoff: number, beta: number, dt: number): void {
    for (const f of [this.ex, this.ey, this.wx, this.wy]) {
      f.minCutoff = minCutoff;
      f.beta = beta;
    }
    const step = (presence: Presence, fx: OneEuroFilter, fy: OneEuroFilter, p: Vector2, c: number): void => {
      const fresh = !presence.tracked;
      if (!presence.observe(c)) return;
      if (fresh) {
        fx.reset(p.x);
        fy.reset(p.y);
      }
      fx.filter(p.x, dt, clamp(c, 0.3, 1));
      fy.filter(p.y, dt, clamp(c, 0.3, 1));
    };
    step(this.wrist, this.wx, this.wy, wrist, cw);
    step(this.elbow, this.ex, this.ey, elbow, ce);
  }

  observeDepth(upper: number, fore: number, confidence: number, dt: number): void {
    if (confidence < EXIT) return;
    if (this.depthSeen > 1) {
      this.depthUpper.reset(upper);
      this.depthFore.reset(fore);
    }
    this.depthUpper.filter(upper, dt, confidence);
    this.depthFore.filter(fore, dt, confidence);
    this.depthSeen = 0;
  }

  observeHand(h: HandObservation, mx: number, s: Settings, dt: number): void {
    const p = h.world.map((v) => new Vector3(-v.x * mx, v.y, v.z));
    const at = (i: number): Vector3 => p[i]!;
    const wrist = at(HAND.wrist);
    const fy = at(HAND.middleMcp).clone().sub(wrist);
    const palmLength = fy.length();
    if (palmLength < 1e-3) return;
    fy.divideScalar(palmLength);
    const fx = reject(at(HAND.indexMcp).clone().sub(at(HAND.littleMcp)), fy);
    if (fx.lengthSq() < 1e-8) return;
    fx.normalize();
    // 手のひらの側（指が曲がっていく向き）。
    const n = new Vector3().crossVectors(fy, fx).multiplyScalar(this.sign);

    const fresh = !this.hand.tracked;
    if (!this.hand.observe(h.palmConfidence)) return;
    const curl = new Float32Array(15), spread = new Float32Array(5);
    for (let f = 1; f < 5; f++) {
      const seg = [0, 1, 2].map((k) => at(fingerPoint(f, k + 1)).clone().sub(at(fingerPoint(f, k))).normalize());
      const [a, b, c] = seg as [Vector3, Vector3, Vector3];
      const base = Math.atan2(a.dot(n), a.dot(fy)) * RAD;
      const mid = deadZone(a.angleTo(b) * RAD, 6);
      const end = deadZone(b.angleTo(c) * RAD, 6);
      curl[f * 3] = clamp(base, -15, 95);
      curl[f * 3 + 1] = clamp(mid, 0, 110);
      // 本物の指では第一関節は第二関節につられて曲がる。先端の点は揺れやすいので、これで落ち着かせる。
      curl[f * 3 + 2] = clamp(0.5 * end + 0.5 * 0.67 * mid, 0, 80);
      // 握っていると開きは測れないので、曲げが深いほど 0 に近づける。
      spread[f] = Math.atan2(a.dot(fx), Math.max(0.2, a.dot(fy))) * RAD * clamp01((75 - base) / 40);
    }
    const middle = spread[2]!;
    spread[1] = clamp(spread[1]! - middle, -10, 25);
    spread[3] = clamp(spread[3]! - middle, -20, 10);
    spread[4] = clamp(spread[4]! - middle, -35, 10);
    spread[2] = 0;
    this.thumb(at, fy, fx, palmLength, curl, spread);

    const smooth = clamp01(s.handSmoothing);
    const minCutoff = lerp(6, 1, smooth), beta = lerp(0.05, 0.008, smooth);
    const q = clamp(h.palmConfidence, 0.3, 1);
    const run = (f: OneEuroFilter, v: number, cutoff: number, b: number): void => {
      f.minCutoff = cutoff;
      f.beta = b;
      if (fresh) f.reset(v);
      f.filter(v, dt, q);
    };
    [...fy.toArray(), ...fx.toArray()].forEach((v, i) => run(this.palm[i]!, v, minCutoff, beta * 40));
    curl.forEach((v, i) => run(this.curl[i]!, v * s.fingerGain, minCutoff, beta));
    spread.forEach((v, i) => run(this.spread[i]!, v, minCutoff * 0.7, beta));
  }

  /** 親指は、先が人差し指の付け根からどれだけ離れているかで、開いているか折りたたんでいるかを決める。 */
  private thumb(at: (i: number) => Vector3, fy: Vector3, fx: Vector3, palm: number, curl: Float32Array, spread: Float32Array): void {
    const v = at(HAND.thumbTip).clone().sub(at(HAND.indexMcp));
    const folded = clamp01((0.95 - Math.hypot(v.dot(fy), v.dot(fx)) / palm) / 0.65);
    const seg = (k: number): Vector3 => at(fingerPoint(0, k + 1)).clone().sub(at(fingerPoint(0, k)));
    curl[0] = folded * 40;
    curl[1] = folded * 35;
    curl[2] = Math.max(folded * 30, clamp(seg(1).angleTo(seg(2)) * RAD, 0, 80) * 0.8);
    const thumb = at(HAND.thumbTip).clone().sub(at(HAND.thumbCmc));
    spread[0] = clamp(thumb.angleTo(fy) * RAD - 30, -20, 35);
  }

  update(p: ArmPose, s: Settings, dt: number, upperLength: number, foreLength: number): void {
    for (const presence of [this.wrist, this.elbow, this.hand]) presence.update(dt);
    this.depthSeen += dt;
    const arms = s.armsEnabled, hand = s.fingersEnabled && this.hand.tracked;
    this.weight = fade(this.weight, arms && this.wrist.tracked, dt);
    this.elbowWeight = fade(this.elbowWeight, arms && this.elbow.tracked, dt);
    this.handWeight = fade(this.handWeight, arms && hand, dt);
    this.fingerWeight = fade(this.fingerWeight, hand, dt);
    this.depthWeight = moveTowards(this.depthWeight, this.depthSeen < 0.5 ? DEPTH_TRUST : 0, dt * 2);

    p.weight = smooth01(this.weight);
    p.elbowWeight = smooth01(this.elbowWeight);
    p.handWeight = smooth01(this.handWeight);
    p.fingerWeight = smooth01(this.fingerWeight);
    p.elbow.set(this.ex.value, this.ey.value);
    p.wrist.set(this.wx.value, this.wy.value);
    p.forearm.copy(p.wrist).sub(p.elbow).divideScalar(foreLength);
    p.elbow.divideScalar(upperLength);
    p.wrist.divideScalar(upperLength + foreLength);
    p.depthWeight = this.depthWeight;
    p.upperDepth = this.depthUpper.value;
    p.foreDepth = this.depthFore.value;
    if (this.palm[0]!.initialized) {
      const v = this.palm.map((f) => f.value);
      const fy = new Vector3(v[0], v[1], v[2]).normalize();
      const fx = reject(new Vector3(v[3], v[4], v[5]), fy).normalize();
      if (fy.lengthSq() > 0.5 && fx.lengthSq() > 0.5) {
        p.handForward.copy(fy);
        p.handAcross.copy(fx);
      }
    }
    for (let i = 0; i < 15; i++) p.curl[i] = this.curl[i]!.value;
    for (let i = 0; i < 5; i++) p.spread[i] = this.spread[i]!.value;
  }
}
