import { REPORT_FORMAT, reportSchema, type AgentReport } from "./report";

/**
 * How the page and the diagnostic agent talk, without a local server or an open port (Safari does not let an https page
 * call http://127.0.0.1 at all):
 *   1. the page opens  bbtechdiag://scan?v=1&n=<nonce>&k=<key>&o=<origin>&m=<identify|diagnose>&b=<browser>
 *   2. the agent reads the hardware and opens  <origin>/agent#v=1&n=<nonce>&s=<hmac>&d=<report>
 * The agent returns only to origins built into it. The page accepts only an answer to a question it asked: the nonce is
 * known, unused and recent, and the HMAC-SHA256 with the one-time key matches. The report is after "#", so it is never
 * sent to any server.
 */
export const SCHEME = "bbtechdiag";
export const PAIRING_MINUTES = 15;
export type ScanMode = "identify" | "diagnose";
export interface Pairing { nonce: string; key: string; inspectionId: string; mode: ScanMode; createdAt: number }

export const b64url = (bytes: Uint8Array) => btoa(Array.from(bytes, (b) => String.fromCharCode(b)).join("")).replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, "");
export function fromB64url(s: string): Uint8Array<ArrayBuffer> {
  if (!/^[A-Za-z0-9_-]*$/.test(s)) throw new Error("not base64url");
  return Uint8Array.from(atob(s.replaceAll("-", "+").replaceAll("_", "/")), (c) => c.charCodeAt(0));
}

export function newPairing(inspectionId: string, mode: ScanMode, now = Date.now()): Pairing {
  return { nonce: b64url(crypto.getRandomValues(new Uint8Array(16))), key: b64url(crypto.getRandomValues(new Uint8Array(32))), inspectionId, mode, createdAt: now };
}

export function browserName(ua: string): string {
  return /Edg\//.test(ua) ? "edge" : /Firefox\//.test(ua) ? "firefox" : /Chrome\//.test(ua) ? "chrome" : /Safari\//.test(ua) ? "safari" : "default";
}

export function launchUrl(p: Pairing, origin: string, browser: string): string {
  return `${SCHEME}://scan?${new URLSearchParams({ v: "1", n: p.nonce, k: p.key, o: origin, m: p.mode, b: browser })}`;
}

export type ReturnResult = { ok: true; report: AgentReport; pairing: Pairing } | { ok: false; reason: string };

export async function readReturn(fragment: string, find: (nonce: string) => Pairing | undefined, now = Date.now()): Promise<ReturnResult> {
  const q = new URLSearchParams(fragment.replace(/^#/, ""));
  const n = q.get("n") ?? "", s = q.get("s") ?? "", d = q.get("d") ?? "";
  if (q.get("v") !== "1" || !n || !s || !d) return { ok: false, reason: "This address does not contain a device report." };
  const pairing = find(n);
  if (!pairing) return { ok: false, reason: "This report does not belong to a scan started in this browser. Use a normal (not private) window and start the scan again." };
  if (now - pairing.createdAt > PAIRING_MINUTES * 60_000) return { ok: false, reason: "This scan was started too long ago. Start it again." };
  try {
    const key = await crypto.subtle.importKey("raw", fromB64url(pairing.key), { name: "HMAC", hash: "SHA-256" }, false, ["verify"]);
    if (!(await crypto.subtle.verify("HMAC", key, fromB64url(s), new TextEncoder().encode(`${n}.${d}`)))) return { ok: false, reason: "The report was changed on the way and was not accepted. Start the scan again." };
    return { ok: true, report: parseReport(new TextDecoder().decode(fromB64url(d))), pairing };
  } catch (e) {
    return { ok: false, reason: e instanceof ReportError ? e.message : "The report could not be read. Start the scan again." };
  }
}

export class ReportError extends Error {}
export function parseReport(json: string): AgentReport {
  let body: unknown;
  try { body = JSON.parse(json); } catch { throw new ReportError("This is not a device report file."); }
  if ((body as { format?: unknown } | null)?.format !== REPORT_FORMAT) throw new ReportError("This report comes from another version of the diagnostic agent. Install the current one.");
  const parsed = reportSchema.safeParse(body);
  if (!parsed.success) throw new ReportError(`The report is not complete (${parsed.error.issues[0]?.path.join(".") ?? "format"}).`);
  return parsed.data;
}
