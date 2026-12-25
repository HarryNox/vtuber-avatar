import { Matrix4, Quaternion, Vector3 } from 'three';
import { DEG, RAD, clamp } from '../tracking/math';

const X = new Vector3(1, 0, 0);
const Y = new Vector3(0, 1, 0);
const Z = new Vector3(0, 0, 1);

export const rotX = (degrees: number): Quaternion => new Quaternion().setFromAxisAngle(X, degrees * DEG);
export const rotY = (degrees: number): Quaternion => new Quaternion().setFromAxisAngle(Y, degrees * DEG);
export const rotZ = (degrees: number): Quaternion => new Quaternion().setFromAxisAngle(Z, degrees * DEG);
export const rotAxis = (axis: Vector3, degrees: number): Quaternion => new Quaternion().setFromAxisAngle(axis, degrees * DEG);

/** AvatarPose の符号（pitch 下、yaw 右、roll 左）の角度から回転を作る。 */
export const poseRotation = (pitch: number, yaw: number, roll: number): Quaternion =>
  rotY(-yaw).multiply(rotX(pitch)).multiply(rotZ(-roll));

/** z 軸が forward、y 軸が up の側を向く回転。 */
export function lookRotation(forward: Vector3, up: Vector3): Quaternion {
  const f = forward.clone().normalize();
  const r = new Vector3().crossVectors(up, f);
  if (r.lengthSq() < 1e-10) r.crossVectors(Math.abs(f.y) < 0.9 ? Y : X, f);
  r.normalize();
  return new Quaternion().setFromRotationMatrix(new Matrix4().makeBasis(r, new Vector3().crossVectors(f, r), f));
}

export const angleBetween = (a: Quaternion, b: Quaternion): number => a.angleTo(b) * RAD;

/** current から target へ、最大 degrees 度だけ回す。 */
export function rotateTowards(current: Quaternion, target: Quaternion, degrees: number): Quaternion {
  return current.clone().rotateTowards(target, Math.max(0, degrees) * DEG);
}

/** axis のまわりのねじれの角度（度、-180〜180）。 */
export function twistAngle(q: Quaternion, axis: Vector3): number {
  const d = q.x * axis.x + q.y * axis.y + q.z * axis.z;
  if (Math.abs(d) < 1e-9 && Math.abs(q.w) < 1e-9) return 0;
  const angle = 2 * Math.atan2(d, q.w) * RAD;
  return angle > 180 ? angle - 360 : angle < -180 ? angle + 360 : angle;
}

/** 手首を人の可動域に収める。曲げは 75 度まで、残ったねじれは 50 度まで。 */
export function limitWrist(q: Quaternion, axis: Vector3): Quaternion {
  const twist = twistAngle(q, axis);
  const swing = q.clone().multiply(rotAxis(axis, twist).invert());
  if (swing.w < 0) swing.set(-swing.x, -swing.y, -swing.z, -swing.w);
  const angle = 2 * Math.acos(clamp(swing.w, -1, 1)) * RAD;
  if (angle > 75) swing.slerpQuaternions(new Quaternion(), swing.clone(), 75 / angle);
  return swing.multiply(rotAxis(axis, clamp(twist, -50, 50)));
}

export function slerpUnit(a: Vector3, b: Vector3, t: number): Vector3 {
  const q = new Quaternion().setFromUnitVectors(a, b);
  return a.clone().applyQuaternion(new Quaternion().slerp(q, t));
}

/** v から、単位ベクトル axis の方向の成分を除く。 */
export const reject = (v: Vector3, axis: Vector3): Vector3 => v.clone().addScaledVector(axis, -v.dot(axis));
