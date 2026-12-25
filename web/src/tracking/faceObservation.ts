import { RAD, clamp, clamp01 } from './math';
import type { FaceRaw } from './raw';

/** カメラ映像 1 枚分の顔の計測値。left / right はミラー前の画像の左右（画像の左 = 本人の右目）。 */
export interface FaceObservation {
  found: boolean;
  time: number;
  /** 度。yaw + = 画像の右を向く、pitch + = 下を向く、roll + = 画像の右側の目が高い。 */
  yaw: number;
  pitch: number;
  roll: number;
  /** 目の縦横比（まぶたの開き ÷ 目の幅）と、モデルが答えたまばたきの度合い。 */
  eyeLeft: number;
  eyeRight: number;
  blinkLeft: number;
  blinkRight: number;
  brow: number;
  mouthOpen: number;
  mouthWidth: number;
  /** 口をすぼめる度合い（う・お）。 */
  mouthRound: number;
  gazeX: number;
  gazeY: number;
  /** 両目の中点（画像に対する割合、y は下向き）と、両目の間隔（幅に対する割合）。 */
  faceX: number;
  faceY: number;
  faceScale: number;
  eyeDistancePixels: number;
  /** この 1 枚をどれだけ信用できるか（0.25〜1）。 */
  quality: number;
  /** 0〜1。顔が画面の端からはみ出しているほど小さい。 */
  inside: number;
  brightness: number;
  gain: number;
  noise: number;
  smoothed: boolean;
  processMs: number;
}

// MediaPipe の顔 478 点の番号。right / left は本人の左右。
const RIGHT_EYE = { outer: 33, inner: 133, upper: [160, 159, 158], lower: [144, 145, 153], iris: 468 };
const LEFT_EYE = { outer: 263, inner: 362, upper: [387, 386, 385], lower: [373, 374, 380], iris: 473 };
const BROWS = [70, 63, 105, 66, 107, 300, 293, 334, 296, 336];
const INNER_LIPS = [78, 191, 80, 81, 82, 13, 312, 311, 310, 415, 308, 324, 318, 402, 317, 14, 87, 178, 88, 95];
const MOUTH_CORNERS = [61, 291] as const;
const OVAL = [10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58,
  132, 93, 234, 127, 162, 21, 54, 103, 67, 109];

/** ブレンドシェイプの並び（このアプリで使うもの）。 */
const BLEND = {
  blinkLeft: 9, blinkRight: 10, lookDownLeft: 11, lookDownRight: 12, lookUpLeft: 17, lookUpRight: 18,
  funnel: 32, pucker: 38,
} as const;

export function emptyFaceObservation(raw?: FaceRaw): FaceObservation {
  return {
    found: false, time: raw?.time ?? 0, yaw: 0, pitch: 0, roll: 0, eyeLeft: 0, eyeRight: 0, blinkLeft: 0, blinkRight: 0,
    brow: 0, mouthOpen: 0, mouthWidth: 0, mouthRound: 0, gazeX: 0, gazeY: 0, faceX: 0.5, faceY: 0.5, faceScale: 0, eyeDistancePixels: 0,
    quality: 0, inside: 0, brightness: raw?.brightness ?? -1, gain: raw?.gain ?? 1, noise: raw?.noise ?? 0,
    smoothed: raw?.smoothed ?? false, processMs: raw?.processMs ?? 0,
  };
}

/** 顔の行列を向きの角度に直す（回す順は yaw → pitch → roll）。 */
export function matrixAngles(m: ArrayLike<number>): { yaw: number; pitch: number; roll: number } {
  return {
    yaw: Math.atan2(m[8]!, m[10]!) * RAD,
    pitch: Math.asin(clamp(-m[9]!, -1, 1)) * RAD,
    roll: Math.atan2(m[1]!, m[5]!) * RAD,
  };
}

export function observeFace(raw: FaceRaw): FaceObservation {
  const o = emptyFaceObservation(raw);
  if (!raw.found || raw.landmarks.length < 478 * 3 || raw.matrix.length < 16) return o;
  const { width: W, height: H, landmarks: lm, matrix: m, blend } = raw;
  Object.assign(o, matrixAngles(m));

  // 点を顔の正面の座標系へ戻してから測る。頭を回しても目や口の見かけの縮みが入らない。
  const local = (i: number): [number, number, number] => {
    const x = lm[i * 3]! * W, y = -lm[i * 3 + 1]! * H, z = -lm[i * 3 + 2]! * W;
    return [m[0]! * x + m[1]! * y + m[2]! * z, m[4]! * x + m[5]! * y + m[6]! * z, m[8]! * x + m[9]! * y + m[10]! * z];
  };
  const center = (e: typeof RIGHT_EYE): [number, number, number] => {
    const a = local(e.outer), b = local(e.inner);
    return [(a[0] + b[0]) / 2, (a[1] + b[1]) / 2, (a[2] + b[2]) / 2];
  };
  const re = center(RIGHT_EYE), le = center(LEFT_EYE);
  const iod = Math.hypot(le[0] - re[0], le[1] - re[1], le[2] - re[2]);
  if (iod < 4) return o;
  const midY = (re[1] + le[1]) / 2;

  const eye = (e: typeof RIGHT_EYE): { open: number; x: number } => {
    const a = local(e.outer), b = local(e.inner);
    const w = Math.max(1e-3, Math.hypot(a[0] - b[0], a[1] - b[1]));
    let gap = 0;
    for (let i = 0; i < e.upper.length; i++) {
      const u = local(e.upper[i]!), l = local(e.lower[i]!);
      gap += u[1] - l[1];
    }
    const iris = local(e.iris);
    return { open: Math.max(0, gap / e.upper.length / w), x: (iris[0] - (a[0] + b[0]) / 2) / (w / 2) };
  };
  const right = eye(RIGHT_EYE), left = eye(LEFT_EYE);
  o.eyeLeft = right.open;
  o.eyeRight = left.open;
  o.blinkLeft = blend[BLEND.blinkRight] ?? 0;
  o.blinkRight = blend[BLEND.blinkLeft] ?? 0;
  o.gazeX = (right.x + left.x) / 2;
  // 縦の視線は黒目がまぶたに隠れて点の位置では測りにくいので、モデルの値を使う。
  o.gazeY = ((blend[BLEND.lookUpLeft] ?? 0) + (blend[BLEND.lookUpRight] ?? 0) - (blend[BLEND.lookDownLeft] ?? 0) - (blend[BLEND.lookDownRight] ?? 0)) / 2;

  let brow = 0;
  for (const i of BROWS) brow += local(i)[1];
  o.brow = (brow / BROWS.length - midY) / iod;

  let area = 0;
  const lips = INNER_LIPS.map(local);
  lips.forEach((p, i) => {
    const q = lips[(i + 1) % lips.length]!;
    area += p[0] * q[1] - q[0] * p[1];
  });
  o.mouthOpen = Math.abs(area) / 2 / (iod * iod);
  const c0 = local(MOUTH_CORNERS[0]), c1 = local(MOUTH_CORNERS[1]);
  o.mouthWidth = Math.hypot(c0[0] - c1[0], c0[1] - c1[1]) / iod;
  o.mouthRound = clamp01(Math.max(blend[BLEND.pucker] ?? 0, blend[BLEND.funnel] ?? 0));

  o.faceX = (lm[RIGHT_EYE.outer * 3]! + lm[LEFT_EYE.outer * 3]!) / 2;
  o.faceY = (lm[RIGHT_EYE.outer * 3 + 1]! + lm[LEFT_EYE.outer * 3 + 1]!) / 2;
  o.faceScale = iod / W;
  o.eyeDistancePixels = iod;

  let out = 0;
  for (const i of OVAL) {
    const x = lm[i * 3]!, y = lm[i * 3 + 1]!;
    if (x < 0 || x > 1 || y < 0 || y > 1) out++;
  }
  // 額や顎が少し切れる程度は問題ないが、輪郭の半分近くが外に出ると点は推測になる。
  o.inside = clamp01(1 - (out / OVAL.length - 0.12) / 0.38);
  // 横を向くほど、また顔が小さいほど、点は不正確になる。
  const turned = clamp01((Math.abs(o.yaw) - 40) / 35);
  const small = clamp01((iod - 14) / 26);
  o.quality = clamp(Math.min(o.inside, 1 - 0.7 * turned, 0.4 + 0.6 * small), 0.25, 1);
  o.found = true;
  return o;
}
