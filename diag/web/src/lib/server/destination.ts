import "server-only";
import { createHash } from "node:crypto";
import { APP_VERSION } from "@/lib/core/version";
import { safeBaseUrl } from "./env";

/**
 * Where ITMS is and with which key. Two sources:
 *   Hub mode (HUB_BASE_URL + HUB_USB_KEY): this site is registered in the Inspection Hub like a USB. The Hub decides whether
 *     it may send and hands over the address and key, exactly as for the Windows tool. A Super Admin can stop it there.
 *   Direct mode (ITMS_BASE_URL + ITMS_API_KEY): the key is a secret of this deployment.
 * The key stays in this server's memory and is never logged or sent to a browser.
 */
export interface Destination {
  baseUrl: string; apiKey: string; authType: "API_KEY" | "BEARER" | "BASIC"; authHeader: string; authUser: string; timeoutMs: number;
  /** Which ITMS this is, for the screen and to keep a waiting request with the website it was made for. */
  id: string; label: string;
}
export type DestinationResult = { ok: true; destination: Destination } | { ok: false; code: string; message: string; retryable: boolean };

const fail = (code: string, message: string, retryable = false): DestinationResult => ({ ok: false, code, message, retryable });

export const hubConfig = () => {
  const base = safeBaseUrl(process.env.HUB_BASE_URL), key = process.env.HUB_USB_KEY?.trim();
  return base && key ? { base, key } : null;
};
export const configuredMode = (): "hub" | "direct" | "none" =>
  hubConfig() ? "hub" : safeBaseUrl(process.env.ITMS_BASE_URL) && process.env.ITMS_API_KEY?.trim() ? "direct" : "none";

/** The Hub asks every caller which computer it is. This deployment is one, always the same. */
export const hubComputerId = () => createHash("sha256").update("bbtech-diag-server/1").digest("hex");

export async function hubFetch(path: string, init: { method?: string; body?: string } = {}): Promise<{ status: number; body: Record<string, unknown> }> {
  const hub = hubConfig();
  if (!hub) throw new Error("The Hub is not configured.");
  const res = await fetch(hub.base + path, {
    method: init.method ?? "GET", body: init.body, cache: "no-store", redirect: "error", signal: AbortSignal.timeout(10_000),
    headers: {
      Accept: "application/json", "X-BBTech-Api-Key": hub.key, "X-BBTech-Computer": hubComputerId(), "X-BBTech-Computer-Name": "BBTECH DIAG server",
      "X-BBTech-Computer-Model": "Web application", "X-BBTech-App-Version": `diag-${APP_VERSION}`, ...(init.body && { "Content-Type": "application/json" }),
    },
  });
  return { status: res.status, body: ((await res.json().catch(() => null)) as Record<string, unknown> | null) ?? {} };
}

const str = (v: unknown) => (typeof v === "string" ? v.trim() : "");
/** The Hub's last yes. It counts for the hours the Hub allows, so a short Hub outage does not stop sending. */
let confirmed: { destination: Destination; sha256: string; until: number; hub: string } | null = null;
export const forgetCredential = () => { confirmed = null; };

async function fromHub(now: number): Promise<DestinationResult> {
  const hub = hubConfig()!.base + "|" + hubConfig()!.key;
  if (confirmed?.hub !== hub) confirmed = null;
  try {
    const p = await hubFetch("/v2/itms/permission");
    if (p.status >= 500) throw new Error(`Hub ${p.status}`);
    if (p.status !== 200) { confirmed = null; return fail(str(p.body.error) || "HUB_REFUSED", str(p.body.message) || "The Inspection Hub did not accept this website's registration."); }
    if (p.body.allowed !== true) { confirmed = null; return fail(str(p.body.reason) || "NOT_PERMITTED", str(p.body.message) || "The Inspection Hub does not allow this website to send to ITMS."); }
    const until = now + Math.max(1, Math.min(720, Number(p.body.valid_hours) || 24)) * 3600_000;
    const sha256 = str(p.body.sha256);
    if (confirmed && sha256 && confirmed.sha256 === sha256) { confirmed.until = until; return { ok: true, destination: confirmed.destination }; }
    const c = await hubFetch("/v2/itms/credential");
    if (c.status >= 500) throw new Error(`Hub ${c.status}`);
    const baseUrl = safeBaseUrl(str(c.body.base_url)), apiKey = str(c.body.api_key);
    if (c.status !== 200 || !apiKey) return fail(str(c.body.error) || "NO_CREDENTIAL", str(c.body.message) || "The Inspection Hub gave no ITMS connection.");
    if (!baseUrl) return fail("INSECURE_ADDRESS", "The ITMS address in the Inspection Hub does not use HTTPS. Nothing was sent.");
    const type = str(c.body.auth_type).toUpperCase(), header = str(c.body.auth_header), environment = str(c.body.environment), profile = str(c.body.profile);
    confirmed = {
      hub, sha256: str(c.body.sha256) || sha256, until,
      destination: {
        baseUrl, apiKey, authType: type === "BEARER" || type === "BASIC" ? type : "API_KEY", authHeader: /^[A-Za-z0-9-]{1,60}$/.test(header) ? header : "x-itms-api-key", authUser: str(c.body.auth_user),
        timeoutMs: Math.max(3, Math.min(60, Number(c.body.timeout_seconds) || 15)) * 1000, id: `hub:${profile}:${environment}`, label: `${str(c.body.profile_name) || "ITMS"}${environment ? ` (${environment.toUpperCase()})` : ""}`,
      },
    };
    return { ok: true, destination: confirmed.destination };
  } catch {
    if (confirmed && now < confirmed.until) return { ok: true, destination: confirmed.destination };
    return fail("HUB_UNREACHABLE", "The Inspection Hub could not be reached to confirm that this website may send. The inspection is kept and tried again.", true);
  }
}

export async function destination(now = Date.now()): Promise<DestinationResult> {
  const mode = configuredMode();
  if (mode === "hub") return fromHub(now);
  if (mode === "none") return fail("NOT_CONFIGURED", "The connection to ITMS is not set up yet. Inspections are kept until an administrator sets it up.", true);
  const environment = process.env.ITMS_ENVIRONMENT?.trim() || "production";
  const baseUrl = safeBaseUrl(process.env.ITMS_BASE_URL)!;
  return { ok: true, destination: { baseUrl, apiKey: process.env.ITMS_API_KEY!.trim(), authType: "API_KEY", authHeader: "x-itms-api-key", authUser: "", timeoutMs: 15_000, id: `direct:${new URL(baseUrl).host}:${environment}`, label: `ITMS (${environment.toUpperCase()})` } };
}
