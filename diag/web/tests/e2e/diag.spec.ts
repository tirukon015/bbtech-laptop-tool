import { createHmac } from "node:crypto";
import { readFileSync } from "node:fs";
import { expect, test, type Page } from "@playwright/test";

const m1 = JSON.parse(readFileSync(new URL("../fixtures/macbook-pro-m1.json", import.meta.url), "utf8"));
const mode = (m: string) => fetch("http://127.0.0.1:3199/__mode", { method: "POST", body: JSON.stringify({ mode: m }) });
const itms = async (): Promise<{ requests: string[]; stored: number }> => (await fetch("http://127.0.0.1:3199/__state")).json();
let serial = 0;
/** Every test inspects its own made-up computer. */
const mac = (change: (r: any) => void = () => {}) => { const r = structuredClone(m1); r.system.serial_number = `C02E2E${String(Date.now()).slice(-6)}${serial++}`; r.system.system_uuid = crypto.randomUUID().toUpperCase(); change(r); return r; };
const file = (r: unknown) => ({ name: "report.json", mimeType: "application/json", buffer: Buffer.from(JSON.stringify(r)) });

async function signIn(page: Page) {
  await page.goto("/"); await page.getByLabel("Inspector ID").fill("BBE-0001"); await page.getByLabel("Password").fill("inspect-this-mac"); await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByRole("button", { name: /^DETECT/ })).toBeVisible();
}
async function start(page: Page, r: unknown) {
  await signIn(page); await page.getByRole("button", { name: /^DETECT/ }).click();
  await page.locator('input[type=file]').first().setInputFiles(file(r)); await expect(page.getByText(/·\s+Detected /)).toBeVisible();
}
const step = (page: Page, name: "tests" | "condition" | "service" | "summary") => page.goto(page.url().split("#")[0] + "#" + name);
const open = (page: Page, id: string) => page.goto(page.url().split("#")[0] + "#tests/" + encodeURIComponent(id));
const chip = (page: Page, text: string) => page.locator(".card .chip").filter({ hasText: text });

let problems: string[] = [];
test.beforeEach(async ({ page }) => { await mode("ok"); problems = []; page.on("console", (m) => { if (m.type() === "error" && !/Failed to load resource|ERR_|due to access control|network connection was lost/i.test(m.text())) problems.push(m.text()); }); page.on("pageerror", (e) => problems.push(e.message)); });
test.afterEach(() => { expect(problems).toEqual([]); });

test("a wrong password is refused", async ({ page }) => {
  await page.goto("/"); await page.getByLabel("Inspector ID").fill("BBE-0001"); await page.getByLabel("Password").fill("nope"); await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.locator(".note.bad")).toContainText("not correct");
});

test("a complete MacBook inspection reaches ITMS", async ({ page, browserName }) => {
  test.setTimeout(60_000);
  const r = mac(); await start(page, r);
  await expect(page.locator(".fields")).toContainText("97% (Healthy)");
  await step(page, "tests"); await page.getByRole("button", { name: "Record measured results" }).click();
  await expect(page.getByText("measured by the agent")).toBeHidden();

  await open(page, "Keyboard"); await page.getByRole("button", { name: "PASS", exact: true }).click(); await expect(page.locator(".note.bad")).toContainText("needs a performed test");
  await page.getByRole("button", { name: "Start keyboard test" }).click();
  const codes = ["Backquote", ..."1234567890".split("").map((d) => "Digit" + d), "Minus", "Equal", "Backspace", "Tab", ..."QWERTYUIOPASDFGHJKLZXCVBNM".split("").map((c) => "Key" + c), "BracketLeft", "BracketRight", "Backslash", "CapsLock", "Semicolon", "Quote", "Enter", "ShiftLeft", "Comma", "Period", "Slash", "ShiftRight", "ControlLeft", "AltLeft", "MetaLeft", "Space", "MetaRight", "AltRight", "ArrowLeft", "ArrowUp", "ArrowDown", "ArrowRight"];
  for (const c of codes.slice(0, -1)) await page.keyboard.press(c);
  await page.getByRole("button", { name: "PASS", exact: true }).click(); await expect(page.locator(".note.bad")).toContainText("1 key(s) were not received");
  await page.keyboard.press("ArrowRight"); await page.getByRole("button", { name: "PASS", exact: true }).click();

  await open(page, "Touchpad"); const area = page.getByLabel("Pointer test area"); await area.scrollIntoViewIfNeeded(); const b = (await area.boundingBox())!;
  for (let y = 0; y < 4; y++) for (let x = 0; x < 6; x++) await page.mouse.move(b.x + (x + 0.5) * b.width / 6, b.y + (y + 0.5) * b.height / 4);
  await page.mouse.wheel(0, 80); await page.mouse.wheel(0, -80); await area.dblclick(); await area.click({ button: "right" });
  await page.mouse.move(b.x + 50, b.y + 50); await page.mouse.down(); await page.mouse.move(b.x + 200, b.y + 90, { steps: 4 }); await page.mouse.up();
  await page.getByRole("button", { name: "PASS", exact: true }).click(); await expect(page.getByRole("link", { name: "Test again: Trackpad, Pass" })).toBeVisible();

  for (const [id, count] of [["Display", 6], ["ScreenColour", 7]] as const) {
    await open(page, id); await page.getByRole("button", { name: "Show full screen" }).click();
    for (let n = 1; n <= count; n++) { await expect(page.locator(".pattern span")).toContainText(`${n}/${count}`); await page.waitForTimeout(450); await page.locator(".pattern").click(); }
    await expect(page.locator(".pattern")).toBeHidden(); await page.getByRole("button", { name: "PASS", exact: true }).click(); await expect(page).not.toHaveURL(new RegExp(`tests/${id}$`));
  }
  if (browserName === "chromium") { // simulated camera and microphone; WebKit in the container has none
    await open(page, "Camera"); await page.getByRole("button", { name: "Start camera" }).click(); await expect(page.getByText(/× \d+/)).toBeVisible({ timeout: 10_000 }); await page.waitForTimeout(1500);
    await page.getByRole("button", { name: "PASS", exact: true }).click(); await expect(page).not.toHaveURL(/tests\/Camera$/);
    await open(page, "Microphone"); await page.getByRole("button", { name: "Record 10 seconds" }).click(); await page.waitForTimeout(6000); await page.getByRole("button", { name: "Stop" }).click(); await expect(page.locator("audio")).toBeVisible();
    await page.getByRole("button", { name: "PASS", exact: true }).click(); await expect(page).not.toHaveURL(/tests\/Microphone$/);
  }
  await open(page, "WiFi"); await page.getByRole("button", { name: "Check the connection" }).click(); await expect(page.getByText(/6\/6 requests answered/)).toBeVisible(); await page.getByRole("button", { name: "PASS", exact: true }).click();
  await open(page, "Speaker"); await page.getByRole("button", { name: "Warning", exact: true }).click(); await expect(page.locator(".note.bad")).toContainText("Write in the note");
  await page.getByLabel("Note").fill("Left side quiet"); await page.getByRole("button", { name: "Warning", exact: true }).click();

  await step(page, "condition"); await page.getByRole("group", { name: "Screen" }).getByRole("button", { name: "Light scratches" }).click(); await page.getByRole("button", { name: "Grade B" }).click();
  await page.getByLabel("Defect").selectOption("Dent"); await page.getByLabel("Where").fill("left corner"); await page.getByRole("button", { name: "Add defect" }).click(); await expect(page.locator(".entry")).toContainText("Dent, left corner");
  await page.locator(".entry input[type=file]").setInputFiles({ name: "dent.png", mimeType: "image/png", buffer: Buffer.from("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==", "base64") });
  await expect(page.locator(".entry img")).toBeVisible();
  await step(page, "service"); await page.getByLabel("Kind of record").selectOption("Inspector observation"); await page.getByLabel("Component").fill("Battery"); await page.getByLabel("Description").fill("Looks original"); await page.getByRole("button", { name: "Add record" }).click(); await expect(page.locator(".entry")).toContainText("Looks original");
  await step(page, "summary"); await expect(chip(page, "Pass").first()).toBeVisible(); await page.getByLabel("Remarks for ITMS").fill("Ready for sale"); await page.getByRole("button", { name: "Send to ITMS" }).click();
  await expect(page.locator(".note.good")).toContainText(/Queued in ITMS as Request #\d+.*verified/);
  const sent = JSON.parse((await itms()).requests.at(-1)!);
  expect(sent).toMatchObject({ overall_result: "PASS", tested_by: "Inspector One", device: { serial_number: r.system.serial_number, model: "MacBook Pro", battery_health: "87%" }, condition: { grade: "Grade B", screen: "Light scratches" } });
  expect(sent.condition.notes).toContain("Dent, left corner"); expect(sent.condition.notes).toContain("Ready for sale");
  expect(sent.tests.find((t: any) => t.test_id === "Speaker")).toMatchObject({ status: "WARNING", notes: expect.stringContaining("Left side quiet") });
  await page.getByRole("link", { name: "Open report" }).click(); await expect(page.getByRole("heading", { name: "Inspection report" })).toBeVisible(); await expect(page.locator(".photos img")).toBeVisible();
  await page.screenshot({ path: `test-results/report-${browserName}.png`, fullPage: true });
});

test("an iMac has no battery test, and its report never says failed", async ({ page }) => {
  await start(page, mac((r) => { Object.assign(r.system, { model_name: "iMac", marketing_name: "iMac (24-inch, 2023)", model_identifier: "Mac15,4", chassis: "all_in_one" }); r.battery = null; }));
  await expect(page.locator(".fields")).toContainText("No battery"); await step(page, "tests"); await page.getByText("Not on this computer").click();
  const row = page.getByRole("listitem").filter({ hasText: "Battery health" }); await expect(row).toContainText("Not applicable"); await expect(row.getByRole("link")).toHaveCount(0);
});

for (const [name, system, battery] of [
  ["an Intel MacBook Pro", { model_name: "MacBook Pro", marketing_name: "MacBook Pro (16-inch, 2019)", model_identifier: "MacBookPro16,1", chassis: "laptop" }, true],
  ["an Apple silicon MacBook Air", { model_name: "MacBook Air", marketing_name: "MacBook Air (M2, 2022)", model_identifier: "Mac14,2", chassis: "laptop" }, true],
  ["an Intel iMac", { model_name: "iMac", marketing_name: "iMac (Retina 5K, 27-inch, 2020)", model_identifier: "iMac20,1", chassis: "all_in_one" }, false],
  ["a Mac mini", { model_name: "Mac mini", marketing_name: "Mac mini (M2, 2023)", model_identifier: "Mac14,3", chassis: "desktop" }, false],
] as const) test(`${name} is sent ${battery ? "with" : "without"} a battery test`, async ({ page }) => {
  await start(page, mac((r) => { Object.assign(r.system, system); if (!battery) r.battery = null; }));
  await step(page, "summary"); page.on("dialog", (d) => void d.accept()); await page.getByRole("button", { name: "Send to ITMS" }).click(); await expect(page.locator(".note.good")).toContainText("Queued in ITMS");
  const sent = JSON.parse((await itms()).requests.at(-1)!); expect(sent.device.model).toContain(system.model_name);
  expect(sent.tests.some((t: any) => t.test_id === "Battery")).toBe(battery); expect(JSON.stringify(sent.tests)).not.toContain('"FAIL"');
});

test("a Mac without the agent gets the download and the steps, only when signed in", async ({ page, request }) => {
  await page.addInitScript(() => Object.defineProperty(navigator, "userAgent", { value: "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/19.0 Safari/605.1.15" }));
  expect((await request.get("/api/agent")).status()).toBe(401);
  await signIn(page); await page.getByRole("button", { name: /^DETECT/ }).click(); await expect(page.getByText("First time on this Mac?")).toBeVisible();
  const [download] = await Promise.all([page.waitForEvent("download"), page.getByRole("link", { name: "Download the agent" }).click()]);
  expect(download.suggestedFilename()).toBe("BBTECH-DIAG-agent.zip"); await expect(page.getByText("Open Anyway")).toBeVisible();
});

test("the agent's answer is accepted once, only for a scan of this browser", async ({ page, context }) => {
  await signIn(page); await page.getByRole("button", { name: /^DETECT/ }).click(); await expect(page.getByText("Not read yet")).toBeVisible();
  const id = new URL(page.url()).searchParams.get("id")!;
  const { nonce, key } = await page.evaluate(async (inspectionId) => {
    const b = (n: number) => btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(n)))).replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, ""), p = { nonce: b(16), key: b(32), inspectionId, mode: "diagnose", createdAt: Date.now() };
    await new Promise<void>((ok) => { const o = indexedDB.open("bbtech-diag", 1); o.onsuccess = () => { const t = o.result.transaction("pairings", "readwrite"); t.objectStore("pairings").put(p); t.oncomplete = () => ok(); }; }); return p;
  }, id);
  const d = Buffer.from(JSON.stringify(mac())).toString("base64url"), url = (k: string) => `/agent#v=1&n=${nonce}&s=${createHmac("sha256", Buffer.from(k, "base64url")).update(`${nonce}.${d}`).digest("base64url")}&d=${d}`;
  const tab = await context.newPage(); await tab.goto(url("AAAA")); await expect(tab.locator(".note.bad")).toContainText("not accepted"); await tab.close();
  const back = await context.newPage(); await back.goto(url(key)); await expect(back).toHaveURL(new RegExp(`inspection\\?id=${id}`)); await expect(back.getByText(/·\s+Detected /)).toBeVisible();
  await expect(page.getByText(/·\s+Detected /)).toBeVisible(); // the first tab follows
  const again = await context.newPage(); await again.goto(url(key)); await expect(again.locator(".note.bad")).toContainText("does not belong to a scan");
});

test("work survives losing the network and is sent afterwards", async ({ page, context, browserName }) => {
  await start(page, mac()); await page.evaluate(() => navigator.serviceWorker.ready.then(() => {}));
  await context.setOffline(true); await expect(page.getByText("Offline: work is saved here")).toBeVisible();
  // Playwright's WebKit does not let a service worker answer while offline; reopening offline is checked in Chromium only.
  if (browserName === "chromium") { await page.reload(); await expect(page.getByText(/·\s+Detected /)).toBeVisible(); }
  await step(page, "summary"); page.on("dialog", (d) => void d.accept()); await page.getByRole("button", { name: "Save and send when online" }).click(); await expect(page.locator(".note[role=status]")).toContainText("No connection");
  await context.setOffline(false); await page.getByRole("button", { name: "Try again now" }).click(); await expect(page.locator(".note.good")).toContainText("Queued in ITMS");
});

test("a lost answer never creates a second request", async ({ page }) => {
  await start(page, mac()); await step(page, "summary"); page.on("dialog", (d) => void d.accept()); const before = (await itms()).stored;
  await mode("lost"); await page.getByRole("button", { name: "Send to ITMS" }).click(); await expect(page.locator(".note[role=status]")).toContainText("tried again");
  await mode("ok"); await page.getByRole("button", { name: "Try again now" }).click(); await expect(page.locator(".note.good")).toContainText("Already received"); expect((await itms()).stored).toBe(before + 1);
});

test("a refused key and a refused inspection are explained", async ({ page }) => {
  await start(page, mac()); await step(page, "summary"); page.on("dialog", (d) => void d.accept());
  await mode("401"); await page.getByRole("button", { name: "Send to ITMS" }).click(); await expect(page.locator(".note[role=status]")).toContainText("administrator");
  await mode("422"); await page.getByRole("button", { name: "Try again now" }).click(); await expect(page.locator(".note.bad")).toContainText("device.model is unknown");
});

test("the server refuses strangers and other websites", async ({ request }) => {
  expect((await request.post("/api/itms/submit", { data: { payload: "{}" } })).status()).toBe(403);
  expect((await request.post("/api/itms/submit", { data: { payload: "{}" }, headers: { origin: "http://localhost:3100" } })).status()).toBe(401);
  expect((await request.post("/api/login", { data: {}, headers: { origin: "https://evil.test" } })).status()).toBe(403);
  const home = await request.get("/"), h = home.headers();
  expect(h["content-security-policy"]).toMatch(/script-src 'self' 'nonce-/); expect(h["content-security-policy"]).not.toContain("unsafe-eval"); expect(h["x-frame-options"]).toBe("DENY");
  expect(await (await request.get("/api/health")).text()).not.toMatch(/test-key|3199|scrypt/);
});

test("Home, Detect and Test work like the Laptop Tool", async ({ page, browserName }) => {
  const r = mac(), shot = (n: string) => page.screenshot({ path: `test-results/look-${n}-${browserName}.png`, fullPage: true });
  await start(page, r); await shot("detect");
  await page.getByText("Export").click(); let [d] = await Promise.all([page.waitForEvent("download"), page.getByRole("button", { name: "CSV file" }).click()]);
  expect(readFileSync(await d.path(), "utf8")).toMatch(/^brand,model,model_number,cpu,generation,ram,storage,battery_health,serial_number,detected_at\r\nApple,MacBook Pro,/);
  await expect(page.getByRole("button", { name: "CSV file" })).toBeHidden(); // the menu closes itself
  await page.getByRole("button", { name: "QR Code" }).click(); await expect(page.getByRole("img", { name: "Inspection QR code" })).toBeVisible(); await shot("qr"); await page.getByRole("dialog").getByRole("button", { name: "Close" }).click(); await expect(page.getByRole("dialog")).toHaveCount(0);
  await page.getByText("Storage drive").click(); await expect(page.getByText("Source of the reading")).toBeVisible(); await shot("details");
  await page.getByRole("link", { name: "Start inspection" }).click(); await expect(page.getByText("0 of 6 done")).toBeVisible(); await shot("tests");
  await page.getByRole("link", { name: /^Start: Keyboard/ }).click(); await expect(page.getByRole("heading", { name: "Keyboard test" })).toBeVisible(); await shot("keyboard");
  await page.getByRole("link", { name: "Back" }).click(); await page.getByRole("button", { name: "All tests" }).click(); await expect(page.getByRole("link", { name: /^Start: Wi-Fi/ })).toBeVisible(); await shot("all-tests");
  await step(page, "condition"); await expect(page.getByRole("heading", { name: "Body" })).toBeVisible(); await shot("condition"); await step(page, "service"); await shot("service");
  await step(page, "summary"); await expect(page.getByText("Ready to send")).toBeVisible(); await shot("send");
  page.on("dialog", (x) => void x.accept()); await page.getByRole("button", { name: "Send to ITMS" }).click(); await expect(page.locator(".note.good")).toContainText("Queued in ITMS");
  await page.goto("/"); await expect(page.getByText("Choose what you want to do")).toBeVisible(); await expect(page.getByText(/Send to ITMS: (?!checking)/)).toBeVisible(); await shot("home");
  await page.getByRole("button", { name: /^TEST/ }).click(); await expect(page.locator(".strip")).toContainText(r.system.serial_number); // still the computer that was just sent
  await page.goto("/#history"); await expect(page.locator(".list li")).toHaveCount(1); await shot("history");
  await page.getByText("More").click(); await page.getByRole("button", { name: "Dark theme" }).click(); await page.goto("/"); await expect(page.getByText("Choose what you want to do")).toBeVisible(); await expect(page.locator("body")).toHaveCSS("background-color", "rgb(11, 13, 16)"); await shot("home-dark");
  await page.getByRole("button", { name: /^TEST/ }).click(); await expect(page.locator(".test").first()).toBeVisible(); await shot("tests-dark");
});
