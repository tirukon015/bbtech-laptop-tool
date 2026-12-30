"use client";
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import type { Inspection, Submission } from "@/lib/core/inspection";
import type { OverallResult, TestStatus } from "@/lib/core/tests";
import { getInspection, getPhoto, onChange, updateInspection } from "@/lib/client/db";

const TONE: Record<string, string> = { PASS: "good", FAIL: "bad", WARNING: "warn", "MANUAL VERIFICATION REQUIRED": "warn", INCOMPLETE: "warn", RECEIVED: "good", REJECTED: "bad", PENDING: "accent" };
const LABEL: Record<string, string> = { PASS: "Pass", FAIL: "Fail", WARNING: "Warning", "NOT TESTED": "Not tested", "NOT AVAILABLE": "Not available", "NOT APPLICABLE": "Not applicable", "MANUAL VERIFICATION REQUIRED": "Needs manual check", INCOMPLETE: "Incomplete" };
const MARK: Record<string, string> = { PASS: "✓", FAIL: "✕", WARNING: "!" };
export const statusLabel = (s: string) => LABEL[s] ?? s;
export const Status = ({ value }: { value: TestStatus | OverallResult }) => <span className={`chip ${TONE[value] ?? ""}`}>{MARK[value] && <span aria-hidden>{MARK[value]} </span>}{statusLabel(value)}</span>;
export function SubmissionChip({ s }: { s: Submission | null }) {
  if (!s) return <span className="chip">Not sent</span>;
  return <span className={`chip ${TONE[s.state]}`}>{s.state === "RECEIVED" ? `In ITMS${s.receipt.startsWith("Request") ? ` · ${s.receipt}` : ""}` : s.state === "REJECTED" ? "Refused by ITMS" : "Waiting to send"}</span>;
}
export const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString(undefined, { dateStyle: "medium", timeStyle: "short" }) : "");

/** undefined = loading, null = not on this computer. */
export function useInspection() {
  const [i, setI] = useState<Inspection | null | undefined>(undefined);
  const id = useRef("");
  useEffect(() => {
    id.current = new URLSearchParams(location.search).get("id") ?? "";
    const load = () => void getInspection(id.current).then((x) => setI(x ?? null)).catch(() => setI(null));
    load();
    return onChange(load);
  }, []);
  const change = useCallback((fn: (i: Inspection) => Inspection) => updateInspection(id.current, fn).catch((e: unknown) => { alert(`This change could not be saved: ${e instanceof Error ? e.message : "unknown error"}. Free some space on this computer.`); throw e; }), []);
  return [i, change] as const;
}
export type Change = ReturnType<typeof useInspection>[1];

/** Types smoothly and saves shortly after the last key, when leaving the field and when the page is hidden. */
export function TextField({ label, value, onSave, multiline, ...rest }: { label: ReactNode; value: string; onSave: (v: string) => void; multiline?: boolean; placeholder?: string; inputMode?: "numeric" | "decimal"; maxLength?: number; list?: string }) {
  const [text, setText] = useState(value);
  const pending = useRef<{ timer: ReturnType<typeof setTimeout>; value: string } | null>(null), save = useRef(onSave);
  save.current = onSave;
  const flush = useCallback(() => { if (pending.current) { clearTimeout(pending.current.timer); const v = pending.current.value; pending.current = null; save.current(v); } }, []);
  useEffect(() => { if (!pending.current) setText(value); }, [value]);
  useEffect(() => { const hide = () => { if (document.visibilityState === "hidden") flush(); }; document.addEventListener("visibilitychange", hide); return () => { document.removeEventListener("visibilitychange", hide); flush(); }; }, [flush]);
  const props = { maxLength: 2000, ...rest, value: text, onBlur: flush, onChange: (e: { target: { value: string } }) => { const v = e.target.value; setText(v); if (pending.current) clearTimeout(pending.current.timer); pending.current = { value: v, timer: setTimeout(flush, 400) }; } };
  return <label>{label}{multiline ? <textarea rows={3} {...props} /> : <input {...props} />}</label>;
}

export function Choice<T extends string>({ label, value, options, onPick }: { label: string; value: T | ""; options: readonly { value: T; label: string }[]; onPick: (v: T | "") => void }) {
  return (
    <div className="choice" role="group" aria-label={label}><span>{label}</span>
      <div>{options.map((o) => <button type="button" key={o.value} aria-pressed={value === o.value} onClick={() => onPick(value === o.value ? "" : o.value)}>{o.label}</button>)}</div>
    </div>
  );
}

export function PhotoImage({ id, alt }: { id: string; alt: string }) {
  const [url, setUrl] = useState("");
  useEffect(() => {
    let made = "", gone = false;
    void getPhoto(id).then((p) => { if (p && !gone) { made = URL.createObjectURL(new Blob([p.data], { type: p.type })); setUrl(made); } });
    return () => { gone = true; if (made) URL.revokeObjectURL(made); };
  }, [id]);
  return url ? <img src={url} alt={alt} /> : <span className="muted small">Loading photo…</span>;
}
