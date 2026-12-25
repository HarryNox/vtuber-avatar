import { VRMLoaderPlugin, VRMUtils, type VRM } from '@pixiv/three-vrm';
import { LoadingManager } from 'three';
import { GLTFLoader } from 'three/addons/loaders/GLTFLoader.js';

export type VrmProblem = 'notVrm' | 'broken' | 'noHumanoid' | 'network' | 'tooLarge';

export class VrmError extends Error {
  constructor(readonly problem: VrmProblem, detail = '') {
    super(detail || problem);
  }
}

const MAX_BYTES = 500 * 1024 * 1024;

/** GLB の先頭と JSON 部分だけを見て、VRM でなければ読み込む前に断る。 */
export function inspectGlb(data: ArrayBuffer): 'vrm0' | 'vrm1' {
  if (data.byteLength > MAX_BYTES) throw new VrmError('tooLarge');
  if (data.byteLength < 20) throw new VrmError('notVrm');
  const view = new DataView(data);
  if (view.getUint32(0, true) !== 0x46546c67 || view.getUint32(16, true) !== 0x4e4f534a) throw new VrmError('notVrm');
  const length = view.getUint32(12, true);
  if (view.getUint32(8, true) > data.byteLength || 20 + length > data.byteLength) throw new VrmError('broken');
  let json: { extensions?: Record<string, unknown> } | null;
  try {
    json = JSON.parse(new TextDecoder().decode(new Uint8Array(data, 20, length)));
  } catch {
    throw new VrmError('broken');
  }
  if (json?.extensions?.['VRMC_vrm']) return 'vrm1';
  if (json?.extensions?.['VRM']) return 'vrm0';
  throw new VrmError('notVrm');
}

/** ファイルの中身から VRM を作る。外部のファイルを参照するモデルでも、ネットワークへは取りに行かない。 */
export async function parseVrm(data: ArrayBuffer): Promise<VRM> {
  inspectGlb(data);
  const manager = new LoadingManager();
  manager.setURLModifier((url) => (url.startsWith('blob:') || url.startsWith('data:') ? url : 'data:,'));
  const loader = new GLTFLoader(manager);
  loader.register((parser) => new VRMLoaderPlugin(parser));
  let vrm: VRM | undefined;
  try {
    const gltf = await loader.parseAsync(data, '');
    vrm = gltf.userData['vrm'] as VRM | undefined;
    nameMorphTargets(gltf);
  } catch (e) {
    throw new VrmError('broken', e instanceof Error ? e.message : String(e));
  }
  if (!vrm) throw new VrmError('broken');
  if (!vrm.humanoid.getRawBoneNode('head') || !vrm.humanoid.getRawBoneNode('hips')) {
    VRMUtils.deepDispose(vrm.scene);
    throw new VrmError('noHumanoid');
  }
  VRMUtils.removeUnnecessaryVertices(vrm.scene);
  VRMUtils.combineSkeletons(vrm.scene);
  VRMUtils.rotateVRM0(vrm);
  return vrm;
}

/** VRM 0.x ではモーフの名前がプリミティブの側に書かれていることがあり、読み込み側が拾わないので補う。 */
function nameMorphTargets(gltf: Awaited<ReturnType<GLTFLoader['parseAsync']>>): void {
  const json = gltf.parser.json as { meshes?: { primitives?: { extras?: { targetNames?: string[] } }[] }[] };
  gltf.scene.traverse((o) => {
    const ref = gltf.parser.associations.get(o) as { meshes?: number; primitives?: number } | undefined;
    const names = ref?.meshes === undefined ? undefined : json.meshes?.[ref.meshes]?.primitives?.[ref.primitives ?? 0]?.extras?.targetNames;
    if (Array.isArray(names) && names.length > 0) o.userData['targetNames'] ??= names;
  });
}
