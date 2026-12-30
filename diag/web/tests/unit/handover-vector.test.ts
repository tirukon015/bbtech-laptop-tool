import { existsSync, readFileSync } from "node:fs";
import { expect, it } from "vitest";
import { capabilitiesOf } from "@/lib/core/capabilities";
import { fromB64url, launchUrl, newPairing, parseReport, readReturn } from "@/lib/core/pairing";

/** The same example is in macos-agent/Tests/AgentCoreTests: both sides must agree on it. */
it("signs as the macOS agent does", async () => {
  const key = await crypto.subtle.importKey("raw", fromB64url("A".repeat(43)), { name: "HMAC", hash: "SHA-256" }, false, ["verify"]);
  expect(await crypto.subtle.verify("HMAC", key, fromB64url("L73MfcBR9v_OHeDxEfBHA1DoZiLVWkXz30E_bSvf0MU"), new TextEncoder().encode("AAAAAAAAAAAAAAAAAAAAAA.eyJhIjoiw7w_PiJ9"))).toBe(true);
});

/** On a Mac (GitHub Actions): AGENT_BIN is the built agent. It answers a real question and this page's own code reads the answer. */
it.skipIf(!process.env.AGENT_BIN)("reads the built agent's answer on this Mac", async () => {
  const { execFileSync } = await import("node:child_process");
  expect(existsSync(process.env.AGENT_BIN!)).toBe(true);
  const p = newPairing("id", "diagnose"), out = execFileSync(process.env.AGENT_BIN!, ["--print-answer", launchUrl(p, "https://diag.bbtech.com.my", "safari")], { encoding: "utf8", timeout: 170_000, maxBuffer: 1 << 24 }).trim();
  const r = await readReturn(new URL(out).hash, (n) => (n === p.nonce ? p : undefined));
  if (!r.ok) throw new Error(r.reason);
  expect(r.report.agent.platform).toBe("macos"); expect(r.report.system.model_identifier).toBeTruthy(); expect(r.report.cpu.name).toBeTruthy(); expect(r.report.memory.total_bytes).toBeGreaterThan(1e9);
  expect(r.report.storage.length).toBeGreaterThan(0); expect(r.report.diagnostics.map((d) => d.id).sort()).toEqual(["Cpu", "Memory", "StoragePerformance", "Thermal"]);
  expect(r.report.diagnostics.find((d) => d.id === "Memory")!.measurements.tested_mb).toBeGreaterThan(100);
  const shown = structuredClone(r.report); for (const k of ["serial_number", "system_uuid", "computer_name"] as const) if (shown.system[k]) shown.system[k] = "(present)";
  console.log(JSON.stringify(shown, null, 1), capabilitiesOf(r.report));
  expect(() => execFileSync(process.env.AGENT_BIN!, ["--print-answer", launchUrl(p, "https://evil.test", "safari")], { stdio: "pipe" })).toThrow();
}, 180_000);
