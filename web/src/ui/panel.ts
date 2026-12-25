import type { App } from '../app/app';
import { RANGES, defaultSettings, encodeSettings, type Language, type RangeKey, type Settings } from '../app/settings';
import { EMOTIONS } from '../avatar/avatar';
import { SAMPLES } from '../avatar/samples';
import { listDevices } from '../tracking/camera';
import { h, icon } from './dom';
import { DICTS, RANGE_LABELS, VRM_PROBLEMS, micProblem, pick, type Dict } from './i18n';

const TABS = ['tabAvatar', 'tabTracking', 'tabBody', 'tabMouth', 'tabLook', 'tabOther'] as const;
type Tab = (typeof TABS)[number];
type BooleanKey = { [K in keyof Settings]: Settings[K] extends boolean ? K : never }[keyof Settings];

const UNITS: Partial<Record<RangeKey, [digits: number, unit: string]>> = {
  avatarYaw: [0, '°'], armAngle: [0, '°'], elbowBend: [0, '°'], viewFov: [0, '°'], lightYaw: [0, '°'], lightPitch: [0, '°'],
  viewDistance: [2, ' m'], viewHeight: [2, ' m'], viewOffsetX: [2, ' m'],
};

/** 設定パネル。タブを開くたびに中身を作り直し、数値の表示だけを毎回更新する。 */
export class Panel {
  readonly element = h('aside', { class: 'panel', id: 'panel' });
  onClose: () => void = () => undefined;
  onLanguage: () => void = () => undefined;
  private tab: Tab = 'tabAvatar';
  private live: (() => void)[] = [];
  private readonly body = h('div', { class: 'panel-body', role: 'tabpanel' });
  private readonly file = h('input', { type: 'file', accept: '.vrm', hidden: true });

  constructor(private readonly app: App) {
    this.file.addEventListener('change', () => {
      const f = this.file.files?.[0];
      this.file.value = '';
      if (f) void app.loadFile(f);
    });
    navigator.mediaDevices?.addEventListener?.('devicechange', () => {
      if (this.tab === 'tabTracking' || this.tab === 'tabMouth') this.render();
    });
    this.render();
  }

  private get s(): Settings {
    return this.app.settings;
  }

  private get t(): Dict {
    return DICTS[this.s.language];
  }

  select(tab: Tab): void {
    this.tab = tab;
    this.render();
    this.body.scrollTop = 0;
  }

  render(): void {
    const { t } = this;
    this.live = [];
    const focused = document.activeElement?.id;
    const tabs = h('div', { class: 'tabs', role: 'tablist' }, ...TABS.map((k) =>
      h('button', { type: 'button', role: 'tab', id: k, 'aria-selected': this.tab === k ? 'true' : 'false', onclick: () => this.select(k) }, t[k])));
    const content = {
      tabAvatar: () => this.avatar(), tabTracking: () => this.tracking(), tabBody: () => this.bodyTab(),
      tabMouth: () => this.mouth(), tabLook: () => this.look(), tabOther: () => this.other(),
    }[this.tab]();
    const scroll = this.body.scrollTop;
    this.body.replaceChildren(...content);
    this.element.replaceChildren(
      h('header', {}, h('h2', {}, t.settings), h('button', { type: 'button', class: 'icon-button', 'aria-label': t.close, onclick: () => this.onClose() }, icon('close'))),
      tabs, this.body, this.file);
    this.element.setAttribute('aria-label', t.settings);
    this.body.scrollTop = scroll;
    if (focused) document.getElementById(focused)?.focus({ preventScroll: true });
    this.update();
  }

  /** メーターなどの数値だけを更新する。 */
  update(): void {
    for (const f of this.live) f();
  }

  openFile(): void {
    this.file.click();
  }

  // ---- 部品

  private section(title: string, ...children: (Node | string | null | false)[]): HTMLElement {
    return h('section', {}, h('h3', {}, title), ...children);
  }

  private note = (text: string): HTMLElement => h('p', { class: 'note' }, text);

  private slider(key: RangeKey, hints?: [string, string]): HTMLElement {
    const [min, max] = RANGES[key];
    const [digits, unit] = UNITS[key] ?? [2, ''];
    const show = (): string => this.s[key].toFixed(digits) + unit;
    const value = h('output', { for: key }, show());
    const input = h('input', { id: key, type: 'range', min, max, step: digits === 0 ? 1 : 0.01, value: this.s[key] });
    input.addEventListener('input', () => {
      this.s[key] = input.valueAsNumber;
      value.textContent = show();
      this.app.settingsChanged();
    });
    // 画面のドラッグなど、ほかの操作で変わった値も映す。
    this.live.push(() => {
      if (document.activeElement !== input && Math.abs(input.valueAsNumber - this.s[key]) > 0.005) {
        input.value = String(this.s[key]);
        value.textContent = show();
      }
    });
    return h('div', { class: 'slider' }, h('label', { for: key }, pick(RANGE_LABELS[key], this.s.language)), value, input,
      hints && h('div', { class: 'hints' }, h('span', {}, hints[0]), h('span', {}, hints[1])));
  }

  private toggle(key: BooleanKey, label: string, after?: () => void): HTMLElement {
    const input = h('input', { id: key, type: 'checkbox', role: 'switch', checked: this.s[key] });
    input.addEventListener('change', () => {
      this.s[key] = input.checked;
      this.app.settingsChanged();
      after?.();
    });
    return h('label', { class: 'toggle' }, h('span', {}, label), input);
  }

  private choice<T extends string | number>(name: string, values: readonly T[], labels: readonly string[], current: T, set: (v: T) => void): HTMLElement {
    return h('div', { class: 'choice', role: 'group', 'aria-label': name }, ...values.map((v, i) => {
      const b = h('button', { type: 'button', 'aria-pressed': v === current ? 'true' : 'false' }, labels[i]);
      b.addEventListener('click', () => {
        b.parentElement!.querySelectorAll('button').forEach((o) => o.setAttribute('aria-pressed', o === b ? 'true' : 'false'));
        set(v);
      });
      return b;
    }));
  }

  private button(label: string, action: () => void, kind = ''): HTMLButtonElement {
    return h('button', { type: 'button', class: `button ${kind}`, onclick: action }, label);
  }

  private meter(label: string, read: () => number): HTMLElement {
    const bar = h('i');
    this.live.push(() => {
      bar.style.transform = `scaleX(${Math.min(1, Math.max(0, read())).toFixed(3)})`;
    });
    return h('div', { class: 'meter' }, h('span', {}, label), h('b', {}, bar));
  }

  private row(label: string, read: () => string): HTMLElement {
    const value = h('span');
    this.live.push(() => {
      const text = read();
      if (value.textContent !== text) value.textContent = text;
    });
    return h('div', { class: 'row' }, h('span', {}, label), value);
  }

  private device(kind: 'cameras' | 'mics', label: string, current: string, set: (id: string) => void): HTMLElement {
    const select = h('select', { id: kind }, h('option', { value: '' }, this.t.defaultDevice));
    void listDevices().then((d) => {
      d[kind].forEach((x, i) => select.append(h('option', { value: x.deviceId }, x.label || `${label} ${i + 1}`)));
      select.value = d[kind].some((x) => x.deviceId === current) ? current : '';
    });
    select.addEventListener('change', () => {
      set(select.value);
      this.app.settingsChanged();
    });
    return h('div', { class: 'field' }, h('label', { for: kind }, label), select);
  }

  // ---- タブの中身

  private avatar(): HTMLElement[] {
    const { t, s, app } = this;
    const problem = app.avatarLoad.problem;
    const emotion = this.choice(t.secEmotion, EMOTIONS, t.emotions, app.avatar?.emotion ?? 'neutral', (v) => {
      if (app.avatar) app.avatar.emotion = v;
    });
    emotion.id = 'emotions';
    return [
      this.section(t.secModel,
        h('p', { class: 'current' }, app.avatarLoad.busy ? `${t.loadingModel}…` : (app.avatar ? `${app.avatar.title}（VRM ${app.avatar.version === '1' ? '1.0' : '0.x'}）` : '—')),
        problem && h('p', { class: 'problem', role: 'alert' }, pick(VRM_PROBLEMS[problem], s.language)),
        this.button(t.openVrm, () => this.openFile(), 'primary'),
        this.note(t.modelNote), h('p', { class: 'note privacy' }, t.modelPrivacy),
        s.avatar === 'file' && this.button(t.forgetVrm, () => void app.forgetFile()),
        h('h4', {}, t.samples),
        h('div', { class: 'samples' }, ...SAMPLES.map((m) => h('div', { class: 'sample' },
          h('button', { type: 'button', 'aria-pressed': s.avatar === m.id ? 'true' : 'false', disabled: app.avatarLoad.busy, onclick: () => void app.loadSample(m.id) }, m.name),
          h('small', {}, `${m.copyright} ・ `, h('a', { href: 'https://vrm.dev/licenses/1.0/', target: '_blank', rel: 'noreferrer' }, t.license), ' ・ ',
            h('a', { href: m.source, target: '_blank', rel: 'noreferrer' }, s.language === 'ja' ? '出典' : 'Source')))))),
      this.section(t.secEmotion, emotion),
      this.section(t.secPose, this.slider('avatarYaw'), this.slider('armAngle'), this.slider('elbowBend'), this.slider('breathing'),
        this.slider('idleMotion'), this.slider('bodyFollow'), this.slider('bodyLean')),
    ];
  }

  private tracking(): HTMLElement[] {
    const { t, s, app } = this;
    const restart = (): void => {
      if (app.camera.active) void app.startCamera();
    };
    const heights = [480, 720, 1080];
    const tip = h('p', { class: 'note tip' });
    const stats = (f: (v: NonNullable<ReturnType<typeof app.stats.summarize>>) => string) => (): string => {
      const v = app.stats.summarize();
      return v ? f(v) : '—';
    };
    this.live.push(() => {
      const v = app.stats.summarize();
      tip.textContent = !v ? t.noData : v.lost > 0.2 ? t.tipLost : v.brightness >= 0 && v.brightness < 45 ? t.tipDark : v.jitter !== null && v.jitter > 6 ? t.tipJitter : '';
    });
    return [
      this.section(t.secCamera,
        this.device('cameras', t.camera, s.cameraId || app.camera.deviceId, (id) => {
          s.cameraId = id;
          restart();
        }),
        h('div', { class: 'field' }, h('span', {}, t.resolution), this.choice(t.resolution, heights, ['480p', '720p', '1080p'], s.cameraHeight, (v) => {
          s.cameraHeight = v;
          app.settingsChanged();
          restart();
        })),
        this.toggle('mirror', t.mirror), this.toggle('showPreview', t.showPreview, () => app.onChange()), this.toggle('showPoints', t.showPoints)),
      this.section(t.secCalibration, this.note(t.calibrateNote),
        h('div', { class: 'buttons' }, this.button(t.calibrate, () => app.calibrate(), 'primary'), this.button(t.clear, () => app.clearCalibration())),
        h('p', { class: 'current' }, s.calibration.valid ? t.calibrated : t.notCalibrated)),
      this.section(t.secHead, this.slider('headYawGain'), this.slider('headPitchGain'), this.slider('headRollGain'), this.slider('headSmoothing'), this.note(t.smoothNote)),
      this.section(t.secEyes, this.slider('eyeCloseEase', [t.easeLow, t.easeHigh]), this.toggle('linkEyes', t.linkEyes), this.toggle('autoBlinkWhenLost', t.autoBlink),
        this.toggle('gazeEnabled', t.gaze), this.slider('gazeGain'), this.slider('browGain'), this.slider('faceSmoothing')),
      this.section(t.secQuality, tip,
        this.row(t.lost, stats((v) => `${(v.lost * 100).toFixed(1)}%`)),
        this.row(t.jitter, stats((v) => (v.jitter === null ? '—' : `${v.jitter.toFixed(2)}%`))),
        this.row(t.brightness, stats((v) => (v.brightness < 0 ? '—' : `${v.brightness.toFixed(0)} / 255${v.gain > 1.05 ? `（${t.boosted(v.gain.toFixed(1))}）` : ''}`))),
        this.row(t.noise, stats((v) => v.noise.toFixed(1))), this.row(t.recognition, stats((v) => v.quality.toFixed(2))),
        this.row(t.cameraRate, () => (app.camera.active ? `${app.camera.video.videoWidth}×${app.camera.video.videoHeight} ${app.camera.fps.toFixed(0)} fps` : '—'))),
    ];
  }

  private bodyTab(): HTMLElement[] {
    const { t, app } = this;
    const p = app.body.pose;
    return [
      this.section(t.secParts, this.toggle('upperBodyEnabled', t.upperBody), this.toggle('armsEnabled', t.arms), this.toggle('fingersEnabled', t.fingers), this.note(t.partsNote)),
      this.section(t.secBodyGain, this.slider('upperBodyGain'), this.slider('armGain'), this.slider('fingerGain'), this.slider('bodySmoothing'),
        this.slider('handSmoothing'), this.note(t.smoothNote)),
      this.section(t.secBodyState, this.row(t.bodyState, () => (app.camera.active && app.bodyWanted && app.body.bodyFound ? t.detected : t.notDetected)),
        this.meter(t.leftArm, () => p.left.weight), this.meter(t.rightArm, () => p.right.weight),
        this.meter(t.leftHand, () => p.left.fingerWeight), this.meter(t.rightHand, () => p.right.fingerWeight), this.note(t.sideNote)),
    ];
  }

  private mouth(): HTMLElement[] {
    const { t, s, app } = this;
    const a = app.lipSync.analyzer;
    const state = app.mic.problem ? h('p', { class: 'problem', role: 'alert' }, micProblem(app.mic.problem, s.language)) : !app.mic.active && app.micWanted && this.note(t.micOff);
    return [
      this.section(t.secMouth, this.choice(t.secMouth, ['both', 'camera', 'mic'] as const, t.lipModes, s.lipSyncMode, (v) => {
        s.lipSyncMode = v;
        app.settingsChanged();
        void app.updateMic();
      }), this.slider('mouthGain'), this.slider('vowelStrength')),
      this.section(t.secMic, state, !app.mic.active && app.micWanted && this.button(t.micStart, () => void app.updateMic(), 'primary'),
        this.device('mics', t.mic, s.micId || app.mic.deviceId, (id) => {
          s.micId = id;
          void app.updateMic();
        }), this.slider('micGain'), this.slider('noiseGate'), this.slider('formantScale'), this.note(t.formantNote)),
      this.section(t.secInput, this.meter(t.volume, () => (app.mic.active ? a.level : 0)),
        ...t.vowels.map((v, i) => this.meter(v, () => app.lipSync.weights[i]!))),
    ];
  }

  private look(): HTMLElement[] {
    const { t, s, app } = this;
    const color = h('input', { id: 'backgroundColor', type: 'color', value: s.backgroundColor });
    const field = h('div', { class: 'field', hidden: s.background !== 'custom' }, h('label', { for: 'backgroundColor' }, t.color), color);
    color.addEventListener('input', () => {
      s.backgroundColor = color.value;
      app.settingsChanged();
      app.onChange();
    });
    return [
      this.section(t.secBackground, this.choice(t.secBackground, ['transparent', 'green', 'blue', 'magenta', 'custom'] as const, t.backgrounds, s.background, (v) => {
        s.background = v;
        field.hidden = v !== 'custom';
        app.settingsChanged();
        app.onChange();
      }), field, this.note(t.backgroundNote)),
      this.section(t.secView, this.slider('viewFov'), this.slider('viewDistance'), this.slider('viewHeight'), this.slider('viewOffsetX'), this.note(t.viewNote),
        this.button(t.resetView, () => {
          const { viewFov, viewDistance, viewHeight, viewOffsetX } = defaultSettings();
          Object.assign(s, { viewFov, viewDistance, viewHeight, viewOffsetX });
          app.settingsChanged();
          this.render();
        })),
      this.section(t.secLight, this.slider('lightIntensity'), this.slider('lightYaw'), this.slider('lightPitch'), this.slider('ambient'), this.slider('rimLight')),
    ];
  }

  private other(): HTMLElement[] {
    const { t, s, app } = this;
    return [
      this.section(t.secObs, this.note(t.obsNote), this.note(t.obsVrm), this.button(t.copyUrl, () => {
        const url = `${location.origin}${location.pathname}?obs=1#s=${encodeSettings({ ...s, background: 'transparent' })}`;
        navigator.clipboard.writeText(url).then(() => app.onNotice('urlCopied'), () => app.onNotice('copyFailed'));
      })),
      this.section(t.secPerf, h('div', { class: 'field' }, h('span', {}, t.quality)),
        this.choice(t.quality, ['auto', 'high', 'medium', 'low'] as const, t.qualities, s.quality, (v) => {
          s.quality = v;
          app.governor.setQuality(v);
          app.settingsChanged();
        }),
        h('div', { class: 'field' }, h('span', {}, t.fpsLimit), this.choice(t.fpsLimit, [30, 60], ['30 fps', '60 fps'], s.targetFps, (v) => {
          s.targetFps = v;
          app.settingsChanged();
        })),
        this.row(t.level, () => t.levels[app.governor.level]!)),
      this.section(t.secDisplay, this.toggle('showStatus', t.showStatus, () => app.onChange()),
        h('div', { class: 'field' }, h('span', {}, t.language), this.choice<Language>(t.language, ['ja', 'en'], ['日本語', 'English'], s.language, (v) => {
          s.language = v;
          app.settingsChanged();
          this.onLanguage();
        }))),
      this.section(t.secKeys, this.note(t.keys)),
      this.section(t.secReset, this.note(t.resetNote), this.button(t.reset, () => app.resetSettings())),
      this.section(t.secAbout, h('p', { class: 'note privacy' }, t.privacy),
        h('p', { class: 'links' }, h('a', { href: 'https://github.com/HarryNox/vtuber-avatar', target: '_blank', rel: 'noreferrer' }, t.source),
          h('a', { href: './licenses.html', target: '_blank' }, t.licenses))),
    ];
  }
}
