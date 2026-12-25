import { Vector2, Vector3 } from 'three';

/**
 * アバターへ渡す目標値。角度は度。
 * yaw + = アバターから見て右を向く、pitch + = 下を向く、roll + = アバターの左肩の側へかしげる。
 * 視線は yaw + = 右、pitch + = 上。
 */
export interface AvatarPose {
  headYaw: number;
  headPitch: number;
  headRoll: number;
  leanRoll: number;
  leanPitch: number;
  blinkLeft: number;
  blinkRight: number;
  browUp: number;
  lookYaw: number;
  lookPitch: number;
  aa: number;
  ih: number;
  ou: number;
  ee: number;
  oh: number;
  trackingWeight: number;
}

export const neutralPose = (): AvatarPose => ({
  headYaw: 0, headPitch: 0, headRoll: 0, leanRoll: 0, leanPitch: 0, blinkLeft: 0, blinkRight: 0, browUp: 0,
  lookYaw: 0, lookPitch: 0, aa: 0, ih: 0, ou: 0, ee: 0, oh: 0, trackingWeight: 0,
});

/**
 * 上半身の目標値。座標はアバター基準の右手系で、x = アバターの左、y = 上、z = 前（カメラの側）。
 * 左右はアバター自身の左右（ミラーの設定は適用済み）。
 */
export class BodyPose {
  /** 0 = 胴は頭にだけついていく、1 = 認識した肩から動かす。 */
  torsoWeight = 0;
  roll = 0;
  pitch = 0;
  yaw = 0;
  /** 肩の上がり具合（肩幅に対する割合）。 */
  shrug = 0;
  readonly left = new ArmPose();
  readonly right = new ArmPose();
}

export class ArmPose {
  /** 0 = 待機ポーズ、1 = 追跡。 */
  weight = 0;
  /** 肘の位置をどれだけ映像から取るか（残りは推定）。 */
  elbowWeight = 0;
  /** 画像面での肩→肘（上腕の長さが 1）、肘→手首（前腕の長さが 1）、肩→手首（腕全体の長さが 1）。 */
  readonly elbow = new Vector2();
  readonly forearm = new Vector2();
  readonly wrist = new Vector2();
  /** 3D の姿勢から得た奥行きの手がかり。上腕・前腕の単位ベクトルの z。 */
  depthWeight = 0;
  upperDepth = 0;
  foreDepth = 0;
  handWeight = 0;
  /** 手首→中指の付け根。 */
  readonly handForward = new Vector3();
  /** 小指の付け根→人差し指の付け根（親指の側）。 */
  readonly handAcross = new Vector3();
  fingerWeight = 0;
  /** 指（親指から小指）× 3 関節の曲げ。度。 */
  readonly curl = new Float32Array(15);
  /** 指の開き。度。親指の側が正。 */
  readonly spread = new Float32Array(5);
}
