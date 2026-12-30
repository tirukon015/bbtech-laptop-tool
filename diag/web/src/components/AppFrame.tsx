"use client";
import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from "react";
import { Icon } from "./icons";
import { fetchSession, remember, rememberedSession, signIn, signOut, type ClientSession } from "@/lib/client/session";
import { allInspections, clearAll, keepData, onChange } from "@/lib/client/db";
import { sync } from "@/lib/client/sync";
import { latestSubmission } from "@/lib/core/inspection";
import { APP_VERSION } from "@/lib/core/version";

interface Bar { title: string; back: string }
interface AppState { session: ClientSession; online: boolean; signedOut: boolean; waiting: number; askSignIn: () => void; setBar: (b: Bar) => void }
const Ctx = createContext<AppState | null>(null);
export const useApp = () => useContext(Ctx)!;
/** What the top bar shows: where you are, and where Back goes ("" on Home). */
export function useBar(title: string, back: string) { const { setBar } = useApp(); useEffect(() => { setBar({ title, back }); document.title = title === "BBTech DIAG" ? title : `${title} · BBTech DIAG`; }, [title, back, setBar]); }
type Theme = "system" | "light" | "dark";
const applyTheme = (t: Theme) => { if (t === "system") delete document.documentElement.dataset.theme; else document.documentElement.dataset.theme = t; };

export function AppFrame({ children }: { children: ReactNode }) {
  const [session, setSession] = useState<ClientSession | null | undefined>(undefined);
  /** The server no longer knows the session, but the work on screen stays. */
  const [signedOut, setSignedOut] = useState(false);
  const [asking, setAsking] = useState(false);
  const [online, setOnline] = useState(true);
  const [waiting, setWaiting] = useState(0);
  const [bar, setBar] = useState<Bar>({ title: "BBTech DIAG", back: "" }), [theme, setTheme] = useState<Theme>("system");
  useEffect(() => { try { const t = localStorage.getItem("diag-theme"); if (t === "light" || t === "dark") { setTheme(t); applyTheme(t); } } catch { /* the system's theme */ } }, []);
  const pickTheme = (t: Theme) => { setTheme(t); applyTheme(t); try { localStorage.setItem("diag-theme", t); } catch { /* for this visit only */ } };
  // An open menu closes when something else is clicked.
  useEffect(() => { const f = (e: MouseEvent) => document.querySelectorAll<HTMLDetailsElement>("details.menu[open], details.dropdown[open]").forEach((d) => { if (!d.contains(e.target as Node) || (e.target as Element).closest(".pop button, .pop a")) d.open = false; }); addEventListener("click", f); return () => removeEventListener("click", f); }, []);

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
    <Ctx value={{ session, online, signedOut, waiting, askSignIn: () => setAsking(true), setBar }}>
      <header className="top no-print">
        {bar.back && <a className="btn" href={bar.back}><Icon n="back" /> Back</a>}
        <img src="/logo-tile.png" alt="" width={30} height={30} /><span className="title grow">{bar.title}</span>
        {signedOut && <button className="btn" onClick={() => setAsking(true)}>Sign in again</button>}
        <span className="state" role="status"><Icon n={online ? "pass" : "warn"} /><span>{!online ? "Offline: work is saved here" : waiting > 0 ? `${waiting} waiting for ITMS` : "Online"}</span></span>
        <details className="menu">
          <summary className="btn">More <Icon n="down" size={12} /></summary>
          <div className="pop"><p><b className="bold">{session.name}</b><br /><span className="muted small">{session.id} · Version {APP_VERSION}</span></p>
            <a href="/#history"><Icon n="history" /> History</a>
            {(["system", "light", "dark"] as const).map((t) => <button key={t} aria-pressed={theme === t} onClick={() => pickTheme(t)}><Icon n={theme === t ? "pass" : "ring"} /> {t === "system" ? "Theme: same as this Mac" : t === "light" ? "Light theme" : "Dark theme"}</button>)}
            <button onClick={wipe}><Icon n="fail" /> Remove data from this computer</button><button onClick={leave}><Icon n="person" /> Sign out</button></div>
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
        <img src="/logo-tile.png" alt="BBTech" width={96} height={96} />
        <h1>BBTech DIAG</h1>
        <p className="muted">Sign in to detect and test a computer.</p>
        <label>Inspector ID<input name="id" autoComplete="username" autoCapitalize="characters" required autoFocus /></label>
        <label>Password<input name="password" type="password" autoComplete="current-password" required /></label>
        {error && <p className="note bad" role="alert">{error}</p>}
        <button className="btn primary big wide" disabled={busy}>{busy ? "Signing in…" : "Sign in"}</button>
        {onCancel && <button type="button" className="btn big wide" onClick={onCancel}>Not now</button>}
      </form>
    </div>
  );
}
