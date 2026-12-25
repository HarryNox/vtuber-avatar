import type { VRM } from '@pixiv/three-vrm';
import { VRMSpringBoneCollider, VRMSpringBoneColliderShapeCapsule, type VRMSpringBoneColliderGroup, type VRMSpringBoneJoint } from '@pixiv/three-vrm';
import { Vector3, type Object3D, type SkinnedMesh } from 'three';
import { clamp, clamp01 } from '../tracking/math';
import type { Capsule, HeadSphere } from './bodyRig';
import type { BoneName } from './rigModel';

// 多くのモデルの当たり判定は服より細く、髪が厚い袖や上着に埋まる。初期姿勢で腕と胴のメッシュの太さを測り、
// 見えている表面に合ったカプセルを求める。手が体にめり込まないようにする計算にも同じ形を使う。
// モデルのファイルは変更しない。

const LIMBS: [BoneName, BoneName][] = [
  ['leftShoulder', 'leftUpperArm'], ['rightShoulder', 'rightUpperArm'],
  ['leftUpperArm', 'leftLowerArm'], ['rightUpperArm', 'rightLowerArm'],
  ['leftLowerArm', 'leftHand'], ['rightLowerArm', 'rightHand'],
];
const TORSO: BoneName[] = ['spine', 'chest', 'upperChest'];

export interface BodyShape {
  /** 骨のローカル座標（初期姿勢で骨格の軸に平行）のカプセル。 */
  limbs: Capsule[];
  torso: Capsule[];
  head: HeadSphere | null;
  /** 頭の骨から頭のてっぺん（髪を含む）までの高さ。測れなければ null。 */
  crown: number | null;
}

const quantile = (values: number[], q: number): number => {
  const v = [...values].sort((a, b) => a - b);
  return v[clamp(Math.floor(v.length * q), 0, v.length - 1)] ?? 0;
};

/** 主にその骨に付いている頂点を、骨の位置を原点とした骨格の座標で集める。 */
function collect(vrm: VRM, root: Object3D, wanted: ReadonlySet<BoneName>): Map<BoneName, Vector3[]> {
  const points = new Map<BoneName, Vector3[]>();
  const owner = new Map<Object3D, BoneName>();
  const origin = new Map<BoneName, Vector3>();
  for (const name of wanted) {
    const bone = vrm.humanoid.getRawBoneNode(name);
    if (!bone) continue;
    owner.set(bone, name);
    origin.set(name, root.worldToLocal(bone.getWorldPosition(new Vector3())));
    points.set(name, []);
  }
  // 腕のねじれを補う骨（ヒューマノイドではない子の骨）に付いた頂点は、腕の頂点として数える。
  const humanoid = new Set(Object.values(vrm.humanoid.rawHumanBones).map((b) => b.node));
  const ownerOf = (bone: Object3D): BoneName | null => {
    const direct = owner.get(bone);
    if (direct) return direct;
    const parent = bone.parent;
    const name = parent && !humanoid.has(bone) ? owner.get(parent) : undefined;
    return name?.includes('Arm') ? name : null;
  };
  const done = new Set<unknown>();
  vrm.scene.traverse((o) => {
    const mesh = o as SkinnedMesh;
    if (!mesh.isSkinnedMesh) return;
    const position = mesh.geometry.getAttribute('position');
    const index = mesh.geometry.getAttribute('skinIndex');
    const weight = mesh.geometry.getAttribute('skinWeight');
    if (!position || !index || !weight || done.has(position)) return;
    done.add(position);
    const { bones, boneInverses } = mesh.skeleton;
    const owners = bones.map(ownerOf);
    for (let i = 0; i < position.count; i++) {
      for (let k = 0; k < 4; k++) {
        if (weight.getComponent(i, k) < 0.5) continue;
        const b = index.getComponent(i, k);
        const name = owners[b];
        if (!name) break;
        const p = new Vector3().fromBufferAttribute(position, i).applyMatrix4(mesh.bindMatrix).applyMatrix4(boneInverses[b]!)
          .applyMatrix4(bones[b]!.matrixWorld);
        points.get(name)!.push(root.worldToLocal(p).sub(origin.get(name)!));
        break;
      }
    }
  });
  return points;
}

/** 初期姿勢のモデルから、腕・胴・頭の太さを測る。root は左が +x、前が +z になるように置いた親。 */
export function measureBody(vrm: VRM, root: Object3D): BodyShape {
  root.updateWorldMatrix(true, true);
  const points = collect(vrm, root, new Set<BoneName>([...LIMBS.map(([b]) => b), ...TORSO, 'head']));
  const at = (name: BoneName): Vector3 | null => {
    const bone = vrm.humanoid.getRawBoneNode(name);
    return bone ? root.worldToLocal(bone.getWorldPosition(new Vector3())) : null;
  };
  const shape: BodyShape = { limbs: [], torso: [], head: null, crown: null };
  for (const [bone, child] of LIMBS) {
    const a = at(bone), b = at(child), list = points.get(bone);
    if (!a || !b || !list || list.length < 24) continue;
    const tail = b.sub(a);
    if (tail.lengthSq() < 1e-6) continue;
    const r = quantile(list.map((p) => p.distanceTo(tail.clone().multiplyScalar(clamp01(p.dot(tail) / tail.lengthSq())))), 0.85);
    shape.limbs.push({ bone, a: new Vector3(), b: tail, radius: clamp(r + 0.008, 0.01, 0.2) });
  }
  // 胴の断面は前後より左右に広いので、前後の厚みを半径にした左右に長いカプセルで表す。
  for (const bone of TORSO) {
    const list = points.get(bone);
    if (!list || list.length < 48) continue;
    const xs = list.map((p) => p.x), zs = list.map((p) => p.z);
    const x0 = quantile(xs, 0.03), x1 = quantile(xs, 0.97);
    const y = quantile(list.map((p) => p.y), 0.5);
    const z = (quantile(zs, 0.1) + quantile(zs, 0.9)) / 2;
    const radius = clamp(quantile(zs.map((v) => Math.abs(v - z)), 0.85) + 0.008, 0.03, 0.25);
    const half = Math.max(0, (x1 - x0) / 2 - radius), cx = (x0 + x1) / 2;
    shape.torso.push({ bone, a: new Vector3(cx - half, y, z), b: new Vector3(cx + half, y, z), radius });
  }
  const head = points.get('head');
  if (head && head.length >= 48) {
    const mid = (pick: (p: Vector3) => number): number => {
      const v = head.map(pick);
      return (quantile(v, 0.05) + quantile(v, 0.95)) / 2;
    };
    const center = new Vector3(mid((p) => p.x), mid((p) => p.y), mid((p) => p.z));
    shape.head = { center, radius: clamp(quantile(head.map((p) => p.distanceTo(center)), 0.8), 0.05, 0.2) };
    // 長い飾りや耳が付いていても、顔が小さくなりすぎないように上限を設ける。
    shape.crown = clamp(quantile(head.map((p) => p.y), 0.998), 0.1, 0.42);
  }
  return shape;
}

/** 測ったカプセルを、もとの当たり判定より太い部分にだけ、揺れものの当たり判定として足す。足した数を返す。 */
export function addSpringColliders(vrm: VRM, root: Object3D, shape: BodyShape): number {
  const manager = vrm.springBoneManager;
  if (!manager) return 0;
  const joints = [...manager.joints].filter((j: VRMSpringBoneJoint) => j.colliderGroups.length > 0);
  if (joints.length === 0) return 0;
  const colliders: VRMSpringBoneCollider[] = [];
  for (const c of [...shape.limbs, ...shape.torso]) {
    const bone = vrm.humanoid.getRawBoneNode(c.bone);
    if (!bone) continue;
    const existing = manager.colliders.filter((x) => x.parent === bone)
      .map((x) => (x.shape as { radius?: number }).radius ?? 0);
    if (shape.limbs.includes(c) && c.radius <= Math.max(0, ...existing) + 0.005) continue;
    const origin = root.worldToLocal(bone.getWorldPosition(new Vector3()));
    const toBone = (p: Vector3): Vector3 => bone.worldToLocal(root.localToWorld(p.clone().add(origin)));
    const scale = bone.getWorldScale(new Vector3()).x || 1;
    const collider = new VRMSpringBoneCollider(
      new VRMSpringBoneColliderShapeCapsule({ radius: c.radius / scale, offset: toBone(c.a), tail: toBone(c.b) }));
    bone.add(collider as unknown as Object3D);
    colliders.push(collider);
  }
  if (colliders.length === 0) return 0;
  const group: VRMSpringBoneColliderGroup = { colliders, name: 'fitted' };
  for (const j of joints) if (!j.colliderGroups.includes(group)) j.colliderGroups = [...j.colliderGroups, group];
  return colliders.length;
}
