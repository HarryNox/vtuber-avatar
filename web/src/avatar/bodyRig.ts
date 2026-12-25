import { Quaternion, Vector2, Vector3 } from 'three';
import type { Settings } from '../app/settings';
import { RAD, clamp, clamp01, lerp } from '../tracking/math';
import type { ArmPose, BodyPose } from './pose';
import { angleBetween, limitWrist, lookRotation, reject, rotAxis, rotateTowards, slerpUnit, twistAngle } from './quat';
import type { BoneName, RigModel } from './rigModel';

// 認識した腕・手・指を骨格に載せる。
//
// カメラから分かるのは肘と手首の画像面での位置で、奥行きは骨の長さから求める。手前か奥かは、体の前に手があること、
// 肘が自然に曲がること、手が胴や頭にめり込まないこと、3D の姿勢の手がかり、前のフレームとのつながりを点数にして選ぶ。
// そのあと 2 ボーン IK でアバターの骨の長さに合わせる。表示する姿勢は、体の外にある前のフレームの姿勢から少しずつ動かし、
// 体に入った分だけを肩・肘・手首で分け合って戻す。1 フレームに入る量は小さいので、腕は跳ばずに体の表面をすべる。

const UPPER_SPEED = 540, LOWER_SPEED = 720, HAND_SPEED = 900, FINGER_SPEED = 1400; // 度/秒
/** 体から押し出すときは、ふだんの速さの上限のこの倍まで許す。 */
const PUSH_SPEED = 1.25;
const SMOOTH_TIME = 0.035;
/** 手の中心と手首を胴と頭の表面から離す距離の、前腕の太さに対する割合。前腕の中心線は、太さの分だけ離す。 */
const HAND_GAP = 0.6, WRIST_GAP = 0.8;
/** 押し出すときの、手首と肘の動かしやすさ（肩が 1）。 */
const HAND_SHARE = 0.6, ELBOW_SHARE = 0.6;
const MAX_BEND = 150;

/** 骨についたカプセル。a と b は骨のローカル座標。 */
export interface Capsule {
  bone: BoneName;
  a: Vector3;
  b: Vector3;
  radius: number;
}

export interface HeadSphere {
  center: Vector3;
  radius: number;
}

export interface Hit {
  distance: number;
  normal: Vector3;
}

export class BodyRig {
  readonly ready: boolean;
  readonly shoulderWidth: number;
  /** 直前のフレームの、手や前腕と胴・頭との最小の距離（m）。負ならめり込み。 */
  minClearance = Infinity;
  /** 直前のフレームの、腕の関節の最大の角速度（度/秒）。 */
  maxAngularSpeed = 0;
  readonly left: ArmRig;
  readonly right: ArmRig;
  private shapes: { a: Vector3; b: Vector3; radius: number }[] = [];

  constructor(readonly rig: RigModel, private readonly torso: Capsule[], private readonly head: HeadSphere | null, readonly armRadius = 0.03) {
    this.left = new ArmRig(this, true);
    this.right = new ArmRig(this, false);
    this.ready = this.left.valid && this.right.valid;
    this.shoulderWidth = this.ready ? rig.position('leftUpperArm').distanceTo(rig.position('rightUpperArm')) : 0.3;
    this.updateShapes();
  }

  /** 胴と頭の形を今の姿勢の位置へ動かす。腕を動かしても変わらないので、1 フレームに 1 回でよい。 */
  updateShapes(): void {
    this.shapes = this.torso.map((c) => ({ a: this.rig.toRoot(c.bone, c.a), b: this.rig.toRoot(c.bone, c.b), radius: c.radius }));
    if (this.head && this.head.radius > 0) {
      const c = this.rig.toRoot('head', this.head.center);
      this.shapes.push({ a: c, b: c, radius: this.head.radius });
    }
  }

  /** 点から胴と頭の表面までの距離。中に入っていれば負。 */
  clearance(p: Vector3): Hit {
    let distance = Infinity;
    const normal = new Vector3(0, 0, 1);
    for (const s of this.shapes) {
      const ab = s.b.clone().sub(s.a);
      const t = clamp01(p.clone().sub(s.a).dot(ab) / Math.max(1e-6, ab.lengthSq()));
      const d = p.clone().sub(s.a).addScaledVector(ab, -t);
      const length = d.length();
      if (length - s.radius < distance) {
        distance = length - s.radius;
        if (length > 1e-4) normal.copy(d).divideScalar(length);
        else normal.set(0, 0, 1);
      }
    }
    return { distance, normal };
  }

  /** (x, y) で、胴（と頭）のいちばん手前の面の z。重ならない場所では null。 */
  front(x: number, y: number, withHead: boolean): number | null {
    let z: number | null = null;
    this.shapes.forEach((s, i) => {
      if (i >= this.torso.length && !withHead) return;
      const dx = s.b.x - s.a.x, dy = s.b.y - s.a.y;
      const t = clamp01(((x - s.a.x) * dx + (y - s.a.y) * dy) / Math.max(1e-6, dx * dx + dy * dy));
      const h = s.radius ** 2 - (x - s.a.x - dx * t) ** 2 - (y - s.a.y - dy * t) ** 2;
      if (h > 0) z = Math.max(z ?? -Infinity, lerp(s.a.z, s.b.z, t) + Math.sqrt(h));
    });
    return z;
  }

  /** 待機ポーズが入った骨格に、追跡した腕と指を重ねる。 */
  apply(pose: BodyPose, s: Settings, dt: number, collide = true): void {
    if (!this.ready) return;
    this.updateShapes();
    this.minClearance = Infinity;
    this.maxAngularSpeed = 0;
    this.left.apply(pose.left, s, dt, collide);
    this.right.apply(pose.right, s, dt, collide);
  }
}

export function twoBoneIK(s: Vector3, target: Vector3, pole: Vector3, a: number, b: number): { elbow: Vector3; wrist: Vector3 } {
  const d = target.clone().sub(s);
  const dist = clamp(d.length(), Math.abs(a - b) + 1e-3, (a + b) * 0.999);
  const dir = d.lengthSq() > 1e-10 ? d.normalize() : new Vector3(0, -1, 0);
  const wrist = s.clone().addScaledVector(dir, dist);
  const x = (a * a - b * b + dist * dist) / (2 * dist);
  const h = Math.sqrt(Math.max(0, a * a - x * x));
  let perp = reject(pole.clone().sub(s), dir);
  if (perp.lengthSq() < 1e-10) perp = new Vector3().crossVectors(dir, new Vector3(1, 0, 0));
  if (perp.lengthSq() < 1e-10) perp.set(0, -1, 0);
  return { elbow: s.clone().addScaledVector(dir, x).addScaledVector(perp.normalize(), h), wrist };
}

const FINGERS = ['Thumb', 'Index', 'Middle', 'Ring', 'Little'] as const;

function fingerBones(left: boolean): BoneName[] {
  const side = left ? 'left' : 'right';
  return FINGERS.flatMap((f) => (f === 'Thumb' ? ['Metacarpal', 'Proximal', 'Distal'] : ['Proximal', 'Intermediate', 'Distal'])
    .map((seg) => `${side}${f}${seg}` as BoneName));
}

class ArmRig {
  readonly valid: boolean;
  /** 肩から見た肘・手首・中指の先の画像面での位置（腕の長さが 1）。計測用。 */
  readonly elbow = new Vector2();
  readonly wrist = new Vector2();
  readonly tip = new Vector2();
  clearance = Infinity;
  readonly upperLength: number = 0;
  readonly foreLength: number = 0;

  private readonly rig: RigModel;
  private readonly sign: number;
  private readonly upper: BoneName;
  private readonly lower: BoneName;
  private readonly hand: BoneName;
  private readonly fingers: (BoneName | null)[];
  private readonly curlAxis: Vector3[] = [];
  private readonly spreadAxis: Vector3[] = [];
  private readonly restUpper = new Vector3();
  private readonly restLower = new Vector3();
  private readonly hinge = new Vector3();
  private readonly handDir = new Vector3();
  private readonly handAcross = new Vector3();
  private readonly handLength: number = 0;

  private qUpper = new Quaternion();
  private qLower = new Quaternion();
  private qHand = new Quaternion();
  private readonly qFingers = Array.from({ length: 15 }, () => new Quaternion());
  private active = false;
  private fingersActive = false;
  private lastHinge: Vector3 | null = null;
  private lastZ: { upper: number; fore: number } | null = null;
  private last: [Quaternion, Quaternion, Quaternion] | null = null;

  constructor(private readonly body: BodyRig, left: boolean) {
    this.rig = body.rig;
    this.sign = left ? 1 : -1;
    this.upper = left ? 'leftUpperArm' : 'rightUpperArm';
    this.lower = left ? 'leftLowerArm' : 'rightLowerArm';
    this.hand = left ? 'leftHand' : 'rightHand';
    this.fingers = fingerBones(left).map((n) => (this.rig.has(n) ? n : null));
    this.valid = this.rig.has(this.upper) && this.rig.has(this.lower) && this.rig.has(this.hand);
    if (!this.valid) return;

    const u = this.rig.rest(this.upper)!, l = this.rig.rest(this.lower)!, h = this.rig.rest(this.hand)!;
    this.upperLength = u.distanceTo(l);
    this.foreLength = l.distanceTo(h);
    this.valid = this.upperLength > 1e-3 && this.foreLength > 1e-3;
    if (!this.valid) return;
    this.restUpper.copy(l).sub(u).normalize();
    this.restLower.copy(h).sub(l).normalize();
    this.hinge.crossVectors(this.restUpper, new Vector3(0, 0, 1)).normalize();

    const at = (i: number): Vector3 | null => (this.fingers[i] ? this.rig.rest(this.fingers[i]!) : null);
    const middle = at(6), index = at(3), little = at(12);
    this.handDir.copy(middle ? middle.clone().sub(h).normalize() : this.restLower);
    this.handLength = middle ? middle.distanceTo(h) * 2.1 : this.foreLength * 0.7;
    const across = reject(index && little ? index.clone().sub(little) : new Vector3(0, 0, 1), this.handDir);
    this.handAcross.copy(across.lengthSq() > 1e-8 ? across.normalize() : new Vector3(0, 0, 1));
    const palm = new Vector3().crossVectors(this.handDir, this.handAcross).multiplyScalar(this.sign).normalize();

    for (let i = 0; i < 15; i++) {
      const p = at(i), child = i % 3 < 2 ? at(i + 1) : null, parent = i % 3 === 2 ? at(i - 1) : null;
      const dir = p && child ? child.sub(p).normalize() : p && parent ? p.clone().sub(parent).normalize() : this.handDir.clone();
      // 親指の付け根は手のひらを横切って小指の側へ、ほかの関節は手のひらの側へ曲がる。
      const towards = i === 0 ? palm.clone().addScaledVector(this.handAcross, -0.6).normalize() : palm;
      this.curlAxis.push(new Vector3().crossVectors(dir, towards).normalize());
      this.spreadAxis.push(new Vector3().crossVectors(dir, this.handAcross).normalize());
    }
  }

  apply(p: ArmPose, s: Settings, dt: number, collide: boolean): void {
    const rig = this.rig;
    const S = rig.position(this.upper);
    const w = p.weight;
    const restUpper = rig.local(this.upper)!.clone(), restLower = rig.local(this.lower)!.clone(), restHand = rig.local(this.hand)!.clone();
    let toUpper = restUpper, toLower = restLower, toHand = restHand;
    if (w > 1e-3) {
      const { elbow: E, wrist: W } = this.solve(p, s, S, rig.position(this.lower), rig.position(this.hand), collide);
      const u = E.clone().sub(S).normalize(), f = W.clone().sub(E).normalize();
      const n = this.stableHinge(u, f);

      const upperRoot = lookRotation(u, n).multiply(lookRotation(this.restUpper, this.hinge).invert());
      // 前腕は上腕から見た向きで表す。曲げの軸が同じなので、肘だけが曲がる。
      const fLocal = f.clone().applyQuaternion(upperRoot.clone().invert());
      const lowerLocal = lookRotation(fLocal, this.hinge).multiply(lookRotation(this.restLower, this.hinge).invert());
      let handLocal = restHand;
      if (p.handWeight > 1e-3 && p.handForward.lengthSq() > 0.5) {
        const handRoot = lookRotation(p.handForward, p.handAcross).multiply(lookRotation(this.handDir, this.handAcross).invert());
        const rel = (): Quaternion => upperRoot.clone().multiply(lowerLocal).invert().multiply(handRoot);
        // 手のひらの返しの半分は、本物の腕と同じように前腕のねじれで受け持つ。
        lowerLocal.multiply(rotAxis(this.restLower, clamp(twistAngle(rel(), this.restLower) * 0.5, -70, 70)));
        handLocal = restHand.clone().slerp(limitWrist(rel(), this.restLower), p.handWeight);
      }
      const upperLocal = rig.parentRotation(this.upper).invert().multiply(upperRoot);

      toUpper = restUpper.clone().slerp(upperLocal, w);
      toLower = restLower.clone().slerp(lowerLocal, w);
      toHand = restHand.clone().slerp(handLocal, w);
    } else {
      this.lastZ = null;
      this.lastHinge = null;
    }
    if (!this.active) {
      this.qUpper.copy(restUpper);
      this.qLower.copy(restLower);
      this.qHand.copy(restHand);
      this.active = true;
    }
    rig.set(this.upper, follow(this.qUpper, toUpper, UPPER_SPEED, dt));
    rig.set(this.lower, follow(this.qLower, toLower, LOWER_SPEED, dt));
    rig.set(this.hand, follow(this.qHand, toHand, HAND_SPEED, dt));
    if (collide) this.pushOut(S);
    // 押し出した分も含めて速さを制限する。離す距離には腕の太さの余裕があるので、少し遅れても体には入らない。
    // 次のフレームは、実際に見せた姿勢から動かす。
    this.qUpper = limitSpeed(this.qUpper, rig.local(this.upper)!, UPPER_SPEED * PUSH_SPEED, dt);
    this.qLower = limitSpeed(this.qLower, rig.local(this.lower)!, LOWER_SPEED * PUSH_SPEED, dt);
    this.qHand = limitSpeed(this.qHand, rig.local(this.hand)!, HAND_SPEED, dt);
    rig.set(this.upper, this.qUpper);
    rig.set(this.lower, this.qLower);
    rig.set(this.hand, this.qHand);
    this.applyFingers(p, dt);
    this.measure(S, dt);
  }

  /** 肘がほぼ伸びていると曲げの軸が定まらないので、前のフレームの軸へ寄せる。 */
  private stableHinge(u: Vector3, f: Vector3): Vector3 {
    let keep = this.lastHinge ? reject(this.lastHinge, u) : new Vector3().crossVectors(u, new Vector3(0, 0, 1));
    if (keep.lengthSq() < 1e-6) keep = new Vector3().crossVectors(u, new Vector3(0, 1, 0));
    keep.normalize();
    const n = new Vector3().crossVectors(u, f);
    const bend = Math.atan2(n.length(), u.dot(f)) * RAD;
    const hinge = n.lengthSq() < 1e-8 ? keep : slerpUnit(keep, n.normalize(), clamp01(bend / 15)).normalize();
    this.lastHinge = hinge.clone();
    return hinge;
  }

  private solve(p: ArmPose, s: Settings, S: Vector3, restE: Vector3, restW: Vector3, collide: boolean): { elbow: Vector3; wrist: Vector3 } {
    const a = this.upperLength, b = this.foreLength;
    const pole = S.clone().addScaledVector(new Vector3(this.sign * 0.6, -1, -0.3).normalize(), a);
    // 肘が映っていないとき: 手は肩の前の、無理のない距離にあるとみなす。
    const w2 = amplify(p.wrist.clone().multiplyScalar(a + b), restW, S, s.armGain);
    const reach = 0.82 * (a + b);
    let zw = Math.sqrt(Math.max(0, reach * reach - w2.lengthSq()));
    if (p.depthWeight > 0) zw = lerp(zw, zw * Math.sign(p.upperDepth * a + p.foreDepth * b + 1e-4), p.depthWeight);
    const guess = twoBoneIK(S, S.clone().add(new Vector3(w2.x, w2.y, zw)), pole, a, b);

    let W = guess.wrist;
    let poleTarget = guess.elbow;
    if (p.elbowWeight > 1e-3) {
      const e2 = amplify(p.elbow.clone().multiplyScalar(a), restE, S, s.armGain).clampLength(0, a);
      const f2 = amplify(p.forearm.clone().multiplyScalar(b), restW, restE, s.armGain).clampLength(0, b);
      const ze = Math.sqrt(Math.max(0, a * a - e2.lengthSq()));
      const zf = Math.sqrt(Math.max(0, b * b - f2.lengthSq()));
      let best = Infinity, bestE = ze, bestF = zf;
      for (const se of ze < 1e-4 ? [1] : [1, -1])
        for (const sf of zf < 1e-4 ? [1] : [1, -1]) {
          const score = this.score(p, S, e2, f2, se * ze, sf * zf);
          if (score < best) {
            best = score;
            bestE = se * ze;
            bestF = sf * zf;
          }
        }
      this.lastZ = { upper: bestE, fore: bestF };
      const Et = S.clone().add(new Vector3(e2.x, e2.y, bestE));
      const Wt = Et.clone().add(new Vector3(f2.x, f2.y, bestF));
      W = W.lerp(Wt, p.elbowWeight);
      poleTarget = poleTarget.clone().lerp(Et, p.elbowWeight);
    }
    if (!collide) return twoBoneIK(S, W, poleTarget, a, b);

    this.bringForward(p, W, poleTarget);
    this.resolve(p, W, poleTarget);
    let out = twoBoneIK(S, W, poleTarget, a, b);
    // IK で肘が胴へ戻ることがあるので、肘の向きを外へ押してもう一度解く。
    const ce = this.body.clearance(out.elbow), cm = this.body.clearance(out.elbow.clone().add(out.wrist).multiplyScalar(0.5));
    const need = this.body.armRadius;
    const worst = ce.distance < cm.distance ? ce : cm;
    if (worst.distance < need)
      out = twoBoneIK(S, out.wrist, out.elbow.clone().addScaledVector(worst.normal, 2 * (need - worst.distance + 0.01)), a, b);
    return out;
  }

  private score(p: ArmPose, S: Vector3, e2: Vector2, f2: Vector2, zE: number, zF: number): number {
    const a = this.upperLength, b = this.foreLength;
    let score = (0.5 * Math.max(0, -zE)) / a + (0.9 * Math.max(0, -zF)) / b;
    if (p.depthWeight > 0) score += p.depthWeight * (Math.abs(zE / a - p.upperDepth) + Math.abs(zF / b - p.foreDepth));
    if (this.lastZ) score += 0.4 * (Math.abs(zE - this.lastZ.upper) / a + Math.abs(zF - this.lastZ.fore) / b);
    const E = S.clone().add(new Vector3(e2.x, e2.y, zE));
    const W = E.clone().add(new Vector3(f2.x, f2.y, zF));
    if (this.body.clearance(W).distance < 0) score += 1.5;
    if (this.body.clearance(E.clone().add(W).multiplyScalar(0.5)).distance < 0) score += 1;
    // 肘は下・外・後ろを向く。腕を下げたまま肘だけが上を向く姿勢は不自然。
    const u = E.clone().sub(S).divideScalar(a), f = W.clone().sub(E).divideScalar(b);
    const bend = f.clone().addScaledVector(u, -f.dot(u)).negate();
    if (bend.lengthSq() > 1e-4 && u.y < 0) score += 0.8 * Math.max(0, bend.normalize().y - 0.3);
    return score;
  }

  /** カメラに映っている手が体に重なっていれば、手は体の前にある。奥行きの推定が後ろを指していても、手前へ出す。 */
  private bringForward(p: ArmPose, W: Vector3, pole: Vector3): void {
    const withHead = p.handWeight > 0.3, gap = this.body.armRadius;
    for (const t of [1, 0.75, 0.5]) {
      const q = pole.clone().lerp(W, t);
      const z = this.body.front(q.x, q.y, withHead);
      if (z !== null && q.z < z + gap) W.z += (z + gap - q.z) / t;
    }
  }

  /** 目標の手首と肘を、胴と頭の外へ押し出す（引数を書き換える）。 */
  private resolve(p: ArmPose, W: Vector3, pole: Vector3): void {
    for (let i = 0; i < 3; i++) {
      let dir = W.clone().sub(pole).normalize();
      if (p.handWeight > 1e-3 && p.handForward.lengthSq() > 0.5) dir = slerpUnit(dir, p.handForward.clone().normalize(), p.handWeight);
      const cw = this.body.clearance(W), ch = this.body.clearance(W.clone().addScaledVector(dir, this.handLength * 0.35));
      const gap = this.body.armRadius;
      const dw = cw.distance - gap, dh = ch.distance - gap;
      if (dw >= 0 && dh >= 0) break;
      if (dw < dh) W.addScaledVector(cw.normal, -dw);
      else W.addScaledVector(ch.normal, -dh);
    }
    const cp = this.body.clearance(pole);
    const gap = this.body.armRadius;
    if (cp.distance < gap) pole.addScaledVector(cp.normal, gap - cp.distance);
  }

  /** いちばん深く入っている点を、関節の動きの合計がいちばん小さくなるように外へ出す。これを、どの点も出るまで繰り返す。 */
  private pushOut(S: Vector3): void {
    const rig = this.rig, radius = this.body.armRadius;
    for (let i = 0; i < 32; i++) {
      const E = rig.position(this.lower), W = rig.position(this.hand);
      let worst: { point: Vector3; normal: Vector3; depth: number; hand: boolean } | null = null;
      const test = (point: Vector3, gap: number, hand: boolean): void => {
        const hit = this.body.clearance(point), depth = gap - hit.distance;
        if (depth > (worst?.depth ?? 0)) worst = { point, normal: hit.normal, depth, hand };
      };
      test(E.clone().lerp(W, 0.5), radius, false);
      test(W, radius * WRIST_GAP, false);
      test(this.handCenter(W), radius * HAND_GAP, true);
      const found = worst as { point: Vector3; normal: Vector3; depth: number; hand: boolean } | null;
      if (!found) return;
      const { point, normal, depth, hand } = found;
      // 背中の側へは押し出さない。腕は体の横か前を通る。
      const n = normal.z < 0 ? new Vector3(normal.x, normal.y, -0.5 * normal.z).normalize() : normal;
      // 各関節を回したときに、点が法線の向きへ動く量（長さが 1 rad あたりの m）。
      const shoulder = point.clone().sub(S).cross(n);
      const u = E.clone().sub(S).normalize(), f = W.clone().sub(E).normalize();
      const axis = new Vector3().crossVectors(u, f);
      const bend = Math.atan2(axis.length(), u.dot(f)) * RAD;
      const elbow = axis.lengthSq() > 1e-6 ? point.clone().sub(E).cross(n).dot(axis.normalize()) : 0;
      const wrist = hand ? point.clone().sub(W).cross(n) : new Vector3();
      const sum = shoulder.lengthSq() + ELBOW_SHARE * elbow * elbow + HAND_SHARE * wrist.lengthSq();
      if (sum < 1e-8) return;
      const k = Math.min((depth + 5e-4) / sum, 0.35 / Math.sqrt(sum));
      const turn = (bone: BoneName, v: Vector3, share: number): void => {
        const angle = v.length() * k * share * RAD;
        if (angle > 1e-6) rig.setRotation(bone, rotAxis(v.clone().normalize(), angle).multiply(rig.rotation(bone)));
      };
      if (hand) turn(this.hand, wrist, HAND_SHARE);
      // 肘は曲げ伸ばしだけ。逆には反らさない。
      const flex = clamp(elbow * k * ELBOW_SHARE * RAD, Math.min(0, 2 - bend), Math.max(0, MAX_BEND - bend));
      if (Math.abs(flex) > 1e-6) rig.setRotation(this.lower, rotAxis(axis, flex).multiply(rig.rotation(this.lower)));
      turn(this.upper, shoulder, 1);
    }
  }

  private handCenter(W: Vector3): Vector3 {
    return W.clone().add(this.handDir.clone().applyQuaternion(this.rig.rotation(this.hand)).multiplyScalar(this.handLength * 0.35));
  }

  private applyFingers(p: ArmPose, dt: number): void {
    if (p.fingerWeight <= 1e-3) {
      this.fingersActive = false;
      return;
    }
    for (let i = 0; i < 15; i++) {
      const name = this.fingers[i];
      if (!name) continue;
      const rest = this.rig.local(name)!.clone();
      const tracked = rotAxis(this.curlAxis[i]!, p.curl[i]!);
      if (i % 3 === 0) tracked.premultiply(rotAxis(this.spreadAxis[i]!, p.spread[i / 3]!));
      if (!this.fingersActive) this.qFingers[i]!.copy(rest);
      this.qFingers[i] = follow(this.qFingers[i]!, rest.slerp(tracked, p.fingerWeight), FINGER_SPEED, dt);
      this.rig.set(name, this.qFingers[i]!);
    }
    this.fingersActive = true;
  }

  private measure(S: Vector3, dt: number): void {
    const rig = this.rig;
    const E = rig.position(this.lower), W = rig.position(this.hand);
    const length = this.upperLength + this.foreLength;
    const distal = this.fingers[8];
    const tip = distal ? rig.position(distal) : this.handCenter(W);
    this.elbow.set(E.x - S.x, E.y - S.y).divideScalar(length);
    this.wrist.set(W.x - S.x, W.y - S.y).divideScalar(length);
    this.tip.set(tip.x - S.x, tip.y - S.y).divideScalar(length);
    this.clearance = Math.min(this.body.clearance(W).distance, this.body.clearance(this.handCenter(W)).distance,
      this.body.clearance(E.add(W).multiplyScalar(0.5)).distance);
    this.body.minClearance = Math.min(this.body.minClearance, this.clearance);

    const now: [Quaternion, Quaternion, Quaternion] = [rig.local(this.upper)!.clone(), rig.local(this.lower)!.clone(), rig.local(this.hand)!.clone()];
    if (dt > 0 && this.last) {
      const speed = Math.max(...now.map((q, i) => angleBetween(q, this.last![i]!))) / dt;
      this.body.maxAngularSpeed = Math.max(this.body.maxAngularSpeed, speed);
    }
    this.last = now;
  }
}

/** 待機ポーズからの動きだけを拡大・縮小する。 */
function amplify(tracked: Vector2, rest: Vector3, origin: Vector3, gain: number): Vector2 {
  const base = new Vector2(rest.x - origin.x, rest.y - origin.y);
  return tracked.sub(base).multiplyScalar(gain).add(base);
}

function follow(current: Quaternion, target: Quaternion, speed: number, dt: number): Quaternion {
  if (dt <= 0) return target.clone();
  const smoothed = current.clone().slerp(target, 1 - Math.exp(-dt / SMOOTH_TIME));
  return rotateTowards(current, smoothed, speed * dt);
}

const limitSpeed = (from: Quaternion, to: Quaternion, speed: number, dt: number): Quaternion =>
  dt > 0 ? rotateTowards(from, to, speed * dt) : to.clone();
