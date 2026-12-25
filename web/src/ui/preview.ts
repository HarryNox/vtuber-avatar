import type { App } from '../app/app';
import { HAND_POINTS } from '../tracking/raw';

const FACE_POINTS = [
  // 輪郭
  10, 338, 297, 332, 284, 251, 389, 356, 454, 323, 361, 288, 397, 365, 379, 378, 400, 377, 152, 148, 176, 149, 150, 136, 172, 58, 132, 93, 234, 127,
  162, 21, 54, 103, 67, 109,
  // 目と黒目
  33, 160, 159, 158, 133, 153, 145, 144, 263, 387, 386, 385, 362, 380, 374, 373, 468, 473,
  // 眉・鼻・口
  70, 63, 105, 66, 107, 300, 293, 334, 296, 336, 1, 4, 5, 6, 98, 327, 61, 291, 0, 17, 13, 14, 78, 308, 81, 311, 178, 402,
];
const ARM_LINES: [number, number][] = [[11, 12], [11, 13], [13, 15], [12, 14], [14, 16]];
const FINGERS = [[0, 1, 2, 3, 4], [0, 5, 6, 7, 8], [5, 9, 10, 11, 12], [9, 13, 14, 15, 16], [13, 17, 18, 19, 20], [0, 17]];

/** カメラの映像と、認識した点の重ね表示。 */
export class Preview {
  readonly canvas = document.createElement('canvas');
  private readonly ctx = this.canvas.getContext('2d')!;

  draw(app: App): void {
    const video = app.camera.video;
    if (!app.camera.active || video.videoWidth === 0) return;
    const ratio = Math.min(2, window.devicePixelRatio || 1);
    const w = Math.round(this.canvas.clientWidth * ratio);
    if (w === 0) return;
    const h = Math.round((w * video.videoHeight) / video.videoWidth);
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
    const c = this.ctx;
    c.setTransform(app.settings.mirror ? -1 : 1, 0, 0, 1, app.settings.mirror ? w : 0, 0);
    c.drawImage(video, 0, 0, w, h);
    if (app.settings.showPoints) this.points(app, w, h, ratio);
  }

  private points(app: App, w: number, h: number, ratio: number): void {
    const c = this.ctx;
    const dot = (x: number, y: number, r: number): void => {
      c.beginPath();
      c.arc(x * w, y * h, r * ratio, 0, Math.PI * 2);
      c.fill();
    };
    const pose = app.lastPose;
    if (pose?.poseFound && app.body.bodyFound && app.bodyWanted) {
      const at = (i: number): [number, number, number] => [pose.pose[i * 4]!, pose.pose[i * 4 + 1]!, pose.pose[i * 4 + 3]!];
      c.strokeStyle = c.fillStyle = '#5ab0ff';
      c.lineWidth = 2 * ratio;
      for (const [a, b] of ARM_LINES) {
        const p = at(a), q = at(b);
        if (Math.min(p[2], q[2]) < 0.3) continue;
        c.beginPath();
        c.moveTo(p[0] * w, p[1] * h);
        c.lineTo(q[0] * w, q[1] * h);
        c.stroke();
      }
      for (const i of [11, 12, 13, 14, 15, 16]) if (at(i)[2] > 0.3) dot(at(i)[0], at(i)[1], 3);
    }
    const body = app.lastBody;
    if (body && (app.settings.armsEnabled || app.settings.fingersEnabled)) {
      c.strokeStyle = c.fillStyle = '#ffd34d';
      c.lineWidth = 1.25 * ratio;
      for (const hand of body.hands) {
        for (const line of FINGERS) {
          c.beginPath();
          line.forEach((i, k) => c[k === 0 ? 'moveTo' : 'lineTo'](hand.landmarks[i * 3]! * w, hand.landmarks[i * 3 + 1]! * h));
          c.stroke();
        }
        for (let i = 0; i < HAND_POINTS; i++) dot(hand.landmarks[i * 3]!, hand.landmarks[i * 3 + 1]!, 1.5);
      }
    }
    const face = app.lastFace;
    if (face?.found) {
      c.fillStyle = app.face.tracking ? '#5cf0a8' : '#ff9d5c';
      for (const i of FACE_POINTS) dot(face.landmarks[i * 3]!, face.landmarks[i * 3 + 1]!, 1.1);
    }
  }
}
