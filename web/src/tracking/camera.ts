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
      const size: MediaTrackConstraints = { width: { ideal: Math.round((height * 16) / 9) }, height: { ideal: height }, frameRate: { ideal: 30 } };
      let stream: MediaStream;
      try {
        stream = await navigator.mediaDevices.getUserMedia({
          video: deviceId ? { ...size, deviceId: { exact: deviceId } } : { ...size, facingMode: 'user' },
        });
      } catch (e) {
        // 前に選んだカメラが外されているときは、既定のカメラで始める。
        if (!deviceId || !(e instanceof DOMException) || !['OverconstrainedError', 'NotFoundError'].includes(e.name)) throw e;
        stream = await navigator.mediaDevices.getUserMedia({ video: size });
      }
      if (version !== this.version) {
        stream.getTracks().forEach((t) => t.stop());
        return false;
      }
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
      await this.video.play();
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

  stop(): void {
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
      if (video.videoWidth > 0) this.onFrame(time);
    };
    if ('requestVideoFrameCallback' in video) {
      const next = (): void => {
        if (version !== this.version) return;
        arrived(performance.now());
        video.requestVideoFrameCallback(next);
      };
      video.requestVideoFrameCallback(next);
      return;
    }
    let last = -1;
    const poll = (): void => {
      if (version !== this.version) return;
      const current = (video as HTMLVideoElement).currentTime;
      if (current !== last) {
        last = current;
        arrived(performance.now());
      }
      requestAnimationFrame(poll);
    };
    requestAnimationFrame(poll);
  }
}

export async function listDevices(): Promise<{ cameras: MediaDeviceInfo[]; mics: MediaDeviceInfo[] }> {
  const all = (await navigator.mediaDevices?.enumerateDevices().catch(() => [])) ?? [];
  // 許可する前は ID も名前も空なので、選択肢には出さない。
  const usable = all.filter((d) => d.deviceId !== '');
  return { cameras: usable.filter((d) => d.kind === 'videoinput'), mics: usable.filter((d) => d.kind === 'audioinput') };
}
