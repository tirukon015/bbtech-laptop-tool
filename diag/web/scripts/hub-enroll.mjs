// Registers this website with the Inspection Hub, once. Usage: npm run hub:enroll -- https://<hub address> <one-time code>
// Prints the credential for the HUB_USB_KEY variable. It is shown once: put it into /etc/bbtech-diag/diag.env and nowhere else.
import { createHash } from "node:crypto";
const [base, code] = process.argv.slice(2);
if (!base || !code || !/^https:\/\/|^http:\/\/(localhost|127\.0\.0\.1)[:/]/.test(base)) { console.error("Usage: npm run hub:enroll -- https://<hub address> <one-time code>"); process.exit(1); }
const res = await fetch(base.replace(/\/+$/, "") + "/v2/usb/enroll", {
  method: "POST", headers: { "Content-Type": "application/json", Accept: "application/json" },
  body: JSON.stringify({ code, app_version: "diag-1.0.0", computer_id: createHash("sha256").update("bbtech-diag-server/1").digest("hex"), computer_name: "BBTECH DIAG server", computer_model: "Web application" }),
});
const body = await res.json().catch(() => ({}));
if (!res.ok || !body.api_key) { console.error("The Hub refused the code: " + (body.message ?? "HTTP " + res.status)); process.exit(1); }
console.error(`Registered as ${body.registration_id} (${body.label}). Put these two lines into /etc/bbtech-diag/diag.env and restart bbtech-diag:`);
console.log(`HUB_BASE_URL=${base.replace(/\/+$/, "")}\nHUB_USB_KEY=${body.api_key}`);
