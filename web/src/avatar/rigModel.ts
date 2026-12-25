import { Quaternion, Vector3 } from 'three';

/** VRM のヒューマノイドの骨のうち、このアプリで動かすものと、その親。 */
export const BONE_PARENTS = {
  hips: null,
  spine: 'hips',
  chest: 'spine',
  upperChest: 'chest',
  neck: 'upperChest',
  head: 'neck',
  leftShoulder: 'upperChest',
  leftUpperArm: 'leftShoulder',
  leftLowerArm: 'leftUpperArm',
  leftHand: 'leftLowerArm',
  rightShoulder: 'upperChest',
  rightUpperArm: 'rightShoulder',
  rightLowerArm: 'rightUpperArm',
  rightHand: 'rightLowerArm',
  leftThumbMetacarpal: 'leftHand',
  leftThumbProximal: 'leftThumbMetacarpal',
  leftThumbDistal: 'leftThumbProximal',
  leftIndexProximal: 'leftHand',
  leftIndexIntermediate: 'leftIndexProximal',
  leftIndexDistal: 'leftIndexIntermediate',
  leftMiddleProximal: 'leftHand',
  leftMiddleIntermediate: 'leftMiddleProximal',
  leftMiddleDistal: 'leftMiddleIntermediate',
  leftRingProximal: 'leftHand',
  leftRingIntermediate: 'leftRingProximal',
  leftRingDistal: 'leftRingIntermediate',
  leftLittleProximal: 'leftHand',
  leftLittleIntermediate: 'leftLittleProximal',
  leftLittleDistal: 'leftLittleIntermediate',
  rightThumbMetacarpal: 'rightHand',
  rightThumbProximal: 'rightThumbMetacarpal',
  rightThumbDistal: 'rightThumbProximal',
  rightIndexProximal: 'rightHand',
  rightIndexIntermediate: 'rightIndexProximal',
  rightIndexDistal: 'rightIndexIntermediate',
  rightMiddleProximal: 'rightHand',
  rightMiddleIntermediate: 'rightMiddleProximal',
  rightMiddleDistal: 'rightMiddleIntermediate',
  rightRingProximal: 'rightHand',
  rightRingIntermediate: 'rightRingProximal',
  rightRingDistal: 'rightRingIntermediate',
  rightLittleProximal: 'rightHand',
  rightLittleIntermediate: 'rightLittleProximal',
  rightLittleDistal: 'rightLittleIntermediate',
} as const satisfies Record<string, string | null>;

export type BoneName = keyof typeof BONE_PARENTS;
export const BONE_NAMES = Object.keys(BONE_PARENTS) as BoneName[];

/**
 * アバターの骨格の計算用の写し。初期姿勢ですべての骨の回転が単位回転になる正規化した骨格で、
 * 座標は右手系（x = アバターの左、y = 上、z = 前）。描画側の骨とは別に持つので、単体で検証できる。
 */
export class RigModel {
  private readonly bones = new Map<BoneName, Bone>();

  constructor(rest: ReadonlyMap<BoneName, Vector3>) {
    for (const name of BONE_NAMES) {
      const position = rest.get(name);
      if (!position) continue;
      let parentName: BoneName | null = BONE_PARENTS[name];
      while (parentName && !this.bones.has(parentName)) parentName = BONE_PARENTS[parentName];
      const parent = parentName ? this.bones.get(parentName)! : null;
      const offset = parent ? position.clone().sub(parent.rest) : position.clone();
      this.bones.set(name, { parent, rest: position.clone(), offset, local: new Quaternion() });
    }
  }

  has(name: BoneName): boolean {
    return this.bones.has(name);
  }

  names(): IterableIterator<BoneName> {
    return this.bones.keys();
  }

  rest(name: BoneName): Vector3 | null {
    return this.bones.get(name)?.rest.clone() ?? null;
  }

  /** 骨のローカル回転（参照。書き換えると姿勢が変わる）。無い骨では null。 */
  local(name: BoneName): Quaternion | null {
    return this.bones.get(name)?.local ?? null;
  }

  set(name: BoneName, q: Quaternion): void {
    this.bones.get(name)?.local.copy(q);
  }

  /** 骨の向き。初期姿勢からの回転に等しい。 */
  rotation(name: BoneName): Quaternion {
    const out = new Quaternion();
    for (let b = this.bones.get(name) ?? null; b; b = b.parent) out.premultiply(b.local);
    return out;
  }

  position(name: BoneName): Vector3 {
    const bone = this.bones.get(name);
    return bone ? positionOf(bone) : new Vector3();
  }

  /** 骨のローカル座標の点を、骨格の座標に直す。 */
  toRoot(name: BoneName, local: Vector3): Vector3 {
    return local.clone().applyQuaternion(this.rotation(name)).add(this.position(name));
  }

  /** 骨の向きを骨格の座標で指定する。 */
  setRotation(name: BoneName, q: Quaternion): void {
    const bone = this.bones.get(name);
    if (!bone) return;
    const parent = new Quaternion();
    for (let b = bone.parent; b; b = b.parent) parent.premultiply(b.local);
    bone.local.copy(parent.invert().multiply(q)).normalize();
  }

  parentRotation(name: BoneName): Quaternion {
    const out = new Quaternion();
    for (let b = this.bones.get(name)?.parent ?? null; b; b = b.parent) out.premultiply(b.local);
    return out;
  }
}

interface Bone {
  parent: Bone | null;
  rest: Vector3;
  offset: Vector3;
  local: Quaternion;
}

function positionOf(bone: Bone): Vector3 {
  const p = bone.offset.clone();
  for (let b = bone.parent; b; b = b.parent) p.applyQuaternion(b.local).add(b.offset);
  return p;
}
