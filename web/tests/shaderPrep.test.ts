import { afterEach, describe, expect, it, vi } from 'vitest';
import { precompileShaders } from '../src/tracking/shaderPrep';

const COMPLETION = 0x91b1;

class FakeGl {
  static waits = 0;
  static polls = 0;
  static parallel = true;
  LINK_STATUS = 1;
  getExtension(name: string): object | null {
    return name === 'KHR_parallel_shader_compile' ? (FakeGl.parallel ? { COMPLETION_STATUS_KHR: COMPLETION } : null) : { loseContext: () => undefined };
  }
  linkProgram(): void {}
  isContextLost(): boolean {
    return false;
  }
  isProgram(): boolean {
    return true;
  }
  getProgramParameter(_: object, name: number): boolean {
    if (name === COMPLETION) return ++FakeGl.polls > 3;
    FakeGl.waits++;
    return true;
  }
}
Object.assign(FakeGl.prototype, { LINK_STATUS: 1 });

function install(): void {
  vi.stubGlobal('WebGL2RenderingContext', FakeGl);
  vi.stubGlobal('OffscreenCanvas', class {
    getContext(): FakeGl {
      return new FakeGl();
    }
  });
  FakeGl.waits = FakeGl.polls = 0;
  FakeGl.parallel = true;
}

/** 1 つ作っては完成を待つ、MediaPipe と同じ順番の準備。 */
const build = (gl: FakeGl): void => {
  for (let i = 0; i < 3; i++) {
    gl.linkProgram();
    if (!gl.getProgramParameter({}, 1)) throw new Error('作れない');
  }
};

describe('シェーダーをまとめて作る', () => {
  afterEach(() => vi.unstubAllGlobals());

  it('下見では完成を待たず、最後にまとめて待ってから片付ける', async () => {
    install();
    const close = vi.fn();
    await precompileShaders(async () => {
      build(new FakeGl());
      return { close };
    });
    expect(FakeGl.waits).toBe(0);
    expect(FakeGl.polls).toBeGreaterThan(3);
    expect(close).toHaveBeenCalledOnce();
  });

  it('下見に失敗しても、描画のメソッドを元に戻す', async () => {
    install();
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const before = { ...Object.getOwnPropertyDescriptors(FakeGl.prototype) };
    await precompileShaders(() => Promise.reject(new Error('x')));
    expect(FakeGl.prototype.linkProgram).toBe(before.linkProgram.value);
    expect(FakeGl.prototype.getProgramParameter).toBe(before.getProgramParameter.value);
  });

  it('並列に作れないブラウザでは、下見をしない', async () => {
    install();
    FakeGl.parallel = false;
    const rehearse = vi.fn();
    await precompileShaders(rehearse);
    expect(rehearse).not.toHaveBeenCalled();
  });
});
