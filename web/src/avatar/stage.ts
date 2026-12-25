import { AmbientLight, DirectionalLight, PerspectiveCamera, Scene, WebGLRenderer } from 'three';
import type { Settings } from '../app/settings';
import { DEG } from '../tracking/math';
import type { Avatar } from './avatar';
import { frameSubject, type Insets, type Subject } from './framing';

const BACKGROUNDS: Record<Exclude<Settings['background'], 'custom' | 'transparent'>, string> = {
  green: '#00ff00', blue: '#0000ff', magenta: '#ff00ff',
};

export const backgroundColor = (s: Settings): string | null =>
  s.background === 'transparent' ? null : s.background === 'custom' ? s.backgroundColor : BACKGROUNDS[s.background];

const DEFAULT_SUBJECT: Subject = { top: 1.62, bottom: 0.9, halfWidth: 0.25 };

/** アバターを描く舞台。背景は常に透明で描き、単色の背景は canvas の後ろに敷く。 */
export class Stage {
  readonly canvas = document.createElement('canvas');
  contextLost = false;
  insets: Insets = { top: 0, bottom: 0 };
  /** 画面の 1 画素（CSS の単位）が、アバターの位置で何 m にあたるか。 */
  worldPerPixel = 0.001;
  private readonly renderer: WebGLRenderer;
  private readonly scene = new Scene();
  private readonly camera = new PerspectiveCamera(22, 1, 0.05, 50);
  private readonly key = new DirectionalLight(0xffffff, 1);
  private readonly rim = new DirectionalLight(0xfff8f0, 1);
  private readonly ambient = new AmbientLight(0xffffff, 1);
  private avatar: Avatar | null = null;
  private width = 0;
  private height = 0;
  private ratio = 0;

  constructor() {
    this.renderer = new WebGLRenderer({ canvas: this.canvas, alpha: true, antialias: true, powerPreference: 'high-performance' });
    this.renderer.setClearColor(0x000000, 0);
    this.scene.add(this.key, this.key.target, this.rim, this.rim.target, this.ambient);
    this.canvas.addEventListener('webglcontextlost', (e) => {
      e.preventDefault();
      this.contextLost = true;
    });
    this.canvas.addEventListener('webglcontextrestored', () => {
      this.contextLost = false;
    });
  }

  setAvatar(avatar: Avatar | null): void {
    if (this.avatar) this.scene.remove(this.avatar.root);
    this.avatar = avatar;
    if (avatar) this.scene.add(avatar.root);
  }

  resize(width: number, height: number, ratio: number): void {
    if (width === this.width && height === this.height && ratio === this.ratio) return;
    if (width < 1 || height < 1) return;
    this.width = width;
    this.height = height;
    this.ratio = ratio;
    this.renderer.setPixelRatio(ratio);
    this.renderer.setSize(width, height, false);
    this.camera.aspect = width / height;
  }

  /** 表示する前に、アバターのシェーダーを並列で作っておく（作り終わるまで画面が止まるのを防ぐ）。 */
  async prepare(avatar: Avatar): Promise<void> {
    if (this.contextLost) return;
    await this.renderer.compileAsync(avatar.root, this.camera, this.scene).catch((e: unknown) => console.warn('シェーダーを先に作れませんでした:', e));
  }

  render(s: Settings): void {
    if (this.contextLost || this.width === 0) return;
    const head = this.avatar?.headHeight ?? 1.4;
    const frame = frameSubject(this.avatar?.subject ?? DEFAULT_SUBJECT, this.camera.aspect, this.insets, s);
    this.worldPerPixel = frame.visibleHeight / this.height;
    this.camera.fov = s.viewFov;
    this.camera.position.set(frame.x, frame.y, frame.distance);
    this.camera.lookAt(frame.x, frame.y, 0);
    this.camera.updateProjectionMatrix();
    if (this.avatar) this.avatar.root.rotation.y = -s.avatarYaw * DEG;

    // MToon は逆光も影の色で正面に足すので、その分だけ正面の光を引き、肌が白く飛ばないようにする。
    this.key.intensity = Math.PI * Math.max(0, s.lightIntensity - s.rimLight);
    place(this.key, s.lightYaw, s.lightPitch, head);
    this.rim.intensity = Math.PI * s.rimLight;
    place(this.rim, 180 - s.lightYaw * 0.5, 20, head);
    // 環境光の設定値は画面で見た明るさなので、光の量に直す。
    this.ambient.intensity = Math.PI * s.ambient ** 2.2;
    this.renderer.render(this.scene, this.camera);
  }
}

/** yaw 0 = 正面から、+ = 画面の右から。pitch + = 上から。 */
function place(light: DirectionalLight, yaw: number, pitch: number, height: number): void {
  const y = yaw * DEG, p = pitch * DEG;
  light.position.set(Math.sin(y) * Math.cos(p) * 5, height + Math.sin(p) * 5, Math.cos(y) * Math.cos(p) * 5);
  light.target.position.set(0, height, 0);
}
