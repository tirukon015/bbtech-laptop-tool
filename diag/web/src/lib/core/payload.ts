import type { Inspection } from "./inspection";
import { checklistOf, overallOf, primaryFields } from "./inspection";
import { capabilitiesOf } from "./capabilities";
import { batteryPercent, driveVerdict } from "./health";
import { driveLabel, parseCpu, storageInterface, storageKind } from "./format";
import { CONDITION_FIELDS } from "./condition";
import { buildTraceability } from "./traceability";
import { sha256Hex } from "./hash";
import type { TestStatus } from "./tests";
import { APP_VERSION } from "./version";

export const MAX_PAYLOAD_BYTES = 1_048_576;
/** The Windows tool's own names for the tests both programs have, so ITMS shows one test under one name. */
const WINDOWS_NAMES: Record<string, string> = {
  Speaker: "Sound", Headphone: "Headphone", Storage: "Storage / SSD", Touchpad: "Touchpad", Battery: "Battery", Ram: "RAM", Usb: "USB", PhysicalInspection: "Physical Inspection",
};
export const itmsTestName = (id: string, name: string) => WINDOWS_NAMES[id] ?? name;

/** The contract's words. A computer without the part is left out of "tests"; a check nobody made is never a pass. */
export function itmsStatus(s: TestStatus): string | null {
  if (s === "NOT APPLICABLE") return null;
  if (s === "NOT AVAILABLE") return "COULD NOT CHECK";
  if (s === "MANUAL VERIFICATION REQUIRED") return "NOT TESTED";
  return s;
}

const pad = (n: number) => String(n).padStart(2, "0");
const localDate = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
const localTime = (d: Date) => `${pad(d.getHours())}:${pad(d.getMinutes())}:${pad(d.getSeconds())}`;

/** Remarks, defects, service records and photo count as text: contract 1.0 has one free-text field for the condition. */
export function conditionNotes(i: Inspection): string {
  const lines: string[] = [];
  if (i.remarks.trim()) lines.push(i.remarks.trim());
  for (const d of i.defects) lines.push(`Defect (${d.severity.toLowerCase()}): ${d.type}${d.location ? `, ${d.location}` : ""}${d.description ? `. ${d.description}` : ""}`);
  for (const s of i.service) lines.push(`${s.kind}: ${s.component}${s.description ? `. ${s.description}` : ""}`);
  if (i.photos.length) lines.push(`${i.photos.length} photo(s) are kept in the BBTECH DIAG report.`);
  return lines.join("\n");
}

/**
 * The ITMS request (contract 1.0), key for key what BBTech.Core ItmsPayload.BuildInspectionPayload writes on Windows.
 * tests/unit/contract.test.ts compares it with a file that the Windows code produced. Do not add, rename or drop a key here.
 */
export async function buildItmsPayload(i: Inspection, requestId: string, updatesRequestId: string | null = null): Promise<string> {
  const r = i.report, s = r.system, p = primaryFields(i), caps = capabilitiesOf(r), cpu = parseCpu(r.cpu.name);
  const at = new Date(r.collected_at);
  const serial = p.serial_number;
  const os = [s.os_name, s.os_version].filter(Boolean).join(" ");
  const chassis = { laptop: "Laptop", all_in_one: "All in One", desktop: "Desktop", unknown: "" }[caps.chassis];
  const drives = [...r.storage].sort((a, b) => Number(b.is_system_disk === true) - Number(a.is_system_disk === true));
  const b = r.battery, pct = batteryPercent(r);
  const display = r.displays.find((d) => d.builtin) ?? r.displays[0];
  const traceability = await buildTraceability(i);

  const root: Record<string, unknown> = {
    schema_version: "1.0", request_id: requestId, source: "bbtech-laptop-tool", tool_version: `diag-${APP_VERSION}`,
    inspection_date: localDate(at), inspection_time: localTime(at), overall_result: overallOf(i), tested_by: i.inspector.name,
  };
  if (i.salesChannel) root.fc_shp = i.salesChannel;
  if (updatesRequestId && updatesRequestId !== requestId) root.updates_request_id = updatesRequestId;
  root.device = {
    brand: p.brand, model: p.model, model_number: p.model_number, cpu: p.cpu, generation: p.generation, ram: p.ram, storage: p.storage, battery_health: p.battery_health,
    serial_number: serial || "Unknown", system_uuid: s.system_uuid ?? "", board_serial: s.board_serial ?? "",
  };
  root.system_details = {
    manufacturer: s.manufacturer ?? "", model: s.marketing_name ?? s.model_name ?? "", system_family: caps.kind === "Unknown" ? "" : caps.kind, product_version: "",
    product_code: s.model_identifier ?? "", system_sku: s.model_number ?? "", serial_number: serial, system_uuid: s.system_uuid ?? "", board_serial: s.board_serial ?? "",
    bios_version: s.firmware_version ?? "", bios_release_date: "", firmware_asset_tag: "", computer_name: s.computer_name ?? "", chassis_type: chassis,
    is_portable: caps.chassis === "unknown" ? null : caps.chassis === "laptop", os, operating_system: os,
  };
  root.cpu_details = {
    full_name: r.cpu.name ?? "", vendor: r.cpu.vendor ?? cpu.vendor, model_code: cpu.modelCode, cores: r.cpu.cores ?? 0, threads: r.cpu.threads ?? 0, max_clock_mhz: r.cpu.max_clock_mhz ?? 0,
  };
  const modules = r.memory.modules;
  const same = <T>(values: T[]) => (new Set(values).size === 1 ? values[0]! : null);
  const types = modules.map((m) => m.type ?? "").filter(Boolean), speeds = modules.map((m) => m.speed_mhz ?? 0).filter(Boolean);
  root.memory_details = {
    total_bytes: r.memory.total_bytes ?? 0, from_modules: modules.length > 0,
    ...(modules.length > 0 && {
      populated_slots: modules.length,
      ...(r.memory.total_slots != null && { total_slots: r.memory.total_slots, empty_slots: Math.max(0, r.memory.total_slots - modules.length) }),
      type: types.length ? same(types) ?? "Mixed" : "", speed_mhz: same(speeds) ?? 0,
    }),
    modules: modules.map((m) => ({
      capacity_bytes: m.capacity_bytes ?? 0, speed_mhz: m.speed_mhz ?? 0, rated_speed_mhz: 0, configured_speed_mhz: m.speed_mhz ?? 0,
      type: m.type ?? "", slot: m.slot ?? "", manufacturer: m.manufacturer ?? "", part_number: m.part_number ?? "",
    })),
  };
  root.storage_device_count = drives.filter((d) => !d.is_external).length;
  root.storage_devices = drives.map((d) => {
    const v = driveVerdict(d), iface = storageInterface(d.bus_type);
    return {
      model: d.model ?? "", capacity_bytes: d.capacity_bytes ?? 0, capacity_label: driveLabel(d.model, d.capacity_bytes), media_type: d.media_type ?? "", bus_type: d.bus_type ?? "",
      interface: iface, storage_type: storageKind(d.media_type, iface, d.is_external), manufacturer: /^apple/i.test(d.model ?? "") ? "Apple" : "", firmware_version: d.firmware_version ?? "",
      serial_number: d.serial_number ?? "", partitions_summary: "", windows_health: d.smart_status ? `SMART ${d.smart_status}` : "", is_external: d.is_external, is_system_disk: d.is_system_disk,
      device_id: d.device_id ?? "", wear_percent: v.wearPercent, power_on_hours: v.powerOnHours, temperature_c: v.temperatureC, health_percent: v.healthPercent, performance_percent: null,
      health_assessment: v.status, diagnostic_details: v.reason, health_source: d.health_source ?? "",
      power_on_time: v.powerOnHours == null ? "" : `${v.powerOnHours} hours`, temperature: v.temperatureC == null ? "" : `${v.temperatureC} °C`,
    };
  });
  // macOS reports milliampere-hours. The mWh fields stay empty instead of being estimated; the measured values are in "source".
  root.battery_details = {
    present: b?.present ?? false, battery_count: b?.present ? 1 : 0, name: b?.name ?? "", manufacturer: b?.manufacturer ?? "", chemistry: "",
    power_state: b?.external_connected == null ? "" : b.external_connected ? "AC power" : "Battery power",
    design_capacity_mwh: null, full_charge_capacity_mwh: null, current_capacity_mwh: null, charge_percent: b?.charge_percent ?? null, cycle_count: b?.cycle_count ?? null,
    health_percent: pct, ac_adapter_connected: b?.external_connected ?? null,
    charging_status: !b?.present || b.is_charging == null ? "" : b.is_charging ? "Charging" : b.fully_charged ? "Fully charged" : "Not charging",
    source: !b?.present ? "" : `BBTECH DIAG agent${b.design_capacity_mah && b.full_charge_capacity_mah ? ` (full ${b.full_charge_capacity_mah} mAh of design ${b.design_capacity_mah} mAh)` : ""}`,
  };
  root.gpus = r.gpus.map((g) => ({
    name: g.name ?? "", manufacturer: g.vendor ?? "", dedicated_vram_bytes: g.vram_bytes, dedicated_vram_label: g.vram_bytes ? `${Math.round(g.vram_bytes / 1024 ** 3)} GB` : "", driver_version: "",
  }));
  root.display = {
    display_count: r.displays.length, resolution: display?.width_px && display.height_px ? `${display.width_px} x ${display.height_px}` : "", refresh_rate_hz: display?.refresh_hz ?? null,
    physical_size_inches: display?.size_inches ?? null, panel_model: display?.name ?? "", touchscreen: null, pen: null,
  };
  const per = r.peripherals, builtin = (l: { name: string; builtin: boolean | null }[]) => (l.find((x) => x.builtin) ?? l[0])?.name ?? "";
  root.peripherals = {
    webcam: builtin(per.cameras), microphone: builtin(per.microphones), speaker: builtin(per.speakers), wifi_adapter: per.wifi?.present ? per.wifi.name ?? "Wi-Fi" : "",
    bluetooth_adapter: per.bluetooth?.present ? per.bluetooth.name ?? "Bluetooth" : "", ethernet_adapter: per.ethernet.join(", "), fingerprint_reader: per.touch_id ? "Touch ID" : "",
    tpm_present: "", tpm_version: "", secure_boot_enabled: r.security.secure_boot ? /full|medium/i.test(r.security.secure_boot) : "",
  };
  const notes = conditionNotes(i), values = CONDITION_FIELDS.map((f) => i.condition[f.key]);
  root.condition = i.grade || notes || values.some(Boolean)
    ? { grade: i.grade, ...Object.fromEntries(CONDITION_FIELDS.map((f) => [f.key, i.condition[f.key]])), notes }
    : {};
  const a = i.accessories;
  root.accessories = Object.values(a).some((v) => v !== null && v !== "") ? { ...a } : {};

  const items = checklistOf(i);
  root.tests = items.filter((t) => t.applicable && (t.required || i.results[t.id])).map((t) => {
    const x = i.results[t.id];
    const manual = x?.status === "MANUAL VERIFICATION REQUIRED" ? "Manual verification required." : "";
    return {
      test_id: t.id, name: itmsTestName(t.id, t.name), status: itmsStatus(x?.status ?? "NOT TESTED") ?? "NOT TESTED", required: t.required || !!x, mandatory: t.required,
      notes: x ? [manual, x.detail, x.remarks].filter(Boolean).join(" ") : "",
      completed_at: x && x.status !== "NOT TESTED" ? `${localDate(new Date(x.completedAt))}T${localTime(new Date(x.completedAt))}` : null,
    };
  });
  root.field_qualities = [
    ...Object.keys(i.corrections).filter((k) => i.corrections[k as keyof typeof i.corrections]?.trim()).map((k) => ({ field: k, status: "MANUALLY_VERIFIED", source: "Inspector", reason: `Entered by ${i.inspector.name}` })),
    ...r.issues.map((q) => ({ field: q.field, status: q.status, source: "BBTECH DIAG agent", reason: q.reason })),
    ...items.filter((t) => !t.applicable).map((t) => ({ field: t.name, status: "UNSUPPORTED", source: "Device capabilities", reason: `Not applicable: ${t.naReason}` })),
  ];
  if (!(root.field_qualities as unknown[]).length) delete root.field_qualities;
  root.details = { os, bios_version: s.firmware_version ?? "", product_code: s.model_identifier ?? "", warnings: r.issues.map((q) => `${q.field}: ${q.reason}`) };
  root.bbtech_traceability = traceability;
  root.traceability_sha256 = await sha256Hex(JSON.stringify(traceability));
  return JSON.stringify(root);
}
