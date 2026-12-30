import { describe, expect, it } from "vitest";
import { applyReport } from "@/lib/core/apply-report";
import { capabilitiesOf } from "@/lib/core/capabilities";
import { driveVerdict } from "@/lib/core/health";
import { checklistOf, overallOf, sendProblems, detectedFields } from "@/lib/core/inspection";
import { blockedReason, suggestionFor } from "@/lib/core/tests";
import { b64url, launchUrl, newPairing, PAIRING_MINUTES, parseReport, readReturn } from "@/lib/core/pairing";
import { buildItmsPayload } from "@/lib/core/payload";
import { keyboardEvidence, keyRows } from "@/components/tools/keys";
import { inspection, m1Raw, macs, report, result } from "../fixtures/make";

const item = (i: ReturnType<typeof inspection>, id: string) => checklistOf(i).find((t) => t.id === id)!;

describe("device-specific checklists", () => {
  it.each([["macbookProM1", "MacBook Pro", "yes"], ["macbookAirM2", "MacBook Air", "yes"], ["macbookProIntel", "MacBook Pro", "yes"], ["imacM3", "iMac", "no"], ["imacIntel", "iMac", "no"], ["macMiniM2", "Mac mini", "no"], ["macStudio", "Mac Studio", "no"]] as const)("%s", (name, kind, battery) => {
    const i = inspection(macs[name]()), c = capabilitiesOf(i.report);
    expect([c.kind, c.battery]).toEqual([kind, battery]);
    expect(item(i, "Battery").applicable).toBe(battery === "yes");
    expect(item(i, "Custom:Charging").applicable).toBe(battery === "yes");
    expect(item(i, "Touchpad").applicable).toBe(battery === "yes");
  });
  it("sends no battery test and an unsupported note for an iMac", async () => {
    const p = JSON.parse(await buildItmsPayload(inspection(macs.imacM3()), crypto.randomUUID()));
    expect(p.tests.map((t: any) => t.test_id)).not.toContain("Battery");
    expect(p.battery_details.present).toBe(false);
    expect(p.field_qualities).toContainEqual(expect.objectContaining({ field: "Battery health", status: "UNSUPPORTED" }));
    expect(p.bbtech_traceability.battery).toBe("NOT_PRESENT");
  });
  it("does not require a Mac mini's separate monitor and keyboard", () => {
    const i = inspection(macs.macMiniM2());
    expect(checklistOf(i).filter((t) => t.required).map((t) => t.id)).toEqual(["Storage"]);
    expect(item(i, "Camera").applicable).toBe(false);
  });
  it("knows a 2022 or later Mac by its identifier alone, and never guesses an unknown one", () => {
    const named = (id: string) => capabilitiesOf(report((r) => Object.assign(r.system, { model_name: null, marketing_name: null, model_identifier: id, chassis: "unknown" }))).kind;
    expect([named("Mac14,2"), named("Mac14,3"), named("Mac99,1")]).toEqual(["MacBook Air", "Mac mini", "Unknown"]);
  });
  it("keeps the battery test for a laptop whose battery is missing", () => {
    const i = inspection(report((r) => { r.battery = { present: false }; }));
    expect(item(i, "Battery").required).toBe(true);
    expect(suggestionFor("Battery", i.report)!.status).toBe("MANUAL VERIFICATION REQUIRED");
  });
});

describe("results", () => {
  const required = ["Display", "ScreenColour", "Keyboard", "Touchpad", "Battery", "Storage"];
  it("follows the Windows overall rule", () => {
    const pass = required.map((id) => result(id, "PASS"));
    expect(overallOf(inspection())).toBe("INCOMPLETE");
    expect(overallOf(inspection(undefined, pass))).toBe("PASS");
    expect(overallOf(inspection(undefined, [...pass, result("Camera", "WARNING")]))).toBe("PASS");
    expect(overallOf(inspection(undefined, [...pass, result("Camera", "NOT AVAILABLE")]))).toBe("INCOMPLETE");
    expect(overallOf(inspection(undefined, [...pass, result("Camera", "MANUAL VERIFICATION REQUIRED")]))).toBe("INCOMPLETE");
    expect(overallOf(inspection(undefined, [result("Camera", "FAIL")]))).toBe("FAIL");
  });
  it("refuses a battery or storage pass that nothing measured", () => {
    const none = report((r) => { r.battery.full_charge_capacity_mah = null; r.storage[0].raw_health = {}; r.storage[0].smart_status = null; });
    expect(blockedReason("Battery", "PASS", none)).toMatch(/could not be measured/);
    expect(blockedReason("Storage", "PASS", none)).toMatch(/could not be measured/);
    expect(blockedReason("Battery", "NOT AVAILABLE", macs.macbookProM1())).toMatch(/was measured/);
  });
  it.each([[5044, "PASS"], [4036, "PASS"], [4030, "WARNING"], [3000, "FAIL"]])("battery with %i of 5044 mAh gives %s", (full, status) => {
    expect(suggestionFor("Battery", report((r) => { r.battery.full_charge_capacity_mah = full; }))!.status).toBe(status);
  });
  it("suggests nothing for a check the agent did not perform", () => {
    const r = report((x) => { x.diagnostics = []; });
    for (const id of ["Ram", "Custom:Processor load", "Custom:Storage speed", "Custom:Thermal and stability", "Keyboard", "WiFi"]) expect(suggestionFor(id, r)).toBeNull();
  });
  it("judges drives from what they report", () => {
    const drive = (h: Record<string, string>, smart: string | null = "Verified") => driveVerdict(report((r) => { r.storage[0].raw_health = h; r.storage[0].smart_status = smart; }).storage[0]!).status;
    expect([drive({ percentage_used: "3" }), drive({ percentage_used: "30" }), drive({ percentage_used: "90" }), drive({ percentage_used: "3" }, "Failing"), drive({}), drive({}, null)]).toEqual(["Healthy", "Warning", "Critical", "Critical", "Healthy", "Unknown"]);
  });
  it("needs an identifier before sending", () => {
    expect(sendProblems(inspection())).toEqual([]);
    expect(sendProblems(inspection(report((r) => { r.system.serial_number = "To Be Filled By O.E.M."; r.system.system_uuid = null; })))[0]).toMatch(/serial number is missing/);
  });
  it("names an Intel iMac's processor and drive", () => {
    expect(detectedFields(macs.imacIntel())).toMatchObject({ brand: "Apple", model: "iMac", storage: "1 TB HDD", battery_health: "Unknown" });
  });
  it("counts keys, and wants all but the optional ones", () => {
    const rows = keyRows("macos", false), need = rows.flat().filter((k) => !k.optional).map((k) => k.code);
    expect(keyboardEvidence(rows, new Set(need)).ready).toBe(true);
    const e = keyboardEvidence(rows, new Set(need.filter((c) => c !== "KeyQ")));
    expect(e.ready).toBe(false); expect(e.measurements.keys_missing).toBe("KeyQ");
  });
  it("never mixes two computers in one inspection", () => {
    const i = inspection(), other = report((r) => { r.system.serial_number = "C02OTHER0001"; });
    expect(applyReport(i, other, "agent").ok).toBe(false);
    expect(applyReport({ ...i, report: other, corrections: { serial_number: "C02TEST0Q05D" } }, i.report, "agent").ok).toBe(true);
  });
  it("keeps earlier checks when only the hardware is read again", () => {
    const r = applyReport(inspection(), report((x) => { x.diagnostics = []; }), "agent");
    expect(r.ok && r.inspection.report.diagnostics.length).toBe(2);
  });
});

describe("agent hand-over", () => {
  async function answer(p: ReturnType<typeof newPairing>, body: unknown = m1Raw(), keyText = p.key) {
    const enc = new TextEncoder(), d = b64url(enc.encode(JSON.stringify(body)));
    const key = await crypto.subtle.importKey("raw", Buffer.from(keyText, "base64url"), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
    return `#v=1&n=${p.nonce}&s=${b64url(new Uint8Array(await crypto.subtle.sign("HMAC", key, enc.encode(`${p.nonce}.${d}`))))}&d=${d}`;
  }
  const p = newPairing("id", "diagnose"), find = (n: string) => (n === p.nonce ? p : undefined);
  it("accepts the answer to its own question, with any characters", async () => {
    const raw = m1Raw(); raw.system.computer_name = "Aisyah’s Mac 测试";
    const r = await readReturn(await answer(p, raw), find);
    expect(r.ok && r.report.system.computer_name).toBe("Aisyah’s Mac 测试");
  });
  it("refuses a wrong key, a changed report, an unknown question and an old one", async () => {
    const good = await answer(p);
    expect((await readReturn(await answer(p, m1Raw(), newPairing("x", "identify").key), find)).ok).toBe(false);
    expect((await readReturn(good.replace(/d=.{40}/, `d=${"A".repeat(40)}`), find)).ok).toBe(false);
    expect((await readReturn(good, () => undefined)).ok).toBe(false);
    expect((await readReturn(good, find, p.createdAt + PAIRING_MINUTES * 60_000 + 1)).ok).toBe(false);
    expect((await readReturn("#v=1", find)).ok).toBe(false);
  });
  it("asks the agent with a custom address that names its own origin", () => {
    const u = new URL(launchUrl(p, "https://diag.bbtech.com.my", "safari"));
    expect([u.protocol, u.searchParams.get("o"), u.searchParams.get("m")]).toEqual(["bbtechdiag:", "https://diag.bbtech.com.my", "diagnose"]);
  });
  it("explains a file that is not a report", () => {
    expect(() => parseReport("{}")).toThrow(/another version/); expect(() => parseReport("x")).toThrow(/not a device report/);
  });
});
