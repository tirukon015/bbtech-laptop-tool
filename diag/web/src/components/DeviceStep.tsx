"use client";
import { useEffect, useState } from "react";
import { applyReport } from "@/lib/core/apply-report";
import { capabilitiesOf, type DeviceKind } from "@/lib/core/capabilities";
import { UNKNOWN, driveLabel, formatRam } from "@/lib/core/format";
import { batteryPercent, driveVerdict } from "@/lib/core/health";
import { detectedFields, type Inspection, type PrimaryFields } from "@/lib/core/inspection";
import { browserName, launchUrl, newPairing, parseReport, ReportError, type ScanMode } from "@/lib/core/pairing";
import { emptyReport } from "@/lib/core/report";
import { savePairing } from "@/lib/client/db";
import { TextField, when, type Change } from "./ui";

const FIELDS: [keyof PrimaryFields, string][] = [["brand", "Brand"], ["model", "Model"], ["serial_number", "Serial number"], ["model_number", "Model identifier"], ["cpu", "Processor"], ["generation", "Generation"], ["ram", "Memory"], ["storage", "Storage"]];
const KINDS: DeviceKind[] = ["MacBook Air", "MacBook Pro", "MacBook", "iMac", "iMac Pro", "Mac mini", "Mac Studio", "Mac Pro", "Laptop", "Desktop", "All-in-One"];

export function DeviceStep({ i, change }: { i: Inspection; change: Change }) {
  const [message, setMessage] = useState(""), [waiting, setWaiting] = useState(false), [agentUrl, setAgentUrl] = useState("");
  const isMac = typeof navigator !== "undefined" && /Macintosh/.test(navigator.userAgent), read = i.reportSource !== "manual";
  useEffect(() => { void fetch("/api/health").then((r) => r.json()).then((h: { agent_url?: string }) => setAgentUrl(h.agent_url ?? "")).catch(() => {}); }, []);
  useEffect(() => setWaiting(false), [i.report.collected_at]);

  async function scan(mode: ScanMode) {
    const p = newPairing(i.id, mode);
    try { await savePairing(p); } catch { return setMessage("This browser cannot save data. Use a normal (not private) window."); }
    setMessage(""); setWaiting(true);
    location.href = launchUrl(p, location.origin, browserName(navigator.userAgent));
  }
  async function importFile(file: File | undefined) {
    if (!file) return;
    try {
      if (file.size > 1_000_000) throw new ReportError("This file is too large to be a device report.");
      const report = parseReport(await file.text()), r = applyReport(i, report, "file");
      if (!r.ok) return setMessage(r.reason);
      await change((x) => { const y = applyReport(x, report, "file"); return y.ok ? y.inspection : x; });
      setMessage("");
    } catch (e) { setMessage(e instanceof ReportError ? e.message : "The file could not be read."); }
  }
  const d = detectedFields(i.report), r = i.report, caps = capabilitiesOf(r), pct = batteryPercent(r);
  const facts: [string, string][] = !read ? [] : [
    ["Product", r.system.marketing_name ?? r.system.model_name ?? "Not available"], ["Operating system", [r.system.os_name, r.system.os_version, r.system.os_build && `(${r.system.os_build})`].filter(Boolean).join(" ") || "Not available"],
    ["Processor", [r.cpu.name, r.cpu.cores && `${r.cpu.cores} cores`].filter(Boolean).join(", ") || "Not available"],
    ["Memory", [formatRam(r.memory.total_bytes), r.memory.type, r.memory.upgradeable === false && "not upgradeable"].filter(Boolean).join(", ")],
    ...r.storage.map((s): [string, string] => { const v = driveVerdict(s); return [s.is_external ? "External drive" : "Internal drive", `${s.model ?? "Drive"}, ${driveLabel(s.model, s.capacity_bytes)}. ${v.status}: ${v.reason}`]; }),
    ["Battery", caps.battery === "no" ? "Not applicable: this device has no battery" : !r.battery?.present ? "Not found" : [pct == null ? "Health not available" : `${Math.floor(pct)}% health`, r.battery.cycle_count != null && `${r.battery.cycle_count} cycles`, r.battery.condition].filter(Boolean).join(", ")],
    ["Graphics", r.gpus.map((g) => g.name).filter(Boolean).join(", ") || "Not available"],
    ["Displays", r.displays.map((x) => `${x.name ?? "Display"}${x.width_px ? ` ${x.width_px} × ${x.height_px}` : ""}`).join(", ") || "Not available"],
    ["Activation Lock", r.security.activation_lock == null ? "Not available" : r.security.activation_lock ? "ON: the previous owner must sign out of iCloud" : "Off"],
    ["FileVault", r.security.filevault == null ? "Not available" : r.security.filevault ? "On" : "Off"],
  ];
  return (
    <>
      <section className="card">
        <div className="row"><div className="grow"><h2>{read ? "Device read" : "Read this computer"}</h2><p className="muted">{read ? `${when(r.collected_at)} · agent ${r.agent.version}${i.reportSource === "file" ? " · from a file" : ""}` : "The BBTECH DIAG agent reads the hardware and runs short checks. It changes nothing on the computer."}</p></div></div>
        {r.security.activation_lock && <p className="note bad" role="alert">Activation Lock is on. This Mac cannot be sold until the previous owner removes it from their Apple Account.</p>}
        {r.system.virtual_machine && <p className="note warn">This report comes from a virtual machine, not from a real computer.</p>}
        {!isMac && <p className="note">The agent is available for Mac. On this computer, enter the device by hand or import a report file; all tests in the browser work.</p>}
        <div className="row">
          <button className={`btn ${read ? "" : "primary"}`} onClick={() => scan("diagnose")} disabled={!isMac}>{read ? "Read again with checks" : "Read and check this Mac"}</button>
          {isMac && <button className="btn" onClick={() => scan("identify")}>Read hardware only</button>}
          <label className="btn">Import report file<input type="file" accept=".json,application/json" className="hidden" onChange={(e) => { void importFile(e.target.files?.[0]); e.target.value = ""; }} /></label>
        </div>
        {waiting && <p className="note" role="status">Waiting for the agent. Allow Safari to open “BBTECH DIAG”; the report then opens by itself. If Safari says it cannot open the page or the address is invalid, the agent is not installed on this Mac yet: {agentUrl ? "follow the steps below" : "your administrator has the installer"}, then try again.</p>}
        {message && <p className="note bad" role="alert">{message}</p>}
        {!read && isMac && agentUrl && <details open={waiting || undefined}><summary>First time on this Mac? Install the agent</summary><ol>
          <li><a className="btn" href={agentUrl} download>Download the agent</a></li>
          <li>Open the downloaded file and move <b>BBTECH DIAG</b> to <b>Applications</b>.</li>
          <li>Open <b>BBTECH DIAG</b> once. If macOS blocks it, go to System Settings, Privacy &amp; Security, and choose <b>Open Anyway</b>.</li>
          <li>Come back here and press <b>Read and check this Mac</b>.</li></ol></details>}
      </section>
      {!read && (
        <section className="card"><h2>Or enter it by hand</h2><p className="muted">The type decides which tests apply.</p>
          <label>Type of computer<select value={caps.kind === "Unknown" ? "" : caps.kind} onChange={(e) => {
            const kind = e.target.value as DeviceKind | "", pc = ["Laptop", "Desktop", "All-in-One"].includes(kind);
            void change((x) => { const base = emptyReport(pc ? "windows" : "macos"); return { ...x, report: { ...base, collected_at: x.report.collected_at, system: { ...base.system, manufacturer: kind && !pc ? "Apple" : null, model_name: kind && !pc ? kind : null, chassis: kind === "Laptop" ? "laptop" : kind === "Desktop" ? "desktop" : kind === "All-in-One" ? "all_in_one" : "unknown" } } }; });
          }}><option value="">Choose…</option>{KINDS.map((k) => <option key={k}>{k}</option>)}</select></label>
        </section>
      )}
      {facts.length > 0 && <section className="card"><h2>What the computer reports</h2><dl className="facts">{facts.map(([k, v], n) => <div key={n}><dt>{k}</dt><dd>{v}</dd></div>)}</dl>
        {r.issues.length > 0 && <details><summary>{r.issues.length} value(s) could not be read</summary><ul className="small muted">{r.issues.map((x, n) => <li key={n}>{x.field}: {x.reason}</li>)}</ul></details>}</section>}
      <section className="card"><h2>Values for ITMS</h2><p className="muted">Correct a value only when the computer reports it wrongly. Corrections are marked as entered by you.</p>
        <div className="grid">{FIELDS.map(([k, label]) => {
          const found = d[k] === UNKNOWN ? "" : d[k];
          return <TextField key={k} label={<>{label}{i.corrections[k]?.trim() && read ? <em> corrected</em> : null}</>} maxLength={200} value={i.corrections[k] ?? found} placeholder="Not available"
            onSave={(v) => void change((x) => { const c = { ...x.corrections }; if (!v.trim() || v.trim() === found) delete c[k]; else c[k] = v.trim(); return { ...x, corrections: c }; })} />;
        })}</div>
      </section>
    </>
  );
}
