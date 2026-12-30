"use client";
import { useCallback, useEffect, useState } from "react";
import { checklistOf, type Inspection } from "@/lib/core/inspection";
import { blockedReason, suggestionFor, type ChecklistItem, type TestResult, type TestStatus } from "@/lib/core/tests";
import { useApp } from "./AppFrame";
import { Status, statusLabel, when, type Change } from "./ui";
import { Tool, type Evidence } from "./tools/Tool";

const CHOICES: TestStatus[] = ["PASS", "WARNING", "FAIL", "NOT AVAILABLE", "MANUAL VERIFICATION REQUIRED"];
const readId = () => { const [step, id] = location.hash.slice(1).split("/"); return step === "tests" && id ? decodeURIComponent(id) : ""; };
export const withResult = (i: Inspection, r: TestResult): Inspection => ({ ...i, results: { ...i.results, [r.testId]: r }, history: [...i.history, r] });

export function TestsStep({ i, change }: { i: Inspection; change: Change }) {
  const { session } = useApp();
  const [open, setOpen] = useState("");
  useEffect(() => { const f = () => setOpen(readId()); f(); addEventListener("hashchange", f); return () => removeEventListener("hashchange", f); }, []);
  const all = checklistOf(i), items = all.filter((t) => t.applicable), none = all.filter((t) => !t.applicable);
  const current = items.find((t) => t.id === open);
  if (current) return <TestPanel key={current.id} t={current} i={i} change={change} next={items[items.indexOf(current) + 1]} />;

  // Only results the agent really measured can be taken over together; everything else needs a person.
  const measured = items.flatMap((t) => { const s = suggestionFor(t.id, i.report); return s && !i.results[t.id] && ["PASS", "WARNING", "FAIL"].includes(s.status) && !blockedReason(t.id, s.status, i.report) ? [{ t, s }] : []; });
  async function takeAll() {
    await change((x) => measured.reduce((y, { t, s }) => y.results[t.id] ? y : withResult(y, { attemptId: crypto.randomUUID(), testId: t.id, status: s.status, method: "agent", startedAt: s.startedAt ?? null, completedAt: new Date().toISOString(), measurements: s.measurements, detail: s.detail, remarks: "", inspector: session.name, inspectorId: session.id }), x));
  }
  return (
    <>
      {measured.length > 0 && <section className="card accent"><h2>{measured.length} result(s) measured by the agent</h2><ul className="plain">{measured.map(({ t, s }) => <li key={t.id}><Status value={s.status} /> <b>{t.name}</b> <span className="muted">{s.detail}</span></li>)}</ul><button className="btn primary" onClick={takeAll}>Record measured results</button></section>}
      {[...new Set(items.map((t) => t.category))].map((c) => (
        <section key={c}><h2 className="group">{c}</h2><ul className="list">{items.filter((t) => t.category === c).map((t) => { const r = i.results[t.id]; return (
          <li key={t.id}><a href={`#tests/${encodeURIComponent(t.id)}`}><b>{t.name}{t.external ? " (connected device)" : ""}</b><span className="muted small">{r?.detail || (t.required ? "Required" : "Optional")}{r?.remarks ? ` · ${r.remarks}` : ""}</span></a><Status value={r?.status ?? "NOT TESTED"} /></li>); })}</ul></section>
      ))}
      {none.length > 0 && <section><h2 className="group">Not applicable to this device</h2><ul className="list">{none.map((t) => <li key={t.id}><span className="grow"><b>{t.name}</b><span className="muted small">{t.naReason}</span></span><Status value="NOT APPLICABLE" /></li>)}</ul></section>}
    </>
  );
}

function TestPanel({ t, i, change, next }: { t: ChecklistItem; i: Inspection; change: Change; next?: ChecklistItem }) {
  const { session } = useApp();
  const last = i.results[t.id], suggestion = suggestionFor(t.id, i.report);
  const [evidence, setEvidence] = useState<Evidence | null>(null), [remarks, setRemarks] = useState(""), [error, setError] = useState(""), [started] = useState(() => new Date().toISOString());
  const onEvidence = useCallback((e: Evidence) => { setEvidence(e); setError(""); }, []);
  const interactive = t.tool !== "result", attempts = i.history.filter((h) => h.testId === t.id);

  async function record(status: TestStatus) {
    const blocked = blockedReason(t.id, status, i.report) ?? (status === "PASS" && interactive && !evidence?.ready ? evidence?.missing ?? "Run the test above first. A pass needs a performed test." : null);
    if (blocked) return setError(blocked);
    if ((status === "FAIL" || status === "WARNING") && !remarks.trim() && !(suggestion?.status === status && suggestion.detail)) return setError("Write in the remarks what is wrong.");
    const measured = !interactive && suggestion && Object.keys(suggestion.measurements).length > 0 && suggestion.status === status;
    await change((x) => withResult(x, {
      attemptId: crypto.randomUUID(), testId: t.id, status, method: interactive && evidence ? "interactive" : measured ? "agent" : "manual", startedAt: measured ? suggestion.startedAt ?? null : started, completedAt: new Date().toISOString(),
      measurements: interactive ? evidence?.measurements ?? {} : suggestion?.measurements ?? {}, detail: interactive ? evidence?.detail ?? "" : suggestion?.detail ?? "", remarks: remarks.trim(), inspector: session.name, inspectorId: session.id,
    }));
    // Only when this test is still open: an inspector who has already gone elsewhere must not be moved.
    if (readId() === t.id) location.hash = next ? `tests/${encodeURIComponent(next.id)}` : "tests";
  }
  return (
    <section className="card">
      <a className="back" href="#tests">‹ All tests</a>
      <div className="row"><div className="grow"><h2>{t.name}</h2><p className="muted">{t.help}</p></div><Status value={last?.status ?? "NOT TESTED"} /></div>
      {interactive && <Tool tool={t.tool} testId={t.id} report={i.report} onEvidence={onEvidence} />}
      {!interactive && suggestion && <p className="note"><b>Measured: {statusLabel(suggestion.status)}.</b> {suggestion.detail}</p>}
      {!interactive && !suggestion && <p className="note">Nothing was measured for this test. Check it yourself and record what you find.</p>}
      <label>Remarks<textarea rows={2} maxLength={1000} value={remarks} onChange={(e) => setRemarks(e.target.value)} placeholder="What did you see? Needed for a warning or a failure." /></label>
      {error && <p className="note bad" role="alert">{error}</p>}
      <div className="results" role="group" aria-label={`Result of ${t.name}`}>{CHOICES.map((s) => <button key={s} className={`btn r-${s === "PASS" ? "good" : s === "FAIL" ? "bad" : s === "WARNING" ? "warn" : "plain"}`} onClick={() => void record(s)}>{statusLabel(s)}</button>)}</div>
      {next && <a className="small" href={`#tests/${encodeURIComponent(next.id)}`}>Skip to {next.name}</a>}
      {attempts.length > 0 && <details><summary>{attempts.length} recorded attempt(s)</summary><ul className="small muted">{attempts.map((a) => <li key={a.attemptId}>{when(a.completedAt)}: {statusLabel(a.status)} by {a.inspector}. {a.detail} {a.remarks}</li>)}</ul></details>}
    </section>
  );
}
