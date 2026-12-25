import { AmbientLight, DirectionalLight, PerspectiveCamera, Scene, Vector3, WebGLRenderer } from 'three';
import type { Settings } from '../app/settings';
import { DEG, clamp } from '../tracking/math';
import type { Avatar } from './avatar';

const BACKGROUNDS: Record<Exclude<Settings['background'], 'custom' | 'transparent'>, string> = {
  green: '#00ff00', blue: '#0000ff', magenta: '#ff00ff',
};

export const backgroundColor = (s: Settings): string | null =>
  s.background === 'transparent' ? null : s.background === 'custom' ? s.backgroundColor : BACKGROUNDS[s.background];

/** アバターを描く舞台。背景は常に透明で描き、単色の背景は canvas の後ろに敷く。 */
export class Stage {
  readonly canvas = document.createElement('canvas');
  contextLost = false;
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

  render(s: Settings): void {
    if (this.contextLost || this.width === 0) return;
    const head = this.avatar?.headHeight ?? 1.4, scale = head / 1.4;
    // 縦長の画面では左右が切れやすいので、肩が入る距離まで離れる。
    const distance = s.viewDistance * scale * clamp(0.86 / this.camera.aspect, 1, 2.2);
    const target = new Vector3(s.viewOffsetX * scale, head + s.viewHeight * scale, 0);
    this.camera.fov = s.viewFov;
    this.camera.position.set(target.x, target.y, distance);
    this.camera.lookAt(target);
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

  /** 直前に描いた絵の一点の色（計測用）。 */
  readPixel(x: number, y: number): [number, number, number, number] {
    const gl = this.renderer.getContext();
    const out = new Uint8Array(4);
    gl.readPixels(Math.round(x * this.canvas.width), Math.round((1 - y) * this.canvas.height), 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, out);
    return [out[0]!, out[1]!, out[2]!, out[3]!];
  }
}

/** yaw 0 = 正面から、+ = 画面の右から。pitch + = 上から。 */
function place(light: DirectionalLight, yaw: number, pitch: number, height: number): void {
  const y = yaw * DEG, p = pitch * DEG;
  light.position.set(Math.sin(y) * Math.cos(p) * 5, height + Math.sin(p) * 5, Math.cos(y) * Math.cos(p) * 5);
  light.target.position.set(0, height, 0);
}
