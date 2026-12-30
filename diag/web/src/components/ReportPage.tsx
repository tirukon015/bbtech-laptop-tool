"use client";
import { CONDITION_FIELDS } from "@/lib/core/condition";
import { checklistOf, latestSubmission, overallOf, primaryFields } from "@/lib/core/inspection";
import { driveVerdict } from "@/lib/core/health";
import { APP_VERSION } from "@/lib/core/version";
import { useBar } from "./AppFrame";
import { PhotoImage, Status, SubmissionChip, useInspection, when } from "./ui";

export function ReportPage() {
  const [i] = useInspection();
  useBar("Inspection report", i ? `/inspection?id=${i.id}#summary` : "/");
  if (i === undefined) return <p className="center muted" role="status">Loading…</p>;
  if (i === null) return <div className="page narrow"><h1>Inspection not found</h1><a className="btn primary" href="/">Back to inspections</a></div>;
  const p = primaryFields(i), r = i.report, items = checklistOf(i);
  function download() {
    const { submissions, ...rest } = i!;
    const url = URL.createObjectURL(new Blob([JSON.stringify({ ...rest, submissions: submissions.map(({ payload: _, ...s }) => s) }, null, 2)], { type: "application/json" })), a = document.createElement("a");
    a.href = url; a.download = `bbtech-diag-${(p.serial_number || i!.id).replace(/[^A-Za-z0-9-]/g, "")}.json`; a.click(); setTimeout(() => URL.revokeObjectURL(url), 5000);
  }
  const facts: [string, string][] = [["Brand", p.brand], ["Model", r.system.marketing_name ?? p.model], ["Model identifier", p.model_number], ["Serial number", p.serial_number], ["Processor", [p.cpu, p.generation !== p.cpu && p.generation].filter(Boolean).join(" ")], ["Memory", p.ram], ["Storage", p.storage], ["Battery health", p.battery_health], ["System", [r.system.os_name, r.system.os_version].filter(Boolean).join(" ")], ...r.storage.filter((d) => !d.is_external).map((d): [string, string] => ["Drive health", `${driveVerdict(d).status}. ${driveVerdict(d).reason}`])];
  return (
    <div className="page report">
      <div className="row no-print"><span className="grow" /><button className="btn" onClick={download}>Download data</button><button className="btn primary" onClick={() => print()}>Print or save as PDF</button></div>
      <div className="row head"><img src="/logo-tile.png" alt="BBTECH" width={56} height={56} /><div className="grow"><h1>Inspection report</h1><p className="muted">{i.inspector.name} · {when(i.createdAt)}</p></div><Status value={overallOf(i)} /></div>
      <h2>Device</h2><dl className="facts">{facts.map(([k, v], n) => <div key={n}><dt>{k}</dt><dd>{v || "Not available"}</dd></div>)}</dl>
      <h2>Tests</h2><table><thead><tr><th>Test</th><th>Result</th><th>Details</th></tr></thead><tbody>{items.map((t) => { const x = i.results[t.id]; return <tr key={t.id}><td>{t.name}</td><td><Status value={!t.applicable ? "NOT APPLICABLE" : x?.status ?? "NOT TESTED"} /></td><td>{t.applicable ? [x?.detail, x?.remarks].filter(Boolean).join(" ") : t.naReason}</td></tr>; })}</tbody></table>
      <h2>Condition{i.grade && `: ${i.grade}`}</h2><dl className="facts">{CONDITION_FIELDS.map((f) => <div key={f.key}><dt>{f.label}</dt><dd>{i.condition[f.key] || "Not recorded"}</dd></div>)}</dl>
      {i.defects.length > 0 && <><h2>Defects</h2><ul>{i.defects.map((d) => <li key={d.id}><b>{d.type}</b>{d.location && `, ${d.location}`} ({d.severity.toLowerCase()}). {d.description}</li>)}</ul></>}
      {i.service.length > 0 && <><h2>Repair and service</h2><ul>{i.service.map((s) => <li key={s.id}><b>{s.kind}</b>: {s.component}. {s.description}{s.evidence && ` Evidence: ${s.evidence}.`}</li>)}</ul></>}
      {i.remarks && <><h2>Remarks</h2><p className="pre">{i.remarks}</p></>}
      {i.photos.length > 0 && <><h2>Photos</h2><div className="photos">{i.photos.map((x) => { const d = i.defects.find((y) => y.id === x.defectId); return <figure key={x.id}><PhotoImage id={x.id} alt={x.name} />{d && <figcaption>{d.type}{d.location && `, ${d.location}`}</figcaption>}</figure>; })}</div></>}
      <p className="muted small">ITMS: <SubmissionChip s={latestSubmission(i)} /> · Inspection {i.id} · BBTECH DIAG {APP_VERSION}</p>
    </div>
  );
}
