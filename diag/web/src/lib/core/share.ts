import type { Inspection } from "./inspection";
import { overallOf, primaryFields } from "./inspection";
import { UNKNOWN, driveLabel, storageInterface, storageKind } from "./format";
import { driveVerdict, judgedDrives } from "./health";

/** "97% (Healthy)" for the system drive, as ItmsPayload.SsdHealthTextFor writes it. Never an invented percentage. */
export function ssdHealth(i: Inspection): string {
  const d = systemDrive(i); if (!d) return UNKNOWN;
  const v = driveVerdict(d); return v.healthPercent == null ? v.status : `${v.healthPercent}% (${v.status})`;
}
const systemDrive = (i: Inspection) => { const l = judgedDrives(i.report); return l.find((d) => d.is_system_disk) ?? l[0]; };

/** The Laptop Tool's Copy button. */
export function copyText(i: Inspection): string {
  const p = primaryFields(i);
  return [["Brand", p.brand], ["Model", p.model], ["Model Number", p.model_number], ["CPU", p.cpu], ["Generation", p.generation], ["RAM", p.ram], ["Storage", p.storage], ["Battery Health", p.battery_health], ["SSD Health", ssdHealth(i)]].map(([k, v]) => `${k}: ${v}`).join("\r\n");
}

/** One CSV cell as DetectionExporter.Csv: text a spreadsheet would run as a formula gets an apostrophe. */
export function csvCell(v: string): string {
  const s = /^[=+\-@\t\r]/.test(v) ? `'${v}` : v;
  return /[,"\r\n]/.test(s) ? `"${s.replaceAll('"', '""')}"` : s;
}
const two = (n: number) => String(n).padStart(2, "0");
export function csvText(i: Inspection): string {
  const p = primaryFields(i), d = new Date(i.report.collected_at), at = `${d.getFullYear()}-${two(d.getMonth() + 1)}-${two(d.getDate())} ${two(d.getHours())}:${two(d.getMinutes())}:${two(d.getSeconds())}`;
  return "brand,model,model_number,cpu,generation,ram,storage,battery_health,serial_number,detected_at\r\n" + [p.brand, p.model, p.model_number, p.cpu, p.generation, p.ram, p.storage, p.battery_health, p.serial_number, at].map(csvCell).join(",") + "\r\n";
}

/** The small payload of the Laptop Tool's QR code (ItmsPayload.BuildCompactInspectionPayload). Same request id every time, so a second scan is no second request. */
export function qrPayload(i: Inspection): string {
  const p = primaryFields(i), s = i.report.system, d = systemDrive(i), at = new Date(i.report.collected_at), tested = Object.keys(i.results).length > 0;
  const known = (v: string | null | undefined) => (v && v !== UNKNOWN ? v : undefined), v = d && driveVerdict(d), iface = d ? storageInterface(d.bus_type) : "";
  return JSON.stringify({
    schema_version: "1.0", request_id: i.id, source: "bbtech-qr-import", inspection_date: `${at.getFullYear()}-${two(at.getMonth() + 1)}-${two(at.getDate())}`, overall_result: tested ? overallOf(i) : "DETECTED", tested_by: i.inspector.name,
    device: { brand: p.brand, model: p.model, model_number: known(p.model_number), serial_number: p.serial_number || UNKNOWN, system_uuid: s.system_uuid ?? undefined, board_serial: s.board_serial ?? undefined, cpu: p.cpu, generation: p.generation, ram: p.ram, storage: p.storage, battery_health: p.battery_health, ssd_health: ssdHealth(i) },
    ...(d && v && { storage_devices: [{ model: d.model ?? UNKNOWN, capacity_label: driveLabel(d.model, d.capacity_bytes), media_type: d.media_type ?? undefined, interface: iface || undefined, storage_type: storageKind(d.media_type, iface, d.is_external) || undefined, is_system_disk: d.is_system_disk ?? undefined, health_percent: v.healthPercent ?? undefined, health_assessment: v.status }] }),
  });
}
/** "BBT1:" + base64(gzip), QrPayloadCompressor. A browser without compression gives the plain JSON, which ITMS reads as well. */
export async function qrText(json: string): Promise<string> {
  if (typeof CompressionStream === "undefined") return json;
  const b = new Uint8Array(await new Response(new Blob([json]).stream().pipeThrough(new CompressionStream("gzip"))).arrayBuffer());
  let s = ""; for (const x of b) s += String.fromCharCode(x);
  return "BBT1:" + btoa(s);
}
