import { clamp, clamp01, lerp, RAD } from '../tracking/math';
import type { Settings } from '../app/settings';
import type { AvatarPose, BodyPose } from './pose';
import { poseRotation, rotX, rotY, rotZ } from './quat';
import type { BoneName, RigModel } from './rigModel';

/** 周期が目立たない、-1〜1 のゆっくりした揺れ。 */
const drift = (t: number, seed: number): number =>
  0.5 * Math.sin(t * 0.61 + seed) + 0.3 * Math.sin(t * 1.07 + seed * 2.3) + 0.2 * Math.sin(t * 1.73 + seed * 4.1);

/** 頭・首・胴と、追跡していないときの腕の姿勢を骨格に入れる。 */
export function applyBase(rig: RigModel, pose: AvatarPose, body: BodyPose, s: Settings, time: number, shoulderWidth: number): void {
  const breath = Math.sin((time * 2 * Math.PI) / 4.6) * s.breathing;
  const idle = s.idleMotion;
  const n1 = drift(time, 0.3), n2 = drift(time * 0.9, 2.1), n3 = drift(time * 1.1, 5.1);
  const headNoise = lerp(1, 0.35, pose.trackingWeight) * idle;
  const yaw = pose.headYaw + n1 * 1.6 * headNoise;
  const pitch = pose.headPitch + n2 * 1.2 * headNoise;
  const roll = pose.headRoll + n3 * headNoise;

  // 肩を認識しているときは、顔の位置からの推定ではなく、測った傾きを使う。頭につられる量も減らす。
  const follow = clamp01(s.bodyFollow), bw = body.torsoWeight;
  const bodyYaw = yaw * follow * (1 - 0.5 * bw) + body.yaw * bw + n1 * 1.2 * idle;
  const bodyRoll = roll * follow * 0.5 * (1 - 0.6 * bw) + lerp(pose.leanRoll, body.roll, bw) + n3 * 0.6 * idle;
  const bodyPitch = pitch * follow * 0.25 + lerp(pose.leanPitch, body.pitch, bw);

  const hasUpper = rig.has('upperChest'), hasChest = rig.has('chest');
  const spine = hasChest ? 0.4 : 1, chest = hasUpper ? 0.35 : 0.6, upper = 0.25;
  rig.set('spine', poseRotation(bodyPitch * spine - breath * 0.5, bodyYaw * spine, bodyRoll * spine));
  rig.set('chest', poseRotation(bodyPitch * chest - breath * 0.9, bodyYaw * chest, bodyRoll * chest));
  rig.set('upperChest', poseRotation(bodyPitch * upper - breath * 0.5, bodyYaw * upper, bodyRoll * upper));

  // 頭は、胴の動きを差し引いて目標の向きに合わせる。首と頭で分け合う。
  const neck = rig.has('neck') ? 0.35 : 0;
  const hp = pitch - bodyPitch + breath * 0.6, hy = yaw - bodyYaw, hr = roll - bodyRoll;
  rig.set('neck', poseRotation(hp * neck, hy * neck, hr * neck));
  rig.set('head', poseRotation(hp * (1 - neck), hy * (1 - neck), hr * (1 - neck)));

  const lift = ((breath + s.breathing) / 2) * 1.4;
  for (const [side, sign] of [['left', 1], ['right', -1]] as const) {
    const bone = (n: string): BoneName => `${side}${n}` as BoneName;
    const shrug = shrugDegrees(rig, bone('Shoulder'), bone('UpperArm'), body.shrug, shoulderWidth) * bw;
    rig.set(bone('Shoulder'), rotZ(sign * (lift + shrug)));
    const arm = s.armAngle - lift + n2 * 0.8 * idle;
    rig.set(bone('UpperArm'), rotZ(-sign * arm).multiply(rotY(-sign * (9 + breath * 0.6))));
    rig.set(bone('LowerArm'), rotY(-sign * s.elbowBend));
    rig.set(bone('Hand'), rotZ(-sign * 6).multiply(rotX(-8)));
    rig.set(bone('ThumbMetacarpal'), rotY(-sign * 8));
    rig.set(bone('ThumbProximal'), rotY(-sign * 10));
    rig.set(bone('ThumbDistal'), rotY(-sign * 10));
    for (const f of ['Index', 'Middle', 'Ring', 'Little']) {
      rig.set(bone(`${f}Proximal`), rotZ(-sign * 12));
      rig.set(bone(`${f}Intermediate`), rotZ(-sign * 18));
      rig.set(bone(`${f}Distal`), rotZ(-sign * 12));
    }
  }
}

/** 肩をすくめた高さ（本人の肩幅が 1）だけ腕の付け根が上がる、鎖骨の角度。 */
function shrugDegrees(rig: RigModel, shoulder: BoneName, upperArm: BoneName, shrug: number, shoulderWidth: number): number {
  const a = rig.rest(shoulder), b = rig.rest(upperArm);
  if (!a || !b) return 0;
  const clavicle = a.distanceTo(b);
  return clavicle < 1e-3 ? 0 : Math.asin(clamp((shrug * shoulderWidth * 0.8) / clavicle, -0.35, 0.6)) * RAD;
}
