"use client";
import { useEffect, useState } from "react";
import { checklistOf, latestSubmission, overallOf, primaryFields, sendProblems, type Inspection } from "@/lib/core/inspection";
import { queueSubmission, sync } from "@/lib/client/sync";
import { useApp } from "./AppFrame";
import { Icon } from "./icons";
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
  const [to, setTo] = useState<{ ready?: boolean; label?: string; message?: string } | null>(null), check = () => { setTo(null); void fetch("/api/itms/status").then((r) => r.json()).then(setTo).catch(() => setTo({ message: "Not confirmed: no connection." })); };
  useEffect(check, []);
  const p = primaryFields(i), env = to?.label?.match(/\((.+)\)$/)?.[1], site = to?.label?.replace(/ \(.+\)$/, "") ?? "Not set up yet";
  return (
    <div className="page">
      <div className="row"><span className="disc sq"><Icon n="send" size={20} /></span><div className="grow"><h1 style={{ fontSize: 20 }}>Send to ITMS</h1><p className="muted">To <b className="bold">{to ? site : "checking…"}</b> {env && <span className="chip warn round">{env}</span>}</p></div><SubmissionChip s={last} /></div>
      <div className="grid" style={{ alignItems: "start" }}>
        <section className="card"><h2>Computer</h2><dl className="pairs"><dt>Serial number</dt><dd>{p.serial_number || "Not available"}</dd><dt>Brand</dt><dd>{p.brand}</dd><dt>Model</dt><dd>{p.model}</dd><dt>Processor</dt><dd>{p.cpu}</dd><dt>RAM</dt><dd>{p.ram}</dd><dt>Storage</dt><dd>{p.storage}</dd><dt>Battery health</dt><dd>{p.battery_health}</dd></dl></section>
        <section className="card"><h2>Destination</h2><dl className="pairs"><dt>ITMS website</dt><dd>{to ? site : "Checking…"}</dd><dt>Environment</dt><dd>{env ?? "Not known"}</dd><dt>Connection</dt><dd className={to?.ready ? "t-good" : ""}>{!to ? "Checking…" : to.ready ? "Ready to send" : to.message}</dd><dt>Tester</dt><dd>{i.inspector.name}</dd></dl></section>
      </div>
      <section className="card"><div className="row"><h2 className="grow">Test result</h2><Status value={overallOf(i)} /></div>
        <p>{count((s) => s === "PASS")} passed · {count((s) => s === "WARNING")} with a warning · {count((s) => s === "FAIL")} failed · {count((s) => !["PASS", "WARNING", "FAIL"].includes(s))} without a verdict</p>
        {findings.length > 0 && <ul className="plain">{findings.map((t) => <li key={t.id}><Status value={i.results[t.id]!.status} /> <b className="bold">{t.name}</b> <span className="muted">{[i.results[t.id]!.detail, i.results[t.id]!.remarks].filter(Boolean).join(" ")}</span></li>)}</ul>}
        {missing.length > 0 && <p className="note warn">Required tests without a result: {missing.map((t, n) => <span key={t.id}>{n > 0 && ", "}<a href={`#tests/${encodeURIComponent(t.id)}`}>{t.name}</a></span>)}.</p>}
        <Choice label="Sales channel" value={i.salesChannel} options={[{ value: "FC", label: "FC" }, { value: "SHP", label: "SHP" }]} onPick={(v) => void change((x) => ({ ...x, salesChannel: v }))} />
        <TextField multiline label="Remarks for ITMS" value={i.remarks} onSave={(v) => void change((x) => ({ ...x, remarks: v }))} />
      </section>
      {last ? <p className={`note ${last.state === "RECEIVED" ? "good" : last.state === "REJECTED" ? "bad" : ""}`} role="status">{last.message}{last.state === "RECEIVED" && last.traceability === "VERIFIED" && " The evidence record was verified."}{last.state === "PENDING" && last.nextAttemptAt && ` Next attempt: ${when(last.nextAttemptAt)}.`}</p>
        : <section className="card"><h2>Not sent yet</h2><p className="muted">The specifications, test results and condition are sent. ITMS adds them to its Registration Queue.</p></section>}
      {problems.length > 0 && <ul className="note bad">{problems.map((x) => <li key={x}>{x}</li>)}</ul>}
      {error && <p className="note bad" role="alert">{error}</p>}
      <div className="row"><button className="link" onClick={check}>Check the connection again</button><span className="grow" /><a className="btn big" href={`/report?id=${i.id}`}><Icon n="report" /> Open report</a>
        {signedOut ? <button className="btn primary big" onClick={askSignIn}>Sign in to send</button>
          : <button className="btn primary big" disabled={busy || problems.length > 0} onClick={send}><Icon n="send" /> {busy ? "Sending…" : last?.state === "PENDING" ? (last.category === "DESTINATION_CHANGED" ? "Send as a new request" : "Try again now") : sent ? "Send an update" : online ? "Send to ITMS" : "Save and send when online"}</button>}</div>
      {i.submissions.length > 0 && <details><summary>Submission history</summary><ul className="small muted">{i.submissions.map((s) => <li key={s.requestId}>{when(s.createdAt)}: {statusLabel(s.state)}{s.receipt && `, ${s.receipt}`}, {s.attempts} attempt(s). {s.message}<br /><code>{s.requestId}</code></li>)}</ul></details>}
    </div>
  );
}
