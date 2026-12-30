// Checks a deployed BBTECH DIAG with WebKit (Safari's engine; BROWSER=chromium for http://localhost) and simulated hardware data.
// Usage: BASE=https://... ID=... PASSWORD=... node scripts/live-check.mjs      Where ITMS is connected it runs only with
// STAGING=1 and only when that ITMS calls itself STAGING: it then sends one computer named TEST, and sends it again to prove there is no duplicate.
import { readFileSync } from "node:fs";
import { chromium, webkit } from "@playwright/test";
const { BASE, ID, PASSWORD } = process.env, health = await (await fetch(BASE + "/api/health")).json();
const staging = process.env.STAGING === "1" && health.itms !== "not configured";
if (health.itms !== "not configured" && !staging) { console.error("ITMS is connected here: this check would send made-up data. Stopped."); process.exit(1); }
const report = JSON.parse(readFileSync(new URL("../tests/fixtures/macbook-pro-m1.json", import.meta.url), "utf8"));
if (staging) Object.assign(report.system, { serial_number: "DIAGTEST" + Date.now().toString(36).toUpperCase(), system_uuid: crypto.randomUUID().toUpperCase() });
const browser = await (process.env.BROWSER === "chromium" ? chromium : webkit).launch(), page = await browser.newPage(), errors = [], sizes = [];
page.on("console", (m) => m.type() === "error" && !/401/.test(m.text()) && errors.push(m.text())); page.on("pageerror", (e) => errors.push(e.message));
page.on("response", async (r) => { if (r.url().startsWith(BASE)) sizes.push(Number(r.headers()["content-length"] ?? 0)); });
const step = async (name, f) => { const t = Date.now(); await f(); console.log(`ok  ${name} (${Date.now() - t} ms)`); };
try {
  await step("sign-in page opens", async () => { await page.goto(BASE); await page.getByLabel("Inspector ID").waitFor(); });
  await step("sign in", async () => { await page.getByLabel("Inspector ID").fill(ID); await page.getByLabel("Password").fill(PASSWORD); await page.getByRole("button", { name: "Sign in" }).click(); await page.getByRole("button", { name: "Start inspection" }).waitFor(); });
  await step("import a simulated MacBook", async () => { await page.getByRole("button", { name: "Start inspection" }).click(); await page.locator("input[type=file]").first().setInputFiles({ name: "r.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(report)) }); await page.getByRole("heading", { name: "Device read" }).waitFor(); });
  await step("record measured results", async () => { await page.goto(page.url().split("#")[0] + "#tests"); await page.getByRole("button", { name: "Record measured results" }).click(); await page.getByText("97% life remaining").waitFor(); });
  if (staging) await step("ITMS staging stores it once", async () => {
    const s = await page.evaluate(() => fetch("/api/itms/status").then((r) => r.json()));
    if (!s.ready || !/STAGING/.test(s.label)) throw new Error("This is not ITMS staging: " + (s.label ?? s.message) + ". Nothing was sent.");
    let sent; page.on("request", (r) => { if (r.url().endsWith("/api/itms/submit")) sent = r.postData(); });
    page.on("dialog", (d) => d.accept()); await page.goto(page.url().split("#")[0] + "#summary"); await page.getByRole("button", { name: "Send to ITMS" }).click();
    await page.locator(".note.good").getByText("Queued in ITMS").waitFor(); console.log("    " + report.system.serial_number + ": " + (await page.locator(".note.good").innerText()).replace(/\s+/g, " "));
    const again = await page.evaluate((body) => fetch("/api/itms/submit", { method: "POST", headers: { "Content-Type": "application/json" }, body }).then((r) => r.json()), sent);
    console.log("    sent again: " + JSON.stringify(again).slice(0, 200)); if (!/already/i.test(JSON.stringify(again))) throw new Error("The repeat was not recognised.");
  }); else await step("sending is kept, not lost, while ITMS is not connected", async () => { page.on("dialog", (d) => d.accept()); await page.goto(page.url().split("#")[0] + "#summary"); await page.getByRole("button", { name: "Send to ITMS" }).click(); await page.locator(".note[role=status]").getByText("not set up yet").waitFor(); });
  if (errors.length) throw new Error(errors.join("\n"));
  console.log("All checks passed, no console errors.");
} finally { await browser.close(); }
