import { Vector2 } from 'three';
import type { HandObservation } from './bodyObservation';
import type { Occlusion } from './faceSolver';
import { clamp01 } from './math';
import type { FaceRaw } from './raw';

/** 手の骨組み（点の番号の組）。指の太さを持たせて、顔のどこを隠しているかを調べる。 */
const BONES: [number, number][] = [
  [0, 1], [1, 2], [2, 3], [3, 4], [0, 5], [5, 6], [6, 7], [7, 8], [9, 10], [10, 11], [11, 12], [13, 14], [14, 15], [15, 16],
  [0, 17], [17, 18], [18, 19], [19, 20], [5, 9], [9, 13], [13, 17], [0, 9], [0, 13],
];

/** 手が目と口をどれだけ隠しているか。顔と手は同じ映像の割合の座標から、画素に直して比べる。 */
export function handOcclusion(face: FaceRaw, eyeDistance: number, hands: HandObservation[], width: number, height: number): Occlusion {
  const none = { eyeLeft: 0, eyeRight: 0, mouth: 0 };
  if (!face.found || hands.length === 0 || width <= 0) return none;
  // 顔と手で映像の解像度が違うことがあるので、手の側の画素にそろえる。
  const iod = (eyeDistance * width) / face.width;
  const at = (...indices: number[]): Vector2 => {
    const v = new Vector2();
    for (const i of indices) v.add(new Vector2(face.landmarks[i * 3]! * width, (1 - face.landmarks[i * 3 + 1]!) * height));
    return v.divideScalar(indices.length);
  };
  const cover = (p: Vector2, reach: number): number => {
    let best = Infinity;
    for (const h of hands)
      for (const [a, b] of BONES) {
        const A = h.points[a]!, ab = h.points[b]!.clone().sub(A);
        const t = clamp01(p.clone().sub(A).dot(ab) / Math.max(1e-6, ab.lengthSq()));
        best = Math.min(best, A.clone().addScaledVector(ab, t).distanceTo(p));
      }
    return clamp01(1 - (best / iod - reach) / 0.25);
  };
  return { eyeLeft: cover(at(33, 133), 0.25), eyeRight: cover(at(263, 362), 0.25), mouth: cover(at(13, 14, 61, 291), 0.3) };
}
