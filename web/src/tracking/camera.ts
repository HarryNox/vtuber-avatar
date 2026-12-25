export type MediaProblem = 'denied' | 'missing' | 'busy' | 'insecure' | 'lost' | 'unknown';

export function classifyMediaError(e: unknown): MediaProblem {
  const name = e instanceof DOMException || e instanceof Error ? e.name : '';
  switch (name) {
    case 'NotAllowedError':
    case 'PermissionDeniedError':
      return 'denied';
    case 'NotFoundError':
    case 'DevicesNotFoundError':
    case 'OverconstrainedError':
      return 'missing';
    case 'NotReadableError':
    case 'TrackStartError':
    case 'AbortError':
      return 'busy';
    case 'SecurityError':
    case 'TypeError':
      return 'insecure';
    default:
      return 'unknown';
  }
}

/**
 * 新しいコマがこれだけ届かなければ、映像が止まったとみなして手を打つ（ミリ秒）。
 * 1 回目は映像をつなぎ直し、2 回目からはカメラを開き直す。起動の遅いカメラを何度も開き直さないよう、間隔を延ばしていく。
 */
const STALL_LIMITS = [1000, 2000, 4000, 8000];
/** 続けてこれだけ届いたら、映像が流れていると判断する。つなぎ直した直後は、止まる前の 1 枚だけが届き直すことがある。 */
const FLOWING = 10;
/** 流れている映像が途切れたときに待つ時間（ミリ秒）。混んだ PC での一時的な遅れでは手を出さない。 */
const FLOWING_LIMIT = 3000;
const CHECK_INTERVAL = 250;
/** 再生の開始を待つ上限（ミリ秒）。映像が 1 枚も届かないと、再生の開始はいつまでも終わらない。 */
const PLAY_TIMEOUT = 3000;

export class Camera {
  readonly video = document.createElement('video');
  active = false;
  starting = false;
  problem: MediaProblem | null = null;
  deviceId = '';
  label = '';
  /** カメラが実際に送ってくる速さ（コマ/秒）。 */
  fps = 0;
  onChange: () => void = () => undefined;
  /** 新しい映像が 1 枚届くたびに呼ばれる。 */
  onFrame: (time: number) => void = () => undefined;

  private stream: MediaStream | null = null;
  private version = 0;
  private frames = 0;
  private since = 0;
  private lastArrival = 0;
  private stalls = 0;
  private streak = 0;
  private lastCheck = 0;
  private polling = false;
  private reopening = false;
  private height = 720;
  private watchdog = 0;

  constructor() {
    this.video.muted = true;
    this.video.playsInline = true;
    this.video.setAttribute('aria-hidden', 'true');
  }

  async start(deviceId: string, height: number): Promise<boolean> {
    this.stop();
    const version = ++this.version;
    this.starting = true;
    this.onChange();
    try {
      if (!navigator.mediaDevices) throw new DOMException('', 'SecurityError');
      this.height = height;
      const stream = await openStream(deviceId, height);
      if (version !== this.version) {
        stream.getTracks().forEach((t) => t.stop());
        return false;
      }
      await this.connect(stream);
      if (version !== this.version) return false;
      this.active = true;
      this.problem = null;
      this.since = performance.now();
      this.frames = 0;
      this.watch(version);
    } catch (e) {
      if (version !== this.version) return false;
      this.stream?.getTracks().forEach((t) => t.stop());
      this.stream = null;
      this.problem = classifyMediaError(e);
    }
    this.starting = false;
    this.onChange();
    return this.active;
  }

  private async connect(stream: MediaStream): Promise<void> {
    this.stream = stream;
    const track = stream.getVideoTracks()[0];
    this.deviceId = track?.getSettings().deviceId ?? '';
    this.label = track?.label ?? '';
    track?.addEventListener('ended', () => {
      if (this.stream !== stream) return;
      this.stop();
      this.problem = 'lost';
      this.onChange();
    });
    this.video.srcObject = stream;
    await Promise.race([this.video.play(), new Promise((resolve) => setTimeout(resolve, PLAY_TIMEOUT))]);
  }

  stop(): void {
    clearInterval(this.watchdog);
    this.version++;
    this.stream?.getTracks().forEach((t) => t.stop());
    this.stream = null;
    this.video.srcObject = null;
    this.active = false;
    this.starting = false;
    this.problem = null;
    this.fps = 0;
  }

  private watch(version: number): void {
    const video = this.video;
    const arrived = (time: number): void => {
      this.frames++;
      const elapsed = time - this.since;
      if (elapsed >= 1000) {
        this.fps = (this.frames * 1000) / elapsed;
        this.frames = 0;
        this.since = time;
      }
      if (video.videoWidth > 0 && video.readyState >= video.HAVE_CURRENT_DATA) this.onFrame(time);
    };
    this.stalls = this.streak = 0;
    this.polling = false;
    if (!('requestVideoFrameCallback' in video)) {
      this.poll(version, arrived);
      return;
    }
    const next = (): void => {
      if (version !== this.version) return;
      this.lastArrival = performance.now();
      if (++this.streak >= FLOWING) {
        this.stalls = 0;
        this.polling = false;
      }
      arrived(this.lastArrival);
      video.requestVideoFrameCallback(next);
    };
    video.requestVideoFrameCallback(next);
    this.lastArrival = this.lastCheck = performance.now();
    clearInterval(this.watchdog);
    this.watchdog = window.setInterval(() => this.checkArrival(version, arrived), CHECK_INTERVAL);
  }

  /** 新しいコマの通知を使えないときに、描画のたびに映像の時刻を見て、進んでいれば 1 枚届いたとみなす。 */
  private poll(version: number, arrived: (time: number) => void): void {
    this.polling = true;
    let last = -1, lastTime = 0;
    const step = (): void => {
      if (version !== this.version || !this.polling) return;
      requestAnimationFrame(step);
      const current = this.video.currentTime, now = performance.now();
      // 映像の時刻は、コマが変わらなくても描画のたびに進むことがある。カメラより速くは読まない。
      if (current === last || now - lastTime < 30) return;
      last = current;
      lastTime = now;
      arrived(now);
    };
    requestAnimationFrame(step);
  }

  /** 混んでいる PC では、カメラを開けても映像が届かないことがある（Chrome で確認）。気付いて自分で立て直す。 */
  private checkArrival(version: number, arrived: (time: number) => void): void {
    const now = performance.now();
    // 画面の処理ごと止まっていた間は、カメラのせいではないので数えない。
    this.lastArrival += Math.max(0, now - this.lastCheck - CHECK_INTERVAL);
    this.lastCheck = now;
    if (document.hidden || this.reopening) this.lastArrival = now;
    const limit = this.streak >= FLOWING ? FLOWING_LIMIT : STALL_LIMITS[Math.min(this.stalls, STALL_LIMITS.length - 1)]!;
    if (this.polling || now - this.lastArrival < limit) return;
    this.stalls++;
    this.streak = 0;
    this.lastArrival = now;
    if (this.stalls === 1) {
      console.warn('カメラの映像が届かないため、つなぎ直します');
      this.video.srcObject = null;
      this.video.srcObject = this.stream;
      void this.video.play().catch(() => undefined);
    } else if (this.stalls >= STALL_LIMITS.length && this.video.videoWidth > 0) {
      console.warn('新しいコマの通知が来ないため、描画に合わせて読み取ります');
      this.poll(version, arrived);
    } else {
      console.warn('カメラの映像が届かないため、開き直します');
      void this.reopen(version);
    }
  }

  private async reopen(version: number): Promise<void> {
    this.reopening = true;
    try {
      const old = this.stream;
      this.stream = null;
      this.video.srcObject = null;
      old?.getTracks().forEach((t) => t.stop());
      const stream = await openStream(this.deviceId, this.height);
      if (version !== this.version) stream.getTracks().forEach((t) => t.stop());
      else await this.connect(stream);
    } catch (e) {
      if (version !== this.version) return;
      this.stop();
      this.problem = classifyMediaError(e);
      this.onChange();
    } finally {
      this.reopening = false;
    }
  }
}

async function openStream(deviceId: string, height: number): Promise<MediaStream> {
  const size: MediaTrackConstraints = { width: { ideal: Math.round((height * 16) / 9) }, height: { ideal: height }, frameRate: { ideal: 30 } };
  try {
    return await navigator.mediaDevices.getUserMedia({
      video: deviceId ? { ...size, deviceId: { exact: deviceId } } : { ...size, facingMode: 'user' },
    });
  } catch (e) {
    // 前に選んだカメラが外されているときは、既定のカメラで始める。
    if (!deviceId || !(e instanceof DOMException) || !['OverconstrainedError', 'NotFoundError'].includes(e.name)) throw e;
    return await navigator.mediaDevices.getUserMedia({ video: size });
  }
}

export async function listDevices(): Promise<{ cameras: MediaDeviceInfo[]; mics: MediaDeviceInfo[] }> {
  const all = (await navigator.mediaDevices?.enumerateDevices().catch(() => [])) ?? [];
  // 許可する前は ID も名前も空なので、選択肢には出さない。
  const usable = all.filter((d) => d.deviceId !== '');
  return { cameras: usable.filter((d) => d.kind === 'videoinput'), mics: usable.filter((d) => d.kind === 'audioinput') };
}
