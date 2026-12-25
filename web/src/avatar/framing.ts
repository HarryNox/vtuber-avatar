import { DEG } from '../tracking/math';

/** 画面に収めたい範囲（m）。頭のてっぺんから腰までと、腕を曲げたときの肘あたりまでの幅。 */
export interface Subject {
  top: number;
  bottom: number;
  halfWidth: number;
}

/** 状態の表示や操作のボタンが重なる部分（画面の高さに対する割合）。 */
export interface Insets {
  top: number;
  bottom: number;
}

export interface View {
  viewFov: number;
  /** 1 = 自動で決めた大きさ。大きいほど拡大。 */
  viewZoom: number;
  viewHeight: number;
  viewOffsetX: number;
}

export interface Frame {
  distance: number;
  x: number;
  y: number;
  /** 画面の高さに映る範囲（m）。 */
  visibleHeight: number;
}

/** 頭の上に空ける余白（映る高さに対する割合）。 */
const MARGIN = 0.035;

/**
 * 顔と上半身がちょうど収まる枠を決める。横長では高さ、縦長では幅で大きさが決まる。
 * 縦長で高さが余るときは、頭の上を空けずに、余りを体の下の方を映すのに使う。
 */
export function frameSubject(s: Subject, aspect: number, insets: Insets, view: View): Frame {
  const height = s.top - s.bottom;
  const usable = 1 - insets.top - insets.bottom - MARGIN;
  const full = Math.max(height / usable, (2 * s.halfWidth) / aspect);
  // 拡大しても、自動の枠の中心は動かさない。
  const center = s.top + (insets.top + MARGIN) * full - full / 2;
  const visibleHeight = full / view.viewZoom;
  return {
    distance: visibleHeight / 2 / Math.tan((view.viewFov * DEG) / 2),
    x: view.viewOffsetX, y: center + view.viewHeight, visibleHeight,
  };
}
