import "server-only";
import { createHash } from "node:crypto";
import { canonicalJson } from "@/lib/core/hash";
import { cleanSerial, cleanUuid, isUuid } from "@/lib/core/identity";
import { hubConfig, hubFetch, type Destination } from "./destination";
import type { ItmsPayload, SendOutcome } from "./itms";
import type { Session } from "./session";

const utc = (v: unknown) => { const d = new Date(String(v)); return Number.isNaN(d.getTime()) ? null : d.toISOString().replace(/\.\d{3}Z$/, "Z"); };
const text = (v: unknown) => (typeof v === "string" && v.trim() ? v.trim() : null);

/** Every test attempt as an event of docs/platform/TEST-EVENTS.md, the way the Windows tool reports them to the Hub. */
export function testEvents(p: ItmsPayload, requestId: string) {
  const rows = (Array.isArray(p.bbtech_traceability.hardware_tests) ? p.bbtech_traceability.hardware_tests : []) as Record<string, unknown>[];
  const serial = cleanSerial(p.device.serial_number)?.replace(/[^A-Z0-9]/g, "") ?? null, uuid = cleanUuid(p.device.system_uuid);
  const maker = p.device.brand.toUpperCase().replace(/[^A-Z0-9]/g, "");
  const bySerial = serial && serial.length >= 5 && maker && maker !== "UNKNOWN";
  const required = new Map(p.tests.map((t) => [t.test_id, t.mandatory]));
  return rows.filter((r) => isUuid(r.record_id) && utc(r.at)).slice(0, 200).map((r, n) => {
    const person = { employee_id: text(r.operator_id), name: text(r.operator_name) ?? "" };
    const content = {
      event_id: String(r.record_id).toLowerCase(), deleted: false, deletes_event_id: null, test_id: String(r.test_id), test_name: String(r.test_name ?? ""), status: String(r.result ?? "NOT TESTED").replaceAll(" ", "_"),
      department: "Hardware", comment: text(r.notes), details: text(r.evidence), tester: { employee_ref: null, ...person, department: "Hardware" }, tester_source: "SESSION_OPERATOR", operator: person, started_at: null, completed_at: utc(r.at),
    };
    return {
      ...content, content_sha256: createHash("sha256").update(canonicalJson(content)).digest("hex"), kind: "TEST", category: content.test_id.startsWith("Custom:") ? "CUSTOM" : "HARDWARE", department_code: null,
      laptop: {
        identity_key: bySerial ? `serial:${maker}:${serial}` : uuid ? `uuid:${uuid}` : null, identity_method: bySerial ? "SERIAL" : uuid ? "SYSTEM_UUID" : "UNVERIFIED", serial_number: cleanSerial(p.device.serial_number),
        system_uuid: uuid, board_serial: cleanSerial(p.device.board_serial), manufacturer: p.device.brand, model: p.device.model,
      },
      local_inspection_id: requestId, sealed_inspection_id: null, session_id: requestId, session_number: null, sequence: n + 1, origin: "LIVE", required: required.get(content.test_id) ?? false, skip_allowed: null,
      definition_version: null, definitions_version: null, definitions_sha256: null, tool_version: p.tool_version, usb_registration_id: null, workstation_id: null, utc_offset_minutes: 0,
    };
  });
}

/** Tells the Hub how a sending ended, as the Windows tool does. ITMS already has the inspection: a failure here changes nothing for the inspector. */
export async function reportToHub(p: ItmsPayload, o: SendOutcome, d: Destination, by: Session): Promise<void> {
  if (!hubConfig()) return;
  const [, profile = "", environment = ""] = d.id.split(":");
  const outcome = o.state === "RECEIVED" ? (o.alreadyReceived ? "ALREADY_RECEIVED" : "RECEIVED") : o.state === "REJECTED" ? "REJECTED" : o.category === "UNAUTHORIZED" ? "UNAUTHORIZED" : "FAILED";
  const jobs = [hubFetch("/v2/itms/submissions", { method: "POST", body: canonicalJson({ request_id: p.request_id, outcome, error_category: o.category, http_status: o.httpStatus, serial_number: p.device.serial_number, profile, environment }) })];
  const events = o.state === "RECEIVED" ? testEvents(p, p.request_id) : [];
  if (events.length) jobs.push(hubFetch("/v2/laptops/test-events", { method: "POST", body: canonicalJson({ format: "bbtech-test-events/1", events }) }));
  for (const r of await Promise.allSettled(jobs)) {
    const rejected = r.status === "fulfilled" && Array.isArray(r.value.body.rejected) ? r.value.body.rejected.length : 0;
    if (r.status === "rejected" || r.value.status >= 300 || rejected) console.warn(JSON.stringify({ event: "hub_report", request_id: p.request_id, status: r.status === "fulfilled" ? r.value.status : "unreachable", rejected, by: by.id }));
  }
}
