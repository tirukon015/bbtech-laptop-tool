// Checks a deployed BBTECH DIAG with WebKit (Safari's engine; BROWSER=chromium for http://localhost) and simulated hardware data.
// Usage: BASE=https://... ID=... PASSWORD=... node scripts/live-check.mjs      Refuses to run where ITMS is connected.
import { readFileSync } from "node:fs";
import { chromium, webkit } from "@playwright/test";
const { BASE, ID, PASSWORD } = process.env, health = await (await fetch(BASE + "/api/health")).json();
if (health.itms !== "not configured") { console.error("ITMS is connected here: this check would send made-up data. Stopped."); process.exit(1); }
const browser = await (process.env.BROWSER === "chromium" ? chromium : webkit).launch(), page = await browser.newPage(), errors = [], sizes = [];
page.on("console", (m) => m.type() === "error" && !/401/.test(m.text()) && errors.push(m.text())); page.on("pageerror", (e) => errors.push(e.message));
page.on("response", async (r) => { if (r.url().startsWith(BASE)) sizes.push(Number(r.headers()["content-length"] ?? 0)); });
const step = async (name, f) => { const t = Date.now(); await f(); console.log(`ok  ${name} (${Date.now() - t} ms)`); };
try {
  await step("sign-in page opens", async () => { await page.goto(BASE); await page.getByLabel("Inspector ID").waitFor(); });
  await step("sign in", async () => { await page.getByLabel("Inspector ID").fill(ID); await page.getByLabel("Password").fill(PASSWORD); await page.getByRole("button", { name: "Sign in" }).click(); await page.getByRole("button", { name: "Start inspection" }).waitFor(); });
  await step("import a simulated MacBook", async () => { await page.getByRole("button", { name: "Start inspection" }).click(); await page.locator("input[type=file]").first().setInputFiles({ name: "r.json", mimeType: "application/json", buffer: readFileSync(new URL("../tests/fixtures/macbook-pro-m1.json", import.meta.url)) }); await page.getByRole("heading", { name: "Device read" }).waitFor(); });
  await step("record measured results", async () => { await page.goto(page.url().split("#")[0] + "#tests"); await page.getByRole("button", { name: "Record measured results" }).click(); await page.getByText("97% life remaining").waitFor(); });
  await step("sending is kept, not lost, while ITMS is not connected", async () => { page.on("dialog", (d) => d.accept()); await page.goto(page.url().split("#")[0] + "#summary"); await page.getByRole("button", { name: "Send to ITMS" }).click(); await page.locator(".note[role=status]").getByText("not set up yet").waitFor(); });
  if (errors.length) throw new Error(errors.join("\n"));
  console.log("All checks passed, no console errors.");
} finally { await browser.close(); }
