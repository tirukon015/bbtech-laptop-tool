"use client";
import { useState } from "react";
import type { ToolProps } from "./Tool";

export function NetworkTool({ onEvidence, report }: ToolProps) {
  const [busy, setBusy] = useState(false), [text, setText] = useState("");
  async function run() {
    setBusy(true); setText("");
    const times: number[] = [];
    for (let n = 0; n < 6; n++) { const t = performance.now(); try { const r = await fetch(`/api/health?t=${Date.now()}`, { cache: "no-store", signal: AbortSignal.timeout(5000) }); if (r.ok) times.push(performance.now() - t); } catch { /* counted as lost */ } }
    const used = times.slice(1).sort((a, b) => a - b), median = Math.round(used[Math.floor(used.length / 2)] ?? times[0] ?? 0), wifi = report.peripherals.wifi;
    const detail = times.length ? `${times.length}/6 requests answered, median ${median} ms.` : "The internet could not be reached.";
    setText(detail); setBusy(false);
    onEvidence({ ready: times.length >= 5, missing: `${detail} Check the connection; if Wi-Fi itself fails, record Fail.`, detail, measurements: { answered: times.length, requests: 6, median_ms: median, ...(wifi?.name && { adapter: wifi.name }) } });
  }
  return <div className="tool"><div className="row"><button className="btn primary" disabled={busy} onClick={() => void run()}>{busy ? "Checking…" : "Check the connection"}</button><span role="status">{text}</span></div><p className="muted small">A web page cannot see which connection is used: unplug any network cable first.</p></div>;
}
