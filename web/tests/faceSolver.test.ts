import { describe, expect, it } from 'vitest';
import { defaultSettings, type Calibration, type Settings } from '../src/app/settings';
import type { FaceObservation } from '../src/tracking/faceObservation';
import { matrixAngles, observeFace } from '../src/tracking/faceObservation';
import { FaceSolver, PITCH_SCALE, YAW_SCALE, type Occlusion } from '../src/tracking/faceSolver';
import { faceObservation, gaussian, std } from './helpers';

const FRAME = 1000 / 30;

/** 1 コマごとに認識 1 回・描画 2 回を進める。 */
class Runner {
  time = 0;
  readonly solver: FaceSolver;
  constructor(readonly s: Settings = defaultSettings()) {
    this.solver = new FaceSolver(s.calibration, () => 0.5);
  }
  step(over: Partial<FaceObservation> | null, occlusion?: Occlusion): ReturnType<FaceSolver['update']> {
    this.time += FRAME;
    if (over) this.solver.observe(faceObservation(this.time, over), this.s, occlusion);
    this.solver.update(this.s, FRAME / 2000);
    return this.solver.update(this.s, FRAME / 2000);
  }
  run(n: number, over: Partial<FaceObservation> | null, occlusion?: Occlusion): ReturnType<FaceSolver['update']> {
    let p = this.solver.update(this.s, 0);
    for (let i = 0; i < n; i++) p = this.step(over, occlusion);
    return { ...p };
  }
}

describe('顔の向き', () => {
  it('行列から yaw・pitch・roll を取り出す', () => {
    const y = 0.3;
    const m = [Math.cos(y), 0, -Math.sin(y), 0, 0, 1, 0, 0, Math.sin(y), 0, Math.cos(y), 0, 0, 0, 0, 1];
    const a = matrixAngles(m);
    expect(a.yaw).toBeCloseTo((0.3 * 180) / Math.PI);
    expect(a.pitch).toBeCloseTo(0);
    expect(a.roll).toBeCloseTo(0);
  });

  it('感度 1 で実際と同じ角度になり、ミラーで左右が入れ替わる', () => {
    const r = new Runner();
    const p = r.run(60, { yaw: 25 / YAW_SCALE, pitch: 10 / PITCH_SCALE, roll: 12 });
    expect(p.headYaw).toBeCloseTo(25, 0);
    expect(p.headPitch).toBeCloseTo(10, 0);
    expect(p.headRoll).toBeCloseTo(12, 0);
    const s = defaultSettings();
    s.mirror = false;
    const q = new Runner(s).run(60, { yaw: 25 / YAW_SCALE, pitch: 10 / PITCH_SCALE, roll: 12 });
    expect(q.headYaw).toBeCloseTo(-25, 0);
    expect(q.headPitch).toBeCloseTo(10, 0);
    expect(q.headRoll).toBeCloseTo(-12, 0);
  });

  it('止まっているときの揺れを抑え、振り向きには 0.15 秒以内に追いつく', () => {
    const r = new Runner(), noise = gaussian(3);
    const out: number[] = [];
    for (let i = 0; i < 300; i++) out.push(r.step({ yaw: noise() * 0.4 }).headYaw);
    expect(std(out.slice(60))).toBeLessThan(0.2);
    let frames = 0;
    while (r.step({ yaw: 30 }).headYaw < 24 && frames < 60) frames++;
    expect(frames * FRAME).toBeLessThan(150);
  });

  it('一瞬だけの飛び値を無視する', () => {
    const r = new Runner();
    r.run(30, { yaw: 0 });
    expect(Math.abs(r.step({ yaw: 70 }).headYaw)).toBeLessThan(0.5);
  });

  it('信頼度が低いときは動きが控えめになる', () => {
    const after = (quality: number): number => {
      const r = new Runner();
      r.run(30, { yaw: 0 });
      return r.run(2, { yaw: 15, quality }).headYaw;
    };
    expect(after(0.25)).toBeLessThan(after(1) * 0.6);
  });

  it('見失うと正面へなめらかに戻り、自動でまばたきする', () => {
    const r = new Runner();
    let last = r.run(60, { yaw: 30 }).headYaw, maxStep = 0, blinked = false;
    for (let i = 0; i < 300; i++) {
      const p = r.step(null);
      maxStep = Math.max(maxStep, Math.abs(p.headYaw - last));
      last = p.headYaw;
      blinked ||= p.blinkLeft > 0.8;
    }
    expect(last).toBeCloseTo(0, 1);
    expect(maxStep).toBeLessThan(3);
    expect(blinked).toBe(true);
    expect(r.solver.tracking).toBe(false);
  });
});

describe('目', () => {
  const closed = { eyeLeft: 0.1, eyeRight: 0.1, blinkLeft: 0.64, blinkRight: 0.64 };

  it('まばたきで閉じ、開くと戻る', () => {
    const r = new Runner();
    expect(r.run(60, {}).blinkLeft).toBeLessThan(0.05);
    expect(r.run(3, closed).blinkLeft).toBeGreaterThan(0.95);
    expect(r.run(6, {}).blinkLeft).toBeLessThan(0.05);
  });

  it('薄目では、閉じにくい設定なら開いたまま、閉じやすい設定なら閉じる', () => {
    const squint = { eyeLeft: 0.17, eyeRight: 0.17, blinkLeft: 0.42, blinkRight: 0.42 };
    const at = (ease: number): number => {
      const s = defaultSettings();
      s.eyeCloseEase = ease;
      const r = new Runner(s);
      r.run(60, {});
      return r.run(6, squint).blinkLeft;
    };
    expect(at(0)).toBeLessThan(0.05);
    expect(at(1)).toBeGreaterThan(0.9);
  });

  it('ウインクは片目だけ閉じる。ミラーでは画面の同じ側の目になる', () => {
    const wink = { eyeLeft: 0.09, blinkLeft: 0.68 };
    const r = new Runner();
    r.run(60, {});
    const p = r.run(6, wink);
    expect(p.blinkLeft).toBeGreaterThan(0.9);
    expect(p.blinkRight).toBeLessThan(0.1);
  });

  it('手で隠れた目は、見えている目に合わせる', () => {
    const r = new Runner();
    r.run(60, {});
    const p = r.run(10, { eyeLeft: 0.02, blinkLeft: 0.9 }, { eyeLeft: 1, eyeRight: 0, mouth: 0 });
    expect(p.blinkLeft).toBeLessThan(0.1);
  });

  it('長く目を閉じていても、開いているときの基準がほとんど下がらない', () => {
    const r = new Runner();
    r.run(60, {});
    r.run(60, closed);
    expect(r.run(1, closed).blinkLeft).toBeGreaterThan(0.95);
    expect(r.run(10, {}).blinkLeft).toBeLessThan(0.05);
  });
});

describe('口・隠れ・キャリブレーション', () => {
  it('口の開きと、すぼめ・横引きを区別する', () => {
    const r = new Runner();
    r.run(30, {});
    r.run(15, { mouthOpen: 0.08, mouthRound: 1, mouthWidth: 0.6 });
    expect(r.solver.cameraMouthOpen).toBeGreaterThan(0.7);
    expect(r.solver.cameraMouthWide).toBeLessThan(-0.6);
    r.run(20, { mouthWidth: 1.02 });
    expect(r.solver.cameraMouthWide).toBeGreaterThan(0.5);
    expect(r.solver.cameraMouthOpen).toBeLessThan(0.05);
  });

  it('口が手で隠れている間は、口の値に引っぱられない', () => {
    const r = new Runner();
    r.run(30, {});
    r.run(3, { mouthOpen: 0.2 }, { eyeLeft: 0, eyeRight: 0, mouth: 1 });
    expect(r.solver.cameraMouthOpen).toBeLessThan(0.4);
  });

  it('登録した向きが正面になる', () => {
    const r = new Runner();
    r.run(30, { yaw: 8, pitch: -6 });
    let result: Calibration | null = null;
    r.solver.startCalibration((c) => {
      result = c;
    });
    r.run(45, { yaw: 8, pitch: -6 });
    expect(result).not.toBeNull();
    r.s.calibration = result!;
    const p = r.run(60, { yaw: 8, pitch: -6 });
    expect(p.headYaw).toBeCloseTo(0, 1);
    expect(p.headPitch).toBeCloseTo(0, 1);
  });

  it('顔が映らないまま登録すると失敗を返す', () => {
    const r = new Runner();
    let called: Calibration | null | undefined;
    r.solver.startCalibration((c) => {
      called = c;
    });
    r.run(60, null);
    expect(called).toBeNull();
  });

  it('認識結果が空でも観測値を作れる', () => {
    const empty = new Float32Array(0);
    const o = observeFace({ role: 'face', time: 1, width: 640, height: 480, processMs: 1, found: false, landmarks: empty, matrix: empty, blend: empty,
      brightness: 3, gain: 1, noise: 0, smoothed: false });
    expect(o.found).toBe(false);
    expect(o.brightness).toBe(3);
  });
});
