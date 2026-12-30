import { hostAllowed } from "@/lib/core/host";
import { randomBytes, scryptSync } from "node:crypto";
import { afterAll, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { buildItmsPayload } from "@/lib/core/payload";
import { configuredMode, destination, forgetCredential } from "@/lib/server/destination";
import { safeBaseUrl } from "@/lib/server/env";
import { sameOrigin, tooMany, countAttempt, readLimited } from "@/lib/server/http";
import { checkPayload, sendToItms, type ItmsPayload } from "@/lib/server/itms";
import { authenticate, createToken, readToken } from "@/lib/server/session";
import { testEvents } from "@/lib/server/hub-report";
import { inspection, result } from "../fixtures/make";
import { mockItms, TEST_KEY } from "../fixtures/mock-itms.mjs";

vi.mock("next/headers", () => ({ cookies: async () => ({ get: () => undefined }) }));
const itms = mockItms();
let base = "", log: string[] = [];
beforeAll(async () => { base = await itms.listen(); });
afterAll(() => itms.close());
beforeEach(() => { vi.unstubAllEnvs(); forgetCredential(); itms.state.mode = "ok"; log = []; for (const m of ["info", "warn", "error"] as const) vi.spyOn(console, m).mockImplementation((x) => { log.push(String(x)); }); });

const user = (id: string, name: string, pw: string) => { const s = randomBytes(16); return { id, name, hash: `scrypt$32768$8$1$${s.toString("base64url")}$${scryptSync(pw, s, 32, { N: 32768, r: 8, p: 1, maxmem: 1 << 27 }).toString("base64url")}` }; };
const one = user("BBE-0001", "Inspector One", "correct horse");

describe("sign-in", () => {
  beforeEach(() => { vi.stubEnv("DIAG_USERS", JSON.stringify([one])); vi.stubEnv("SESSION_SECRET", "s".repeat(40)); });
  it("accepts the right password only", async () => {
    expect((await authenticate("bbe-0001", "correct horse"))?.name).toBe("Inspector One");
    expect(await authenticate("BBE-0001", "wrong")).toBeNull();
    expect(await authenticate("nobody", "correct horse")).toBeNull();
  });
  it("ends a session when it expires, is changed, or the password or secret changes", () => {
    const { token } = createToken(one);
    expect(readToken(token)?.id).toBe("BBE-0001");
    expect(readToken(token, Date.now() + 13 * 3600_000)).toBeNull();
    expect(readToken(token.replace(/^./, "X"))).toBeNull();
    expect(readToken(undefined)).toBeNull();
    vi.stubEnv("DIAG_USERS", JSON.stringify([user("BBE-0001", "Inspector One", "new password")]));
    expect(readToken(token)).toBeNull();
    vi.stubEnv("DIAG_USERS", JSON.stringify([one])); vi.stubEnv("SESSION_SECRET", "t".repeat(40));
    expect(readToken(token)).toBeNull();
    vi.stubEnv("SESSION_SECRET", "short"); expect(() => createToken(one)).toThrow();
  });
  it("brakes repeated attempts and checks the origin and size", async () => {
    for (let n = 0; n < 8; n++) countAttempt("k"); expect(tooMany("k", 8, 1000)).toBe(true); expect(tooMany("k", 8, 1000, Date.now() + 2000)).toBe(false);
    const req = (origin?: string) => new Request("https://diag.test/api", { method: "POST", body: "12345", headers: { host: "diag.test", ...(origin && { origin }) } });
    expect([sameOrigin(req("https://diag.test")), sameOrigin(req("https://evil.test")), sameOrigin(req())]).toEqual([true, false, false]);
    vi.stubEnv("DIAG_HOST", "diag.bbtech.com.my"); expect(sameOrigin(req("https://diag.test"))).toBe(false);
    expect(["diag.bbtech.com.my", "DIAG.bbtech.com.my", "localhost:3120", "127.0.0.1:3120", "diag.bbtech.com.my.evil.test", "localhost.evil.test", "other.test", null].map((h) => hostAllowed(h))).toEqual([true, true, true, true, false, false, false, false]); vi.unstubAllEnvs();
    expect(await readLimited(req(), 5)).toBe("12345"); expect(await readLimited(req(), 4)).toBeNull();
  });
});

const text = async (change: (p: any) => void = () => {}) => { const p = JSON.parse(await buildItmsPayload(inspection(undefined, [result("Keyboard", "FAIL", { remarks: "Q" })]), crypto.randomUUID())); change(p); return JSON.stringify(p); };
const parsed = (t: string) => { const c = checkPayload(t); if (!c.ok) throw new Error(c.message); return c.payload; };
const to = (over = {}) => ({ baseUrl: base, apiKey: TEST_KEY, authType: "API_KEY" as const, authHeader: "x-itms-api-key", authUser: "", timeoutMs: 1000, id: "t", label: "t", ...over });
const send = async (t: string, over = {}) => sendToItms(to(over), t, parsed(t));

describe("sending to ITMS", () => {
  it("delivers the exact text once, and a repeat is recognised", async () => {
    const t = await text(), first = await send(t), second = await send(t);
    expect(first).toMatchObject({ state: "RECEIVED", traceability: "VERIFIED", alreadyReceived: false }); expect(first.receipt).toMatch(/^Request #/);
    expect(second).toMatchObject({ state: "RECEIVED", alreadyReceived: true, receipt: first.receipt });
    expect(itms.state.requests.at(-1)!.text).toBe(t);
  });
  it.each([["503", "PENDING", true, "HTTP_503"], ["401", "PENDING", false, "UNAUTHORIZED"], ["422", "REJECTED", false, "REJECTED"], ["mismatch", "REJECTED", false, "TRACEABILITY_MISMATCH"], ["lost", "PENDING", true, "NETWORK_ERROR"], ["html", "PENDING", false, "UNEXPECTED_ANSWER"]])("answer %s gives %s", async (mode, state, retryable, category) => {
    itms.state.mode = mode;
    expect(await send(await text())).toMatchObject({ state, retryable, category });
  });
  it("reports an unreachable ITMS as retryable, and logs neither key nor device", async () => {
    expect(await send(await text(), { baseUrl: "http://127.0.0.1:1" })).toMatchObject({ state: "PENDING", retryable: true, category: "NETWORK_ERROR" });
    await send(await text());
    expect(log.length).toBeGreaterThan(0); expect(log.join()).not.toMatch(new RegExp(`${TEST_KEY}|C02TEST|127\\.0\\.0\\.1`));
  });
  it("refuses payloads that are not a DIAG inspection", async () => {
    const bad = async (f: (p: any) => void) => checkPayload(await text(f)).ok;
    expect(await bad(() => {})).toBe(true);
    expect(await bad((p) => { p.source = "manual"; })).toBe(false);
    expect(await bad((p) => { p.request_id = "1"; })).toBe(false);
    expect(await bad((p) => { p.extra = 1; })).toBe(false);
    expect(await bad((p) => { p.bbtech_traceability.identity = {}; })).toBe(false);
    expect(await bad((p) => { p.device.serial_number = "Unknown"; p.device.system_uuid = ""; })).toBe(false);
  });
});

describe("where to send", () => {
  it("accepts https, and http only on this computer", () => {
    expect(["https://a.test/x/", "http://a.test", "http://127.0.0.1:1", "https://u:p@a.test", "nonsense", undefined].map(safeBaseUrl)).toEqual(["https://a.test/x", null, "http://127.0.0.1:1", null, null, null]);
  });
  it("keeps inspections when nothing is configured", async () => { expect(configuredMode()).toBe("none"); expect(await destination()).toMatchObject({ ok: false, retryable: true }); });
  it("asks the Hub every time, obeys a no, and bridges a short outage only", async () => {
    vi.stubEnv("HUB_BASE_URL", "https://hub.test"); vi.stubEnv("HUB_USB_KEY", "usb-key");
    let answer: "yes" | "no" | "down" = "yes"; const paths: string[] = [];
    vi.stubGlobal("fetch", async (url: string, init: any) => {
      paths.push(new URL(url).pathname); expect(init.headers["X-BBTech-Api-Key"]).toBe("usb-key");
      if (answer === "down") throw new TypeError("network");
      if (url.endsWith("/permission")) return Response.json(answer === "yes" ? { allowed: true, valid_hours: 2, sha256: "a" } : { allowed: false, reason: "NOT_ASSIGNED", message: "Not allowed." });
      return Response.json({ base_url: "https://itms.test", api_key: "k", auth_type: "API_KEY", auth_header: "x-itms-api-key", profile: "main", profile_name: "ITMS", environment: "test", timeout_seconds: 15, sha256: "a" });
    });
    try {
      const now = Date.now();
      expect(await destination(now)).toMatchObject({ ok: true, destination: { id: "hub:main:test", apiKey: "k" } });
      await destination(now); expect(paths.filter((p) => p.endsWith("credential")).length).toBe(1); expect(paths.filter((p) => p.endsWith("permission")).length).toBe(2);
      answer = "down"; expect((await destination(now + 3600_000)).ok).toBe(true); expect(await destination(now + 3 * 3600_000)).toMatchObject({ ok: false, code: "HUB_UNREACHABLE", retryable: true });
      answer = "no"; expect(await destination(now)).toMatchObject({ ok: false, code: "NOT_ASSIGNED", retryable: false });
      answer = "down"; expect((await destination(now)).ok).toBe(false);
    } finally { vi.unstubAllGlobals(); }
  });
  it("reports each test attempt to the Hub as an event", async () => {
    const p = parsed(await text()) as ItmsPayload, [e] = testEvents(p, p.request_id);
    expect(e).toMatchObject({ test_id: "Keyboard", status: "FAIL", laptop: { identity_key: "serial:APPLE:C02TEST0Q05D" } }); expect(e!.content_sha256).toMatch(/^[0-9a-f]{64}$/);
  });
});
