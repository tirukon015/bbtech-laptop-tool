"use client";
import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";
import { fetchSession, remember, rememberedSession, signIn, signOut, type ClientSession } from "@/lib/client/session";
import { allInspections, clearAll, keepData, onChange } from "@/lib/client/db";
import { sync } from "@/lib/client/sync";
import { latestSubmission } from "@/lib/core/inspection";
import { APP_VERSION } from "@/lib/core/version";

interface AppState { session: ClientSession; online: boolean; signedOut: boolean; askSignIn: () => void }
const Ctx = createContext<AppState | null>(null);
export const useApp = () => useContext(Ctx)!;

export function AppFrame({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<ClientSession | null | undefined>(undefined);
  /** The server no longer knows the session, but the work on screen stays. */
  const [signedOut, setSignedOut] = useState(false);
  const [asking, setAsking] = useState(false);
  const [online, setOnline] = useState(true);
  const [waiting, setWaiting] = useState(0);

  useEffect(() => {
    const local = rememberedSession();
    if (local) setSession(local);
    void fetchSession().then((s) => {
      if (s) { remember(s); setSession(s); }
      else if (s === null) { if (local) setSignedOut(true); else setSession(null); }
      else setSession((x) => x ?? null);
    });
    const net = () => setOnline(navigator.onLine);
    net();
    addEventListener("online", net); addEventListener("offline", net);
    if ("serviceWorker" in navigator && process.env.NODE_ENV === "production") void navigator.serviceWorker.register("/sw.js").catch(() => {});
    return () => { removeEventListener("online", net); removeEventListener("offline", net); };
  }, []);

  const id = session?.id;
  useEffect(() => {
    if (!id) return;
    keepData();
    const count = () => void allInspections().then((l) => setWaiting(l.filter((i) => latestSubmission(i)?.state === "PENDING").length)).catch(() => {});
    const run = () => { if (navigator.onLine && !signedOut) void sync().then((r) => { if (r === "signed-out") setSignedOut(true); }).catch(() => {}); };
    count(); run();
    const off = onChange(count), timer = setInterval(run, 30_000);
    addEventListener("online", run); addEventListener("focus", run);
    return () => { off(); clearInterval(timer); removeEventListener("online", run); removeEventListener("focus", run); };
  }, [id, signedOut]);

  const signedIn = useCallback((s: ClientSession) => { remember(s); setSession(s); setSignedOut(false); setAsking(false); }, []);
  async function leave() {
    if (waiting && !confirm(`${waiting} inspection(s) have not reached ITMS yet. They stay on this computer and are sent after the next sign-in. Sign out?`)) return;
    await signOut(); remember(null); location.href = "/";
  }
  async function wipe() {
    if (!confirm(`Remove all BBTECH DIAG data from this computer?${waiting ? `\n\n${waiting} inspection(s) have NOT reached ITMS and would be lost.` : ""}\n\nThis cannot be undone.`)) return;
    await clearAll(); await signOut(); remember(null); location.href = "/";
  }

  if (session === undefined) return <div className="center muted" role="status">Loading…</div>;
  if (session === null) return <SignIn onDone={signedIn} />;
  return (
    <Ctx value={{ session, online, signedOut, askSignIn: () => setAsking(true) }}>
      <header className="top no-print">
        <a className="brand" href="/"><img src="/bbtech-logo.webp" alt="" width={34} height={34} /><span>BBTECH <b>DIAG</b></span></a>
        <span className="grow" />
        {!online && <span className="chip warn">Offline: work is saved here</span>}
        {waiting > 0 && <span className="chip accent">{waiting} waiting for ITMS</span>}
        {signedOut && <button className="btn small" onClick={() => setAsking(true)}>Sign in again</button>}
        <details className="menu">
          <summary>{session.name}</summary>
          <div><p className="muted small">{session.id} · version {APP_VERSION}</p><button onClick={leave}>Sign out</button><button onClick={wipe}>Remove data from this computer</button></div>
        </details>
      </header>
      <main>{children}</main>
      {asking && <div className="overlay" role="dialog" aria-modal="true" aria-label="Sign in again"><SignIn onDone={signedIn} onCancel={() => setAsking(false)} /></div>}
    </Ctx>
  );
}

function SignIn({ onDone, onCancel }: { onDone: (s: ClientSession) => void; onCancel?: () => void }) {
  const [error, setError] = useState(""), [busy, setBusy] = useState(false);
  return (
    <div className="signin">
      <form className="card" method="post" onSubmit={async (e) => {
        e.preventDefault();
        const f = new FormData(e.currentTarget);
        setBusy(true); setError("");
        const r = await signIn(String(f.get("id")), String(f.get("password")));
        setBusy(false);
        if (r.ok) onDone(r.body.session); else setError(r.body.error ?? "Sign-in failed. Try again.");
      }}>
        <img src="/bbtech-logo.webp" alt="BBTECH" width={84} height={84} className="logo" />
        <h1>BBTECH DIAG</h1>
        <p className="muted">Sign in to inspect a computer.</p>
        <label>Inspector ID<input name="id" autoComplete="username" autoCapitalize="characters" required autoFocus /></label>
        <label>Password<input name="password" type="password" autoComplete="current-password" required /></label>
        {error && <p className="note bad" role="alert">{error}</p>}
        <button className="btn primary wide" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</button>
        {onCancel && <button type="button" className="btn wide" onClick={onCancel}>Not now</button>}
      </form>
    </div>
  );
}
