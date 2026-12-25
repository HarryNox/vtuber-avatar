export type LipSyncMode = 'both' | 'camera' | 'mic';
export type BackgroundMode = 'transparent' | 'green' | 'blue' | 'magenta' | 'custom';
export type Quality = 'auto' | 'high' | 'medium' | 'low';
export type Language = 'ja' | 'en';

/** 「正面・ふつうの状態」の計測値。映像の左右はミラー前の画像の左右。 */
export interface Calibration {
  valid: boolean;
  yaw: number;
  pitch: number;
  roll: number;
  eyeLeft: number;
  eyeRight: number;
  brow: number;
  mouthOpen: number;
  mouthWidth: number;
  gazeX: number;
  gazeY: number;
  faceX: number;
  faceScale: number;
  bodyValid: boolean;
  /** 肩幅と両肩の中点（映像の幅に対する割合）、肩の線の角度、体のひねり、肩から目までの高さ（肩幅が 1）。 */
  shoulderWidth: number;
  shoulderX: number;
  shoulderRoll: number;
  shoulderYaw: number;
  neckHeight: number;
}

export const defaultCalibration = (): Calibration => ({
  valid: false, yaw: 0, pitch: 0, roll: 0, eyeLeft: 0.3, eyeRight: 0.3, brow: 0.36, mouthOpen: 0, mouthWidth: 0.8,
  gazeX: 0, gazeY: 0, faceX: 0.5, faceScale: 0.07,
  bodyValid: false, shoulderWidth: 0.3, shoulderX: 0.5, shoulderRoll: 0, shoulderYaw: 0, neckHeight: 0.55,
});

export interface Settings {
  version: number;
  language: Language;
  avatar: string;

  cameraId: string;
  cameraHeight: number;
  mirror: boolean;
  quality: Quality;

  headYawGain: number;
  headPitchGain: number;
  headRollGain: number;
  headSmoothing: number;
  faceSmoothing: number;
  bodyFollow: number;
  bodyLean: number;

  linkEyes: boolean;
  eyeCloseEase: number;
  browGain: number;
  gazeEnabled: boolean;
  gazeGain: number;
  autoBlinkWhenLost: boolean;

  lipSyncMode: LipSyncMode;
  mouthGain: number;
  micId: string;
  micGain: number;
  noiseGate: number;
  formantScale: number;
  vowelStrength: number;

  breathing: number;
  idleMotion: number;
  armAngle: number;
  elbowBend: number;

  upperBodyEnabled: boolean;
  armsEnabled: boolean;
  fingersEnabled: boolean;
  upperBodyGain: number;
  armGain: number;
  fingerGain: number;
  bodySmoothing: number;
  handSmoothing: number;

  background: BackgroundMode;
  backgroundColor: string;
  targetFps: number;

  viewFov: number;
  /** 1 = 顔と上半身が収まる大きさ（自動）。大きいほど拡大。 */
  viewZoom: number;
  viewHeight: number;
  viewOffsetX: number;
  avatarYaw: number;
  lightIntensity: number;
  lightYaw: number;
  lightPitch: number;
  ambient: number;
  rimLight: number;

  showPreview: boolean;
  showPoints: boolean;
  showStatus: boolean;

  calibration: Calibration;
}

export const SETTINGS_VERSION = 1;

export const defaultSettings = (): Settings => ({
  version: SETTINGS_VERSION,
  language: typeof navigator !== 'undefined' && !navigator.language.toLowerCase().startsWith('ja') ? 'en' : 'ja',
  avatar: 'twist',
  cameraId: '', cameraHeight: 720, mirror: true, quality: 'auto',
  headYawGain: 1, headPitchGain: 1, headRollGain: 1, headSmoothing: 0.5, faceSmoothing: 0.5, bodyFollow: 0.35, bodyLean: 1,
  linkEyes: true, eyeCloseEase: 0.4, browGain: 1, gazeEnabled: true, gazeGain: 1, autoBlinkWhenLost: true,
  lipSyncMode: 'both', mouthGain: 1, micId: '', micGain: 1, noiseGate: 0.3, formantScale: 1.1, vowelStrength: 1,
  breathing: 1, idleMotion: 1, armAngle: 78, elbowBend: 28,
  upperBodyEnabled: true, armsEnabled: true, fingersEnabled: true, upperBodyGain: 1, armGain: 1, fingerGain: 1,
  bodySmoothing: 0.5, handSmoothing: 0.5,
  background: 'transparent', backgroundColor: '#3a4252', targetFps: 60,
  viewFov: 22, viewZoom: 1, viewHeight: 0, viewOffsetX: 0, avatarYaw: 0,
  lightIntensity: 0.9, lightYaw: -25, lightPitch: 30, ambient: 0.25, rimLight: 0.25,
  showPreview: true, showPoints: true, showStatus: true,
  calibration: defaultCalibration(),
});

/** 数値の設定の範囲。設定画面のスライダーと、保存された値の検査で共用する。 */
export const RANGES = {
  headYawGain: [0, 2], headPitchGain: [0, 2], headRollGain: [0, 2], headSmoothing: [0, 1], faceSmoothing: [0, 1],
  bodyFollow: [0, 0.8], bodyLean: [0, 2], eyeCloseEase: [0, 1], browGain: [0, 2], gazeGain: [0, 2],
  mouthGain: [0.2, 2.5], micGain: [0.2, 5], noiseGate: [0, 1], formantScale: [0.95, 1.3], vowelStrength: [0.2, 1.5],
  breathing: [0, 2], idleMotion: [0, 2], armAngle: [55, 88], elbowBend: [0, 60],
  upperBodyGain: [0, 2], armGain: [0.5, 1.5], fingerGain: [0, 1.5], bodySmoothing: [0, 1], handSmoothing: [0, 1],
  viewFov: [10, 50], viewZoom: [0.4, 4], viewHeight: [-0.8, 0.8], viewOffsetX: [-1, 1], avatarYaw: [-45, 45],
  lightIntensity: [0.2, 2], lightYaw: [-90, 90], lightPitch: [-10, 80], ambient: [0, 1.2], rimLight: [0, 1.5],
} as const satisfies Partial<Record<keyof Settings, readonly [number, number]>>;

export type RangeKey = keyof typeof RANGES;

const CHOICES: Partial<Record<keyof Settings, readonly (string | number)[]>> = {
  language: ['ja', 'en'],
  quality: ['auto', 'high', 'medium', 'low'],
  lipSyncMode: ['both', 'camera', 'mic'],
  background: ['transparent', 'green', 'blue', 'magenta', 'custom'],
  cameraHeight: [480, 720, 1080],
  targetFps: [30, 60],
};

/** 保存された値や URL の値を検査し、型や範囲が合わないものは初期値に置き換える。 */
export function sanitize(input: unknown): Settings {
  const out = defaultSettings();
  if (typeof input !== 'object' || input === null) return out;
  const source = input as Record<string, unknown>;
  const target = out as unknown as Record<string, unknown>;
  for (const key of Object.keys(out) as (keyof Settings)[]) {
    const v = source[key];
    if (key === 'calibration' || key === 'version' || typeof v !== typeof target[key]) continue;
    if (typeof v === 'number') {
      if (!Number.isFinite(v)) continue;
      const range = (RANGES as Partial<Record<string, readonly [number, number]>>)[key];
      if (range) {
        target[key] = Math.min(range[1], Math.max(range[0], v));
        continue;
      }
    }
    const choices = CHOICES[key];
    if (choices && !choices.includes(v as string | number)) continue;
    if (key === 'backgroundColor' && !/^#[0-9a-f]{6}$/i.test(v as string)) continue;
    target[key] = v;
  }
  const c = source['calibration'];
  if (typeof c === 'object' && c !== null) {
    const from = c as Record<string, unknown>;
    const to = out.calibration as unknown as Record<string, unknown>;
    const ok = Object.keys(to).every((k) => typeof from[k] === typeof to[k] && (typeof from[k] !== 'number' || Number.isFinite(from[k])));
    if (ok) for (const k of Object.keys(to)) to[k] = from[k];
  }
  return out;
}

const KEY = 'vtuber-avatar.settings';

export function loadSettings(): Settings {
  try {
    const text = localStorage.getItem(KEY);
    return sanitize(text ? JSON.parse(text) : null);
  } catch {
    return defaultSettings();
  }
}

export function saveSettings(s: Settings): boolean {
  try {
    localStorage.setItem(KEY, JSON.stringify(s));
    return true;
  } catch {
    return false;
  }
}

/** 初期値と違う項目だけを URL に載せられる文字列にする（OBS のブラウザソースへ設定を渡すため）。 */
export function encodeSettings(s: Settings): string {
  const base = defaultSettings() as unknown as Record<string, unknown>;
  const all = s as unknown as Record<string, unknown>;
  const diff: Record<string, unknown> = {};
  // 機器の ID はブラウザごとに違うため渡しても使えない。
  const skip = new Set(['version', 'cameraId', 'micId', 'calibration']);
  for (const k of Object.keys(base)) if (!skip.has(k) && all[k] !== base[k]) diff[k] = all[k];
  return encodeURIComponent(JSON.stringify(diff));
}

export function decodeSettings(text: string): Settings {
  try {
    return sanitize(JSON.parse(text));
  } catch {
    return defaultSettings();
  }
}
