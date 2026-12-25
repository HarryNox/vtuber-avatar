import { Vector3 } from 'three';
import type { FaceObservation } from '../src/tracking/faceObservation';
import { emptyFaceObservation } from '../src/tracking/faceObservation';
import { BONE_NAMES, type BoneName } from '../src/avatar/rigModel';
import { POSE_POINTS, type BodyRaw } from '../src/tracking/raw';

/** 再現できる乱数（平均 0、標準偏差 1 の正規分布）。 */
export function gaussian(seed: number): () => number {
  let a = seed >>> 0;
  const uniform = (): number => {
    a = (a + 0x6d2b79f5) >>> 0;
    let t = Math.imul(a ^ (a >>> 15), 1 | a);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
  return () => Math.sqrt(-2 * Math.log(uniform() + 1e-12)) * Math.cos(2 * Math.PI * uniform());
}

export const std = (v: number[]): number => {
  const m = v.reduce((a, b) => a + b, 0) / v.length;
  return Math.sqrt(v.reduce((a, b) => a + (b - m) ** 2, 0) / v.length);
};

export function faceObservation(time: number, over: Partial<FaceObservation> = {}): FaceObservation {
  return {
    ...emptyFaceObservation(), found: true, time, eyeLeft: 0.27, eyeRight: 0.27, blinkLeft: 0.25, blinkRight: 0.25, brow: 0.41, mouthOpen: 0.001,
    mouthWidth: 0.88, faceX: 0.5, faceY: 0.4, faceScale: 0.07, eyeDistancePixels: 90, quality: 1, inside: 1, ...over,
  };
}

/** T ポーズの、大人の体格の骨格。 */
export function restSkeleton(): Map<BoneName, Vector3> {
  const m = new Map<BoneName, Vector3>();
  const set = (n: BoneName, x: number, y: number, z = 0): void => void m.set(n, new Vector3(x, y, z));
  set('hips', 0, 0.9);
  set('spine', 0, 1);
  set('chest', 0, 1.12);
  set('upperChest', 0, 1.22);
  set('neck', 0, 1.38);
  set('head', 0, 1.46);
  for (const [side, k] of [['left', 1], ['right', -1]] as const) {
    const b = (n: string): BoneName => `${side}${n}` as BoneName;
    set(b('Shoulder'), 0.03 * k, 1.34);
    set(b('UpperArm'), 0.12 * k, 1.34);
    set(b('LowerArm'), 0.36 * k, 1.34);
    set(b('Hand'), 0.58 * k, 1.34);
    ['Metacarpal', 'Proximal', 'Distal'].forEach((s, i) => set(b(`Thumb${s}`), (0.6 + 0.025 * i) * k, 1.33, 0.025 + 0.02 * i));
    ['Index', 'Middle', 'Ring', 'Little'].forEach((f, j) =>
      ['Proximal', 'Intermediate', 'Distal'].forEach((s, i) => set(b(`${f}${s}`), (0.66 + 0.03 * i) * k, 1.34, 0.025 - 0.017 * j)));
  }
  if (m.size !== BONE_NAMES.length) throw new Error('骨の数が合いません');
  return m;
}

type Vec = [number, number, number];

export interface Person {
  /** 画像の割合の座標（左上が原点）。 */
  shoulderL?: [number, number];
  shoulderR?: [number, number];
  elbowL?: [number, number];
  elbowR?: [number, number];
  wristL?: [number, number];
  wristR?: [number, number];
  visibility?: number;
  armVisibility?: number;
}

/** カメラに正面を向けて座っている人の、姿勢の認識結果。本人の左肩は画像の右にある。 */
export function bodyRaw(time: number, p: Person = {}): BodyRaw {
  const pose = new Float32Array(POSE_POINTS * 4), poseWorld = new Float32Array(POSE_POINTS * 3);
  const vis = p.visibility ?? 1, arm = p.armVisibility ?? vis;
  const width = 1280, height = 720;
  const put = (i: number, [x, y]: [number, number], v: number, z = 0): void => {
    pose.set([x, y, z, v], i * 4);
    const w: Vec = [(x - 0.5) * 1.4, (y - 0.9) * 0.79, z];
    poseWorld.set(w, i * 3);
  };
  put(0, [0.5, 0.35], vis);
  put(2, [0.52, 0.32], vis);
  put(5, [0.48, 0.32], vis);
  put(11, p.shoulderL ?? [0.62, 0.6], vis);
  put(12, p.shoulderR ?? [0.38, 0.6], vis);
  put(13, p.elbowL ?? [0.68, 0.9], arm);
  put(14, p.elbowR ?? [0.32, 0.9], arm);
  put(15, p.wristL ?? [0.66, 0.7], arm);
  put(16, p.wristR ?? [0.34, 0.7], arm);
  return { role: 'body', time, width, height, processMs: 10, poseRan: true, poseFound: vis > 0, pose, poseWorld, handsRan: true, hands: [] };
}
