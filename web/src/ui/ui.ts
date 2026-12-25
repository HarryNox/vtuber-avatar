import type { App, NoticeKey } from '../app/app';
import { RANGES } from '../app/settings';
import { EMOTIONS, type Emotion } from '../avatar/avatar';
import type { VrmProblem } from '../avatar/loadVrm';
import { backgroundColor } from '../avatar/stage';
import { clamp } from '../tracking/math';
import { h, icon } from './dom';
import { DICTS, NOTICES, VRM_PROBLEMS, cameraProblem, micProblem, pick, type Dict } from './i18n';
import { Panel } from './panel';
import { Preview } from './preview';

const LIVE_INTERVAL = 0.12;
/** ボタンが画面の下いっぱいに並ぶ幅。style.css の条件と同じ。 */
const NARROW = window.matchMedia('(max-width: 760px), (orientation: portrait) and (max-width: 1024px)');

export class Ui {
  private readonly root: HTMLElement;
  private readonly stage = h('main', { class: 'stage' });
  private readonly status = h('div', { class: 'status' });
  private readonly toolbar = h('nav', { class: 'toolbar' });
  private readonly card = h('div', { class: 'card', role: 'dialog' });
  private readonly progress = h('div', { class: 'progress', role: 'status' });
  private readonly notice = h('div', { class: 'notice', role: 'status' });
  private readonly previewBox = h('div', { class: 'preview' });
  private readonly dropZone = h('div', { class: 'drop' });
  private readonly preview = new Preview();
  private readonly panel: Panel;
  private panelOpen: boolean;
  private hidden = false;
  /** 最初の案内を閉じたか。 */
  private dismissed = false;
  private withMic = true;
  private noticeTimer = 0;
  private liveTimer = 0;
  private viewChanged = false;
  private lastPanel = '';
  private lastProblem: VrmProblem | null = null;

  constructor(private readonly app: App, container: HTMLElement, private readonly obs: boolean) {
    this.root = container;
    this.panel = new Panel(app);
    this.panelOpen = false;
    this.previewBox.append(this.preview.canvas);
    this.stage.append(app.stage.canvas, this.status, this.progress, this.notice, this.previewBox, this.toolbar, this.card);
    // iOS では画面に入っていない video が再生されないため、見えない大きさで置いておく。
    app.camera.video.className = 'source-video';
    this.root.append(this.stage, this.panel.element, this.dropZone, app.camera.video);

    this.panel.onClose = () => this.togglePanel(false);
    this.panel.onLanguage = () => {
      this.panel.render();
      this.refresh();
    };
    app.onChange = () => this.refresh();
    app.onNotice = (key, detail) => this.show(key, detail);
    app.onFrame = (dt) => this.frame(dt);
    this.bindKeys();
    this.bindDrop();
    this.bindView();
    new ResizeObserver(() => this.updateInsets()).observe(this.stage);
    this.refresh();
  }

  private get t(): Dict {
    return DICTS[this.app.settings.language];
  }

  private togglePanel(open = !this.panelOpen): void {
    this.panelOpen = open;
    if (open) this.panel.render();
    this.refresh();
    if (!open) this.toolbar.querySelector<HTMLElement>('[data-id=settings]')?.focus();
  }

  private setHidden(hidden: boolean): void {
    this.hidden = hidden;
    this.refresh();
    if (hidden) this.toast(this.t.hideUiHint, 2.5);
  }

  /** 状態が変わったときに、画面の部品を作り直す。 */
  private refresh(): void {
    const { app, t } = this, s = app.settings;
    document.documentElement.lang = s.language;
    const color = backgroundColor(s);
    this.root.classList.toggle('obs', this.obs);
    this.root.classList.toggle('ui-hidden', this.hidden || this.obs);
    this.root.classList.toggle('panel-open', this.panelOpen && !this.hidden && !this.obs);
    this.stage.classList.toggle('transparent', color === null);
    this.stage.style.backgroundColor = color ?? '';
    // 閉じている間は、キーボードや読み上げの対象から外す。
    this.panel.element.inert = !this.panelOpen;
    this.previewBox.hidden = !app.camera.active || !s.showPreview;
    this.status.hidden = !s.showStatus;
    this.viewChanged = app.viewChanged;
    this.renderToolbar(t);
    this.updateInsets();
    this.renderCard(t);
    // パネルは、中身に関わる状態が変わったときだけ作り直す（操作中のスライダーを消さないため）。
    const key = [app.avatar?.title, app.avatarLoad.busy, app.avatarLoad.problem, s.avatar, app.mic.active, app.mic.problem, app.camera.active,
      s.calibration.valid, app.engineState].join('|');
    if (key !== this.lastPanel) {
      this.lastPanel = key;
      this.panel.render();
    }
    const problem = app.avatarLoad.problem;
    const isNew = problem !== this.lastProblem;
    this.lastProblem = problem;
    if (problem && isNew) this.toast(pick(VRM_PROBLEMS[problem], s.language), 7, true);
  }

  /** 状態の表示とボタンに隠れない所へアバターを収める。操作を隠しても枠が動かないよう、出ているものとして数える。 */
  private updateInsets(): void {
    const height = Math.max(1, this.stage.clientHeight), narrow = NARROW.matches;
    const top = this.obs || !this.app.settings.showStatus ? 0 : 40;
    const bottom = this.obs || !narrow || this.root.classList.contains('panel-open') ? 0 : 84;
    this.app.stage.insets = { top: Math.min(0.15, top / height), bottom: Math.min(0.2, bottom / height) };
  }

  private renderToolbar(t: Dict): void {
    const { app } = this;
    const button = (id: string, name: Parameters<typeof icon>[0], label: string, action: () => void, pressed?: boolean): HTMLElement =>
      h('button', { type: 'button', 'data-id': id, title: label, 'aria-pressed': pressed === undefined ? null : String(pressed), onclick: action },
        icon(name), h('span', {}, label));
    const focused = (document.activeElement as HTMLElement | null)?.dataset?.['id'];
    this.toolbar.replaceChildren(
      button('camera', 'camera', app.camera.active ? t.cameraOff : t.cameraOn, () => {
        if (app.camera.active) app.stopCamera();
        else {
          this.dismissed = false;
          void app.startCamera();
        }
      }, app.camera.active),
      ...(app.viewChanged ? [button('fit', 'fit', t.resetView, () => app.resetView())] : []),
      button('calibrate', 'target', t.calibrate, () => app.calibrate()),
      button('hide', 'hide', t.hideUi, () => this.setHidden(true)),
      button('settings', 'gear', t.settings, () => this.togglePanel(), this.panelOpen));
    if (focused) this.toolbar.querySelector<HTMLElement>(`[data-id=${focused}]`)?.focus();
  }

  /** 始める前の案内と、カメラが使えないときの説明。 */
  private renderCard(t: Dict): void {
    const { app } = this, problem = app.camera.problem;
    const visible = !app.camera.active && (problem !== null || !this.dismissed);
    this.card.hidden = !visible;
    this.card.classList.toggle('has-problem', problem !== null);
    if (!visible) return;
    const start = async (): Promise<void> => {
      // 音声の処理は、ボタンを押した直後でないと始められないブラウザがある。
      app.mic.resume();
      await app.startCamera();
      if (app.camera.active) this.dismissed = true;
      if (app.camera.active && this.withMic && app.micWanted && !app.mic.active) {
        await app.updateMic();
        if (app.mic.problem) this.toast(micProblem(app.mic.problem, app.settings.language), 8, true);
      }
    };
    const mic = h('input', { type: 'checkbox', role: 'switch', checked: this.withMic });
    mic.addEventListener('change', () => {
      this.withMic = mic.checked;
    });
    const waiting = app.camera.starting;
    this.card.setAttribute('aria-label', t.title);
    this.card.replaceChildren(
      h('h1', {}, t.title),
      problem ? h('p', { class: 'problem', role: 'alert' }, cameraProblem(problem, app.settings.language)) : h('p', { class: 'lead' }, t.lead),
      h('button', { type: 'button', class: 'button primary big', disabled: waiting, onclick: () => void start() }, waiting ? t.starting : problem ? t.retry : t.start),
      app.micWanted ? h('label', { class: 'toggle' }, h('span', {}, t.micToo), mic) : '',
      h('button', { type: 'button', class: 'button quiet', onclick: () => {
        this.dismissed = true;
        app.camera.problem = null;
        this.refresh();
      } }, t.later),
      h('p', { class: 'note privacy' }, t.privacy));
  }

  private frame(dt: number): void {
    if (!this.previewBox.hidden && !this.hidden && !this.obs) this.preview.draw(this.app);
    this.liveTimer += dt;
    if (this.liveTimer < LIVE_INTERVAL) return;
    this.liveTimer = 0;
    if (this.panelOpen && !this.hidden) this.panel.update();
    this.renderStatus();
    this.renderProgress();
  }

  private renderStatus(): void {
    const { app, t } = this;
    if (this.status.hidden || this.hidden || this.obs) return;
    const active = app.camera.active;
    const state = !active ? t.cameraStopped : app.face.calibrating ? t.calibrating : app.face.tracking ? t.tracking : t.searching;
    const parts = [`${t.statRender} ${app.renderRate.fps.toFixed(0)} fps`];
    if (active && app.engineState === 'ready') {
      parts.push(`${t.statFace} ${app.faceRate.fps.toFixed(0)} fps`);
      if (app.bodyWanted) parts.push(`${t.statBody} ${app.bodyRate.fps.toFixed(0)} fps`);
    }
    const text = parts.join('  ');
    const kind = !active ? 'off' : app.face.tracking ? 'ok' : 'warn';
    if (this.status.dataset['text'] === text + state) return;
    this.status.dataset['text'] = text + state;
    this.status.replaceChildren(h('strong', { class: kind }, state), h('span', {}, text));
  }

  private renderProgress(): void {
    const { app, t } = this;
    const avatar = app.avatarLoad.busy, engine = app.engineState === 'loading' ? app.started || app.engineProgress < 1 : app.warmingUp;
    this.progress.hidden = !avatar && !engine;
    if (this.progress.hidden) return;
    const line = (label: string, ratio: number | null): HTMLElement => h('div', {},
      h('span', {}, label), h('span', {}, ratio === null ? '' : `${Math.round(ratio * 100)}%`),
      h('b', { class: ratio === null ? 'busy' : '' }, h('i', { style: `transform:scaleX(${ratio ?? 1})` })));
    this.progress.replaceChildren(
      ...(avatar ? [line(t.loadingModel, app.avatarLoad.progress)] : []),
      ...(engine ? [line(t.loadingEngine, app.engineState === 'loading' && app.engineProgress < 1 ? app.engineProgress : null), h('small', {}, t.engineNote)] : []));
  }

  private show(key: NoticeKey, detail?: string): void {
    const text = pick(NOTICES[key], this.app.settings.language);
    const failed = ['engineFailed', 'bodyFailed', 'storageFailed', 'calibrationFailed', 'noFace', 'copyFailed'].includes(key);
    this.toast(detail ? `${text} ${detail}` : text, failed ? 6 : key === 'autoCalibrated' ? 5 : 2.5, failed);
  }

  private toast(text: string, seconds: number, warn = false): void {
    if (this.obs) return;
    // 注意を出している間は、ふつうのお知らせで消さない。
    if (!warn && this.notice.matches('.warn.visible')) return;
    this.notice.textContent = text;
    this.notice.classList.toggle('warn', warn);
    this.notice.classList.add('visible');
    clearTimeout(this.noticeTimer);
    this.noticeTimer = window.setTimeout(() => this.notice.classList.remove('visible'), seconds * 1000);
  }

  // ---- 操作

  private bindKeys(): void {
    window.addEventListener('pointerdown', () => {
      if (this.app.mic.suspended) this.app.mic.resume();
    });
    window.addEventListener('keydown', (e) => {
      if (e.ctrlKey || e.metaKey || e.altKey || e.isComposing) return;
      const target = e.target as HTMLElement;
      const inField = target.closest('input, select, textarea') !== null;
      if (e.key === 'Escape') {
        if (this.hidden) this.setHidden(false);
        else if (this.panelOpen) this.togglePanel(false);
      } else if (inField) {
        return;
      } else if (e.key.toLowerCase() === 'h') {
        this.setHidden(!this.hidden);
      } else if (e.key === '0') {
        this.app.resetView();
      } else if (e.key.toLowerCase() === 'c') {
        this.app.calibrate();
      } else if (/^[1-6]$/.test(e.key)) {
        this.setEmotion(EMOTIONS[Number(e.key) - 1]!);
      }
    });
  }

  private setEmotion(e: Emotion): void {
    if (!this.app.avatar) return;
    this.app.avatar.emotion = e;
    document.querySelectorAll('#emotions button').forEach((b, i) => b.setAttribute('aria-pressed', String(EMOTIONS[i] === e)));
  }

  private bindDrop(): void {
    let depth = 0;
    const isFile = (e: DragEvent): boolean => e.dataTransfer?.types.includes('Files') ?? false;
    const set = (on: boolean): void => {
      if (on) this.dropZone.replaceChildren(h('p', {}, icon('file'), h('strong', {}, this.t.dropHere), h('span', {}, this.t.dropNote)));
      this.dropZone.classList.toggle('visible', on);
    };
    window.addEventListener('dragenter', (e) => {
      if (isFile(e) && ++depth === 1) set(true);
    });
    window.addEventListener('dragleave', (e) => {
      if (isFile(e) && --depth <= 0) {
        depth = 0;
        set(false);
      }
    });
    window.addEventListener('dragover', (e) => {
      if (isFile(e)) e.preventDefault();
    });
    window.addEventListener('drop', (e) => {
      if (!isFile(e)) return;
      e.preventDefault();
      depth = 0;
      set(false);
      const file = e.dataTransfer?.files[0];
      if (file) void this.app.loadFile(file);
    });
  }

  /** 画面のドラッグで位置を、ホイールとピンチで大きさを変える。 */
  private bindView(): void {
    const canvas = this.app.stage.canvas, s = this.app.settings;
    const pointers = new Map<number, { x: number; y: number }>();
    let pinch = 0, moved = 0;
    const move = (dx: number, dy: number): void => {
      const [x0, x1] = RANGES.viewOffsetX, [y0, y1] = RANGES.viewHeight, unit = this.app.stage.worldPerPixel;
      s.viewOffsetX = clamp(s.viewOffsetX - dx * unit, x0, x1);
      s.viewHeight = clamp(s.viewHeight + dy * unit, y0, y1);
      changed();
    };
    /** 画面の (x, y) に見えている場所を動かさずに、拡大・縮小する。 */
    const zoom = (factor: number, x: number, y: number): void => {
      const [min, max] = RANGES.viewZoom, before = s.viewZoom, r = canvas.getBoundingClientRect();
      s.viewZoom = clamp(before * factor, min, max);
      const shift = 1 - before / s.viewZoom;
      move((r.left + r.width / 2 - x) * shift, (r.top + r.height / 2 - y) * shift);
    };
    const changed = (): void => {
      this.app.settingsChanged();
      if (this.app.viewChanged !== this.viewChanged) this.refresh();
    };
    const spread = (): number => {
      const [a, b] = [...pointers.values()];
      return a && b ? Math.hypot(a.x - b.x, a.y - b.y) : 0;
    };
    canvas.addEventListener('pointerdown', (e) => {
      canvas.setPointerCapture(e.pointerId);
      pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      pinch = spread();
      moved = 0;
    });
    canvas.addEventListener('pointermove', (e) => {
      const last = pointers.get(e.pointerId);
      if (!last) return;
      const dx = e.clientX - last.x, dy = e.clientY - last.y;
      moved += Math.abs(dx) + Math.abs(dy);
      pointers.set(e.pointerId, { x: e.clientX, y: e.clientY });
      if (pointers.size === 2) {
        const now = spread();
        const [a, b] = [...pointers.values()] as [{ x: number; y: number }, { x: number; y: number }];
        // 2 本の指の中心が動いた分は移動にする（この通知では片方の指だけが動いている）。
        move(dx / 2, dy / 2);
        if (pinch > 0 && now > 0) zoom(now / pinch, (a.x + b.x) / 2, (a.y + b.y) / 2);
        pinch = now;
      } else if (moved > 4) {
        move(dx, dy);
      }
    });
    const end = (e: PointerEvent): void => {
      const tapped = pointers.delete(e.pointerId) && moved <= 4 && e.type === 'pointerup';
      pinch = spread();
      if (tapped && this.hidden) this.setHidden(false);
    };
    canvas.addEventListener('pointerup', end);
    canvas.addEventListener('pointercancel', end);
    canvas.addEventListener('wheel', (e) => {
      e.preventDefault();
      zoom(Math.exp(clamp(e.deltaY, -100, 100) * -0.0015), e.clientX, e.clientY);
    }, { passive: false });
  }
}
