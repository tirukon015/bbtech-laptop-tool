"use client";
import { useCallback, useEffect, useRef, useState, type ReactNode } from "react";
import type { Inspection, Submission } from "@/lib/core/inspection";
import type { OverallResult, TestStatus } from "@/lib/core/tests";
import { Icon, type IconName } from "./icons";
import { getInspection, getPhoto, onChange, updateInspection } from "@/lib/client/db";

const TONE: Record<string, string> = { PASS: "good", FAIL: "bad", WARNING: "warn", "MANUAL VERIFICATION REQUIRED": "warn", INCOMPLETE: "warn", RECEIVED: "good", REJECTED: "bad", PENDING: "accent" };
const LABEL: Record<string, string> = { PASS: "Pass", FAIL: "Fail", WARNING: "Warning", "NOT TESTED": "Not tested", "NOT AVAILABLE": "Could not check", "NOT APPLICABLE": "Not applicable", "MANUAL VERIFICATION REQUIRED": "Needs manual check", INCOMPLETE: "Incomplete" };
const MARK: Record<string, IconName> = { PASS: "pass", FAIL: "fail", WARNING: "warn", "NOT TESTED": "ring", "NOT AVAILABLE": "ask", "MANUAL VERIFICATION REQUIRED": "ask", INCOMPLETE: "history" };
export const statusLabel = (s: string) => LABEL[s] ?? s;
export const Status = ({ value }: { value: TestStatus | OverallResult }) => <span className={`chip ${TONE[value] ?? ""}`}>{MARK[value] && <Icon n={MARK[value]} size={12} />}{statusLabel(value)}</span>;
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

/** Copies and says so on the button for a moment, as in the Laptop Tool. */
export function useCopy() {
  const [done, setDone] = useState(false);
  const copy = async (text: string) => { try { await navigator.clipboard.writeText(text); setDone(true); setTimeout(() => setDone(false), 1500); } catch { alert("This browser did not allow copying."); } };
  return [done, copy] as const;
}
export function CopyLink({ text, children }: { text: string; children: ReactNode }) { const [done, copy] = useCopy(); return <button className="link" onClick={() => void copy(text)}>{done ? "Copied!" : children}</button>; }
export function saveFile(name: string, type: string, content: string) {
  const url = URL.createObjectURL(new Blob([content], { type })), a = document.createElement("a");
  a.href = url; a.download = name; a.click(); setTimeout(() => URL.revokeObjectURL(url), 5000);
}
