import { VRMUtils, type VRM } from '@pixiv/three-vrm';
import { Group, Vector3, type Mesh, type Object3D } from 'three';
import type { Settings } from '../app/settings';
import { clamp, clamp01, moveTowards } from '../tracking/math';
import { BodyRig } from './bodyRig';
import { addSpringColliders, measureBody } from './colliderFitter';
import type { Subject } from './framing';
import { parseVrm } from './loadVrm';
import type { AvatarPose, BodyPose } from './pose';
import { applyBase } from './restPose';
import { BONE_NAMES, RigModel, type BoneName } from './rigModel';

export const EMOTIONS = ['neutral', 'happy', 'angry', 'sad', 'relaxed', 'surprised'] as const;
export type Emotion = (typeof EMOTIONS)[number];

interface BrowShape {
  influences: number[];
  index: number;
  scale: number;
}

const EMOTION_SECONDS = 0.25;

/** 読み込んだ 1 体のアバター。目標値を骨・表情・視線・揺れものに反映する。 */
export class Avatar {
  readonly root = new Group();
  readonly rig: RigModel;
  readonly body: BodyRig;
  readonly headHeight: number;
  /** 画面に収めたい範囲。 */
  readonly subject: Subject;
  readonly title: string;
  readonly version: '0' | '1';
  readonly addedColliders: number;
  emotion: Emotion = 'neutral';

  private readonly nodes: { name: BoneName; node: Object3D }[] = [];
  private readonly flip: number;
  private readonly emotionWeights = new Map<Emotion, number>(EMOTIONS.map((e) => [e, 0]));
  private readonly expressions: ReadonlySet<string>;
  private readonly surprised: string;
  private readonly browUp: BrowShape[] = [];
  private readonly browDown: BrowShape[] = [];

  static async load(data: ArrayBuffer, fallbackTitle: string): Promise<Avatar> {
    return new Avatar(await parseVrm(data), fallbackTitle);
  }

  private constructor(private readonly vrm: VRM, fallbackTitle: string) {
    const meta = vrm.meta;
    this.version = meta.metaVersion;
    this.title = (meta.metaVersion === '1' ? meta.name : meta.title) || fallbackTitle;
    // VRM 0.x の正規化した骨は後ろ向きの座標系なので、x と z の符号を反転して書き込む。
    this.flip = meta.metaVersion === '0' ? -1 : 1;
    this.root.add(vrm.scene);
    this.root.updateWorldMatrix(true, true);

    const rest = new Map<BoneName, Vector3>();
    for (const name of BONE_NAMES) {
      const node = vrm.humanoid.getNormalizedBoneNode(name);
      if (!node) continue;
      rest.set(name, node.getWorldPosition(new Vector3()));
      this.nodes.push({ name, node });
    }
    this.rig = new RigModel(rest);
    this.headHeight = rest.get('head')?.y ?? 1.4;
    const shape = measureBody(vrm, this.root);
    const shoulder = rest.get('leftUpperArm'), elbow = rest.get('leftLowerArm');
    const halfWidth = shoulder && elbow ? Math.abs(shoulder.x) + 0.55 * shoulder.distanceTo(elbow) : 0.25;
    this.subject = { top: this.headHeight + (shape.crown ?? 0.22), bottom: rest.get('hips')?.y ?? this.headHeight - 0.55, halfWidth };
    const forearms = shape.limbs.filter((l) => /LowerArm/.test(l.bone)).map((l) => l.radius);
    // 袖の太さまでは離さない。手首に近い所の太さの目安。
    this.body = new BodyRig(this.rig, shape.torso, shape.head, clamp(Math.min(...forearms, 0.035), 0.02, 0.035));
    this.addedColliders = addSpringColliders(vrm, this.root, shape);

    const manager = vrm.expressionManager;
    this.expressions = new Set(Object.keys(manager?.expressionMap ?? {}));
    // VRM 0.x には「驚き」の決まった名前が無く、作者が付けた名前で入っている。
    this.surprised = [...this.expressions].find((n) => n.toLowerCase() === 'surprised') ?? 'surprised';
    this.findBrows();
    vrm.scene.traverse((o) => {
      // 揺れものや腕が画面の外から戻るときに消えないよう、毎フレーム描く。
      o.frustumCulled = false;
    });
    if (vrm.lookAt) vrm.lookAt.target = null;
  }

  private findBrows(): void {
    this.vrm.scene.traverse((o) => {
      const mesh = o as Mesh;
      const influences = mesh.morphTargetInfluences;
      if (!mesh.isMesh || !influences) return;
      const names = new Map<string, number>();
      (o.userData['targetNames'] as string[] | undefined)?.forEach((n, i) => names.set(n, i));
      for (const [n, i] of Object.entries(mesh.morphTargetDictionary ?? {})) if (!/^\d+$/.test(n)) names.set(n, i);
      for (const [raw, index] of names) {
        if (index >= influences.length) continue;
        const n = raw.toLowerCase();
        if (n.includes('brw_surprised') || n.endsWith('browinnerup')) this.browUp.push({ influences, index, scale: 1 });
        else if (n.includes('browouterup')) this.browUp.push({ influences, index, scale: 0.6 });
        else if (n.includes('brw_angry') || n.includes('browdown')) this.browDown.push({ influences, index, scale: 1 });
      }
    });
  }

  apply(pose: AvatarPose, body: BodyPose, s: Settings, time: number, dt: number): void {
    applyBase(this.rig, pose, body, s, time, this.body.shoulderWidth);
    this.body.apply(body, s, dt);
    for (const { name, node } of this.nodes) {
      const q = this.rig.local(name)!;
      node.quaternion.set(q.x * this.flip, q.y, q.z * this.flip, q.w);
    }
    this.applyExpressions(pose, dt);
    const lookAt = this.vrm.lookAt;
    if (lookAt) {
      lookAt.yaw = -pose.lookYaw;
      lookAt.pitch = -pose.lookPitch;
    }
    this.vrm.update(clamp(dt, 0, 0.1));
    const calm = 1 - this.emotionTotal();
    for (const b of this.browUp) b.influences[b.index] = clamp01(pose.browUp) * calm * b.scale;
    for (const b of this.browDown) b.influences[b.index] = clamp01(-pose.browUp) * calm * b.scale;
  }

  private emotionTotal(): number {
    let total = 0;
    for (const [e, w] of this.emotionWeights) if (e !== 'neutral') total = Math.max(total, w);
    return total;
  }

  private applyExpressions(pose: AvatarPose, dt: number): void {
    const m = this.vrm.expressionManager;
    if (!m) return;
    for (const e of EMOTIONS) {
      if (e === 'neutral') continue;
      const w = moveTowards(this.emotionWeights.get(e)!, this.emotion === e ? 1 : 0, dt / EMOTION_SECONDS);
      this.emotionWeights.set(e, w);
      m.setValue(e === 'surprised' ? this.surprised : e, w);
    }
    // 眉だけを動かせないモデルでは、「驚き」を薄く混ぜて眉が上がったように見せる。
    if (this.browUp.length === 0 && this.expressions.has(this.surprised)) {
      const w = clamp01(pose.browUp) * (1 - this.emotionTotal()) * 0.35;
      m.setValue(this.surprised, Math.max(this.emotionWeights.get('surprised')!, w));
    }
    if (this.expressions.has('blinkLeft') && this.expressions.has('blinkRight')) {
      m.setValue('blink', 0);
      m.setValue('blinkLeft', pose.blinkLeft);
      m.setValue('blinkRight', pose.blinkRight);
    } else {
      m.setValue('blink', Math.max(pose.blinkLeft, pose.blinkRight));
    }
    const scale = 1 - this.emotionTotal() * 0.3;
    for (const v of ['aa', 'ih', 'ou', 'ee', 'oh'] as const) m.setValue(v, pose[v] * scale);
  }

  /** 揺れものを今の姿勢で落ち着かせる（読み込んだ直後や、長く止まっていたとき）。 */
  resetSprings(): void {
    this.vrm.springBoneManager?.reset();
  }

  /** 実際の頭の骨の向き（度）。計測用。符号は AvatarPose と同じ。 */
  headAngles(): { yaw: number; pitch: number; roll: number } {
    const f = new Vector3(0, 0, 1).applyQuaternion(this.rig.rotation('head'));
    const x = new Vector3(1, 0, 0).applyQuaternion(this.rig.rotation('head'));
    const y = new Vector3(0, 1, 0).applyQuaternion(this.rig.rotation('head'));
    const deg = 180 / Math.PI;
    return { yaw: -Math.atan2(f.x, f.z) * deg, pitch: Math.asin(clamp(-f.y, -1, 1)) * deg, roll: -Math.atan2(x.y, y.y) * deg };
  }

  expressionValue(name: string): number {
    return this.vrm.expressionManager?.getValue(name) ?? 0;
  }

  dispose(): void {
    this.root.removeFromParent();
    VRMUtils.deepDispose(this.vrm.scene);
  }
}
