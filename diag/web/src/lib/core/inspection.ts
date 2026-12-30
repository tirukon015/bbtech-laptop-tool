import type { AgentReport } from "./report";
import { emptyReport } from "./report";
import { capabilitiesOf } from "./capabilities";
import { checklistFor, overallResult, type TestResult } from "./tests";
import { batteryHealth, formatBatteryHealth, driveLabel, formatRam, parseCpu, storageInterface, UNKNOWN } from "./format";
import { cleanSerial, hasStrongIdentifier } from "./identity";
import { CONDITION_FIELDS, type ConditionKey } from "./condition";

export interface Inspector { id: string; name: string }
export interface Defect { id: string; type: string; location: string; severity: "Cosmetic" | "Functional"; description: string; createdAt: string }
export type ServiceKind = "Confirmed repair history" | "Reported by customer or seller" | "Inspector observation" | "Repair needed" | "Service recommendation" | "Repair verified after retest";
export interface ServiceRecord { id: string; kind: ServiceKind; component: string; description: string; evidence: string; createdAt: string; inspector: string; inspectorId: string }
export interface Photo { id: string; defectId: string | null; name: string; type: string; caption: string; createdAt: string }
export interface Accessories {
  charger_included: boolean | null; charger_manufacturer: string; charger_model: string; charger_wattage: number | null; charger_voltage: number | null;
  charger_amperage: number | null; connector_type: string; bag_included: boolean | null; stylus_included: boolean | null; dongle_included: boolean | null; notes: string;
}
/** The eight ITMS values an inspector may correct when the computer reports them wrongly or not at all. */
export interface PrimaryFields { brand: string; model: string; model_number: string; cpu: string; generation: string; ram: string; storage: string; serial_number: string }

export type SubmissionState = "PENDING" | "RECEIVED" | "REJECTED";
export interface Submission {
  requestId: string;
  /** The exact text sent. A retry sends the same text, so ITMS recognises the request and never adds the laptop twice. */
  payload: string;
  updatesRequestId: string | null;
  state: SubmissionState;
  category: string; message: string; httpStatus: number | null; receipt: string; traceability: "VERIFIED" | "UNCONFIRMED" | "MISMATCH" | "";
  destination: string;
  attempts: number; createdAt: string; lastAttemptAt: string | null; nextAttemptAt: string | null; receivedAt: string | null;
}

export interface Inspection {
  id: string; schema: 1; createdAt: string; updatedAt: string;
  inspector: Inspector;
  report: AgentReport; reportSource: "agent" | "file" | "manual";
  corrections: Partial<PrimaryFields>;
  /** Latest result per test, and every earlier attempt: a failure stays in the history after a retest. */
  results: Record<string, TestResult>; history: TestResult[];
  condition: Record<ConditionKey, string>; grade: "" | "Grade A" | "Grade B" | "Grade C";
  defects: Defect[]; service: ServiceRecord[]; photos: Photo[]; accessories: Accessories;
  salesChannel: "" | "FC" | "SHP"; remarks: string;
  completedAt: string | null;
  submissions: Submission[];
}

export const emptyAccessories = (): Accessories => ({
  charger_included: null, charger_manufacturer: "", charger_model: "", charger_wattage: null, charger_voltage: null, charger_amperage: null,
  connector_type: "", bag_included: null, stylus_included: null, dongle_included: null, notes: "",
});

export function newInspection(inspector: Inspector, now = new Date(), id: string = crypto.randomUUID()): Inspection {
  const at = now.toISOString();
  return {
    id, schema: 1, createdAt: at, updatedAt: at, inspector, report: emptyReport("macos", now), reportSource: "manual", corrections: {}, results: {}, history: [],
    condition: Object.fromEntries(CONDITION_FIELDS.map((f) => [f.key, ""])) as Record<ConditionKey, string>, grade: "", defects: [], service: [], photos: [],
    accessories: emptyAccessories(), salesChannel: "", remarks: "", completedAt: null, submissions: [],
  };
}

/** The ITMS values as detected, before corrections. */
export function detectedFields(r: AgentReport): PrimaryFields & { battery_health: string } {
  const caps = capabilitiesOf(r), cpu = parseCpu(r.cpu.name), s = r.system;
  const internal = r.storage.filter((d) => !d.is_external).sort((a, b) => Number(b.is_system_disk === true) - Number(a.is_system_disk === true));
  return {
    brand: /apple/i.test(s.manufacturer ?? "") || caps.kind.includes("Mac") ? "Apple" : s.manufacturer ?? UNKNOWN,
    model: ["Laptop", "Desktop", "All-in-One", "Unknown"].includes(caps.kind) ? s.model_name ?? UNKNOWN : caps.kind,
    model_number: s.model_identifier ?? s.model_number ?? "",
    cpu: cpu.family, generation: cpu.generation, ram: formatRam(r.memory.total_bytes),
    storage: internal.length ? internal.map((d) => { const size = driveLabel(d.model, d.capacity_bytes); const type = d.media_type ?? (storageInterface(d.bus_type) === "NVMe" ? "SSD" : ""); return type ? `${size} ${type}` : size; }).join(" + ") : UNKNOWN,
    serial_number: s.serial_number ?? "",
    battery_health: formatBatteryHealth(r.battery?.present ? batteryHealth(r.battery.design_capacity_mah, r.battery.full_charge_capacity_mah) : null),
  };
}

export function primaryFields(i: Inspection): PrimaryFields & { battery_health: string } {
  const out = detectedFields(i.report);
  for (const [k, v] of Object.entries(i.corrections)) if (v?.trim()) out[k as keyof PrimaryFields] = v.trim();
  return out;
}

export const checklistOf = (i: Inspection) => checklistFor(capabilitiesOf(i.report));
export const overallOf = (i: Inspection) => overallResult(checklistOf(i), i.results);

/** What must be filled in before sending. ITMS needs an identifier; the rest is what a reviewer cannot do without. */
export function sendProblems(i: Inspection): string[] {
  const p = primaryFields(i), problems: string[] = [];
  if (!hasStrongIdentifier({ serial_number: p.serial_number, system_uuid: i.report.system.system_uuid, board_serial: i.report.system.board_serial }))
    problems.push("The serial number is missing. Read the device again or type it from the label.");
  else if (!cleanSerial(p.serial_number)) problems.push("The serial number is not usable. Type it from the label under the computer.");
  if (!p.brand || p.brand === UNKNOWN) problems.push("The brand is missing.");
  if (!p.model || p.model === UNKNOWN) problems.push("The model is missing.");
  if (!i.inspector.name) problems.push("The inspector is missing.");
  return problems;
}

export const latestSubmission = (i: Inspection) => i.submissions.at(-1) ?? null;
