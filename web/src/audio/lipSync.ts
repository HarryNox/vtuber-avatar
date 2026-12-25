import type { Settings } from '../app/settings';
import { clamp01, lerp } from '../tracking/math';
import { VOWELS, VowelAnalyzer } from './vowelAnalyzer';

/** マイクから聞き取った母音と、カメラで見た口の形を合わせて「あいうえお」の口を作る。 */
export class LipSync {
  readonly analyzer = new VowelAnalyzer();
  /** あ・い・う・え・お の順の口の形の強さ。 */
  readonly weights = new Float32Array(VOWELS);

  configure(s: Settings): void {
    this.analyzer.formantScale = s.formantScale;
    this.analyzer.noiseGate = s.noiseGate;
    this.analyzer.gain = s.micGain;
  }

  /** micActive が false なら、マイクを使わずカメラだけで動かす。 */
  mix(s: Settings, micActive: boolean, open: number, wideness: number, dt: number): void {
    const wide = clamp01(wideness), narrow = clamp01(-wideness);
    const camera = [
      open * (1 - wide * 0.6) * (1 - narrow * 0.7),
      Math.min(open * 2, 0.6) * wide * (1 - open),
      Math.min(open * 2.5, 0.7) * narrow * (1 - open),
      open * wide * 0.8,
      open * narrow * 0.9,
    ];
    const level = micActive ? this.analyzer.level : 0;
    const voice = this.analyzer.probabilities;
    const sum = camera.reduce((a, b) => a + b, 0);
    let target: number[];
    if (s.lipSyncMode === 'camera' || (s.lipSyncMode === 'both' && !micActive)) {
      target = camera;
    } else if (s.lipSyncMode === 'mic') {
      target = Array.from(voice, (p) => p * level);
    } else if (level > 0.05) {
      const amplitude = Math.max(level, open * 0.9), k = sum > 0.05 ? 0.25 : 0;
      target = camera.map((c, i) => lerp(voice[i]!, sum > 0.05 ? c / sum : 0, k) * amplitude);
    } else {
      target = camera.map((c) => c * 0.75);
    }
    for (let i = 0; i < VOWELS; i++) {
      const t = clamp01(target[i]! * s.vowelStrength);
      this.weights[i] = lerp(this.weights[i]!, t, clamp01(dt / (t > this.weights[i]! ? 0.035 : 0.09)));
    }
  }
}
