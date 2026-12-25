// 選んだ VRM をこのブラウザの中（IndexedDB）にだけ覚えておき、次に開いたときに読み込む。サーバーへは送らない。

const DB = 'vtuber-avatar', STORE = 'files', KEY = 'vrm';

export interface StoredVrm {
  name: string;
  data: Blob;
}

function open(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open(DB, 1);
    request.onupgradeneeded = () => request.result.createObjectStore(STORE);
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error ?? new Error('IndexedDB'));
    request.onblocked = () => reject(new Error('IndexedDB'));
  });
}

async function run<T>(mode: IDBTransactionMode, action: (s: IDBObjectStore) => IDBRequest<T>): Promise<T> {
  const db = await open();
  try {
    return await new Promise<T>((resolve, reject) => {
      const tx = db.transaction(STORE, mode);
      const request = action(tx.objectStore(STORE));
      tx.oncomplete = () => resolve(request.result);
      tx.onabort = tx.onerror = () => reject(tx.error ?? new Error('IndexedDB'));
    });
  } finally {
    db.close();
  }
}

export const saveVrm = (v: StoredVrm): Promise<unknown> => run('readwrite', (s) => s.put(v, KEY));
export const deleteVrm = (): Promise<unknown> => run('readwrite', (s) => s.delete(KEY));
export const loadStoredVrm = async (): Promise<StoredVrm | null> => {
  const v: unknown = await run<unknown>('readonly', (s) => s.get(KEY));
  return typeof v === 'object' && v !== null && 'data' in v && v.data instanceof Blob && 'name' in v ? { name: String(v.name), data: v.data } : null;
};
