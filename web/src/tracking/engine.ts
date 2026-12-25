import { FaceLandmarker, HandLandmarker, PoseLandmarker } from '@mediapipe/tasks-vision';
import { ImagePrep } from './imagePrep';
import { precompileShaders } from './shaderPrep';
import { POSE_POINTS, type BodyRaw, type EngineInit, type EngineResult, type FaceRaw, type FrameOptions, type HandRaw } from './raw';

type Frame = ImageBitmap | HTMLVideoElement | HTMLImageElement | OffscreenCanvas;

let loaderCount = 0;

// モジュール形式の wasm ローダーは一度しか評価されないが、MediaPipe はタスクごとに評価されることを前提にしている。
// クエリで URL を変えて、タスクごとに評価し直させる。
const fileset = (init: EngineInit, wasmUrl: string): { wasmLoaderPath: string; wasmBinaryPath: string } => ({
  wasmLoaderPath: `${init.loaderUrl}?task=${loaderCount++}`,
  wasmBinaryPath: wasmUrl,
});

const bytes = async (blob: Blob | undefined): Promise<Uint8Array> => {
  if (!blob) throw new Error('モデルがありません');
  return new Uint8Array(await blob.arrayBuffer());
};

export interface Engine {
  process(frame: Frame, width: number, height: number, time: number, options: FrameOptions): EngineResult;
  /** 空の画像を 1 回認識する。人が映っていなくても、使うシェーダーはこのときにすべて作られる。 */
  warmUp(): void;
  close(): void;
}

function blank(): OffscreenCanvas {
  const canvas = new OffscreenCanvas(320, 180);
  canvas.getContext('2d')?.fillRect(0, 0, 320, 180);
  return canvas;
}

export async function createEngine(init: EngineInit): Promise<Engine> {
  const wasmUrl = URL.createObjectURL(init.wasm);
  try {
    const create = (): Promise<Engine> => (init.role === 'face' ? FaceEngine.create(init, wasmUrl) : BodyEngine.create(init, wasmUrl));
    const createWarm = async (): Promise<Engine> => {
      const engine = await create();
      engine.warmUp();
      return engine;
    };
    if (init.warm && init.delegate === 'GPU') await precompileShaders(createWarm);
    return await (init.warm ? createWarm() : create());
  } finally {
    URL.revokeObjectURL(wasmUrl);
  }
}

// MediaPipe は時刻が必ず増えることを求める。
class Clock {
  private last = 0;
  next(time: number): number {
    this.last = Math.max(this.last + 1, Math.round(time));
    return this.last;
  }
}

class FaceEngine implements Engine {
  private readonly clock = new Clock();
  private readonly prep = new ImagePrep();

  private constructor(private readonly task: FaceLandmarker) {}

  static async create(init: EngineInit, wasmUrl: string): Promise<FaceEngine> {
    const task = await FaceLandmarker.createFromOptions(fileset(init, wasmUrl), {
      baseOptions: { modelAssetBuffer: await bytes(init.models.face), delegate: init.delegate },
      runningMode: 'VIDEO',
      numFaces: 1,
      minFaceDetectionConfidence: 0.5,
      minFacePresenceConfidence: 0.5,
      minTrackingConfidence: 0.5,
      outputFaceBlendshapes: true,
      outputFacialTransformationMatrixes: true,
    });
    return new FaceEngine(task);
  }

  process(frame: Frame, width: number, height: number, time: number, options: FrameOptions): FaceRaw {
    const start = performance.now();
    this.prep.measure(frame, width, height);
    if (options.gain > 0) this.prep.gain = options.gain;
    const image = this.prep.apply(frame, width, height);
    const r = this.task.detectForVideo(image, this.clock.next(time));
    const lm = r.faceLandmarks[0];
    const found = lm !== undefined && lm.length >= 478 && r.facialTransformationMatrixes.length > 0 && r.faceBlendshapes.length > 0;
    const landmarks = new Float32Array(found ? lm.length * 3 : 0);
    if (found) {
      lm.forEach((p, i) => {
        landmarks[i * 3] = p.x;
        landmarks[i * 3 + 1] = p.y;
        landmarks[i * 3 + 2] = p.z;
      });
    }
    this.prep.setFace(found ? landmarks : null);
    return {
      role: 'face',
      time,
      width,
      height,
      processMs: performance.now() - start,
      found,
      landmarks,
      matrix: Float32Array.from(found ? r.facialTransformationMatrixes[0]!.data : []),
      blend: Float32Array.from(found ? r.faceBlendshapes[0]!.categories.map((c) => c.score) : []),
      brightness: this.prep.brightness,
      gain: this.prep.gain,
      noise: this.prep.noise,
      smoothed: this.prep.smoothing,
    };
  }

  warmUp(): void {
    this.task.detectForVideo(blank(), this.clock.next(0));
  }

  close(): void {
    this.task.close();
  }
}

class BodyEngine implements Engine {
  private readonly clock = new Clock();
  private readonly prep = new ImagePrep();

  private constructor(private readonly pose: PoseLandmarker, private readonly hands: HandLandmarker) {}

  static async create(init: EngineInit, wasmUrl: string): Promise<BodyEngine> {
    const pose = await PoseLandmarker.createFromOptions(fileset(init, wasmUrl), {
      baseOptions: { modelAssetBuffer: await bytes(init.models.pose), delegate: init.delegate },
      runningMode: 'VIDEO',
      numPoses: 1,
      minPoseDetectionConfidence: 0.5,
      minPosePresenceConfidence: 0.5,
      minTrackingConfidence: 0.5,
    });
    const hands = await HandLandmarker.createFromOptions(fileset(init, wasmUrl), {
      baseOptions: { modelAssetBuffer: await bytes(init.models.hand), delegate: init.delegate },
      runningMode: 'VIDEO',
      numHands: 2,
      minHandDetectionConfidence: 0.5,
      minHandPresenceConfidence: 0.5,
      minTrackingConfidence: 0.5,
    });
    return new BodyEngine(pose, hands);
  }

  process(frame: Frame, width: number, height: number, time: number, options: FrameOptions): BodyRaw {
    const start = performance.now();
    this.prep.gain = Math.max(1, options.gain);
    const image = this.prep.apply(frame, width, height);
    const t = this.clock.next(time);
    const result: BodyRaw = {
      role: 'body', time, width, height, processMs: 0,
      poseRan: options.pose, poseFound: false, pose: new Float32Array(0), poseWorld: new Float32Array(0),
      handsRan: options.hands, hands: [],
    };
    if (options.pose) {
      const r = this.pose.detectForVideo(image, t);
      const lm = r.landmarks[0];
      const world = r.worldLandmarks[0];
      if (lm && world && lm.length === POSE_POINTS) {
        result.poseFound = true;
        result.pose = new Float32Array(POSE_POINTS * 4);
        result.poseWorld = new Float32Array(POSE_POINTS * 3);
        lm.forEach((p, i) => result.pose.set([p.x, p.y, p.z, p.visibility ?? 0], i * 4));
        world.forEach((p, i) => result.poseWorld.set([p.x, p.y, p.z], i * 3));
      }
      r.close();
    }
    if (options.hands) {
      const r = this.hands.detectForVideo(image, t);
      r.landmarks.forEach((lm, h) => {
        const world = r.worldLandmarks[h];
        const side = r.handedness[h]?.[0];
        if (!world || !side) return;
        const hand: HandRaw = {
          chirality: side.categoryName === 'Left' ? -1 : 1,
          score: side.score,
          landmarks: new Float32Array(lm.length * 3),
          world: new Float32Array(lm.length * 3),
        };
        lm.forEach((p, i) => hand.landmarks.set([p.x, p.y, p.z], i * 3));
        world.forEach((p, i) => hand.world.set([p.x, p.y, p.z], i * 3));
        result.hands.push(hand);
      });
    }
    result.processMs = performance.now() - start;
    return result;
  }

  warmUp(): void {
    const image = blank(), t = this.clock.next(0);
    this.pose.detectForVideo(image, t).close();
    this.hands.detectForVideo(image, t);
  }

  close(): void {
    this.pose.close();
    this.hands.close();
  }
}
