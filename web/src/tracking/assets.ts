import type { EngineInit, EngineRole, PoseModel } from './raw';

// 認識に使う大きなファイルの取得。取得の進み具合を 1 本の値にまとめて画面に出す。

/** 展開後の大きさ（バイト）の目安。圧縮して配信されると Content-Length が使えないため、ここの値で割合を出す。 */
const SIZES: Record<string, number> = {
  'wasm/vision_wasm_module_internal.wasm': 11_153_641,
  'wasm/vision_wasm_internal.wasm': 11_153_617,
  'wasm/vision_wasm_nosimd_internal.wasm': 10_481_398,
  'models/face_landmarker.task': 3_758_596,
  'models/pose_landmarker_full.task': 9_398_198,
  'models/pose_landmarker_lite.task': 5_777_746,
  'models/hand_landmarker.task': 7_819_105,
};

// SIMD の命令を 1 つだけ使う最小のモジュール。検証に通れば SIMD 版の wasm が動く。
const SIMD_PROBE = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 5, 1, 96, 0, 1, 123, 3, 2, 1, 0, 10, 10, 1, 8, 0, 65, 0, 253, 15, 253, 98, 11]);

const cache = new Map<string, Promise<Blob>>();
const progress = new Map<string, { loaded: number; total: number }>();
let onProgress: (ratio: number) => void = () => undefined;

export function setProgressHandler(handler: (ratio: number) => void): void {
  onProgress = handler;
}

/** 応答を読み進めながら進み具合を知らせる。 */
export async function readWithProgress(response: Response, step: (loaded: number) => void): Promise<Uint8Array<ArrayBuffer>[]> {
  if (!response.body) {
    const all = new Uint8Array(await response.arrayBuffer());
    step(all.length);
    return [all];
  }
  const reader = response.body.getReader();
  const chunks: Uint8Array<ArrayBuffer>[] = [];
  for (let loaded = 0; ; ) {
    const { done, value } = await reader.read();
    if (done) return chunks;
    chunks.push(value as Uint8Array<ArrayBuffer>);
    loaded += value.length;
    step(loaded);
  }
}

function report(): void {
  let loaded = 0, total = 0;
  for (const p of progress.values()) {
    loaded += Math.min(p.loaded, p.total);
    total += p.total;
  }
  onProgress(total > 0 ? loaded / total : 0);
}

function fetchBlob(base: string, path: string): Promise<Blob> {
  const existing = cache.get(path);
  if (existing) return existing;
  const entry = { loaded: 0, total: SIZES[path] ?? 1 };
  progress.set(path, entry);
  const task = (async () => {
    const response = await fetch(base + path);
    if (!response.ok) throw new Error(`HTTP ${response.status}: ${path}`);
    const chunks = await readWithProgress(response, (loaded) => {
      entry.loaded = loaded;
      report();
    });
    entry.loaded = entry.total;
    report();
    return new Blob(chunks, { type: path.endsWith('.wasm') ? 'application/wasm' : 'application/octet-stream' });
  })();
  cache.set(path, task);
  // 失敗したものは残さず、次の試みで取り直す。
  task.catch(() => {
    cache.delete(path);
    progress.delete(path);
  });
  return task;
}

/** 使うファイルを先に取得しておく。 */
export async function prefetch(pose: PoseModel | null, base: string): Promise<void> {
  await Promise.all([engineInit('face', 'full', base, true), pose && engineInit('body', pose, base, true)]);
}

/** エンジンの初期化に必要なものを揃える。inWorker はモジュール形式のワーカーで動かすかどうか。 */
export async function engineInit(role: EngineRole, pose: PoseModel, base: string, inWorker: boolean): Promise<EngineInit> {
  const name = inWorker ? 'vision_wasm_module_internal' : WebAssembly.validate(SIMD_PROBE) ? 'vision_wasm_internal' : 'vision_wasm_nosimd_internal';
  const get = (path: string): Promise<Blob> => fetchBlob(base, path);
  const [wasm, first, hand] = await Promise.all([
    get(`wasm/${name}.wasm`),
    get(role === 'face' ? 'models/face_landmarker.task' : `models/pose_landmarker_${pose}.task`),
    role === 'body' ? get('models/hand_landmarker.task') : undefined,
  ]);
  return {
    role, loaderUrl: `${base}wasm/${name}.js`, wasm, delegate: 'GPU', warm: inWorker,
    models: role === 'face' ? { face: first } : { pose: first, ...(hand ? { hand } : {}) },
  };
}
