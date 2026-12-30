import "server-only";
import { createHash } from "node:crypto";
import { z } from "zod";
import { hasStrongIdentifier, isUuid } from "@/lib/core/identity";
import { APP_VERSION } from "@/lib/core/version";
import type { Destination } from "./destination";

export interface SendOutcome {
  state: "RECEIVED" | "REJECTED" | "PENDING"; category: string; message: string; httpStatus: number | null; retryable: boolean;
  receipt: string; traceability: "VERIFIED" | "UNCONFIRMED" | "MISMATCH" | ""; alreadyReceived: boolean;
}

/** Contract 1.0 as this site may send it. Unknown keys are refused: nothing reaches ITMS that the contract does not name. */
const payloadSchema = z.strictObject({
  schema_version: z.literal("1.0"), request_id: z.string().refine(isUuid), source: z.literal("bbtech-laptop-tool"), tool_version: z.string().regex(/^diag-\d+\.\d+\.\d+$/),
  inspection_date: z.string().regex(/^\d{4}-\d{2}-\d{2}$/), inspection_time: z.string().regex(/^\d{2}:\d{2}:\d{2}$/), overall_result: z.enum(["PASS", "FAIL", "INCOMPLETE"]), tested_by: z.string().min(1).max(120),
  fc_shp: z.enum(["FC", "SHP"]).optional(), updates_request_id: z.string().refine(isUuid).optional(),
  device: z.strictObject({
    brand: z.string().min(1).max(300), model: z.string().min(1).max(300), model_number: z.string().max(300), cpu: z.string().max(300), generation: z.string().max(300), ram: z.string().max(300),
    storage: z.string().max(300), battery_health: z.string().max(300), serial_number: z.string().max(300), system_uuid: z.string().max(300), board_serial: z.string().max(300),
  }),
  system_details: z.object({}).loose(), cpu_details: z.object({}).loose(), memory_details: z.object({}).loose(), storage_device_count: z.number(), storage_devices: z.array(z.object({}).loose()).max(64),
  battery_details: z.object({}).loose(), gpus: z.array(z.object({}).loose()).max(64), display: z.object({}).loose(), peripherals: z.object({}).loose(), condition: z.object({}).loose(), accessories: z.object({}).loose(),
  tests: z.array(z.strictObject({
    test_id: z.string().min(1).max(200), name: z.string().max(200), status: z.enum(["PASS", "FAIL", "WARNING", "NOT TESTED", "COULD NOT CHECK"]), required: z.boolean(), mandatory: z.boolean(),
    notes: z.string().max(20_000), completed_at: z.string().max(40).nullable(),
  })).max(100),
  field_qualities: z.array(z.object({}).loose()).max(200).optional(), details: z.object({}).loose(), bbtech_traceability: z.object({}).loose(), traceability_sha256: z.string().regex(/^[0-9a-f]{64}$/),
});
export type ItmsPayload = z.infer<typeof payloadSchema>;

export function checkPayload(text: string): { ok: true; payload: ItmsPayload } | { ok: false; message: string } {
  let body: unknown;
  try { body = JSON.parse(text); } catch { return { ok: false, message: "The inspection is not valid JSON." }; }
  const parsed = payloadSchema.safeParse(body);
  if (!parsed.success) { const e = parsed.error.issues[0]; return { ok: false, message: `The inspection is not complete: ${e?.path.join(".") || "body"} (${e?.message ?? "invalid"}).` }; }
  const p = parsed.data;
  if (!hasStrongIdentifier(p.device)) return { ok: false, message: "The device has no usable serial number, system UUID or board serial." };
  if (createHash("sha256").update(JSON.stringify((body as ItmsPayload).bbtech_traceability), "utf8").digest("hex") !== p.traceability_sha256) return { ok: false, message: "The evidence record does not match its checksum." };
  return { ok: true, payload: p };
}

/** One attempt. The answer is read as HttpItmsConnector.cs reads it, so both programs treat ITMS alike. */
export async function sendToItms(d: Destination, text: string, p: ItmsPayload): Promise<SendOutcome> {
  const base = { receipt: "", traceability: "" as const, alreadyReceived: false };
  const auth: Record<string, string> =
    d.authType === "BEARER" ? { Authorization: `Bearer ${d.apiKey}` } : d.authType === "BASIC" ? { Authorization: `Basic ${Buffer.from(`${d.authUser}:${d.apiKey}`).toString("base64")}` } : { [d.authHeader]: d.apiKey };
  const started = Date.now();
  let res: Response, body: Record<string, unknown>;
  try {
    res = await fetch(`${d.baseUrl}/api/devices/requests`, {
      method: "POST", body: text, cache: "no-store", redirect: "error", signal: AbortSignal.timeout(d.timeoutMs),
      headers: { "Content-Type": "application/json; charset=utf-8", "User-Agent": `BBTech-LaptopTool/diag-${APP_VERSION}`, ...auth },
    });
    body = ((await res.json().catch(() => null)) as Record<string, unknown> | null) ?? {};
  } catch (e) {
    const timeout = e instanceof Error && e.name === "TimeoutError";
    console.info(JSON.stringify({ event: "itms_send", request_id: p.request_id, status: null, result: timeout ? "TIMEOUT" : "NETWORK_ERROR", ms: Date.now() - started }));
    return { ...base, state: "PENDING", category: timeout ? "TIMEOUT" : "NETWORK_ERROR", httpStatus: null, retryable: true, message: timeout ? "ITMS did not answer in time. It is not known whether the inspection arrived; sending it again is safe." : "ITMS could not be reached. The inspection is kept and tried again." };
  }
  const s = res.status, code = typeof body.code === "string" && /^[A-Za-z0-9_]{1,40}$/.test(body.code) ? body.code : "";
  // The log holds the outcome only: never the key, the address, the answer's text or anything about the device.
  console.info(JSON.stringify({ event: "itms_send", request_id: p.request_id, status: s, code: code || "NONE", ms: Date.now() - started }));
  const problems = Array.isArray(body.problems) ? body.problems.filter((x): x is string => typeof x === "string").slice(0, 10).join(" ") : "";
  const text1 = [typeof body.error === "string" ? body.error : typeof body.message === "string" ? body.message : "", problems].filter(Boolean).join(": ").slice(0, 1000);

  if (res.ok) {
    if (body.success === false || typeof body.status !== "string" && typeof body.request_no !== "number" && body.success !== true)
      return { ...base, state: "PENDING", category: "UNEXPECTED_ANSWER", httpStatus: s, retryable: false, message: "ITMS answered without confirming the inspection. It is not marked as received." };
    const no = typeof body.request_no === "number" ? body.request_no : 0, already = body.status === "already_received";
    const echo = typeof body.traceability_sha256 === "string" ? body.traceability_sha256.toLowerCase() : "";
    if (echo && echo !== p.traceability_sha256)
      return { ...base, state: "REJECTED", category: "TRACEABILITY_MISMATCH", httpStatus: s, retryable: false, traceability: "MISMATCH", receipt: no ? `Request #${no}` : "", message: `ITMS stored a different evidence record than the one sent${no ? ` (Request #${no})` : ""}. Ask an administrator to check that request.` };
    return { state: "RECEIVED", category: "", httpStatus: s, retryable: false, alreadyReceived: already, traceability: echo ? "VERIFIED" : "UNCONFIRMED", receipt: no ? `Request #${no}` : "Received", message: no ? `${already ? "Already received by" : "Queued in"} ITMS as Request #${no}.` : "Received by ITMS." };
  }
  if (s === 401 || s === 403) return { ...base, state: "PENDING", category: "UNAUTHORIZED", httpStatus: s, retryable: false, message: "ITMS did not accept this website's key. An administrator must check the ITMS connection. The inspection is kept." };
  if (s === 400 || s === 413 || s === 422) return { ...base, state: "REJECTED", category: code || "REJECTED", httpStatus: s, retryable: false, message: text1 || `ITMS refused the inspection (HTTP ${s}).` };
  const retryable = [408, 429, 500, 502, 503, 504].includes(s);
  return { ...base, state: "PENDING", category: code || `HTTP_${s}`, httpStatus: s, retryable, message: `${retryable ? "ITMS is temporarily unavailable" : "ITMS gave an unexpected answer"} (HTTP ${s})${text1 ? `: ${text1}` : ""}. The inspection is kept and tried again.` };
}
