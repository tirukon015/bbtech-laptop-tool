"use client";
import { useEffect, useState, type ReactNode } from "react";
import { applyReport } from "@/lib/core/apply-report";
import { capabilitiesOf, type DeviceKind } from "@/lib/core/capabilities";
import { UNKNOWN, driveLabel, formatRam, storageInterface, storageKind } from "@/lib/core/format";
import { batteryPercent, driveVerdict } from "@/lib/core/health";
import { detectedFields, primaryFields, type Inspection, type PrimaryFields } from "@/lib/core/inspection";
import { copyText, csvText, ssdHealth } from "@/lib/core/share";
import { browserName, launchUrl, newPairing, parseReport, ReportError, type ScanMode } from "@/lib/core/pairing";
import { emptyReport } from "@/lib/core/report";
import { savePairing } from "@/lib/client/db";
import { useApp } from "./AppFrame";
import { Icon } from "./icons";
import { QrWindow } from "./QrWindow";
import { saveFile, TextField, useCopy, when, type Change } from "./ui";

const FIELDS: [keyof PrimaryFields, string][] = [["brand", "Brand"], ["model", "Model"], ["serial_number", "Serial number"], ["model_number", "Model identifier"], ["cpu", "Processor"], ["generation", "Generation"], ["ram", "Memory"], ["storage", "Storage"]];
const KINDS: DeviceKind[] = ["MacBook Air", "MacBook Pro", "MacBook", "iMac", "iMac Pro", "Mac mini", "Mac Studio", "Mac Pro", "Laptop", "Desktop", "All-in-One"];

type Row = [string, ReactNode];
/** One line per area, opened on request. A value the computer does not report is said to be not reported, never guessed. */
function Section({ title, sub, rows, children }: { title: string; sub?: string | null; rows?: Row[]; children?: ReactNode }) {
  return <details><summary><span className="chev"><Icon n="right" size={12} /></span><span>{title}</span><span>{sub}</span></summary>{rows && <dl>{rows.map(([k, v], n) => <div key={n} style={{ display: "contents" }}><dt>{k}</dt><dd>{v || "Not reported"}</dd></div>)}</dl>}{children && <div className="inner">{children}</div>}</details>;
}
const onOff = (v: boolean | null) => (v == null ? "" : v ? "On" : "Off"), names = (l: { name: string | null }[]) => l.map((x) => x.name).filter(Boolean).join(", "), mah = (n: number | null) => (n == null ? "" : `${n.toLocaleString()} mAh`);

export function DeviceStep({ i, change }: { i: Inspection; change: Change }) {
  const { session } = useApp();
  const [message, setMessage] = useState(""), [waiting, setWaiting] = useState(false), [late, setLate] = useState(false), [agentUrl, setAgentUrl] = useState(""), [qr, setQr] = useState(false), [notice, setNotice] = useState("");
  const [copied, copy] = useCopy(), [nameCopied, copyName] = useCopy();
  const isMac = typeof navigator !== "undefined" && /Macintosh/.test(navigator.userAgent), read = i.reportSource !== "manual";
  useEffect(() => { void fetch("/api/health").then((r) => r.json()).then((h: { agent_url?: string }) => setAgentUrl(h.agent_url ?? "")).catch(() => {}); }, []);
  useEffect(() => { setWaiting(false); setLate(false); }, [i.report.collected_at]);
  useEffect(() => { if (!waiting) return; const t = setTimeout(() => setLate(true), 6000); return () => clearTimeout(t); }, [waiting]);

  async function scan(mode: ScanMode) {
    const p = newPairing(i.id, mode);
    try { await savePairing(p); } catch { return setMessage("This browser cannot save data. Use a normal (not private) window."); }
    setMessage(""); setLate(false); setWaiting(true);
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
  const d = detectedFields(i.report), r = i.report, caps = capabilitiesOf(r), pct = batteryPercent(r), p = primaryFields(i), s = r.system, b = r.battery;
  const have = read || (p.model !== "" && p.model !== UNKNOWN), name = have ? [p.brand !== UNKNOWN && p.brand, p.model].filter(Boolean).join(" ") : "This computer";
  const ssd = ssdHealth(i), tone = (v: string) => (/Critical/.test(v) ? "t-bad" : /Warning/.test(v) ? "t-warn" : /Healthy/.test(v) ? "t-good" : "");
  const noBattery = caps.battery === "no", batteryText = noBattery ? "No battery" : p.battery_health;
  const grid: [string, string, string?][] = [["Brand", p.brand], ["Model", p.model], ["Model Number", p.model_number], ["Processor", p.cpu], ["Generation", p.generation], ["RAM", p.ram], ["Storage", p.storage], ["Battery Health", batteryText, noBattery || pct == null ? "" : pct < 60 ? "t-bad" : pct < 80 ? "t-warn" : "t-good"], ["SSD Health", ssd, tone(ssd)]];
  const file = `bbtech-diag-${(p.serial_number || i.id).replace(/[^A-Za-z0-9-]/g, "")}`;
  function json() { const { submissions, ...rest } = i; saveFile(`${file}.json`, "application/json", JSON.stringify({ ...rest, submissions: submissions.map(({ payload: _, ...x }) => x) }, null, 2)); }
  const install = agentUrl && <ol className="steps">
    <li><a className="btn" href={agentUrl} download><Icon n="download" /> Download the agent</a></li>
    <li>Open the downloaded file and move <b>BBTECH DIAG</b> to <b>Applications</b>.</li>
    <li>Open <b>BBTECH DIAG</b> once. If macOS blocks it, go to System Settings, Privacy &amp; Security, and choose <b>Open Anyway</b>.</li>
    <li>Come back here and press <b>Detect this Mac</b>.</li></ol>;
  return (
    <div className="page">
      <div className="row"><div className="grow"><h1>{name}</h1><p className="muted">{have ? `${p.serial_number ? `Serial ${p.serial_number}` : "No serial number"}  ·  ${read ? `Detected ${when(r.collected_at)}` : "Entered by hand"}` : "Not read yet"}</p></div>
        {have && <button className="btn" onClick={() => void copyName(name)}><Icon n={nameCopied ? "pass" : "copy"} /> {nameCopied ? "Copied!" : "Copy name"}</button>}</div>
      <div className="row">
        {have && <a className="btn primary" href="#summary"><Icon n="send" /> Send to ITMS</a>}
        <button className={`btn ${have ? "" : "primary"}`} onClick={() => void scan("diagnose")} disabled={!isMac}><Icon n={read ? "again" : "detect"} /> {read ? "Detect again" : "Detect this Mac"}</button>
        {have && <><button className="btn" onClick={() => { void copy(copyText(i)); setNotice("Copied the ITMS fields to the clipboard."); }}><Icon n={copied ? "pass" : "copy"} /> Copy</button>
          <details className="dropdown"><summary className="btn">Export <Icon n="down" size={12} /></summary><div className="pop"><button onClick={() => saveFile(`${file}.csv`, "text/csv", csvText(i))}>CSV file</button><button onClick={json}>JSON file</button><a href={`/report?id=${i.id}`}>Report (print or PDF)</a></div></details>
          <button className="btn" onClick={() => setQr(true)}><Icon n="qr" /> QR Code</button></>}
        <a className="btn" href="/#history"><Icon n="history" /> History</a>
        <a className="btn" href="#tests"><Icon n="play" /> Start inspection</a>
      </div>
      {notice && <p className="note good" role="status">{notice}</p>}
      {message && <p className="note bad" role="alert">{message}</p>}
      {waiting && <section className="card" role="status"><h2>Detecting hardware</h2><div className="busy" /><p className="muted">Allow Safari to open “BBTECH DIAG”. The result then opens by itself, in about a minute.</p>
        {late && <><p className="note warn">Nothing happened, or Safari says it cannot open the page or the address is invalid? Then the agent is not installed on this Mac yet{agentUrl ? ". Install it once:" : ": your administrator has the installer."}</p>{install}</>}</section>}
      {!isMac && !read && <p className="note">Automatic detection is available on a Mac. On this computer, enter the values by hand; all tests in the browser work.</p>}
      {!read && !waiting && isMac && install && <section className="card"><h2>First time on this Mac? Install the agent</h2><p className="muted">A website cannot read the hardware by itself. The BBTECH DIAG agent does it. It changes nothing on the computer.</p>{install}</section>}
      {have && <section className="card" style={{ padding: 0 }}><dl className="fields">{grid.map(([k, v, c]) => <div key={k}><dt>{k}</dt><dd className={c}>{v && v !== UNKNOWN ? v : "Not available"}</dd></div>)}</dl></section>}
      {(r.security.activation_lock || s.virtual_machine || r.issues.length > 0 && read) && <div className="note warn"><b>Notes</b>
        {r.security.activation_lock && <p>• Activation Lock is on. This Mac cannot be sold until the previous owner removes it from their Apple Account.</p>}
        {s.virtual_machine && <p>• This report comes from a virtual machine, not from a real computer.</p>}
        {read && r.issues.length > 0 && <details><summary>{r.issues.length} value(s) are not reported by this computer</summary>{r.issues.map((x, n) => <p key={n}>• {x.field}: {x.reason}</p>)}</details>}</div>}
      <h2 style={{ marginTop: 14 }}>Details</h2>
      <section className="card details">
        {read && <>
          <Section title="System" sub={s.marketing_name ?? s.model_name} rows={[["Manufacturer", s.manufacturer], ["Product", s.marketing_name ?? s.model_name], ["Model identifier", s.model_identifier], ["Part number", s.model_number], ["Serial number", s.serial_number], ["System UUID", s.system_uuid], ["Type", caps.kind], ["Firmware", s.firmware_version], ["macOS", [s.os_name, s.os_version, s.os_build && `(${s.os_build})`].filter(Boolean).join(" ")], ["Agent", r.agent.version]]} />
          <Section title="Processor" sub={r.cpu.name} rows={[["Full name", r.cpu.name], ["Cores / threads", r.cpu.cores && `${r.cpu.cores} / ${r.cpu.threads ?? r.cpu.cores}`], ...(r.cpu.performance_cores ? [["Performance / efficiency", `${r.cpu.performance_cores} / ${r.cpu.efficiency_cores ?? 0}`] as Row] : []), ...(r.cpu.max_clock_mhz ? [["Max clock", `${(r.cpu.max_clock_mhz / 1000).toFixed(2)} GHz`] as Row] : [])]} />
          <Section title="Memory" sub={[formatRam(r.memory.total_bytes), r.memory.type].filter(Boolean).join(", ")} rows={[["RAM", formatRam(r.memory.total_bytes)], ["Type", r.memory.type], ["Manufacturer", r.memory.manufacturer], ["Upgradeable", r.memory.upgradeable == null ? "" : r.memory.upgradeable ? "Yes" : "No, part of the processor"], ...r.memory.modules.map((m, n): Row => [`Module ${n + 1}${m.slot ? ` (${m.slot})` : ""}`, [formatRam(m.capacity_bytes), m.type, m.speed_mhz && `${m.speed_mhz} MHz`, m.manufacturer].filter(Boolean).join(", ")])]} />
          <Section title="Graphics" sub={names(r.gpus)} rows={r.gpus.length ? r.gpus.map((g, n): Row => [r.gpus.length > 1 ? `GPU ${n + 1}` : "GPU", [g.name, g.cores && `${g.cores} cores`, g.vram_bytes && formatRam(g.vram_bytes)].filter(Boolean).join("  ·  ")]) : [["GPU", ""]]} />
          {r.storage.map((x, n) => { const v = driveVerdict(x), iface = storageInterface(x.bus_type); return <Section key={n} title={x.is_external ? "External drive" : "Storage drive"} sub={`${driveLabel(x.model, x.capacity_bytes)}, ${v.status}`} rows={[["Storage device", driveLabel(x.model, x.capacity_bytes)], ["Interface", iface], ["Type", storageKind(x.media_type, iface, x.is_external)], ["Model", x.model], ["Serial number", x.serial_number], ["Firmware", x.firmware_version], ["Health", v.healthPercent != null && `${v.healthPercent}%`], ["Status", `${v.status}. ${v.reason}`], ["Wear (life used)", v.wearPercent != null && `${v.wearPercent}%`], ["Power-on time", v.powerOnHours != null && `${v.powerOnHours} hours`], ["Temperature", v.temperatureC != null && `${v.temperatureC} °C`], ["SMART status", x.smart_status], ["Source of the reading", x.health_source]]} />; })}
          {noBattery ? <Section title="Battery" sub="Not applicable: this device has no battery" rows={[["Battery", "Not applicable: this device has no battery"]]} />
            : <Section title="Battery" sub={!b?.present ? "Not found" : pct == null ? "Health not available" : `${Math.floor(pct)}%${b.cycle_count != null ? `, ${b.cycle_count} cycles` : ""}`} rows={!b?.present ? [["Battery", "Not found"]] : [["Health", pct != null && `${Math.floor(pct)}%  (exact ${pct.toFixed(1)}%)`], ["Condition", b.condition], ["Cycle count", b.cycle_count?.toString()], ["Design capacity", mah(b.design_capacity_mah)], ["Full charge capacity", mah(b.full_charge_capacity_mah)], ["Current capacity", mah(b.current_capacity_mah)], ["Power state", b.is_charging ? "Charging" : b.fully_charged ? "Fully charged" : b.external_connected ? "Connected, not charging" : b.external_connected === false ? "On battery" : ""], ["Charger", [b.adapter_name, b.adapter_watts && `${b.adapter_watts} W`].filter(Boolean).join(", ")], ["Manufacturer", b.manufacturer]]} />}
          <Section title="Display" sub={r.displays.map((x) => `${x.name ?? "Display"}${x.width_px ? ` ${x.width_px} × ${x.height_px}` : ""}`).join(", ")} rows={r.displays.length ? r.displays.map((x): Row => [x.builtin ? "Built-in display" : "External display", [x.name, x.width_px && `${x.width_px} × ${x.height_px}`, x.refresh_hz && `${x.refresh_hz} Hz`, x.size_inches && `${x.size_inches}″`].filter(Boolean).join(", ")]) : [["Display", ""]]} />
          <Section title="Devices and network" sub={[r.peripherals.wifi?.present && "Wi-Fi", r.peripherals.bluetooth?.present && "Bluetooth", r.peripherals.cameras.length > 0 && "Camera"].filter(Boolean).join(", ")} rows={[["Wi-Fi", r.peripherals.wifi?.present ? r.peripherals.wifi.name ?? "Present" : ""], ["Bluetooth", r.peripherals.bluetooth?.present ? r.peripherals.bluetooth.name ?? "Present" : ""], ["Ethernet", r.peripherals.ethernet.join(", ")], ["Camera", names(r.peripherals.cameras)], ["Microphone", names(r.peripherals.microphones)], ["Speakers", names(r.peripherals.speakers)], ["Touch ID", r.peripherals.touch_id == null ? "" : r.peripherals.touch_id ? "Yes" : "No"], ["Thunderbolt ports", r.peripherals.thunderbolt_ports?.toString()], ["Connected USB devices", names(r.peripherals.usb_devices)]]} />
          <Section title="Security" sub={r.security.activation_lock ? "Activation Lock is ON" : ""} rows={[["Activation Lock", r.security.activation_lock ? "ON: the previous owner must sign out of iCloud" : onOff(r.security.activation_lock)], ["FileVault", onOff(r.security.filevault)], ["Startup security", r.security.secure_boot], ["System Integrity Protection", onOff(r.security.sip)]]} />
        </>}
        <Section title={read ? "Correct a value" : "Enter by hand"} sub={read ? "Only when the computer reports it wrongly" : "Without the agent"}>
          {!read && <label>Type of computer<select value={caps.kind === "Unknown" ? "" : caps.kind} onChange={(e) => {
            const kind = e.target.value as DeviceKind | "", pc = ["Laptop", "Desktop", "All-in-One"].includes(kind);
            void change((x) => { const base = emptyReport(pc ? "windows" : "macos"); return { ...x, report: { ...base, collected_at: x.report.collected_at, system: { ...base.system, manufacturer: kind && !pc ? "Apple" : null, model_name: kind && !pc ? kind : null, chassis: kind === "Laptop" ? "laptop" : kind === "Desktop" ? "desktop" : kind === "All-in-One" ? "all_in_one" : "unknown" } } }; });
          }}><option value="">Choose…</option>{KINDS.map((k) => <option key={k}>{k}</option>)}</select></label>}
          <div className="grid">{FIELDS.map(([k, label]) => {
            const found = d[k] === UNKNOWN ? "" : d[k];
            return <TextField key={k} label={<>{label}{i.corrections[k]?.trim() && read ? <em> corrected</em> : null}</>} maxLength={200} value={i.corrections[k] ?? found} placeholder="Not available"
              onSave={(v) => void change((x) => { const c = { ...x.corrections }; if (!v.trim() || v.trim() === found) delete c[k]; else c[k] = v.trim(); return { ...x, corrections: c }; })} />;
          })}</div>
        </Section>
        <Section title="Agent tools" sub="Hardware only, report file">
          <div className="row"><button className="btn" disabled={!isMac} onClick={() => void scan("identify")}>Read hardware only</button>
            <label className="btn">Import report file<input type="file" accept=".json,application/json" className="hidden" onChange={(e) => { void importFile(e.target.files?.[0]); e.target.value = ""; }} /></label></div>
          <p className="muted small">Signed in as {session.name}. The agent can also save its report as a file, for a Mac without a connection.</p>
        </Section>
      </section>
      {qr && <QrWindow i={i} onClose={() => setQr(false)} />}
    </div>
  );
}
