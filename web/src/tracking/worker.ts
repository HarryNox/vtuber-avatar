import { createEngine, type Engine } from './engine';
import type { FromWorker, ToWorker } from './raw';

let engine: Engine | null = null;

const send = (message: FromWorker, transfer: Transferable[] = []): void => {
  (self as unknown as { postMessage(m: FromWorker, t: Transferable[]): void }).postMessage(message, transfer);
};

self.addEventListener('message', (event: MessageEvent<ToWorker>) => {
  void handle(event.data);
});

async function handle(message: ToWorker): Promise<void> {
  try {
    if (message.type === 'init') {
      engine = await createEngine(message.init);
      send({ type: 'ready' });
      return;
    }
    const { bitmap, width, height, time, options } = message;
    try {
      if (!engine) return;
      send({ type: 'result', result: engine.process(bitmap, width, height, time, options) });
    } finally {
      bitmap.close();
    }
  } catch (e) {
    send({ type: 'error', message: e instanceof Error ? e.message : String(e) });
  }
}
