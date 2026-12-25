import { engineInit } from './assets';
import { createEngine, type Engine } from './engine';
import { Patience } from './patience';
import type { EngineResult, EngineRole, FrameOptions, FromWorker, PoseModel, ToWorker } from './raw';

/** 準備には GPU のシェーダーの作成も含む。保存が無い初回は、速い PC でも 10 秒前後かかる。 */
const INIT_TIMEOUT = 180_000;
const MAX_ERRORS = 10;

/** 認識エンジン 1 つ。ふだんはワーカーで動かし、使えない環境では画面側で動かす。 */
export class EngineHost {
  busy = false;
  onWorker = true;
  /** 止まって使えなくなった理由。動いていれば null。 */
  failure: string | null = null;
  onResult: (r: EngineResult) => void = () => undefined;

  private worker: Worker | null = null;
  private engine: Engine | null = null;
  private readonly patience = new Patience();
  private errors = 0;
  private closed = false;

  private constructor(readonly role: EngineRole) {}

  /** ワーカーの CPU で動かす。GPU の準備を待つ間のつなぎに使う（シェーダーを作らないので、すぐに動く）。 */
  static async createOnCpu(role: EngineRole, pose: PoseModel, base: string): Promise<EngineHost> {
    const host = new EngineHost(role);
    try {
      await host.startWorker({ type: 'init', init: { ...await engineInit(role, pose, base, true), delegate: 'CPU' } });
      return host;
    } catch (e) {
      host.close();
      throw e;
    }
  }

  static async create(role: EngineRole, pose: PoseModel, base: string, options: { forceMain: boolean; cpu: string }): Promise<EngineHost> {
    const host = new EngineHost(role);
    if (!options.forceMain && canUseWorker()) {
      try {
        const init = await engineInit(role, pose, base, true);
        if (options.cpu.includes(role)) init.delegate = 'CPU';
        await host.startWorker({ type: 'init', init });
        return host;
      } catch (e) {
        console.warn('ワーカーで認識を始められないため、画面側で動かします:', e);
        host.worker?.terminate();
        host.worker = null;
      }
    }
    host.onWorker = false;
    const init = await engineInit(role, pose, base, false);
    if (options.cpu.includes(role)) init.delegate = 'CPU';
    try {
      host.engine = await createEngine(init);
    } catch (e) {
      console.warn('GPU で認識を始められないため、CPU で動かします:', e);
      host.engine = await createEngine({ ...init, delegate: 'CPU' });
    }
    return host;
  }

  private startWorker(message: ToWorker): Promise<void> {
    const worker = new Worker(new URL('./worker.ts', import.meta.url), { type: 'module' });
    this.worker = worker;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => reject(new Error('ワーカーの準備が時間内に終わりません')), INIT_TIMEOUT);
      let ready = false;
      worker.addEventListener('message', (event: MessageEvent<FromWorker>) => {
        const m = event.data;
        if (!ready) {
          clearTimeout(timer);
          if (m.type === 'ready') {
            ready = true;
            resolve();
          } else {
            reject(new Error(m.type === 'error' ? m.message : '想定外の返事'));
          }
          return;
        }
        this.busy = false;
        if (this.closed) return;
        if (m.type === 'result') {
          this.receive(m.result);
        } else if (m.type === 'error') {
          this.countError(m.message);
        }
      });
      worker.addEventListener('error', (e) => {
        clearTimeout(timer);
        reject(new Error(e.message || 'ワーカーを読み込めません'));
        if (ready) this.failure = `ワーカーのエラー: ${e.message}`;
      });
      worker.postMessage(message);
    });
  }

  private receive(result: EngineResult): void {
    this.errors = 0;
    this.patience.answered(result.role === 'face' ? result.found : result.poseFound && result.hands.length > 0);
    this.onResult(result);
  }

  private countError(message: string): void {
    if (this.errors++ === 0) console.warn('認識でエラーが起きました:', message);
    if (this.errors >= MAX_ERRORS) this.failure = `エラーが ${MAX_ERRORS} 回続きました: ${message}`;
  }

  /** 映像を 1 枚送る。まだ前の 1 枚を処理していれば捨てる（古い映像を溜めて遅れるより良い）。 */
  async submit(video: HTMLVideoElement, targetWidth: number, time: number, options: FrameOptions): Promise<void> {
    if (this.closed || this.failure !== null) return;
    if (this.busy) {
      if (this.patience.expired(time)) this.failure = `${this.patience.waited.toFixed(0)} 秒待っても返事がありません`;
      return;
    }
    this.busy = true;
    this.patience.sent(time);
    const vw = video.videoWidth, vh = video.videoHeight;
    const scale = Math.min(1, targetWidth / Math.max(vw, vh));
    const width = Math.round(vw * scale), height = Math.round(vh * scale);
    try {
      const bitmap = scale < 1
        ? await createImageBitmap(video, { resizeWidth: width, resizeHeight: height, resizeQuality: 'medium' })
        : await createImageBitmap(video);
      if (this.closed) {
        bitmap.close();
        return;
      }
      if (this.worker) {
        const message: ToWorker = { type: 'frame', bitmap, width, height, time, options };
        this.worker.postMessage(message, [bitmap]);
        return;
      }
      try {
        const result = this.engine?.process(bitmap, width, height, time, options);
        this.busy = false;
        if (result) this.receive(result);
      } finally {
        bitmap.close();
      }
    } catch (e) {
      this.busy = false;
      this.countError(e instanceof Error ? e.message : String(e));
    }
  }

  close(): void {
    this.closed = true;
    this.worker?.terminate();
    this.worker = null;
    this.engine?.close();
    this.engine = null;
  }
}

/** MediaPipe はワーカーの中で WebGL2 を使う。 */
export function canUseWorker(): boolean {
  if (typeof Worker === 'undefined' || typeof OffscreenCanvas === 'undefined') return false;
  try {
    const gl = new OffscreenCanvas(1, 1).getContext('webgl2');
    gl?.getExtension('WEBGL_lose_context')?.loseContext();
    return gl !== null;
  } catch {
    return false;
  }
}
