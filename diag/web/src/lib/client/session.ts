export interface ClientSession { id: string; name: string; expiresAt: number }
const KEY = "bbtech-diag-session";

/** Name and end of the session only; the session itself is a cookie that scripts cannot read. Lets an inspector go on working offline. */
export function rememberedSession(): ClientSession | null {
  try { const s = JSON.parse(localStorage.getItem(KEY) ?? "null") as ClientSession | null; return s && s.expiresAt > Date.now() ? s : null; } catch { return null; }
}
export function remember(s: ClientSession | null) { try { if (s) localStorage.setItem(KEY, JSON.stringify(s)); else localStorage.removeItem(KEY); } catch { /* storage is off: the user signs in again next time */ } }

/** null = signed out; undefined = the server could not be reached. */
export async function fetchSession(): Promise<ClientSession | null | undefined> {
  try {
    const res = await fetch("/api/session", { cache: "no-store" });
    if (res.status === 401) return null;
    return res.ok ? ((await res.json()) as { session: ClientSession }).session : undefined;
  } catch { return undefined; }
}
async function post(path: string, body?: unknown): Promise<{ ok: boolean; body: any }> {
  try { const res = await fetch(path, { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body ?? {}) }); return { ok: res.ok, body: await res.json().catch(() => ({})) }; }
  catch { return { ok: false, body: { error: "BBTECH DIAG could not be reached. Check the internet connection." } }; }
}
export const signIn = (id: string, password: string) => post("/api/login", { id, password });
export const signOut = () => post("/api/logout");
