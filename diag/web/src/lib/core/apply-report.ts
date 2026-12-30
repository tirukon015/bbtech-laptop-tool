import type { AgentReport } from "./report";
import type { Inspection } from "./inspection";
import { cleanSerial, cleanUuid } from "./identity";

/** Whether two reports can be the same computer. Only values both of them have are compared. */
function sameComputer(i: Inspection, r: AgentReport): boolean {
  const before = cleanSerial(i.corrections.serial_number || i.report.system.serial_number), now = cleanSerial(r.system.serial_number);
  if (before && now) return before === now;
  const uuid = cleanUuid(i.report.system.system_uuid), uuidNow = cleanUuid(r.system.system_uuid);
  return uuid && uuidNow ? uuid === uuidNow : true;
}

/** Puts a new device report into an inspection. A report of another computer is refused, so results never mix. */
export function applyReport(i: Inspection, r: AgentReport, source: "agent" | "file"): { ok: true; inspection: Inspection } | { ok: false; reason: string } {
  if (!sameComputer(i, r)) return { ok: false, reason: `This report is from another computer (serial ${r.system.serial_number ?? "unknown"}). Start a new inspection for it.` };
  const kept = i.report.diagnostics.filter((d) => !r.diagnostics.some((n) => n.id === d.id));
  return { ok: true, inspection: { ...i, report: { ...r, diagnostics: [...kept, ...r.diagnostics] }, reportSource: source } };
}
