import { BufferGeometry, Euler, Float32BufferAttribute, Mesh, PerspectiveCamera, Scene, ShaderMaterial, Vector3, WebGLRenderer } from 'three';

export interface Step {
  part: 'still' | 'yaw' | 'pitch' | 'roll' | 'fast' | 'turn';
  time: number;
  yaw: number;
  pitch: number;
  roll: number;
}

export interface View {
  /** 縦の画角（度）と、目からカメラまでの距離（10 cm 単位）。 */
  fov: number;
  distance: number;
  /** 顔立ちを変える差分ファイル（MakeHuman の .target）の中身。 */
  target: string;
  short: boolean;
}

interface SynthScene {
  pivot: Vector3;
  renderer: WebGLRenderer;
  scene: Scene;
  camera: PerspectiveCamera;
  body: Mesh;
  output: HTMLCanvasElement;
}

const WIDTH = 1280, HEIGHT = 720;
const FPS = 30;

/** 静止 → 左右 → 上下 → かしげ → 速い左右 → 真横まで、と動かす。角度は度。short なら、倍率を測る分だけにする。 */
export function sequence(short: boolean): Step[] {
  const steps: Step[] = [];
  const parts: [Step['part'], number, number, number][] = short ? [['still', 2, 0, 0], ['yaw', 4, 20, 0.5], ['pitch', 4, 15, 0.5], ['roll', 4, 15, 0.5]] : [['still', 5, 0, 0], ['yaw', 6, 20, 0.5], ['pitch', 6, 12, 0.5], ['roll', 6, 15, 0.5], ['fast', 5, 20, 1.2], ['turn', 8, 85, 0.25]];
  for (const [part, seconds, size, hz] of parts)
    for (let i = 0; i < seconds * FPS; i++) {
      const v = size * Math.sin((2 * Math.PI * hz * i) / FPS);
      steps.push({
        part, time: 1 + (steps.length * 1000) / FPS, yaw: part === 'yaw' || part === 'fast' || part === 'turn' ? v : 0, pitch: part === 'pitch' ? v : 0, roll: part === 'roll' ? v : 0,
      });
    }
  return steps;
}

/** 顔のおおよその位置（モデルの座標、単位は 10 cm）。肌の色しか無い体に、目・眉・唇・髪の色を塗る。 */
const FRAGMENT = `
varying vec3 vPosition;
varying vec3 vNormal2;
varying float vEye;
void main() {
  vec3 p = vPosition;
  float ax = abs(p.x);
  vec3 color = vec3(0.80, 0.58, 0.47);
  if (vEye > 0.5) {
    float r = length(vec2(ax - 0.308, p.y - 7.284));
    color = mix(vec3(0.30, 0.18, 0.10), vec3(0.93, 0.91, 0.89), smoothstep(0.058, 0.066, r));
    color = mix(vec3(0.03), color, smoothstep(0.024, 0.030, r));
    color += vec3(0.9) * (1.0 - smoothstep(0.008, 0.014, length(vec2(p.x - sign(p.x) * 0.308 - 0.02, p.y - 7.312))));
  } else if (p.z > 0.6) {
    float browLine = 7.50 + 0.07 * (1.0 - pow((ax - 0.36) / 0.22, 2.0));
    float brow = (1.0 - smoothstep(0.022, 0.045, abs(p.y - browLine))) * smoothstep(0.12, 0.17, ax) * (1.0 - smoothstep(0.52, 0.58, ax));
    color = mix(color, vec3(0.16, 0.10, 0.07), 0.9 * brow);
    float lips = 1.0 - smoothstep(0.85, 1.05, length(vec2(p.x / 0.27, (p.y - 6.605) / 0.105)));
    color = mix(color, vec3(0.66, 0.30, 0.28), 0.85 * lips);
    float lash = 1.0 - smoothstep(0.0, 0.02, abs(length(vec2((ax - 0.315) / 0.165, (p.y - 7.284) / 0.085)) - 1.0) * 0.08);
    color = mix(color, vec3(0.2, 0.12, 0.1), 0.6 * lash);
  }
  // 額の生え際より上と後ろは髪、首から下は服にする。
  float hair = smoothstep(7.86, 7.94, p.y + 0.9 * max(0.0, 1.0 - p.z) * step(6.7, p.y));
  color = mix(color, vec3(0.13, 0.09, 0.07), hair);
  if (p.y < 5.75) color = vec3(0.20, 0.27, 0.42);
  vec3 n = normalize(vNormal2);
  float key = max(0.0, dot(n, normalize(vec3(0.45, 0.7, 1.0)))), fill = max(0.0, dot(n, normalize(vec3(-0.8, 0.1, 0.6))));
  gl_FragColor = vec4(color * (0.32 + 0.72 * key + 0.22 * fill), 1.0);
}`;

/** 人の形の OBJ（MakeHuman の base.obj）から、体と目だけを読む。色を塗る位置は、顔立ちを変える前の形で決める。 */
function parseBody(text: string, target: string): BufferGeometry {
  const v: number[] = [], eye: number[] = [], index: number[] = [];
  let group = '';
  for (const line of text.split('\n')) {
    const [kind, ...rest] = line.trim().split(/\s+/);
    if (kind === 'v') v.push(...rest.slice(0, 3).map(Number));
    else if (kind === 'g') group = rest[0] ?? '';
    else if (kind === 'f' && (group === 'body' || /^helper-[lr]-eye$/.test(group))) {
      const f = rest.map((x) => parseInt(x, 10) - 1);
      for (const i of f) eye[i] = group === 'body' ? 0 : 1;
      for (let k = 2; k < f.length; k++) index.push(f[0]!, f[k - 1]!, f[k]!);
    }
  }
  const paint = [...v];
  for (const line of target.split('\n')) {
    const [i, ...d] = line.trim().split(/\s+/);
    if (!/^\d+$/.test(i ?? '') || d.length < 3) continue;
    for (let k = 0; k < 3; k++) v[Number(i) * 3 + k]! += Number(d[k]);
  }
  const g = new BufferGeometry();
  g.setAttribute('paint', new Float32BufferAttribute(paint, 3));
  g.setAttribute('position', new Float32BufferAttribute(v, 3));
  g.setAttribute('eye', new Float32BufferAttribute(Array.from({ length: v.length / 3 }, (_, i) => eye[i] ?? 0), 1));
  g.setIndex(index);
  g.computeVertexNormals();
  return g;
}

/** 顔を、机の上のカメラと同じくらいの距離から写す。 */
export async function load(url: string, view: View): Promise<SynthScene> {
  const geometry = parseBody(await (await fetch(url)).text(), view.target);
  const body = new Mesh(geometry, new ShaderMaterial({
    vertexShader: `attribute float eye; attribute vec3 paint; varying vec3 vPosition; varying vec3 vNormal2; varying float vEye;
      void main() { vPosition = paint; vNormal2 = normalize(mat3(modelMatrix) * normal); vEye = eye; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }`,
    fragmentShader: FRAGMENT,
  }));
  const scene = new Scene();
  scene.add(body);
  const camera = new PerspectiveCamera(view.fov, WIDTH / HEIGHT, 0.1, 100);
  const eyes = eyeCenter(geometry);
  camera.position.set(0, eyes.y - 0.18, eyes.z + view.distance);
  // 首の付け根のあたりを中心に回す。
  const pivot = eyes.clone().add(new Vector3(0, -1.08, -1.05));
  const renderer = new WebGLRenderer({ antialias: true, preserveDrawingBuffer: true });
  renderer.setSize(WIDTH, HEIGHT, false);
  renderer.setClearColor(0x8a8f98);
  const output = document.createElement('canvas');
  output.width = WIDTH;
  output.height = HEIGHT;
  return { renderer, scene, camera, body, output, pivot };
}

function eyeCenter(g: BufferGeometry): Vector3 {
  const p = g.getAttribute('position'), eye = g.getAttribute('eye'), sum = new Vector3();
  let n = 0;
  for (let i = 0; i < p.count; i++)
    if (eye.getX(i) > 0.5) {
      sum.add(new Vector3().fromBufferAttribute(p, i));
      n++;
    }
  return sum.divideScalar(Math.max(1, n));
}

let seed = 1;
const random = (): number => {
  seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
  return seed / 4294967296;
};

export function render(s: SynthScene, step: Step, noise: number, light: number): HTMLCanvasElement {
  const d = Math.PI / 180;
  s.body.rotation.copy(new Euler(step.pitch * d, step.yaw * d, step.roll * d, 'YXZ'));
  s.body.position.copy(s.pivot).sub(s.pivot.clone().applyEuler(s.body.rotation));
  s.renderer.render(s.scene, s.camera);
  const c = s.output.getContext('2d', { willReadFrequently: true })!;
  c.drawImage(s.renderer.domElement, 0, 0);
  const image = c.getImageData(0, 0, WIDTH, HEIGHT), v = image.data;
  for (let i = 0; i < v.length; i += 4) {
    // 一様乱数 3 つの和で、正規分布に近いノイズを作る。
    const e = (random() + random() + random() - 1.5) * 2 * noise;
    for (let k = 0; k < 3; k++) v[i + k] = v[i + k]! * light + e;
  }
  c.putImageData(image, 0, 0);
  return s.output;
}
