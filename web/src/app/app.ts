import { LipSync } from '../audio/lipSync';
import { Microphone } from '../audio/microphone';
import { Avatar } from '../avatar/avatar';
import { VrmError, type VrmProblem } from '../avatar/loadVrm';
import type { AvatarPose } from '../avatar/pose';
import { SAMPLES } from '../avatar/samples';
import { Stage } from '../avatar/stage';
import { deleteVrm, loadStoredVrm, saveVrm } from '../avatar/vrmStore';
import { prefetch, readWithProgress, setProgressHandler } from '../tracking/assets';
import { observeBody } from '../tracking/bodyObservation';
import { BodySolver } from '../tracking/bodySolver';
import { Camera } from '../tracking/camera';
import { EngineHost, canUseWorker } from '../tracking/engineHost';
import { observeFace } from '../tracking/faceObservation';
import { FaceSolver } from '../tracking/faceSolver';
import { clamp } from '../tracking/math';
import { handOcclusion } from '../tracking/occlusion';
import type { BodyRaw, FaceRaw, PoseModel } from '../tracking/raw';
import { StatsWindow } from '../tracking/stats';
import { Governor, initialLevel, type Profile } from './governor';
import { defaultCalibration, defaultSettings, saveSettings, type Settings } from './settings';

export type NoticeKey =
  | 'calibrating' | 'calibrated' | 'autoCalibrated' | 'calibrationFailed' | 'noFace' | 'avatarLoaded' | 'settingsReset'
  | 'engineFailed' | 'bodyFailed' | 'storageFailed' | 'urlCopied' | 'copyFailed' | 'forgotten';

export type EngineState = 'idle' | 'loading' | 'ready' | 'failed';

export interface LoadState {
  busy: boolean;
  /** 0〜1。割合が分からない間は null。 */
  progress: number | null;
  problem: VrmProblem | null;
}

/** 開始を押してから、CPU でのつなぎを用意し始めるまで（ミリ秒）。 */
const BRIDGE_DELAY = 500;
const MAX_BODY_FAILURES = 2;
const MAX_FACE_FAILURES = 2;

/** 1 秒ごとに数え直す速さの計測。 */
class RateMeter {
  fps = 0;
  private count = 0;
  tick(): void {
    this.count++;
  }
  roll(seconds: number): void {
    this.fps = this.count / seconds;
    this.count = 0;
  }
}

/** カメラ・認識・アバターをつなぎ、毎フレーム動かす本体。画面の部品は onChange などで状態を受け取る。 */
export class App {
  readonly camera = new Camera();
  readonly mic = new Microphone();
  readonly lipSync = new LipSync();
  readonly stage = new Stage();
  readonly face: FaceSolver;
  readonly body = new BodySolver();
  readonly stats = new StatsWindow();
  readonly governor = new Governor(initialLevel());
  readonly renderRate = new RateMeter();
  readonly faceRate = new RateMeter();
  readonly bodyRate = new RateMeter();

  avatar: Avatar | null = null;
  avatarLoad: LoadState = { busy: false, progress: null, problem: null };
  engineState: EngineState = 'idle';
  engineProgress = 0;
  pose: AvatarPose;
  lastFace: FaceRaw | null = null;
  lastBody: BodyRaw | null = null;
  lastPose: BodyRaw | null = null;
  bodyMs = 0;
  jitter: number | null = null;

  /** 画面の部品に、状態が変わったことを知らせる。 */
  onChange: () => void = () => undefined;
  onNotice: (key: NoticeKey, detail?: string) => void = () => undefined;
  /** 毎フレーム、描画のあとに呼ばれる。 */
  onFrame: (dt: number) => void = () => undefined;

  private faceHost: EngineHost | null = null;
  private bodyHost: EngineHost | null = null;
  private bodyModel: PoseModel | null = null;
  /** GPU の準備を待つ間だけ使う、CPU の認識。 */
  private faceBridge: EngineHost | null = null;
  private bridging = false;
  private preparing = false;
  /** 開始を押されたか。 */
  started = false;
  private bodyLoading = false;
  private bodyFailures = 0;
  private faceFailures = 0;
  private bodyCount = 0;
  /** いちばん新しい映像の時刻。 */
  private frameTime = 0;
  private lastFaceSubmit = 0;
  private lastBodySubmit = 0;
  private lastFrame = 0;
  private lastSecond = 0;
  private time = 0;
  private stable = 0;
  private autoCalibrated = false;
  private saveTimer = 0;
  private avatarVersion = 0;
  private hands: { list: ReturnType<typeof observeBody>['hands']; time: number; width: number; height: number } = { list: [], time: 0, width: 0, height: 0 };

  constructor(public settings: Settings, private readonly base: string, private readonly options: { persist: boolean; forceMain: boolean; cpu: string }) {
    this.face = new FaceSolver(settings.calibration);
    this.body.resetReference(settings.calibration);
    this.pose = this.face.update(settings, 0);
    this.governor.setQuality(settings.quality);
    this.lipSync.configure(settings);
    this.camera.onChange = () => {
      if (!this.camera.active) this.stats.clear();
      this.onChange();
    };
    this.mic.onChange = () => this.onChange();
    this.camera.onFrame = (t) => this.track(t);
    setProgressHandler((ratio) => {
      this.engineProgress = ratio;
    });
  }

  run(): void {
    this.lastFrame = this.lastSecond = performance.now();
    const frame = (now: number): void => {
      requestAnimationFrame(frame);
      this.frame(now);
    };
    requestAnimationFrame(frame);
  }

  get profile(): Profile {
    return this.governor.profile(this.settings);
  }

  get bodyWanted(): boolean {
    const s = this.settings;
    return s.upperBodyEnabled || s.armsEnabled || s.fingersEnabled;
  }

  get micWanted(): boolean {
    return this.settings.lipSyncMode !== 'camera';
  }

  // ---- 設定

  /** 設定を変えたあとに呼ぶ。少し待ってまとめて保存する。 */
  settingsChanged(): void {
    this.lipSync.configure(this.settings);
    clearTimeout(this.saveTimer);
    this.saveTimer = window.setTimeout(() => this.save(), 400);
  }

  save(): void {
    clearTimeout(this.saveTimer);
    if (this.options.persist && !saveSettings(this.settings)) this.onNotice('storageFailed');
  }

  /** 自動で決めた枠から、拡大や移動をしているか。 */
  get viewChanged(): boolean {
    const s = this.settings;
    return Math.abs(s.viewZoom - 1) > 0.01 || Math.abs(s.viewHeight) > 0.005 || Math.abs(s.viewOffsetX) > 0.005;
  }

  resetView(): void {
    const { viewFov, viewZoom, viewHeight, viewOffsetX } = defaultSettings();
    Object.assign(this.settings, { viewFov, viewZoom, viewHeight, viewOffsetX });
    this.settingsChanged();
    this.onChange();
  }

  resetSettings(): void {
    const { avatar, language } = this.settings;
    Object.assign(this.settings, defaultSettings(), { avatar, language });
    this.clearCalibration();
    this.governor.setQuality(this.settings.quality);
    this.settingsChanged();
    this.onNotice('settingsReset');
    this.onChange();
    if (this.camera.active) void this.startCamera();
    void this.updateMic();
  }

  // ---- カメラとマイク

  async startCamera(): Promise<void> {
    // カメラの許可を待つ間に、認識の準備を先に進めておく。
    this.started = true;
    this.faceFailures = 0;
    this.bodyFailures = 0;
    void this.prepareEngines();
    void this.bridge();
    const s = this.settings;
    if (await this.camera.start(s.cameraId, s.cameraHeight)) {
      this.stable = 0;
      this.onChange();
    }
  }

  stopCamera(): void {
    this.camera.stop();
    this.lastFace = this.lastBody = this.lastPose = null;
    this.stats.clear();
    this.onChange();
  }

  async updateMic(): Promise<void> {
    if (this.micWanted) await this.mic.start(this.settings.micId);
    else this.mic.stop();
    this.lipSync.analyzer.reset();
    this.onChange();
  }

  // ---- 認識

  /** 顔も体も、本来の認識の準備が済んだか。 */
  get prepared(): boolean {
    return this.faceHost !== null && this.faceBridge === null && (!this.bodyWanted || this.bodyModel !== null);
  }

  /** GPU の準備を待つ間、CPU で認識しているか。 */
  get onCpu(): boolean {
    return this.faceBridge !== null || (this.bodyHost !== null && this.bodyModel === null);
  }

  /** 認識を始めたが、最初の結果がまだ出ていない（GPU の準備をしている）。 */
  get warmingUp(): boolean {
    return this.engineState === 'ready' && this.camera.active && this.lastFace === null;
  }

  /**
   * 開始を押される前に、認識の準備を進めておく。初めて開いたブラウザでは GPU のシェーダーの作成に 20 秒ほどかかるため。
   * GPU は描画と共用なので、アバターが表示されてから始める。
   */
  async preload(avatarReady: Promise<void>): Promise<void> {
    const saveData = (navigator as { connection?: { saveData?: boolean } }).connection?.saveData === true;
    if (saveData || this.options.forceMain || !canUseWorker()) return;
    // ここでの失敗は知らせない。開始を押したときにやり直す。
    prefetch(this.bodyWanted ? this.profile.pose : null, this.base).catch(() => undefined);
    await avatarReady;
    await new Promise((r) => setTimeout(r, 300));
    await this.prepareEngines();
  }

  private createFace(): Promise<EngineHost> {
    return EngineHost.create('face', 'full', this.base, this.options);
  }

  private async prepareEngines(): Promise<void> {
    if (this.preparing || (this.faceHost && this.faceHost !== this.faceBridge)) return;
    this.preparing = true;
    this.bodyFailures = 0;
    if (!this.faceHost) this.engineState = 'loading';
    this.onChange();
    try {
      // 通信の途切れなど一時的な失敗もあるので、一度だけ自動でやり直す。
      this.useFace(await this.createFace().catch((e: unknown) => {
        console.warn('認識の準備をやり直します:', e);
        return this.createFace();
      }));
    } catch (e) {
      console.warn('認識の準備に失敗しました:', e);
      if (this.faceHost) this.faceBridge = null; // つなぎが動いているなら、そのまま使い続ける。
      else if (this.started) {
        this.engineState = 'failed';
        this.onNotice('engineFailed');
      } else this.engineState = 'idle';
    }
    this.preparing = false;
    this.onChange();
    // 同時に準備すると GPU を取り合って顔が遅れるので、体と手は顔のあとにする。
    if (this.engineState === 'ready') await this.prepareBody();
  }

  private useFace(host: EngineHost): void {
    host.onResult = (r) => {
      this.receiveFace(r as FaceRaw);
      this.submitFace();
    };
    this.faceHost?.close();
    this.faceHost = host;
    this.faceBridge = null;
    this.engineState = 'ready';
  }

  private useBody(host: EngineHost, model: PoseModel | null): void {
    host.onResult = (r) => {
      this.receiveBody(r as BodyRaw);
      this.submitBody();
    };
    this.bodyHost?.close();
    this.bodyHost = host;
    this.bodyModel = model;
  }

  /** GPU の準備が終わる前に開始されたら、終わるまで CPU で認識する。 */
  private async bridge(): Promise<void> {
    // 前にも開いたことのあるブラウザでは、準備はすぐ終わる。
    await new Promise((r) => setTimeout(r, BRIDGE_DELAY));
    if (this.bridging || this.options.forceMain || !canUseWorker()) return;
    this.bridging = true;
    try {
      if (this.preparing && !this.faceHost) {
        const host = await EngineHost.createOnCpu('face', 'full', this.base);
        if (this.faceHost || !this.preparing) host.close();
        else {
          this.useFace(host);
          this.faceBridge = host;
          this.onChange();
        }
      }
      // 体と手は CPU では重いので、余裕のある端末だけにする。
      const needed = (): boolean => this.bodyWanted && !this.bodyHost && (this.preparing || this.bodyLoading);
      if (needed() && this.governor.level === 0) {
        const host = await EngineHost.createOnCpu('body', this.profile.pose, this.base);
        if (needed()) this.useBody(host, null);
        else host.close();
      }
    } catch (e) {
      console.warn('CPU での認識を始められません。GPU の準備を待ちます:', e);
    } finally {
      this.bridging = false;
    }
  }

  /** 体と手の認識を用意する。段階が変わって別のモデルが要るときは、新しい方ができてから入れ替える。 */
  private async prepareBody(): Promise<void> {
    const model = this.profile.pose;
    if (!this.bodyWanted || this.preparing || this.bodyLoading || this.bodyModel === model || this.bodyFailures >= MAX_BODY_FAILURES) return;
    this.bodyLoading = true;
    try {
      this.useBody(await EngineHost.create('body', model, this.base, this.options), model);
    } catch (e) {
      // 体が使えなくても顔だけで動けるので、全体は止めない。準備は 1 秒ごとの確認のときにやり直す。
      console.warn('体と手の認識の準備に失敗しました:', e);
      if (++this.bodyFailures >= MAX_BODY_FAILURES && this.started) this.onNotice('bodyFailed');
    } finally {
      this.bodyLoading = false;
    }
  }

  private track(time: number): void {
    this.frameTime = time;
    if (this.faceHost?.failure) {
      console.error('顔の認識が止まりました:', this.faceHost.failure);
      const bridged = this.faceHost === this.faceBridge;
      this.faceHost.close();
      this.faceHost = this.faceBridge = null;
      this.engineState = bridged ? 'loading' : 'failed';
      if (!bridged) {
        if (++this.faceFailures < MAX_FACE_FAILURES) void this.prepareEngines();
        else this.onNotice('engineFailed');
      }
      this.onChange();
    }
    if (this.bodyHost?.failure) {
      console.error('体と手の認識が止まりました:', this.bodyHost.failure);
      this.bodyHost.close();
      this.bodyHost = null;
      this.bodyModel = null;
      if (++this.bodyFailures >= MAX_BODY_FAILURES) this.onNotice('bodyFailed');
    }
    this.submitFace();
    this.submitBody();
  }

  /** 最新の映像を顔の認識へ送る。映像が届いたときと、前の認識が終わったときに呼ぶ（終わるまでに届いた映像を無駄にしない）。 */
  private submitFace(): void {
    const p = this.profile, time = this.frameTime, host = this.faceHost;
    if (!host || !this.camera.active || time <= this.lastFaceSubmit || time - this.lastFaceSubmit < p.faceInterval) return;
    if (!host.busy) this.lastFaceSubmit = time;
    void host.submit(this.camera.video, p.analysisWidth, time, { gain: 0, pose: false, hands: false });
  }

  private submitBody(): void {
    const p = this.profile, time = this.frameTime, host = this.bodyHost, s = this.settings;
    if (!host || !this.bodyWanted || !this.camera.active || time <= this.lastBodySubmit || time - this.lastBodySubmit < p.bodyInterval) return;
    const wantHands = s.armsEnabled || s.fingersEnabled, pose = s.armsEnabled || s.upperBodyEnabled;
    if (!host.busy) {
      this.lastBodySubmit = time;
      this.bodyCount++;
    }
    void host.submit(this.camera.video, p.analysisWidth, time,
      { gain: this.lastFace?.gain ?? 1, pose, hands: wantHands && (!pose || this.bodyCount % p.handEvery === 0) });
  }

  private receiveFace(raw: FaceRaw): void {
    if (!this.camera.active) return;
    this.lastFace = raw;
    this.faceRate.tick();
    const o = observeFace(raw);
    this.jitter = this.stats.add(raw, o);
    const h = this.hands;
    const recent = raw.time - h.time < 300 ? h.list : [];
    this.face.observe(o, this.settings, handOcclusion(raw, o.eyeDistancePixels, recent, h.width, h.height));
  }

  private receiveBody(raw: BodyRaw): void {
    if (!this.camera.active) return;
    this.lastBody = raw;
    if (raw.poseRan) this.lastPose = raw;
    this.bodyRate.tick();
    this.bodyMs = this.bodyMs === 0 ? raw.processMs : this.bodyMs * 0.9 + raw.processMs * 0.1;
    const o = observeBody(raw);
    if (raw.handsRan) this.hands = { list: o.hands, time: raw.time, width: raw.width, height: raw.height };
    this.body.observe(o, this.settings, this.pose.headPitch);
  }

  // ---- キャリブレーション

  calibrate(automatic = false): void {
    if (!this.face.tracking) {
      this.onNotice('noFace');
      return;
    }
    if (!automatic) this.onNotice('calibrating');
    this.body.startCalibration();
    this.face.startCalibration((c) => {
      this.body.finishCalibration(c);
      if (!c) {
        this.onNotice('calibrationFailed');
        return;
      }
      this.settings.calibration = c;
      this.settingsChanged();
      this.onNotice(automatic ? 'autoCalibrated' : 'calibrated');
      this.onChange();
    });
  }

  clearCalibration(): void {
    this.settings.calibration = defaultCalibration();
    this.face.resetReference(this.settings.calibration);
    this.body.resetReference(this.settings.calibration);
    this.autoCalibrated = true;
    this.settingsChanged();
    this.onChange();
  }

  /** 初めて使うときは、顔が安定して映った時点で正面を登録する。 */
  private autoCalibrate(dt: number): void {
    if (this.settings.calibration.valid || this.autoCalibrated) return;
    this.stable = this.face.tracking ? this.stable + dt : 0;
    if (this.stable > 2) {
      this.autoCalibrated = true;
      this.calibrate(true);
    }
  }

  // ---- アバター

  /** 保存してある、または最初から入っているモデルを読み込む。 */
  async loadInitialAvatar(): Promise<void> {
    if (this.settings.avatar === 'file') {
      const stored = await loadStoredVrm().catch(() => null);
      if (stored && (await this.loadAvatar(stored.name, () => stored.data.arrayBuffer()))) return;
    }
    await this.loadSample(SAMPLES.find((s) => s.id === this.settings.avatar)?.id ?? SAMPLES[0]!.id);
  }

  async loadSample(id: string): Promise<boolean> {
    const sample = SAMPLES.find((s) => s.id === id);
    if (!sample) return false;
    const ok = await this.loadAvatar(sample.name, async (step) => {
      const response = await fetch(this.base + sample.file).catch(() => null);
      if (!response?.ok) throw new VrmError('network');
      const chunks = await readWithProgress(response, (n) => step(Math.min(1, n / sample.bytes))).catch(() => {
        throw new VrmError('network');
      });
      return new Blob(chunks).arrayBuffer();
    });
    if (ok) {
      this.settings.avatar = id;
      this.settingsChanged();
      this.onChange();
    }
    return ok;
  }

  /** 端末の中のファイルを開く。中身はこのブラウザの外へ送らない。 */
  async loadFile(file: File): Promise<boolean> {
    const ok = await this.loadAvatar(file.name.replace(/\.vrm$/i, ''), () => file.arrayBuffer());
    if (!ok) return false;
    this.settings.avatar = 'file';
    this.settingsChanged();
    if (this.options.persist) await saveVrm({ name: file.name, data: file }).catch(() => this.onNotice('storageFailed'));
    this.onChange();
    return true;
  }

  async forgetFile(): Promise<void> {
    await deleteVrm().catch(() => undefined);
    await this.loadSample(SAMPLES[0]!.id);
    this.onNotice('forgotten');
  }

  private async loadAvatar(name: string, read: (step: (ratio: number) => void) => Promise<ArrayBuffer>): Promise<boolean> {
    const version = ++this.avatarVersion;
    this.avatarLoad = { busy: true, progress: null, problem: null };
    this.onChange();
    let loaded: Avatar;
    try {
      const data = await read((ratio) => {
        if (version === this.avatarVersion) this.avatarLoad.progress = ratio;
      });
      if (version !== this.avatarVersion) return false;
      this.avatarLoad.progress = null;
      loaded = await Avatar.load(data, name);
      await this.stage.prepare(loaded);
      if (version !== this.avatarVersion) {
        loaded.dispose();
        return false;
      }
    } catch (e) {
      if (version !== this.avatarVersion) return false;
      console.warn('アバターを読み込めません:', e);
      this.avatarLoad = { busy: false, progress: null, problem: e instanceof VrmError ? e.problem : 'broken' };
      this.onChange();
      return false;
    }
    const previous = this.avatar;
    this.avatar = loaded;
    this.stage.setAvatar(loaded);
    previous?.dispose();
    // 腕を下ろした姿勢にしてから揺れものを始め、T ポーズからの急な動きで髪が跳ねないようにする。
    loaded.apply(this.pose, this.body.pose, this.settings, this.time, 0);
    loaded.resetSprings();
    this.avatarLoad = { busy: false, progress: null, problem: null };
    this.onNotice('avatarLoaded', loaded.title);
    this.onChange();
    return true;
  }

  // ---- 毎フレーム

  private frame(now: number): void {
    const p = this.profile;
    // 目標の速さより速く呼ばれたときは間引く。時刻のずれを見込んで少し早めに通す。
    if (now - this.lastFrame < 1000 / p.maxFps - 3) return;
    const elapsed = (now - this.lastFrame) / 1000;
    this.lastFrame = now;
    const dt = clamp(elapsed, 0, 0.1);
    this.time += dt;
    this.renderRate.tick();

    this.pose = this.face.update(this.settings, dt);
    this.body.update(this.settings, dt);
    this.autoCalibrate(dt);
    const samples = this.mic.read();
    if (samples) this.lipSync.analyzer.analyze(samples, this.mic.sampleRate, dt);
    this.lipSync.mix(this.settings, samples !== null, this.face.cameraMouthOpen, this.face.cameraMouthWide, dt);
    const [aa, ih, ou, ee, oh] = this.lipSync.weights as unknown as [number, number, number, number, number];
    Object.assign(this.pose, { aa, ih, ou, ee, oh });

    if (this.avatar) {
      // 別のタブを見ていたなどで長く止まっていたあとは、揺れものをその場で落ち着かせる。
      if (elapsed > 1) this.avatar.resetSprings();
      this.avatar.apply(this.pose, this.body.pose, this.settings, this.time, dt);
    }
    const canvas = this.stage.canvas;
    this.stage.resize(canvas.clientWidth, canvas.clientHeight, Math.min(window.devicePixelRatio || 1, p.maxPixelRatio));
    this.stage.render(this.settings);
    this.onFrame(dt);
    if (now - this.lastSecond >= 1000) this.everySecond(now);
  }

  private everySecond(now: number): void {
    const seconds = (now - this.lastSecond) / 1000;
    this.lastSecond = now;
    for (const r of [this.renderRate, this.faceRate, this.bodyRate]) r.roll(seconds);
    // 裏に回っていた間や準備中の遅さは、端末の性能とは関係ない。
    if (seconds > 1.6 || document.hidden || this.preparing || this.bodyLoading || this.avatarLoad.busy) return;
    const tracking = this.camera.active && this.faceHost !== null;
    const changed = this.governor.sample(this.settings.quality, {
      renderFps: this.renderRate.fps, targetFps: this.profile.maxFps,
      faceFps: tracking ? this.faceRate.fps : 0, cameraFps: this.camera.fps,
    });
    if (changed) this.onChange();
    if (this.engineState === 'ready') void this.prepareBody();
  }
}
