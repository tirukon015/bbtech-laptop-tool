import type { Inspection } from "./inspection";
import { checklistOf, overallOf, primaryFields } from "./inspection";
import type { TestResult } from "./tests";
import { itmsStatus, itmsTestName } from "./payload";
import { cleanSerial, cleanUuid } from "./identity";
import { capabilitiesOf } from "./capabilities";
import { batteryPercent, driveVerdict } from "./health";
import { sha256Hex } from "./hash";

export const TRACEABILITY_SCHEMA = "bbtech-traceability/2";
const UNKNOWN = "UNKNOWN", NOT_PRESENT = "NOT_PRESENT", NOT_REPORTED = "NOT_REPORTED (the source returned no value)";
const HASH_DOMAIN = "BBTech.LaptopTool.DeviceIdentity.v1";

export interface IdentityHashes { serial: string | null; uuid: string | null; board: string | null; fingerprint: string | null }

/** The Windows tool's identity hashes and fingerprint (DeviceIdentity.cs): the same computer gives the same values in both programs. */
export async function identityHashes(manufacturer: string, serial: string | null, uuid: string | null, board: string | null): Promise<IdentityHashes> {
  const hash = async (kind: string, value: string | null) => (value == null ? null : sha256Hex(`${HASH_DOMAIN}|${kind}|${value}`));
  const [s, u, b] = await Promise.all([hash("serial", cleanSerial(serial)), hash("uuid", cleanUuid(uuid)), hash("board", cleanSerial(board))]);
  const maker = manufacturer.trim().toUpperCase().replace(/[^A-Z0-9]/g, "");
  return { serial: s, uuid: u, board: b, fingerprint: s || u || b ? await sha256Hex(`${HASH_DOMAIN}|${["fp", maker, s ?? "-", u ?? "-", b ?? "-"].join("|")}`) : null };
}

type Json = Record<string, unknown>;
const SOURCE = "BBTECH DIAG agent";

/** { value, unit, source, confidence, reason }: the wrapper every technical value of this record has. */
function value(v: unknown, unit?: string, confidence = "DETECTED", calculation?: string): Json {
  if (v == null || v === "") return { value: UNKNOWN, source: NOT_REPORTED, confidence: UNKNOWN, reason: NOT_REPORTED };
  return { value: v, ...(unit && { unit }), source: SOURCE, confidence, ...(calculation && { calculation }) };
}
function item(name: string, identity: string | null, values: Json): Json {
  return { name, identity: identity ?? { value: UNKNOWN, reason: "NO_UNIQUE_ID" }, source: SOURCE, ...values };
}
const listOf = (items: Json[]) => (items.length ? items : NOT_PRESENT);

/**
 * The structured evidence record (contract 1.1). It holds what contract 1.0 has no field for: every attempt of every
 * test with its measurements, and the repair and service records. Built only from the inspection: missing is UNKNOWN,
 * absent hardware is NOT_PRESENT.
 */
export async function buildTraceability(i: Inspection): Promise<Json> {
  const r = i.report, s = r.system, p = primaryFields(i), caps = capabilitiesOf(r), b = r.battery;
  const hashes = await identityHashes(p.brand, p.serial_number, s.system_uuid, s.board_serial);
  const manual = i.reportSource === "manual";
  const checklist = checklistOf(i);
  const event = (x: TestResult): Json => ({
    record_id: x.attemptId, at: x.completedAt, department: "Hardware", test_id: x.testId,
    test_name: itmsTestName(x.testId, checklist.find((t) => t.id === x.testId)?.name ?? x.testId), result: itmsStatus(x.status) ?? "NOT TESTED",
    operator_id: x.inspectorId || UNKNOWN, operator_name: x.inspector || UNKNOWN, notes: [x.detail, x.remarks].filter(Boolean).join(" "),
    evidence: Object.keys(x.measurements).length ? JSON.stringify(x.measurements) : "",
    source: x.method === "manual" ? "manual_test" : x.method === "agent" ? "agent_measurement" : "interactive_test",
    confidence: x.method === "manual" ? "MANUAL" : x.method === "agent" ? "MEASURED" : "VERIFIED",
  });
  const events = i.history.map(event);
  const peripheral = (l: { name: string; builtin?: boolean | null }[]) => listOf(l.map((x) => item(x.name, null, { built_in: value(x.builtin) })));

  return {
    schema: TRACEABILITY_SCHEMA, generated_at: new Date().toISOString(), technical_inventory_available: !manual,
    inventory_captured_at: manual ? null : r.collected_at, inventory_stage: "BBTECH DIAG inspection",
    identity: {
      bbtech_device_id: UNKNOWN, hardware_fingerprint: hashes.fingerprint ?? UNKNOWN,
      identity_hashes: { serial: hashes.serial ?? UNKNOWN, uuid: hashes.uuid ?? UNKNOWN, baseboard_serial: hashes.board ?? UNKNOWN },
      first_seen: i.createdAt,
      system: item(s.marketing_name ?? p.model, cleanSerial(p.serial_number), {
        manufacturer: value(p.brand), model: value(p.model), model_identifier: value(s.model_identifier), model_number: value(s.model_number), system_uuid: value(s.system_uuid),
        activation_lock: value(r.security.activation_lock), filevault: value(r.security.filevault),
      }),
      chassis: item(caps.kind, null, { type: value(caps.chassis === "unknown" ? null : caps.chassis) }),
    },
    motherboard: item("Logic board", cleanSerial(s.board_serial), { board_id: value(s.board_id) }),
    bios: item("Firmware", null, { version: value(s.firmware_version) }),
    cpu: item(r.cpu.name ?? UNKNOWN, null, {
      architecture: value(r.cpu.architecture), cores: value(r.cpu.cores), performance_cores: value(r.cpu.performance_cores), efficiency_cores: value(r.cpu.efficiency_cores), threads: value(r.cpu.threads), max_clock: value(r.cpu.max_clock_mhz, "MHz"),
    }),
    memory: {
      summary: item("Memory", null, { total: value(r.memory.total_bytes, "bytes"), type: value(r.memory.type), manufacturer: value(r.memory.manufacturer), upgradeable: value(r.memory.upgradeable) }),
      modules: listOf(r.memory.modules.map((m) => item(m.slot ?? "Module", null, { capacity: value(m.capacity_bytes, "bytes"), speed: value(m.speed_mhz, "MHz"), type: value(m.type), manufacturer: value(m.manufacturer), part_number: value(m.part_number) }))),
    },
    storage: r.storage.length ? r.storage.map((d) => {
      const v = driveVerdict(d);
      return {
        device: item(d.model ?? UNKNOWN, d.serial_number, { capacity: value(d.capacity_bytes, "bytes"), free: value(d.free_bytes, "bytes"), bus: value(d.bus_type), firmware: value(d.firmware_version), external: value(d.is_external), system_disk: value(d.is_system_disk) }),
        health: item(d.model ?? UNKNOWN, d.serial_number, { health_status: value(v.status, undefined, "CALCULATED", v.reason), percentage_used: value(v.wearPercent, "%", "MEASURED"), power_on_hours: value(v.powerOnHours, "hours", "MEASURED"), temperature_c: value(v.temperatureC, "°C", "MEASURED"), smart_status: value(d.smart_status) }),
        raw_metrics: Object.keys(d.raw_health).length ? Object.fromEntries(Object.entries(d.raw_health).map(([k, x]) => [k, value(x, undefined, "MEASURED")])) : UNKNOWN,
      };
    }) : manual ? UNKNOWN : NOT_PRESENT,
    battery: caps.battery === "no" ? NOT_PRESENT : !b?.present ? (manual ? UNKNOWN : NOT_PRESENT) : item(b.name ?? "Internal battery", b.serial_number, {
      design_capacity: value(b.design_capacity_mah, "mAh"), full_charge_capacity: value(b.full_charge_capacity_mah, "mAh", "MEASURED"), current_capacity: value(b.current_capacity_mah, "mAh", "MEASURED"),
      voltage: value(b.voltage_mv, "mV", "MEASURED"), cycle_count: value(b.cycle_count), condition: value(b.condition), maximum_capacity_reported: value(b.maximum_capacity_percent, "%"),
      health_percent: value(batteryPercent(r), "%", "CALCULATED", "full_charge_capacity / design_capacity"), temperature_c: value(b.temperature_c, "°C", "MEASURED"),
    }),
    gpu: { internal: listOf(r.gpus.map((g) => item(g.name ?? UNKNOWN, null, { vendor: value(g.vendor), cores: value(g.cores), vram: value(g.vram_bytes, "bytes") }))), external: UNKNOWN },
    display: Object.fromEntries((["internal", "external"] as const).map((k) => [k, listOf(r.displays.filter((d) => d.builtin === (k === "internal")).map((d) => item(d.name ?? "Display", null, { width: value(d.width_px, "px"), height: value(d.height_px, "px"), refresh_rate: value(d.refresh_hz, "Hz"), size: value(d.size_inches, "inch") })))])),
    network: { physical: listOf([...(r.peripherals.wifi?.present ? [item(r.peripherals.wifi.name ?? "Wi-Fi", null, { powered: value(r.peripherals.wifi.powered) })] : []), ...r.peripherals.ethernet.map((n) => item(n, null, {}))]), external: UNKNOWN, virtual: UNKNOWN },
    audio: { controllers: UNKNOWN, endpoints: peripheral([...r.peripherals.speakers, ...r.peripherals.microphones]) },
    camera: peripheral(r.peripherals.cameras),
    bluetooth: r.peripherals.bluetooth ? (r.peripherals.bluetooth.present ? [item(r.peripherals.bluetooth.name ?? "Bluetooth", null, { powered: value(r.peripherals.bluetooth.powered) })] : NOT_PRESENT) : UNKNOWN,
    tpm: r.agent.platform === "macos" ? NOT_PRESENT : UNKNOWN,
    security: { firmware: item("Startup security", null, { secure_boot: value(r.security.secure_boot), system_integrity_protection: value(r.security.sip) }), virtualization: UNKNOWN },
    windows: r.agent.platform === "macos" ? NOT_PRESENT : UNKNOWN, office: UNKNOWN, drivers: { key_drivers: UNKNOWN, problems: UNKNOWN },
    operating_system: item([s.os_name, s.os_version].filter(Boolean).join(" ") || UNKNOWN, null, { build: value(s.os_build) }),
    usb: { controllers: UNKNOWN, port_tests: events.filter((e) => e.test_id === "Usb") },
    hardware_tests: events,
    not_applicable_tests: checklist.filter((t) => !t.applicable).map((t) => ({ test_id: t.id, test_name: itmsTestName(t.id, t.name), reason: t.naReason })),
    repairs: i.service.map((x) => ({
      record_id: x.id, at: x.createdAt, department: "Hardware", test_id: `Repair:${x.component}`, test_name: x.component, result: x.kind === "Repair verified after retest" ? "FIXED" : "NOTED",
      operator_id: x.inspectorId || UNKNOWN, operator_name: x.inspector || UNKNOWN, notes: x.description, evidence: x.evidence, source: x.kind, confidence: "MANUAL",
    })),
    software: { windows_installation: [], installations: [], activation: [], checks: [] },
    qc: { checklist: [], decisions: [], current_decision: "NONE", decided_by: UNKNOWN, decided_at: null, basis: "", ...(i.salesChannel && { sales_channel: i.salesChannel }), reworked_items: [], delivery_check: { items: [], decision: "NONE", order_reference: UNKNOWN, decided_by: UNKNOWN, decided_at: null, reason: "" } },
    lifecycle: { status: UNKNOWN, hardware_ready: overallOf(i) === "PASS", software_ready: false, ready_for_itms: false, qc_returns: 0, hardware_changed_after_qc_pass: false, events: [] },
    hardware_changes: [], snapshots: [],
    defects: i.defects.map((d) => ({ record_id: d.id, at: d.createdAt, type: d.type, location: d.location, severity: d.severity, description: d.description, photos: i.photos.filter((x) => x.defectId === d.id).length })),
    qc_pass_vs_current_hardware: { qc_pass_at: null, hardware_at_qc_pass: UNKNOWN, hardware_now: UNKNOWN, changed_since_qc_pass: UNKNOWN, changes_since_qc_pass: [], rechecked_after_qc_pass: false },
  };
}
