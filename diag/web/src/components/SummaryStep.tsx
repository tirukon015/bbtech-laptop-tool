"use client";
import { useState } from "react";
import { checklistOf, latestSubmission, overallOf, sendProblems, type Inspection } from "@/lib/core/inspection";
import { queueSubmission, sync } from "@/lib/client/sync";
import { useApp } from "./AppFrame";
import { Choice, Status, statusLabel, SubmissionChip, TextField, when, type Change } from "./ui";

export function SummaryStep({ i, change }: { i: Inspection; change: Change }) {
  const { online, signedOut, askSignIn } = useApp();
  const [busy, setBusy] = useState(false), [error, setError] = useState("");
  const items = checklistOf(i).filter((t) => t.applicable), count = (f: (s: string) => boolean) => items.filter((t) => f(i.results[t.id]?.status ?? "NOT TESTED")).length;
  const missing = items.filter((t) => t.required && (i.results[t.id]?.status ?? "NOT TESTED") === "NOT TESTED"), findings = items.filter((t) => ["FAIL", "WARNING", "MANUAL VERIFICATION REQUIRED"].includes(i.results[t.id]?.status ?? ""));
  const problems = sendProblems(i), last = latestSubmission(i), sent = i.submissions.some((s) => s.state === "RECEIVED");
  async function send() {
    if (last?.state === "RECEIVED" && !confirm("ITMS already has this inspection. Send the current version as an update?")) return;
    if (last?.state !== "PENDING" && missing.length && !confirm(`${missing.length} required test(s) have no result: ${missing.map((t) => t.name).join(", ")}.\n\nThe inspection is sent as Incomplete. Continue?`)) return;
    setBusy(true); setError("");
    try { await queueSubmission(i.id); if ((await sync(i.id)) === "signed-out") askSignIn(); }
    catch (e) { setError(e instanceof Error ? e.message : "The inspection could not be prepared."); }
    finally { setBusy(false); }
  }
  return (
    <>
      <section className="card"><div className="row"><h2 className="grow">Result</h2><Status value={overallOf(i)} /></div>
        <p>{count((s) => s === "PASS")} passed · {count((s) => s === "WARNING")} with a warning · {count((s) => s === "FAIL")} failed · {count((s) => !["PASS", "WARNING", "FAIL"].includes(s))} without a verdict</p>
        {findings.length > 0 && <ul className="plain">{findings.map((t) => <li key={t.id}><Status value={i.results[t.id]!.status} /> <b>{t.name}</b> <span className="muted">{[i.results[t.id]!.detail, i.results[t.id]!.remarks].filter(Boolean).join(" ")}</span></li>)}</ul>}
        {missing.length > 0 && <p className="note warn">Required tests without a result: {missing.map((t, n) => <span key={t.id}>{n > 0 && ", "}<a href={`#tests/${encodeURIComponent(t.id)}`}>{t.name}</a></span>)}.</p>}
        <Choice label="Sales channel" value={i.salesChannel} options={[{ value: "FC", label: "FC" }, { value: "SHP", label: "SHP" }]} onPick={(v) => void change((x) => ({ ...x, salesChannel: v }))} />
        <TextField multiline label="Remarks for ITMS" value={i.remarks} onSave={(v) => void change((x) => ({ ...x, remarks: v }))} />
      </section>
      <section className="card"><div className="row"><h2 className="grow">ITMS</h2><SubmissionChip s={last} /></div>
        {last && <p className={`note ${last.state === "RECEIVED" ? "good" : last.state === "REJECTED" ? "bad" : ""}`} role="status">{last.message}{last.state === "RECEIVED" && last.traceability === "VERIFIED" && " The evidence record was verified."}{last.state === "PENDING" && last.nextAttemptAt && ` Next attempt: ${when(last.nextAttemptAt)}.`}</p>}
        {problems.length > 0 && <ul className="note bad">{problems.map((p) => <li key={p}>{p}</li>)}</ul>}
        {error && <p className="note bad" role="alert">{error}</p>}
        <div className="row">
          {signedOut ? <button className="btn primary" onClick={askSignIn}>Sign in to send</button>
            : <button className="btn primary" disabled={busy || problems.length > 0} onClick={send}>{busy ? "Sending…" : last?.state === "PENDING" ? (last.category === "DESTINATION_CHANGED" ? "Send as a new request" : "Try again now") : sent ? "Send an update" : online ? "Send to ITMS" : "Save and send when online"}</button>}
          <a className="btn" href={`/report?id=${i.id}`}>Open report</a>
        </div>
        {i.submissions.length > 0 && <details><summary>Submission history</summary><ul className="small muted">{i.submissions.map((s) => <li key={s.requestId}>{when(s.createdAt)}: {statusLabel(s.state)}{s.receipt && `, ${s.receipt}`}, {s.attempts} attempt(s). {s.message}<br /><code>{s.requestId}</code></li>)}</ul></details>}
      </section>
    </>
  );
}
