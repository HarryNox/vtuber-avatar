// 認識エンジン（ワーカー側）と画面側でやり取りするデータの形。

export type EngineRole = 'face' | 'body';
export type PoseModel = 'full' | 'lite';

export interface EngineInit {
  role: EngineRole;
  /** wasm の読み込み役の JS の URL。 */
  loaderUrl: string;
  /** 先に取得しておいた wasm 本体とモデル。 */
  wasm: Blob;
  models: { face?: Blob; pose?: Blob; hand?: Blob };
  delegate: 'GPU' | 'CPU';
  /** 用意ができたことにする前に、空の画像を 1 回認識して、GPU のシェーダーを作っておく。 */
  warm: boolean;
}

export interface FrameOptions {
  /** 暗い映像を明るくする倍率。0 なら映像から自動で決める（顔のエンジンのみ）。 */
  gain: number;
  pose: boolean;
  hands: boolean;
}

export interface FaceRaw {
  role: 'face';
  time: number;
  width: number;
  height: number;
  processMs: number;
  found: boolean;
  /** 478 点 × (x, y, z)。x と y は画像に対する割合（左上が原点）、z は x と同じ尺度で手前が負。 */
  landmarks: Float32Array;
  /** 顔の姿勢の 4x4 行列（列優先）。 */
  matrix: Float32Array;
  /** ARKit 互換のブレンドシェイプ 52 個（MediaPipe の並び）。 */
  blend: Float32Array;
  /** 顔の明るさ 0〜255。測れないときは -1。 */
  brightness: number;
  gain: number;
  noise: number;
  smoothed: boolean;
}

export const POSE_POINTS = 33;
export const HAND_POINTS = 21;

export interface HandRaw {
  /** 本人の左右。-1 = 左手、1 = 右手（ミラーしていない映像での判定）。 */
  chirality: number;
  score: number;
  /** 21 点 × (x, y, z)。画像に対する割合。 */
  landmarks: Float32Array;
  /** 21 点 × (x, y, z)。メートル、手の中心が原点。x 右、y 下、z 奥。 */
  world: Float32Array;
}

export interface BodyRaw {
  role: 'body';
  time: number;
  width: number;
  height: number;
  processMs: number;
  /** 姿勢の認識を行ったか（行わなかったフレームでは poseFound は意味を持たない）。 */
  poseRan: boolean;
  poseFound: boolean;
  /** 33 点 × (x, y, z, visibility)。 */
  pose: Float32Array;
  /** 33 点 × (x, y, z)。メートル、腰の中心が原点。x 右、y 下、z 奥。 */
  poseWorld: Float32Array;
  handsRan: boolean;
  hands: HandRaw[];
}

export type EngineResult = FaceRaw | BodyRaw;

/** 画面側 → ワーカー。 */
export type ToWorker =
  | { type: 'init'; init: EngineInit }
  | { type: 'frame'; bitmap: ImageBitmap; width: number; height: number; time: number; options: FrameOptions };

/** ワーカー → 画面側。 */
export type FromWorker =
  | { type: 'ready' }
  | { type: 'result'; result: EngineResult }
  | { type: 'error'; message: string };
