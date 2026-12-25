import { classifyMediaError, type MediaProblem } from '../tracking/camera';
import { inputLength } from './vowelAnalyzer';

/** マイクの音声。端末の外へは送らず、最新の波形だけを取り出して使う。 */
export class Microphone {
  active = false;
  problem: MediaProblem | null = null;
  deviceId = '';
  onChange: () => void = () => undefined;

  private context: AudioContext | null = null;
  private stream: MediaStream | null = null;
  private analyser: AnalyserNode | null = null;
  private source: MediaStreamAudioSourceNode | null = null;
  private buffer = new Float32Array(0);
  private version = 0;

  get sampleRate(): number {
    return this.context?.sampleRate ?? 48000;
  }

  /** ブラウザが自動再生の制限で音声の処理を止めているか。 */
  get suspended(): boolean {
    return this.active && this.context?.state !== 'running';
  }

  async start(deviceId: string): Promise<boolean> {
    this.stop();
    const version = ++this.version;
    try {
      if (!navigator.mediaDevices) throw new DOMException('', 'SecurityError');
      const audio: MediaTrackConstraints = { echoCancellation: false, autoGainControl: false, noiseSuppression: true };
      let stream: MediaStream;
      try {
        stream = await navigator.mediaDevices.getUserMedia({ audio: deviceId ? { ...audio, deviceId: { exact: deviceId } } : audio });
      } catch (e) {
        // 前に選んだマイクが外されているときは、既定のマイクで始める。
        if (!deviceId || !(e instanceof DOMException) || !['OverconstrainedError', 'NotFoundError'].includes(e.name)) throw e;
        stream = await navigator.mediaDevices.getUserMedia({ audio });
      }
      if (version !== this.version) {
        stream.getTracks().forEach((t) => t.stop());
        return false;
      }
      this.stream = stream;
      this.context ??= new AudioContext();
      void this.context.resume();
      this.analyser = this.context.createAnalyser();
      this.analyser.fftSize = 2 ** Math.ceil(Math.log2(inputLength(this.context.sampleRate)));
      this.buffer = new Float32Array(this.analyser.fftSize);
      this.source = this.context.createMediaStreamSource(stream);
      this.source.connect(this.analyser);
      const track = stream.getAudioTracks()[0];
      this.deviceId = track?.getSettings().deviceId ?? '';
      track?.addEventListener('ended', () => {
        if (this.stream !== stream) return;
        this.stop();
        this.problem = 'lost';
        this.onChange();
      });
      this.active = true;
      this.problem = null;
    } catch (e) {
      if (version !== this.version) return false;
      this.problem = classifyMediaError(e);
    }
    this.onChange();
    return this.active;
  }

  /** 止められている音声の処理を再開する。画面に触れた直後に呼ぶ（iPhone は電話などでも止まる）。 */
  resume(): void {
    this.context ??= new AudioContext();
    if (this.context.state !== 'running') void this.context.resume().catch(() => undefined);
  }

  stop(): void {
    this.version++;
    this.source?.disconnect();
    this.stream?.getTracks().forEach((t) => t.stop());
    this.source = null;
    this.stream = null;
    this.analyser = null;
    this.active = false;
    this.problem = null;
  }

  /** 最新の波形。まだ音声が無ければ null。 */
  read(): Float32Array | null {
    if (!this.analyser || this.suspended) return null;
    this.analyser.getFloatTimeDomainData(this.buffer);
    return this.buffer;
  }
}
