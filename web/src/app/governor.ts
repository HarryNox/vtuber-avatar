import type { PoseModel } from '../tracking/raw';
import type { Quality } from './settings';

/** 処理の重さの段階。0 が最も高品質。 */
export interface Profile {
  /** 認識に使う映像の長い辺の画素数。 */
  analysisWidth: number;
  pose: PoseModel;
  /** 体と手の認識を行う間隔の下限（ミリ秒）。 */
  bodyInterval: number;
  /** 手の認識を、体の認識の何回に 1 回行うか。 */
  handEvery: number;
  /** 顔の認識を行う間隔の下限（ミリ秒）。 */
  faceInterval: number;
  maxPixelRatio: number;
  maxFps: number;
}

export const PROFILES: readonly Profile[] = [
  { analysisWidth: 1280, pose: 'full', bodyInterval: 0, handEvery: 1, faceInterval: 0, maxPixelRatio: 2, maxFps: 60 },
  { analysisWidth: 960, pose: 'full', bodyInterval: 45, handEvery: 1, faceInterval: 0, maxPixelRatio: 1.5, maxFps: 60 },
  { analysisWidth: 640, pose: 'lite', bodyInterval: 60, handEvery: 1, faceInterval: 0, maxPixelRatio: 1.25, maxFps: 60 },
  { analysisWidth: 640, pose: 'lite', bodyInterval: 95, handEvery: 2, faceInterval: 0, maxPixelRatio: 1, maxFps: 30 },
  { analysisWidth: 480, pose: 'lite', bodyInterval: 160, handEvery: 2, faceInterval: 30, maxPixelRatio: 0.75, maxFps: 30 },
];

const FIXED: Record<Exclude<Quality, 'auto'>, number> = { high: 0, medium: 1, low: 3 };

export interface LoadSample {
  /** 描画の速さと、その目標（どちらもコマ/秒）。 */
  renderFps: number;
  targetFps: number;
  /** 顔の認識の速さと、カメラの速さ。認識していないときは 0。 */
  faceFps: number;
  cameraFps: number;
}

const DOWN_AFTER = 2;
const UP_AFTER = 8;
const MAX_UP_AFTER = 120;
/** 認識がこの速さ（コマ/秒）あれば、画質を落としてまで速くはしない。 */
const ENOUGH_FACE = 20;
/** 段階を下げた効果を見るまでの時間と、効果が無かったときに認識の遅さを理由に下げない時間（秒）。 */
const TRIAL = 4, NO_TRIAL = 60;

/** 1 秒ごとの速さを見て、重ければ段階を下げ、余裕が続けば戻す。 */
export class Governor {
  level: number;
  private bad = 0;
  private good = 0;
  private upAfter = UP_AFTER;
  private sinceUp = Infinity;
  /** 認識が遅いために段階を下げたときの、下げる前の速さ。 */
  private trial: { fps: number; left: number } | null = null;
  private noTrial = 0;

  constructor(private readonly startLevel: number) {
    this.level = startLevel;
  }

  setQuality(q: Quality): void {
    this.level = q === 'auto' ? this.startLevel : FIXED[q];
    this.bad = this.good = 0;
    this.upAfter = UP_AFTER;
    this.trial = null;
    this.noTrial = 0;
  }

  profile(s: { targetFps: number }): Profile {
    const p = PROFILES[this.level]!;
    return { ...p, maxFps: Math.min(p.maxFps, s.targetFps) };
  }

  /** 段階が変わったら true。 */
  sample(q: Quality, v: LoadSample): boolean {
    if (q !== 'auto') {
      const changed = this.level !== FIXED[q];
      this.level = FIXED[q];
      return changed;
    }
    this.sinceUp++;
    const expected = Math.min(v.cameraFps, 1000 / Math.max(1, PROFILES[this.level]!.faceInterval));
    const slowRender = v.renderFps < v.targetFps * 0.75;
    this.noTrial--;
    if (this.trial && --this.trial.left <= 0) {
      // ほかのアプリの負荷などが原因なら、段階を下げても認識は速くならない。画質だけが落ちるので元に戻す。
      const useless = !slowRender && v.faceFps < this.trial.fps * 1.1;
      this.trial = null;
      if (useless && this.level > 0) {
        this.level--;
        this.bad = this.good = 0;
        this.noTrial = NO_TRIAL;
        return true;
      }
    }
    const slowFace = this.noTrial <= 0 && !this.trial && v.faceFps > 0 && v.faceFps < Math.min(ENOUGH_FACE, expected * 0.7);
    if (slowRender || slowFace) {
      this.good = 0;
      if (++this.bad >= DOWN_AFTER && this.level < PROFILES.length - 1) {
        // 戻した直後にまた重くなったなら、次に戻すまでの時間を延ばして、行き来を防ぐ。
        if (this.sinceUp < 20) this.upAfter = Math.min(MAX_UP_AFTER, this.upAfter * 2);
        this.trial = slowRender ? null : { fps: v.faceFps, left: TRIAL };
        this.level++;
        this.bad = 0;
        return true;
      }
      return false;
    }
    this.bad = 0;
    const roomy = v.renderFps > v.targetFps * 0.93 && (v.faceFps === 0 || v.faceFps > expected * 0.9);
    this.good = roomy ? this.good + 1 : 0;
    if (this.good >= this.upAfter && this.level > 0) {
      this.level--;
      this.good = 0;
      this.sinceUp = 0;
      return true;
    }
    return false;
  }
}

/** 端末の種類から、最初の段階を決める。 */
export function initialLevel(): number {
  const mobile = /Android|iPhone|iPad|iPod/i.test(navigator.userAgent) || (navigator.maxTouchPoints > 1 && /Macintosh/.test(navigator.userAgent));
  const cores = navigator.hardwareConcurrency || 4;
  return mobile ? 2 : cores <= 4 ? 1 : 0;
}
