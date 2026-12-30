import { readFileSync } from "node:fs";
import { createHash } from "node:crypto";
import { describe, expect, it } from "vitest";
import { buildItmsPayload } from "@/lib/core/payload";
import { identityHashes } from "@/lib/core/traceability";
import { canonicalJson } from "@/lib/core/hash";
import { inspection, macs, result } from "../fixtures/make";

const read = (path: string) => JSON.parse(readFileSync(new URL(`../../../${path}`, import.meta.url), "utf8"));
/** Written by BBTech.Core (the Windows tool), see diag/contract/generate.sh. */
const windows = read("contract/windows-reference-payload.json");

function sameMac() {
  const i = inspection(macs.macbookProM1(), [
    result("Display", "PASS", { detail: "Patterns viewed 5/5", completedAt: "2026-12-30T10:16:30" }), result("ScreenColour", "PASS", { completedAt: "2026-12-30T10:17:30" }),
    result("Keyboard", "FAIL", { detail: "78/79 keys", remarks: "Q does not respond", completedAt: "2026-12-30T10:18:30" }), result("Touchpad", "PASS", { completedAt: "2026-12-30T10:19:30" }),
    result("Speaker", "WARNING", { remarks: "Left channel quiet", completedAt: "2026-12-30T10:20:30" }), result("Battery", "PASS", { detail: "Health 87%, 143 cycles", completedAt: "2026-12-30T10:21:30" }),
    result("Bluetooth", "NOT AVAILABLE", { completedAt: "2026-12-30T10:22:30" }),
  ]);
  i.condition = { ...i.condition, screen: "No damage", lid_cover: "Light scratches", hinges: "Firm" };
  i.grade = "Grade B"; i.remarks = "Clean machine."; i.salesChannel = "FC";
  i.accessories = { ...i.accessories, charger_included: true, charger_wattage: 61, connector_type: "USB-C" };
  return i;
}
const build = async (i = sameMac()) => JSON.parse(await buildItmsPayload(i, i.id));

describe("ITMS payload against the Windows tool's own output", () => {
  it("has the same keys in the same order at every level, plus only the traceability record", async () => {
    const mine = await build();
    expect(Object.keys(mine)).toEqual([...Object.keys(windows), "bbtech_traceability", "traceability_sha256"]);
    const shape = (v: any): any => (Array.isArray(v) ? (v.length ? [shape(v[0])] : []) : v && typeof v === "object" ? Object.fromEntries(Object.entries(v).map(([k, x]) => [k, shape(x)])) : 0);
    for (const key of Object.keys(windows)) expect(JSON.stringify(shape(mine[key])), key).toBe(JSON.stringify(shape(windows[key])));
  });

  it("has the same values for the same computer", async () => {
    const mine = await build();
    const byId = (l: any[]) => [...l].sort((a, b) => a.test_id.localeCompare(b.test_id));
    for (const key of Object.keys(windows)) {
      if (key === "tests") expect(byId(mine.tests)).toEqual(byId(windows.tests));
      else expect(mine[key], key).toEqual(windows[key]);
    }
  });

  it("gives a computer the same identity hashes and fingerprint", async () => {
    const id = read("contract/windows-reference-identity.json");
    expect(await identityHashes("Apple", "C02TEST0Q05D", "6A3F2C10-1B2D-51B2-A85C-D5A1A3B0C9E1", null)).toEqual({ ...id, board: null });
  });

  it("hashes the traceability record the way ITMS checks it", async () => {
    const mine = await build();
    expect(createHash("sha256").update(JSON.stringify(mine.bbtech_traceability), "utf8").digest("hex")).toBe(mine.traceability_sha256);
  });

  it("writes canonical JSON exactly as the Hub hashes it", () => {
    for (const file of ["normal-attempt", "repair-row", "repeated-three-attempts"]) {
      for (const e of read(`../tests/fixtures/test-events/${file}.json`).events) {
        const keys = ["event_id", "deleted", "deletes_event_id", "test_id", "test_name", "status", "department", "comment", "details", "tester", "tester_source", "operator", "started_at", "completed_at"];
        expect(createHash("sha256").update(canonicalJson(Object.fromEntries(keys.map((k) => [k, e[k]])))).digest("hex")).toBe(e.content_sha256);
      }
    }
  });
});
