import { Vector2, Vector3 } from 'three';
import { clamp01 } from './math';
import { HAND_POINTS, type BodyRaw } from './raw';

/** MediaPipe の姿勢 33 点のうち使うもの。left / right は本人の左右。 */
export const JOINT = {
  nose: 0, leftEye: 2, rightEye: 5, leftShoulder: 11, rightShoulder: 12, leftElbow: 13, rightElbow: 14, leftWrist: 15, rightWrist: 16,
  leftHip: 23, rightHip: 24,
} as const;
export type JointName = keyof typeof JOINT;

/** 手の 21 点の番号。指は付け根から先まで 4 点ずつ。 */
export const HAND = { wrist: 0, thumbCmc: 1, thumbTip: 4, indexMcp: 5, middleMcp: 9, middleTip: 12, ringMcp: 13, littleMcp: 17 } as const;
export const fingerPoint = (finger: number, segment: number): number => 1 + finger * 4 + segment;

/** 画像上の点。画素の単位で x は右、y は上。confidence は 0〜1。 */
export interface Point extends Vector2 {
  confidence: number;
}

export interface HandObservation {
  /** -1 = 本人の左手、1 = 右手。 */
  chirality: number;
  confidence: number;
  points: Vector2[];
  /** 実寸の 3D の点（メートル）。x = 画像の右、y = 上、z = カメラの側。 */
  world: Vector3[];
  /** 画像の端に近い点を割り引いた、手のひらの 5 点の信頼度の最小値。 */
  palmConfidence: number;
}

export interface BodyObservation {
  time: number;
  width: number;
  height: number;
  poseRan: boolean;
  handsRan: boolean;
  found: boolean;
  joints: Record<JointName, Point> | null;
  /** 実寸の 3D の点。向きは HandObservation.world と同じ。 */
  world: Record<JointName, Vector3> | null;
  hands: HandObservation[];
  processMs: number;
}

/** 画像の端からこの割合（幅に対して）より近い点は、信頼度を下げる。端では位置が推測になるため。 */
const EDGE_MARGIN = 0.035;

export function edgeFactor(x: number, y: number, width: number, height: number): number {
  return clamp01(Math.min(x, width - x, y, height - y) / (EDGE_MARGIN * width));
}

const PALM = [HAND.wrist, HAND.indexMcp, HAND.middleMcp, HAND.ringMcp, HAND.littleMcp];

export function observeBody(raw: BodyRaw): BodyObservation {
  const { width: W, height: H } = raw;
  const o: BodyObservation = {
    time: raw.time, width: W, height: H, poseRan: raw.poseRan, handsRan: raw.handsRan, found: raw.poseFound, joints: null, world: null,
    hands: [], processMs: raw.processMs,
  };
  if (raw.poseFound) {
    const joints = {} as Record<JointName, Point>, world = {} as Record<JointName, Vector3>;
    for (const name of Object.keys(JOINT) as JointName[]) {
      const i = JOINT[name];
      const x = raw.pose[i * 4]! * W, y = (1 - raw.pose[i * 4 + 1]!) * H;
      joints[name] = Object.assign(new Vector2(x, y), { confidence: raw.pose[i * 4 + 3]! * edgeFactor(x, y, W, H) });
      world[name] = new Vector3(raw.poseWorld[i * 3]!, -raw.poseWorld[i * 3 + 1]!, -raw.poseWorld[i * 3 + 2]!);
    }
    o.joints = joints;
    o.world = world;
  }
  for (const h of raw.hands) {
    if (h.landmarks.length < HAND_POINTS * 3 || h.world.length < HAND_POINTS * 3) continue;
    const points: Vector2[] = [], world: Vector3[] = [];
    for (let i = 0; i < HAND_POINTS; i++) {
      points.push(new Vector2(h.landmarks[i * 3]! * W, (1 - h.landmarks[i * 3 + 1]!) * H));
      world.push(new Vector3(h.world[i * 3]!, -h.world[i * 3 + 1]!, -h.world[i * 3 + 2]!));
    }
    const palmConfidence = h.score * Math.min(...PALM.map((i) => edgeFactor(points[i]!.x, points[i]!.y, W, H)));
    o.hands.push({ chirality: h.chirality, confidence: h.score, points, world, palmConfidence });
  }
  return o;
}
