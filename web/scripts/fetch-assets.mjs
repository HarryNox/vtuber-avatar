// 認識モデル・サンプルのアバター・wasm を public/ に用意する。
// 大きいファイルはリポジトリに入れず、版を固定した配布元から取得して SHA-256 で確かめる。
import { createHash } from 'node:crypto';
import { copyFile, mkdir, readFile, rename, writeFile } from 'node:fs/promises';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const pub = join(root, 'public');
const MODELS = 'https://storage.googleapis.com/mediapipe-models';
const SAMPLES =
  'https://raw.githubusercontent.com/vrm-c/vrm-specification/94e82dd346fa6cf0337c4421728640e5252dd38e/samples';

const files = [
  ['models/face_landmarker.task', `${MODELS}/face_landmarker/face_landmarker/float16/1/face_landmarker.task`,
    '64184e229b263107bc2b804c6625db1341ff2bb731874b0bcc2fe6544e0bc9ff'],
  ['models/pose_landmarker_full.task', `${MODELS}/pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task`,
    '5134a3aad27a58b93da0088d431f366da362b44e3ccfbe3462b3827a839011b1'],
  ['models/pose_landmarker_lite.task', `${MODELS}/pose_landmarker/pose_landmarker_lite/float16/1/pose_landmarker_lite.task`,
    '59929e1d1ee95287735ddd833b19cf4ac46d29bc7afddbbf6753c459690d574a'],
  ['models/hand_landmarker.task', `${MODELS}/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task`,
    'fbc2a30080c3c557093b5ddfc334698132eb341044ccee322ccf8bcf3607cde1'],
  ['avatars/VRM1_Constraint_Twist_Sample.vrm', `${SAMPLES}/VRM1_Constraint_Twist_Sample/vrm/VRM1_Constraint_Twist_Sample.vrm`,
    '12c2b97e95e700783a6a550dc0eee2d7880aeedccef9ae67bc4c5a2f0f2631a2'],
  ['avatars/Seed-san.vrm', `${SAMPLES}/Seed-san/vrm/Seed-san.vrm`,
    '624d0d554bc205bbdc33e22a68a2c3c20edebb3e573011ead8878a65e5329b23'],
];

const sha256 = (data) => createHash('sha256').update(data).digest('hex');

async function ensure([path, url, hash]) {
  const target = join(pub, path);
  const current = await readFile(target).catch(() => null);
  if (current && sha256(current) === hash) return;
  console.log(`取得中: ${path}`);
  const response = await fetch(url);
  if (!response.ok) throw new Error(`${url} を取得できません (HTTP ${response.status})`);
  const data = Buffer.from(await response.arrayBuffer());
  if (sha256(data) !== hash) throw new Error(`${path} の SHA-256 が一致しません`);
  await mkdir(dirname(target), { recursive: true });
  await writeFile(`${target}.part`, data);
  await rename(`${target}.part`, target);
}

await Promise.all(files.map(ensure));

const wasm = join(root, 'node_modules/@mediapipe/tasks-vision/wasm');
await mkdir(join(pub, 'wasm'), { recursive: true });
for (const base of ['vision_wasm_internal', 'vision_wasm_module_internal', 'vision_wasm_nosimd_internal'])
  for (const ext of ['js', 'wasm']) await copyFile(join(wasm, `${base}.${ext}`), join(pub, 'wasm', `${base}.${ext}`));
