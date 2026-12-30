"use client";
import { useCallback, useState } from "react";
import { checklistOf, latestSubmission, overallOf, type Inspection } from "@/lib/core/inspection";
import { blockedReason, suggestionFor, type ChecklistItem, type TestResult, type TestStatus } from "@/lib/core/tests";
import { useApp } from "./AppFrame";
import { Icon, TestIcon } from "./icons";
import { Status, statusLabel, SubmissionChip, when, type Change } from "./ui";
import { Tool, type Evidence } from "./tools/Tool";

/** The line under each tile's title, in the Laptop Tool's words where it has the test. */
const SHORT: Record<string, string> = { Keyboard: "Press every key once", Touchpad: "Movement, clicks and scrolling", Display: "Dead pixels, lines and backlight", ScreenColour: "Colour, evenness and banding", Battery: "Measured health, wear and cycles", Storage: "Health and wear of the system drive", Mouse: "A connected mouse", Speaker: "Left and right sound", Headphone: "Sound through the headphone output", Microphone: "Record and listen", Camera: "Picture and focus", Ram: "Writes and verifies free memory", WiFi: "Connection and speed", Bluetooth: "Pair and use a device", Usb: "Every port with a device", PhysicalInspection: "Case, hinges and screws", "Custom:Charging": "Charger and charging", "Custom:Power and startup": "Starts, sleeps and wakes", "Custom:Processor load": "Every core under load", "Custom:Thermal and stability": "Heat and speed under load", "Custom:Storage speed": "Writes and reads a file", "Custom:External display": "Picture on a connected monitor" };
const readId = () => { const [step, id] = location.hash.slice(1).split("/"); return step === "tests" && id ? decodeURIComponent(id) : ""; };
export const withResult = (i: Inspection, r: TestResult): Inspection => ({ ...i, results: { ...i.results, [r.testId]: r }, history: [...i.history, r] });

export function TestsStep({ i, change, open }: { i: Inspection; change: Change; open: string }) {
  const { session } = useApp();
  const [allTests, setAllTests] = useState(false), [history, setHistory] = useState(false);
  const all = checklistOf(i), items = all.filter((t) => t.applicable), none = all.filter((t) => !t.applicable);
  const current = items.find((t) => t.id === open);
  if (current) return <TestPanel key={current.id} t={current} i={i} change={change} next={items[items.indexOf(current) + 1]} />;

  // Only results the agent really measured can be taken over together; everything else needs a person.
  const measured = items.flatMap((t) => { const s = suggestionFor(t.id, i.report); return s && !i.results[t.id] && ["PASS", "WARNING", "FAIL"].includes(s.status) && !blockedReason(t.id, s.status, i.report) ? [{ t, s }] : []; });
  async function takeAll() {
    await change((x) => measured.reduce((y, { t, s }) => y.results[t.id] ? y : withResult(y, { attemptId: crypto.randomUUID(), testId: t.id, status: s.status, method: "agent", startedAt: s.startedAt ?? null, completedAt: new Date().toISOString(), measurements: s.measurements, detail: s.detail, remarks: "", inspector: session.name, inspectorId: session.id }), x));
  }
  const required = items.filter((t) => t.required), extra = items.filter((t) => !t.required), done = (l: ChecklistItem[]) => l.filter((t) => i.results[t.id] && i.results[t.id]!.status !== "NOT TESTED").length;
  const tile = (t: ChecklistItem) => { const r = i.results[t.id], tested = !!r && r.status !== "NOT TESTED"; return (
    <a key={t.id} className="tile test" href={`#tests/${encodeURIComponent(t.id)}`} aria-label={`${tested ? "Test again" : "Start"}: ${t.name}, ${statusLabel(r?.status ?? "NOT TESTED")}`}><TestIcon id={t.id} /><b>{t.name}</b><span className="d">{SHORT[t.id] ?? t.help}</span>
      {tested && <span className="l" title={[r.detail, r.remarks].filter(Boolean).join(" · ")}>{[r.inspector, r.detail, r.remarks].filter(Boolean).join("  ·  ")}</span>}
      <span className="f"><Status value={r?.status ?? "NOT TESTED"} /><span className="go">{tested ? "Test again" : "Start"}</span></span></a>); };
  const wide = (href: string, icon: "camera" | "wrench" | "send", title: string, text: string) => <a className="tile wide-tile" href={href}><span className="disc s"><Icon n={icon} size={20} /></span><span className="grow"><b>{title}</b><span>{text}</span></span><Icon n="right" size={16} /></a>;
  return (
    <div className="page wide-page">
      <section className="card"><div className="row"><h2>Inspection</h2><Status value={overallOf(i)} /><SubmissionChip s={latestSubmission(i)} /><span className="muted">Started {when(i.createdAt)}</span><span className="grow" /><span className="chip accent"><Icon n="person" size={12} /> Tester: {session.name}</span></div></section>
      {measured.length > 0 && <section className="card accent"><h2>{measured.length} result(s) measured by the agent</h2><ul className="plain">{measured.map(({ t, s }) => <li key={t.id}><Status value={s.status} /> <b className="bold">{t.name}</b> <span className="muted">{s.detail}</span></li>)}</ul><div><button className="btn primary" onClick={takeAll}>Record measured results</button></div></section>}
      <div className="row"><div className="grow"><h2>Hardware tests</h2><p className="muted small">{done(required)} of {required.length} done</p></div><a className="btn primary" href="#summary"><Icon n="send" /> Finish and send</a></div>
      <div className="row"><span className="seg"><button className={`btn ${allTests ? "" : "on"}`} aria-pressed={!allTests} onClick={() => setAllTests(false)}>Required</button><button className={`btn ${allTests ? "on" : ""}`} aria-pressed={allTests} onClick={() => setAllTests(true)}>All tests</button></span>
        <button className="btn" aria-expanded={history} onClick={() => setHistory(!history)}><Icon n="history" /> View Test History</button></div>
      {history && <section className="card"><h2>Test history</h2>{i.history.length === 0 ? <p className="muted">No test has been recorded yet.</p> : <table><thead><tr><th>Test</th><th>Result</th><th>Tester and time</th><th>Details</th></tr></thead><tbody>{[...i.history].reverse().map((h) => <tr key={h.attemptId}><td>{all.find((t) => t.id === h.testId)?.name ?? h.testId}</td><td><Status value={h.status} /></td><td>{h.inspector}, {when(h.completedAt)}</td><td>{[h.detail, h.remarks].filter(Boolean).join(" ")}</td></tr>)}</tbody></table>}</section>}
      <div className="tests">{(allTests ? items : required).map(tile)}</div>
      {!allTests && extra.length > 0 && <details className="adv"><summary><span className="chev"><Icon n="right" size={12} /></span><h2>Advanced testing</h2><span className="muted small">Optional, {done(extra)} of {extra.length} done</span></summary><div className="tests">{extra.map(tile)}</div></details>}
      {none.length > 0 && <details className="adv" open={allTests || undefined}><summary><span className="chev"><Icon n="right" size={12} /></span><h2>Not on this computer</h2><span className="muted small">{none.map((t) => t.name).join(", ")}</span></summary><div className="tests">{none.map((t) => <div key={t.id} className="tile test na" role="listitem"><TestIcon id={t.id} /><b>{t.name}</b><span className="d">{t.naReason}</span><span className="f"><Status value="NOT APPLICABLE" /></span></div>)}</div></details>}
      {wide("#condition", "camera", "Condition and photos", `Body, defects, photos, grade and accessories.${i.grade ? ` ${i.grade}.` : ""}${i.defects.length ? ` ${i.defects.length} defect(s).` : ""}`)}
      {wide("#service", "wrench", "Repair and service", `Repair history and what still needs work.${i.service.length ? ` ${i.service.length} record(s).` : ""}`)}
      {wide("#summary", "send", "Send to ITMS", "Check the result, add remarks and send.")}
    </div>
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
    if ((status === "FAIL" || status === "WARNING") && !remarks.trim() && !(suggestion?.status === status && suggestion.detail)) return setError("Write in the note what is wrong.");
    const measured = !interactive && suggestion && Object.keys(suggestion.measurements).length > 0 && suggestion.status === status;
    await change((x) => withResult(x, {
      attemptId: crypto.randomUUID(), testId: t.id, status, method: interactive && evidence ? "interactive" : measured ? "agent" : "manual", startedAt: measured ? suggestion.startedAt ?? null : started, completedAt: new Date().toISOString(),
      measurements: interactive ? evidence?.measurements ?? {} : suggestion?.measurements ?? {}, detail: interactive ? evidence?.detail ?? "" : suggestion?.detail ?? "", remarks: remarks.trim(), inspector: session.name, inspectorId: session.id,
    }));
    // Only when this test is still open: an inspector who has already gone elsewhere must not be moved. Back to the tiles, as in the Laptop Tool.
    if (readId() === t.id) location.hash = "tests";
  }
  const btn = (status: TestStatus, cls: string, icon: "pass" | "fail" | "warn" | "ask" | "person", text: string) => <button className={`btn ${cls}`} onClick={() => void record(status)}><Icon n={icon} /> {text}</button>;
  return (
    <div className="host">
      <header><h1>{/test$/i.test(t.name) ? t.name : `${t.name} test`}</h1><p>{t.help}</p></header>
      <div className="work">
        {interactive ? <Tool tool={t.tool} testId={t.id} report={i.report} onEvidence={onEvidence} />
          : <section className="card"><h2>{t.name}</h2>{suggestion ? <><p className={`value ${suggestion.status === "PASS" ? "t-good" : suggestion.status === "FAIL" ? "t-bad" : suggestion.status === "WARNING" ? "t-warn" : "muted"}`}>{statusLabel(suggestion.status)}</p><p>{suggestion.detail}</p></> : <><p className="value muted">Not measured</p><p>Nothing was measured for this test. Check it yourself and record what you find.</p></>}</section>}
        {attempts.length > 0 && <section className="card"><h2>Earlier results</h2><ul className="plain">{[...attempts].reverse().map((a) => <li key={a.attemptId}><Status value={a.status} /> {a.inspector}, {when(a.completedAt)}. <span className="muted">{a.detail} {a.remarks}</span></li>)}</ul></section>}
      </div>
      <div className="bar">
        <div className="left">{error ? <p className="note bad" role="alert">{error}</p> : <p className="note">{interactive ? evidence?.ready ? "Done. Record the result." : evidence?.missing || "Run the test above, then record the result." : last ? `Last result: ${statusLabel(last.status)}` : "Record the result."}</p>}
          <label>Note<textarea rows={1} maxLength={1000} value={remarks} onChange={(e) => setRemarks(e.target.value)} placeholder="Needed for a warning or a failure" /></label></div>
        <div className="row" role="group" aria-label={`Result of ${t.name}`}><a className="link" href="#tests">Close</a>{next && <a className="btn" href={`#tests/${encodeURIComponent(next.id)}`}><Icon n="skip" /> Skip</a>}
          {btn("NOT AVAILABLE", "", "ask", "Could not check")}{btn("MANUAL VERIFICATION REQUIRED", "", "person", "Check later")}{btn("WARNING", "warnb", "warn", "Warning")}{btn("FAIL", "fail", "fail", "FAIL")}{btn("PASS", "pass", "pass", "PASS")}</div>
      </div>
    </div>
  );
}
