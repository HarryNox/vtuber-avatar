import { defaultCalibration, type Calibration, type Settings } from '../app/settings';
import { neutralPose, type AvatarPose } from '../avatar/pose';
import type { FaceObservation } from './faceObservation';
import { SmoothDamp, clamp, clamp01, deltaAngle, lerp, moveTowards, smooth01, softClamp } from './math';
import { OneEuroFilter } from './oneEuro';

/** 手で隠れている度合い（0〜1）。目は画像の左右。 */
export interface Occlusion {
  eyeLeft: number;
  eyeRight: number;
  mouth: number;
}

const LOST_DELAY = 0.35;
const RETURN_SECONDS = 0.9;
/**
 * モデルの答える角度を実際の角度に合わせる倍率。顔立ち 6 種とカメラの画角・距離 3 通りの、角度の分かっている映像で測った平均。
 * モデルは平均的な顔の形に当てはめて角度を出すので、上下は顔立ちによって 1 割ほどずれが残る（感度の設定で合わせられる）。
 */
export const YAW_SCALE = 0.935, PITCH_SCALE = 1.18;
const MAX_ROLL = 55;
const MAX_YAW = 75;
const OUTPUT_SMOOTH_TIME = 0.04;
const CALIBRATION_SECONDS = 1.2;
/** しっかり閉じたときに、モデルのまばたきの値が最低でも届く大きさ。 */
const BLINK_CLOSED = 0.62;
/** そのときの縦横比の、開いているときに対する割合。 */
const CLOSED_RATIO = 0.35;

/** 顔の計測値を、平滑化と補正をかけてアバターの目標値にする。 */
export class FaceSolver {
  lostSeconds = 999;
  last: FaceObservation | null = null;
  cameraMouthOpen = 0;
  /** -1（すぼめる）〜 1（横に引く）。 */
  cameraMouthWide = 0;

  private readonly yaw = new OneEuroFilter(1.5, 0.02);
  private readonly pitch = new OneEuroFilter(1.5, 0.02);
  private readonly roll = new OneEuroFilter(1.5, 0.02);
  private readonly leanX = new OneEuroFilter(0.8, 0.5);
  private readonly leanZ = new OneEuroFilter(0.6, 0.5);
  private readonly eyeL = new OneEuroFilter(6, 2);
  private readonly eyeR = new OneEuroFilter(6, 2);
  private readonly brow = new OneEuroFilter(1.2, 0.5);
  private readonly mouth = new OneEuroFilter(5, 1.5);
  private readonly wide = new OneEuroFilter(2, 0.5);
  private readonly gazeX = new OneEuroFilter(1, 0.3);
  private readonly gazeY = new OneEuroFilter(0.8, 0.3);

  // 個人差とカメラの差をならす基準値。キャリブレーションで決まり、使っている間も少しずつ合わせる。
  private eyeRefL = 0;
  private eyeRefR = 0;
  private blinkRefL = 0.25;
  private blinkRefR = 0.25;
  private browRef = 0;
  private mouthClosedRef = 0;
  private mouthWidthRef = 0;

  private lastTime = -1;
  private weight = 0;
  private outliers = 0;
  private hasValue = false;

  private calibrationLeft = 0;
  private samples: FaceObservation[] = [];
  private calibrationDone: ((c: Calibration | null) => void) | null = null;

  private readonly pose = neutralPose();
  private readonly damp = {
    headYaw: new SmoothDamp(OUTPUT_SMOOTH_TIME), headPitch: new SmoothDamp(OUTPUT_SMOOTH_TIME), headRoll: new SmoothDamp(OUTPUT_SMOOTH_TIME),
    leanRoll: new SmoothDamp(OUTPUT_SMOOTH_TIME), leanPitch: new SmoothDamp(OUTPUT_SMOOTH_TIME),
    lookYaw: new SmoothDamp(OUTPUT_SMOOTH_TIME), lookPitch: new SmoothDamp(OUTPUT_SMOOTH_TIME), browUp: new SmoothDamp(OUTPUT_SMOOTH_TIME),
  };
  private autoBlinkTimer = 3;
  private autoBlinkPhase = -1;

  constructor(calibration: Calibration = defaultCalibration(), private readonly random: () => number = Math.random) {
    this.resetReference(calibration);
  }

  get tracking(): boolean {
    return this.weight > 0.5;
  }

  get calibrating(): boolean {
    return this.calibrationLeft > 0;
  }

  resetReference(c: Calibration): void {
    this.eyeRefL = c.eyeLeft;
    this.eyeRefR = c.eyeRight;
    this.browRef = c.brow;
    this.mouthClosedRef = c.mouthOpen;
    this.mouthWidthRef = c.mouthWidth;
  }

  startCalibration(done: (c: Calibration | null) => void): void {
    this.calibrationLeft = CALIBRATION_SECONDS;
    this.samples = [];
    this.calibrationDone = done;
  }

  observe(o: FaceObservation, s: Settings, occlusion: Occlusion = { eyeLeft: 0, eyeRight: 0, mouth: 0 }): void {
    this.last = o;
    if (!o.found) return;
    const c = s.calibration;
    const dt = this.lastTime < 0 ? 1 / 30 : clamp((o.time - this.lastTime) / 1000, 1 / 120, 0.25);
    const fresh = this.lostSeconds > LOST_DELAY;

    const yaw = deltaAngle(c.yaw, o.yaw) * YAW_SCALE, pitch = deltaAngle(c.pitch, o.pitch) * PITCH_SCALE, roll = deltaAngle(c.roll, o.roll);
    if (Math.abs(roll) > MAX_ROLL || Math.abs(yaw) > MAX_YAW) return;
    if (this.hasValue && !fresh) {
      const jump = Math.max(Math.abs(yaw - this.yaw.value), Math.abs(pitch - this.pitch.value), Math.abs(roll - this.roll.value));
      if (jump > 35 * Math.max(1, dt * 30) && this.outliers < 3) {
        this.outliers++;
        return;
      }
    }
    this.outliers = 0;
    this.lastTime = o.time;
    this.lostSeconds = 0;

    this.configure(s);
    const covered = Math.max(occlusion.eyeLeft, occlusion.eyeRight, occlusion.mouth);
    if (this.calibrationLeft > 0 && covered < 0.3) this.samples.push(o);
    // 手が顔に重なると、隠れた点は推測になる。動きを控えめにして、手につられて頭が揺れないようにする。
    const q = clamp(o.quality * (1 - 0.65 * covered), 0.15, 1);
    if (fresh || !this.hasValue) {
      this.yaw.reset(yaw);
      this.pitch.reset(pitch);
      this.roll.reset(roll);
    }
    this.yaw.filter(yaw, dt, q);
    this.pitch.filter(pitch, dt, q);
    this.roll.filter(roll, dt, q);

    this.leanX.filter(clamp(((o.faceX - c.faceX) / Math.max(0.02, c.faceScale)) * 0.12, -1.5, 1.5), dt, q);
    this.leanZ.filter(clamp(o.faceScale / Math.max(0.01, c.faceScale) - 1, -0.5, 0.5), dt, q);
    this.observeEyes(o, s, occlusion, dt);

    if (occlusion.eyeLeft < 0.5 && occlusion.eyeRight < 0.5) {
      this.browRef = lerp(this.browRef, o.brow, dt * 0.01);
      const delta = (o.brow - this.browRef) / 0.07;
      this.brow.filter((Math.sign(delta) * Math.max(0, Math.abs(delta) - 0.25)) / 0.75, dt, q);
    }
    this.observeMouth(o, s, dt, q * (1 - 0.85 * occlusion.mouth));

    if (Math.min(this.eyeL.value, this.eyeR.value) > 0.6 && Math.max(occlusion.eyeLeft, occlusion.eyeRight) < 0.5) {
      this.gazeX.filter(o.gazeX - c.gazeX, dt, q);
      this.gazeY.filter(o.gazeY - c.gazeY, dt, q);
    }
    this.hasValue = true;
  }

  private observeEyes(o: FaceObservation, s: Settings, occlusion: Occlusion, dt: number): void {
    // 頭を上下に傾けると、カメラを見続ける目のまぶたの開きも変わる（下を向くと上目づかいで大きく開く）。
    const comp = 1 / (1 + 0.0034 * clamp(this.pitch.value, -30, 30));
    const l = o.eyeLeft * comp, r = o.eyeRight * comp;
    const trust = o.quality;
    if (occlusion.eyeLeft < 0.5) {
      this.eyeRefL = clamp(quantile(this.eyeRefL, l, 0.85, this.eyeRefL * 0.35 * dt), 0.12, 0.6);
      this.blinkRefL = clamp(quantile(this.blinkRefL, o.blinkLeft, 0.3, 0.15 * dt), 0, 0.42);
      this.eyeL.filter(openness(l / this.eyeRefL, o.blinkLeft, this.blinkRefL, s), dt, trust);
    }
    if (occlusion.eyeRight < 0.5) {
      this.eyeRefR = clamp(quantile(this.eyeRefR, r, 0.85, this.eyeRefR * 0.35 * dt), 0.12, 0.6);
      this.blinkRefR = clamp(quantile(this.blinkRefR, o.blinkRight, 0.3, 0.15 * dt), 0, 0.42);
      this.eyeR.filter(openness(r / this.eyeRefR, o.blinkRight, this.blinkRefR, s), dt, trust);
    }
    // 片目だけ隠れているときは、見えている目に合わせる。
    if (occlusion.eyeLeft >= 0.5 && occlusion.eyeRight < 0.5) this.eyeL.filter(this.eyeR.value, dt);
    if (occlusion.eyeRight >= 0.5 && occlusion.eyeLeft < 0.5) this.eyeR.filter(this.eyeL.value, dt);
  }

  private observeMouth(o: FaceObservation, s: Settings, dt: number, q: number): void {
    this.mouthClosedRef = lerp(this.mouthClosedRef, o.mouthOpen, dt * (o.mouthOpen < this.mouthClosedRef ? 0.5 : 0.004));
    this.mouth.filter(clamp01(((o.mouthOpen - this.mouthClosedRef - 0.004) / 0.085) * s.mouthGain), dt, q);
    this.mouthWidthRef = lerp(this.mouthWidthRef, o.mouthWidth, dt * 0.01);
    const width = clamp((o.mouthWidth / Math.max(0.1, this.mouthWidthRef) - 1) / 0.12, -1, 1);
    this.wide.filter(width > 0.3 ? width : Math.min(width, -0.9 * o.mouthRound), dt, q);
  }

  private configure(s: Settings): void {
    const h = clamp01(s.headSmoothing);
    for (const f of [this.yaw, this.pitch, this.roll]) {
      f.minCutoff = lerp(4, 0.5, h);
      f.beta = lerp(0.24, 0.04, h);
    }
    // 上下は倍率を掛けた分だけ揺れも大きくなるので、止まっているときの平滑化を強め、動いたときの追従を速める。
    this.pitch.minCutoff *= 0.4;
    this.pitch.beta *= 1.2;
    const f = clamp01(s.faceSmoothing);
    this.mouth.minCutoff = lerp(9, 2.5, f);
    this.eyeL.minCutoff = this.eyeR.minCutoff = lerp(10, 3.5, f);
    this.brow.minCutoff = lerp(2.5, 0.6, f);
    this.gazeX.minCutoff = this.gazeY.minCutoff = lerp(2, 0.5, f);
  }

  private finishCalibration(): void {
    const done = this.calibrationDone;
    const list = this.samples;
    this.calibrationDone = null;
    this.samples = [];
    if (list.length < 5) {
      done?.(null);
      return;
    }
    // まばたきや一瞬の乱れに引っぱられないように、平均ではなく中央値を使う。
    const median = (pick: (o: FaceObservation) => number): number => {
      const v = list.map(pick).sort((a, b) => a - b);
      return v[v.length >> 1]!;
    };
    const c = defaultCalibration();
    c.valid = true;
    c.yaw = median((o) => o.yaw);
    c.pitch = median((o) => o.pitch);
    c.roll = median((o) => o.roll);
    c.eyeLeft = Math.max(0.12, median((o) => o.eyeLeft));
    c.eyeRight = Math.max(0.12, median((o) => o.eyeRight));
    c.brow = median((o) => o.brow);
    c.mouthOpen = median((o) => o.mouthOpen);
    c.mouthWidth = median((o) => o.mouthWidth);
    c.gazeX = median((o) => o.gazeX);
    c.gazeY = median((o) => o.gazeY);
    c.faceX = median((o) => o.faceX);
    c.faceScale = median((o) => o.faceScale);
    this.resetReference(c);
    this.blinkRefL = median((o) => o.blinkLeft);
    this.blinkRefR = median((o) => o.blinkRight);
    for (const f of [this.yaw, this.pitch, this.roll, this.gazeX, this.gazeY]) f.reset(0);
    done?.(c);
  }

  update(s: Settings, dt: number): AvatarPose {
    this.lostSeconds += dt;
    if (this.calibrationLeft > 0) {
      this.calibrationLeft -= dt;
      if (this.calibrationLeft <= 0) this.finishCalibration();
    }
    const target = this.hasValue && this.lostSeconds < LOST_DELAY ? 1 : 0;
    this.weight = moveTowards(this.weight, target, target > this.weight ? dt / 0.25 : dt / RETURN_SECONDS);
    const w = smooth01(this.weight);
    const mirror = s.mirror ? 1 : -1;
    const gaze = s.gazeEnabled ? w * s.gazeGain : 0;

    let openL = this.eyeL.initialized ? this.eyeL.value : 1;
    let openR = this.eyeR.initialized ? this.eyeR.value : 1;
    if (s.linkEyes && !(Math.abs(openL - openR) > 0.55 && Math.min(openL, openR) < 0.2)) openL = openR = (openL + openR) / 2;
    const auto = this.autoBlink(s, dt);
    const blinkL = lerp(auto, shapeBlink(1 - openL), w), blinkR = lerp(auto, shapeBlink(1 - openR), w);
    // 画像の左の目は本人の右目。ミラーのときは、画面で同じ側に見えるアバターの左目に対応する。
    const p = this.pose;
    p.blinkLeft = s.mirror ? blinkL : blinkR;
    p.blinkRight = s.mirror ? blinkR : blinkL;

    p.headYaw = this.damp.headYaw.update(softClamp(this.yaw.value * s.headYawGain, 60) * mirror * w, dt);
    p.headPitch = this.damp.headPitch.update(softClamp(this.pitch.value * s.headPitchGain, 35) * w, dt);
    p.headRoll = this.damp.headRoll.update(softClamp(this.roll.value * s.headRollGain, 30) * mirror * w, dt);
    p.leanRoll = this.damp.leanRoll.update(-this.leanX.value * mirror * 6 * s.bodyLean * w, dt);
    p.leanPitch = this.damp.leanPitch.update(this.leanZ.value * 10 * s.bodyLean * w, dt);
    p.browUp = this.damp.browUp.update(clamp(this.brow.value * s.browGain, -1, 1) * w, dt);
    p.lookYaw = this.damp.lookYaw.update(clamp(this.gazeX.value * 45 * gaze, -25, 25) * mirror * (1 - Math.max(blinkL, blinkR)), dt);
    p.lookPitch = this.damp.lookPitch.update(clamp(this.gazeY.value * 22 * gaze, -15, 15), dt);
    p.trackingWeight = w;
    this.cameraMouthOpen = this.mouth.value * w;
    this.cameraMouthWide = this.wide.value * w;
    return p;
  }

  private autoBlink(s: Settings, dt: number): number {
    if (!s.autoBlinkWhenLost) return 0;
    if (this.autoBlinkPhase >= 0) {
      this.autoBlinkPhase += dt / 0.16;
      if (this.autoBlinkPhase >= 1) {
        this.autoBlinkPhase = -1;
        this.autoBlinkTimer = 2.5 + this.random() * 3.5;
        return 0;
      }
      return Math.sin(this.autoBlinkPhase * Math.PI);
    }
    this.autoBlinkTimer -= dt;
    if (this.autoBlinkTimer <= 0) this.autoBlinkPhase = 0;
    return 0;
  }
}

/** 値の q 分位点をゆっくり追う。まばたきのような短い変化には引っぱられない。 */
function quantile(reference: number, value: number, q: number, rate: number): number {
  return value > reference ? Math.min(value, reference + rate * q) : Math.max(value, reference - rate * (1 - q));
}

/** 目の開き（0 = 閉、1 = 開）。まぶたの点から測った縦横比と、モデルのまばたきの値の両方を使う。 */
function openness(ratio: number, blink: number, blinkRef: number, s: Settings): number {
  const fromBlink = 1 - ((1 - CLOSED_RATIO) * (blink - blinkRef)) / Math.max(0.1, BLINK_CLOSED - blinkRef);
  const value = 0.6 * ratio + 0.4 * fromBlink;
  const ease = clamp01(s.eyeCloseEase);
  const closeAt = ease < 0.4 ? lerp(0.22, 0.44, ease / 0.4) : lerp(0.44, 0.68, (ease - 0.4) / 0.6);
  return clamp01((value - closeAt) / 0.22);
}

function shapeBlink(blink: number): number {
  return blink > 0.82 ? 1 : smooth01(blink / 0.82);
}

