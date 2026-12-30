import { execFileSync } from "node:child_process";
import { expect, it } from "vitest";
import { buildItmsPayload } from "@/lib/core/payload";
import { inspection, result } from "../fixtures/make";

// Run by diag/contract/hub-check/run.sh: real Hub, real PostgreSQL, real built website, mock ITMS.
const web = "http://localhost:55442", sql = (q: string) => execFileSync("docker", ["exec", `${process.env.name}-pg`, "psql", "-U", "postgres", "-d", "hub", "-Atc", q], { encoding: "utf8" }).trim();
let cookie = "";
const call = async (path: string, body?: unknown) => { const r = await fetch(web + path, { method: body ? "POST" : "GET", headers: { origin: web, cookie, "Content-Type": "application/json" }, body: body ? JSON.stringify(body) : undefined }); cookie = r.headers.get("set-cookie")?.split(";")[0] ?? cookie; return { status: r.status, body: (await r.json()) as any }; };

it("sends through the Hub's permission and credential, and the Hub knows the outcome and every test", async () => {
  expect((await call("/api/login", { id: "T", password: "hub-check-pw" })).status).toBe(200);
  const status = (await call("/api/itms/status")).body; expect(status).toMatchObject({ ready: true, destination: "hub:itms:test" });
  const i = inspection(undefined, [result("Keyboard", "FAIL", { remarks: "Q" }), result("Keyboard", "PASS"), result("Battery", "PASS", { method: "agent", measurements: { health_percent: 87.9 } })]), payload = await buildItmsPayload(i, i.id);
  const sent = (await call("/api/itms/submit", { payload, destination: "" })).body; expect(sent.outcome).toMatchObject({ state: "RECEIVED", traceability: "VERIFIED" }); expect(sent.destination).toBe("hub:itms:test");
  expect(JSON.stringify([status, sent])).not.toContain("test-key");
  await expect.poll(() => sql(`SELECT outcome || '/' || integration_code || '/' || serial_number FROM itms_submissions WHERE request_id = '${i.id}'`), { timeout: 10_000 }).toBe("RECEIVED/itms/C02TEST0Q05D");
  const table = sql("SELECT string_agg(table_name, ',') FROM information_schema.columns WHERE column_name = 'event_id' AND table_schema = 'public'"); console.log("event tables:", table);
  const events = table.split(",").find((t) => /test/.test(t))!;
  await expect.poll(() => sql(`SELECT count(*) FROM ${events}`), { timeout: 10_000 }).toBe("3");
  console.log(sql(`SELECT * FROM ${events} LIMIT 1`).slice(0, 600));
  await call("/api/itms/submit", { payload, destination: "hub:itms:test" }); await new Promise((r) => setTimeout(r, 1500));
  expect(sql(`SELECT count(*) FROM ${events}`)).toBe("3"); expect(sql("SELECT count(*) FROM itms_submissions")).toBe("1");
});

it("stops at once when a Super Admin takes the ITMS website away", async () => {
  sql("UPDATE usb_devices SET integration_code = NULL, itms_submit = false");
  const i = inspection(); i.id = crypto.randomUUID();
  const r = (await call("/api/itms/submit", { payload: await buildItmsPayload(i, i.id), destination: "" })).body; expect(r.outcome).toMatchObject({ state: "PENDING", retryable: false, category: "NOT_PERMITTED" });
});
