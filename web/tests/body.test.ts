import { Vector3 } from 'three';
import { describe, expect, it } from 'vitest';
import { defaultSettings, type Settings } from '../src/app/settings';
import { BodyRig, twoBoneIK, type Capsule } from '../src/avatar/bodyRig';
import { BodyPose, neutralPose } from '../src/avatar/pose';
import { limitWrist, rotAxis, rotX, twistAngle } from '../src/avatar/quat';
import { applyBase } from '../src/avatar/restPose';
import { RigModel } from '../src/avatar/rigModel';
import { observeBody } from '../src/tracking/bodyObservation';
import { BodySolver } from '../src/tracking/bodySolver';
import type { HandRaw } from '../src/tracking/raw';
import { bodyRaw, gaussian, restSkeleton, type Person } from './helpers';

const FRAME = 1000 / 30;
const TORSO: Capsule[] = [
  { bone: 'chest', a: new Vector3(-0.05, 0.02, 0), b: new Vector3(0.05, 0.02, 0), radius: 0.1 },
  { bone: 'spine', a: new Vector3(-0.05, 0.02, 0), b: new Vector3(0.05, 0.02, 0), radius: 0.1 },
];
const HEAD = { center: new Vector3(0, 0.1, 0.01), radius: 0.11 };

class Runner {
  time = 0;
  readonly solver = new BodySolver();
  readonly model = new RigModel(restSkeleton());
  readonly rig = new BodyRig(this.model, TORSO, HEAD);
  minClearance = Infinity;
  maxSpeed = 0;
  constructor(readonly s: Settings = defaultSettings()) {
    s.idleMotion = 0;
    s.breathing = 0;
  }
  run(n: number, person: Person | null, hands: HandRaw[] = []): BodyPose {
    for (let i = 0; i < n; i++) {
      this.time += FRAME;
      if (person) this.solver.observe(observeBody({ ...bodyRaw(this.time, person), hands }), this.s, 0);
      this.solver.update(this.s, FRAME / 1000);
      applyBase(this.model, neutralPose(), this.solver.pose, this.s, 0, this.rig.shoulderWidth);
      this.rig.apply(this.solver.pose, this.s, FRAME / 1000);
      this.minClearance = Math.min(this.minClearance, this.rig.minClearance);
      this.maxSpeed = Math.max(this.maxSpeed, this.rig.maxAngularSpeed);
    }
    return this.solver.pose;
  }
}

/** 指を伸ばした手。画像では指先が上、手のひらがカメラを向く本人の右手。 */
function openHand(curl = 0): HandRaw {
  const landmarks = new Float32Array(63), world = new Float32Array(63);
  const put = (i: number, x: number, y: number, z: number): void => {
    world.set([x, -y, -z], i * 3);
    landmarks.set([0.3 + x * 1.2, 0.5 - y * 2.1, -z], i * 3);
  };
  put(0, 0, 0, 0);
  for (let k = 0; k < 4; k++) put(1 + k, 0.025 + 0.02 * k, 0.02 + 0.018 * k, 0);
  for (let f = 1; f < 5; f++) {
    let x = 0.03 - 0.018 * (f - 1), y = 0.09, z = 0, angle = 0;
    x = Number(x.toFixed(4));
    put(1 + f * 4, x, y, z);
    for (let k = 1; k < 4; k++) {
      angle += curl;
      y += 0.03 * Math.cos(angle);
      z += 0.03 * Math.sin(angle);
      put(1 + f * 4 + k, x, y, z);
    }
  }
  return { chirality: 1, score: 0.95, landmarks, world };
}

describe('骨格', () => {
  it('2 ボーン IK は骨の長さを保って目標に届く', () => {
    const s = new Vector3(0.1, 1.3, 0), target = new Vector3(0.2, 1.4, 0.3);
    const { elbow, wrist } = twoBoneIK(s, target, new Vector3(0.3, 1, 0), 0.24, 0.22);
    expect(elbow.distanceTo(s)).toBeCloseTo(0.24, 5);
    expect(wrist.distanceTo(elbow)).toBeCloseTo(0.22, 5);
    expect(wrist.distanceTo(target)).toBeLessThan(1e-5);
  });

  it('届かない目標には、腕を伸ばした向きで近づく', () => {
    const { wrist } = twoBoneIK(new Vector3(), new Vector3(0, 5, 0), new Vector3(1, 0, 0), 0.24, 0.22);
    expect(wrist.y).toBeCloseTo(0.46, 2);
  });

  it('途中の骨が無いモデルでも、親子の位置が正しい', () => {
    const rest = restSkeleton();
    rest.delete('upperChest');
    rest.delete('leftShoulder');
    const m = new RigModel(rest);
    expect(m.position('leftHand').distanceTo(rest.get('leftHand')!)).toBeLessThan(1e-9);
    m.set('chest', rotX(90));
    expect(m.position('head').z).toBeGreaterThan(0.3);
  });

  it('手首の回転を可動域に収める', () => {
    const axis = new Vector3(1, 0, 0);
    expect(twistAngle(rotAxis(axis, 130), axis)).toBeCloseTo(130);
    expect(twistAngle(limitWrist(rotAxis(axis, 130), axis), axis)).toBeCloseTo(50);
    const q = limitWrist(rotAxis(new Vector3(0, 0, 1), 120), axis);
    expect((2 * Math.acos(q.w) * 180) / Math.PI).toBeCloseTo(75, 1);
  });

  it('待機ポーズでは、両手が体の横に下りて左右対称になる', () => {
    const r = new Runner();
    r.run(1, null);
    const l = r.model.position('leftHand'), rr = r.model.position('rightHand');
    expect(l.y).toBeLessThan(1.05);
    expect(l.x).toBeGreaterThan(0.1);
    expect(l.x).toBeCloseTo(-rr.x, 5);
    expect(l.z).toBeCloseTo(rr.z, 5);
    expect(l.z).toBeGreaterThan(0);
  });
});

describe('上半身と腕', () => {
  it('ミラーでは、本人の右手を上げるとアバターの左手（画面の同じ側）が上がる', () => {
    const r = new Runner();
    const p = r.run(60, { elbowR: [0.25, 0.7], wristR: [0.22, 0.35] });
    expect(p.left.weight).toBeGreaterThan(0.95);
    expect(r.model.position('leftHand').y).toBeGreaterThan(1.4);
    expect(r.model.position('leftHand').x).toBeGreaterThan(0.12);
    expect(r.model.position('rightHand').y).toBeLessThan(1.4);
  });

  it('ミラーを切ると、本人の右手でアバターの右手が上がる', () => {
    const s = defaultSettings();
    s.mirror = false;
    const r = new Runner(s);
    r.run(60, { elbowR: [0.25, 0.7], wristR: [0.22, 0.35] });
    expect(r.model.position('rightHand').y).toBeGreaterThan(1.4);
    expect(r.model.position('rightHand').x).toBeLessThan(-0.12);
  });

  it('見失った腕は、少し保ってから待機ポーズへ戻る', () => {
    const r = new Runner();
    r.run(60, { wristR: [0.22, 0.35] });
    expect(r.run(9, null).left.weight).toBeGreaterThan(0.95);
    expect(r.run(60, null).left.weight).toBe(0);
    expect(r.maxSpeed).toBeLessThanOrEqual(900.5);
  });

  it('自信の無い腕は動かさない', () => {
    expect(new Runner().run(60, { armVisibility: 0.2 }).left.weight).toBe(0);
  });

  it('手を胸や顔に重ねても、胴と頭にめり込まない', () => {
    const r = new Runner();
    for (let i = 0; i < 90; i++) {
      const y = 0.75 - 0.4 * (i / 90);
      r.run(1, { elbowR: [0.33, 0.85], wristR: [0.5, y], elbowL: [0.67, 0.85], wristL: [0.5, y] });
    }
    expect(r.solver.pose.left.weight).toBeGreaterThan(0.95);
    expect(r.minClearance).toBeGreaterThan(-0.02);
  });

  it('奥行きの推定が後ろを指していても、映っている手は体の前に出る', () => {
    const r = new Runner(), pose = new BodyPose();
    pose.torsoWeight = 1;
    for (const [arm, side] of [[pose.left, 1], [pose.right, -1]] as const) {
      arm.weight = arm.elbowWeight = arm.depthWeight = 1;
      arm.elbow.set(side * 0.2, -0.95);
      arm.forearm.set(-side * 0.8, 0.2);
      arm.wrist.set(-side * 0.25, -0.4);
      arm.upperDepth = -0.3;
      arm.foreDepth = -0.6;
    }
    for (let i = 0; i < 60; i++) {
      applyBase(r.model, neutralPose(), pose, r.s, 0, r.rig.shoulderWidth);
      r.rig.apply(pose, r.s, 1 / 60);
    }
    for (const hand of ['leftHand', 'rightHand'] as const) expect(r.model.position(hand).z).toBeGreaterThan(0.1);
  });

  it('手が体や頭を何度も横切っても、めり込まず、関節の速さの上限も超えない', () => {
    const random = gaussian(7);
    const r = new Runner();
    const pose = new BodyPose();
    for (let i = 0; i < 6000; i++) {
      if (i % 20 === 0)
        for (const [arm, side] of [[pose.left, 1], [pose.right, -1]] as const) {
          arm.weight = random() > -1 ? 1 : 0;
          arm.elbowWeight = random() > 0 ? 1 : 0;
          arm.handWeight = random() > 0 ? 1 : 0;
          arm.elbow.set(side * (0.2 + 0.5 * random()), -0.5 + 0.5 * random()).clampLength(0, 1);
          arm.forearm.set(-side * 0.6 + 0.5 * random(), 0.3 + 0.6 * random()).clampLength(0, 1);
          arm.wrist.set(-side * 0.3 + 0.3 * random(), 0.1 + 0.4 * random()).clampLength(0, 1);
          arm.handForward.set(random(), random(), random()).normalize();
          arm.handAcross.set(random(), random(), random()).cross(arm.handForward).normalize();
        }
      const face = { ...neutralPose(), headYaw: 40 * Math.sin(i / 17), headPitch: 20 * Math.sin(i / 23), headRoll: 15 * Math.sin(i / 31) };
      applyBase(r.model, face, pose, r.s, i / 60, r.rig.shoulderWidth);
      r.rig.apply(pose, r.s, 1 / 60);
      if (i === 0) continue;
      r.minClearance = Math.min(r.minClearance, r.rig.minClearance);
      r.maxSpeed = Math.max(r.maxSpeed, r.rig.maxAngularSpeed);
    }
    expect(r.minClearance).toBeGreaterThanOrEqual(0);
    expect(r.maxSpeed).toBeLessThan(901);
  });

  it('体を傾けると胴が同じ側へ傾き、切るとその動きが消える', () => {
    const lean: Person = { shoulderL: [0.62, 0.56], shoulderR: [0.38, 0.64] };
    const r = new Runner();
    r.run(15, {});
    const p = r.run(60, lean);
    expect(p.torsoWeight).toBeGreaterThan(0.95);
    expect(p.roll).toBeGreaterThan(4);
    r.s.upperBodyEnabled = false;
    expect(r.run(60, lean).torsoWeight).toBe(0);
  });

  it('肩をすくめると肩が上がる', () => {
    const r = new Runner();
    r.run(15, {});
    const before = r.model.position('leftUpperArm').y;
    r.run(60, { shoulderL: [0.62, 0.55], shoulderR: [0.38, 0.55] });
    expect(r.model.position('leftUpperArm').y).toBeGreaterThan(before + 0.004);
  });
});

describe('手と指', () => {
  const person: Person = { elbowR: [0.28, 0.8], wristR: [0.3, 0.5] };

  it('開いた手では指が伸び、握ると曲がる', () => {
    const r = new Runner();
    const open = Array.from(r.run(40, person, [openHand(0)]).left.curl);
    expect(r.solver.pose.left.fingerWeight).toBeGreaterThan(0.95);
    expect(Math.max(...open.slice(3))).toBeLessThan(15);
    const fist = Array.from(r.run(40, person, [openHand(1.2)]).left.curl);
    expect(Math.min(fist[3]!, fist[6]!, fist[9]!, fist[12]!)).toBeGreaterThan(50);
    expect(Math.min(fist[4]!, fist[7]!)).toBeGreaterThan(50);
  });

  it('手のひらをカメラへ向けると、アバターの手のひらも前を向く', () => {
    const r = new Runner();
    r.run(60, person, [openHand(0)]);
    const p = r.solver.pose.left;
    expect(p.handForward.y).toBeGreaterThan(0.9);
    // 左手の手のひらの向き = 指の向き × 親指の側。
    const palm = new Vector3().crossVectors(p.handForward, p.handAcross);
    expect(palm.z).toBeGreaterThan(0.8);
  });

  it('手指を切ると、指だけが待機の形に戻る', () => {
    const r = new Runner();
    r.run(40, person, [openHand(0)]);
    r.s.fingersEnabled = false;
    const p = r.run(40, person, [openHand(0)]);
    expect(p.left.fingerWeight).toBe(0);
    expect(p.left.weight).toBeGreaterThan(0.95);
  });
});
