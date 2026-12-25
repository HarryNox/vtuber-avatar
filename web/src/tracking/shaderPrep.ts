// GPU のシェーダーを、先にまとめて並列で作る。
//
// MediaPipe は 100 種類ほどのシェーダーを、1 つ作っては完成を待つ順番で用意するため、保存が無い初回は 20 秒近くかかる。
// 必要なシェーダーは GPU の種類で変わり、前もって一覧にはできない。そこで、完成を待つ問い合わせと描画を省いた状態で
// 一度認識を動かし（下見）、作成の依頼だけを一斉に出す。ブラウザが並列に作って保存するので、このあとの本番の準備はすぐ終わる。

/** 並列での作成が終わるのを待つ上限（ミリ秒）。過ぎたら、残りは本番の準備の中で作られる。 */
const TIMEOUT = 60_000;

type Method = (this: WebGL2RenderingContext, ...args: never[]) => unknown;

/** 完成を待たずに、作成できたことにして答える。 */
function answers(gl: typeof WebGL2RenderingContext.prototype): Record<string, Method> {
  const nothing = (): void => undefined;
  return {
    getProgramParameter: (...a: unknown[]) => (a[1] === gl.LINK_STATUS || a[1] === gl.VALIDATE_STATUS ? true : 0),
    getShaderParameter: (...a: unknown[]) => (a[1] === gl.COMPILE_STATUS ? true : 0),
    getProgramInfoLog: () => '',
    getShaderInfoLog: () => '',
    getUniformLocation: () => null,
    getAttribLocation: () => 0,
    getUniformBlockIndex: () => 0,
    clientWaitSync: () => gl.ALREADY_SIGNALED,
    getError: () => gl.NO_ERROR,
    useProgram: nothing, validateProgram: nothing, uniformBlockBinding: nothing,
    drawArrays: nothing, drawElements: nothing, drawArraysInstanced: nothing, drawElementsInstanced: nothing,
    readPixels: nothing, finish: nothing,
  };
}

/** ワーカーの中だけで使う（描画のメソッドを一時的に差し替えるため）。並列に作れないブラウザでは何もしない。 */
export async function precompileShaders(rehearse: () => Promise<{ close(): void }>): Promise<void> {
  const probe = new OffscreenCanvas(1, 1).getContext('webgl2');
  const parallel = probe?.getExtension('KHR_parallel_shader_compile') as { COMPLETION_STATUS_KHR: number } | null | undefined;
  probe?.getExtension('WEBGL_lose_context')?.loseContext();
  if (!parallel) return;

  const proto = WebGL2RenderingContext.prototype as unknown as Record<string, unknown>;
  const original = new Map<string, unknown>();
  const programs: { gl: WebGL2RenderingContext; program: WebGLProgram }[] = [];
  const replace = (name: string, method: unknown): void => {
    original.set(name, proto[name]);
    proto[name] = method;
  };
  const link = proto['linkProgram'] as (p: WebGLProgram) => void;
  replace('linkProgram', function (this: WebGL2RenderingContext, program: WebGLProgram) {
    link.call(this, program);
    programs.push({ gl: this, program });
  });
  for (const [name, method] of Object.entries(answers(WebGL2RenderingContext.prototype))) replace(name, method);

  let engine: { close(): void } | null = null;
  try {
    engine = await rehearse();
  } catch (e) {
    // 下見ができなくても、本番の準備で 1 つずつ作られるだけ。
    console.warn('シェーダーをまとめて作れませんでした:', e);
  } finally {
    for (const [name, method] of original) proto[name] = method;
  }
  for (const start = performance.now(); performance.now() - start < TIMEOUT;) {
    if (programs.every(({ gl, program }) => gl.isContextLost() || !gl.isProgram(program) || gl.getProgramParameter(program, parallel.COMPLETION_STATUS_KHR))) break;
    await new Promise((r) => setTimeout(r, 10));
  }
  engine?.close();
}
