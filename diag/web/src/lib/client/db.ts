import type { Inspection } from "@/lib/core/inspection";
import type { Pairing } from "@/lib/core/pairing";

/** Everything an inspector records lives in this browser until ITMS has it: nothing is lost by a closed tab or a missing network. */
const NAME = "bbtech-diag", VERSION = 1;
type Store = "inspections" | "photos" | "pairings";
/** Plain bytes: Safari refuses to store Blobs in some windows. */
export interface StoredPhoto { id: string; inspectionId: string; type: string; data: ArrayBuffer }

let opening: Promise<IDBDatabase> | null = null;
function open(): Promise<IDBDatabase> {
  return (opening ??= new Promise((ok, no) => {
    const req = indexedDB.open(NAME, VERSION);
    req.onupgradeneeded = () => {
      const db = req.result;
      db.createObjectStore("inspections", { keyPath: "id" });
      db.createObjectStore("photos", { keyPath: "id" }).createIndex("inspectionId", "inspectionId");
      db.createObjectStore("pairings", { keyPath: "nonce" });
    };
    req.onsuccess = () => { req.result.onversionchange = () => { req.result.close(); opening = null; }; ok(req.result); };
    req.onerror = () => { opening = null; no(req.error); };
  }));
}

/** One transaction. The value is returned only after the browser has really stored it. */
async function run<T>(stores: Store[], mode: IDBTransactionMode, work: (tx: IDBTransaction, set: (v: T) => void) => void): Promise<T> {
  const db = await open();
  return new Promise<T>((ok, no) => {
    const tx = db.transaction(stores, mode);
    let value: T;
    tx.oncomplete = () => ok(value);
    tx.onerror = () => no(tx.error);
    tx.onabort = () => no(tx.error ?? new Error("The change was not saved."));
    work(tx, (v) => { value = v; });
  });
}
const read = <T>(store: Store, get: (s: IDBObjectStore) => IDBRequest) => run<T>([store], "readonly", (tx, set) => { const r = get(tx.objectStore(store)); r.onsuccess = () => set(r.result as T); });

const channel = typeof BroadcastChannel === "undefined" ? null : new BroadcastChannel("bbtech-diag");
const listeners = new Set<() => void>();
export function onChange(fn: () => void): () => void {
  listeners.add(fn);
  if (channel) channel.onmessage = () => listeners.forEach((l) => l());
  return () => listeners.delete(fn);
}
function changed() { listeners.forEach((l) => l()); channel?.postMessage("changed"); }

export const getInspection = (id: string) => read<Inspection | undefined>("inspections", (s) => s.get(id));
export const allInspections = async () => (await read<Inspection[]>("inspections", (s) => s.getAll())).sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
export async function addInspection(i: Inspection) { await run<void>(["inspections"], "readwrite", (tx) => { tx.objectStore("inspections").add(i); }); changed(); }

/** Reads, changes and writes in one transaction, so two tabs never overwrite each other's work. */
export async function updateInspection(id: string, change: (i: Inspection) => Inspection): Promise<Inspection | undefined> {
  const out = await run<Inspection | undefined>(["inspections"], "readwrite", (tx, set) => {
    const s = tx.objectStore("inspections"), r = s.get(id);
    r.onsuccess = () => {
      if (!r.result) return set(undefined);
      const next = { ...change(r.result as Inspection), updatedAt: new Date().toISOString() };
      s.put(next); set(next);
    };
  });
  changed();
  return out;
}

export async function deleteInspection(id: string) {
  await run<void>(["inspections", "photos"], "readwrite", (tx) => {
    tx.objectStore("inspections").delete(id);
    const cursor = tx.objectStore("photos").index("inspectionId").openCursor(IDBKeyRange.only(id));
    cursor.onsuccess = () => { if (cursor.result) { cursor.result.delete(); cursor.result.continue(); } };
  });
  changed();
}
export async function clearAll() {
  await run<void>(["inspections", "photos", "pairings"], "readwrite", (tx) => { for (const s of ["inspections", "photos", "pairings"]) tx.objectStore(s).clear(); });
  changed();
}

export const savePhoto = (p: StoredPhoto) => run<void>(["photos"], "readwrite", (tx) => { tx.objectStore("photos").put(p); });
export const getPhoto = (id: string) => read<StoredPhoto | undefined>("photos", (s) => s.get(id));
export const deletePhoto = (id: string) => run<void>(["photos"], "readwrite", (tx) => { tx.objectStore("photos").delete(id); });

export const savePairing = (p: Pairing) => run<void>(["pairings"], "readwrite", (tx) => {
  const s = tx.objectStore("pairings"), all = s.getAll();
  all.onsuccess = () => { for (const old of all.result as Pairing[]) if (Date.now() - old.createdAt > 3600_000) s.delete(old.nonce); s.put(p); };
});
export const getPairing = (nonce: string) => read<Pairing | undefined>("pairings", (s) => s.get(nonce));
export const usePairing = (nonce: string) => run<void>(["pairings"], "readwrite", (tx) => { tx.objectStore("pairings").delete(nonce); });

/** Asks the browser not to clear this data when space runs low. */
export const keepData = () => void navigator.storage?.persist?.().catch(() => false);
