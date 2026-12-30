#!/usr/bin/env node
// Inspectors and the ITMS staging connection of BBTECH DIAG. Run on the server with sudo:
//   diag-admin.mjs list | add <inspector id> "<name as ITMS shows it>" | remove <inspector id> | connect-staging | disconnect-itms
// Passwords and keys are asked for and never shown. Everything is stored in /etc/bbtech-diag/diag.env (root only).
import { randomBytes, scryptSync } from "node:crypto";
import { execFileSync } from "node:child_process";
import { readFileSync, renameSync, writeFileSync } from "node:fs";
import { text } from "node:stream/consumers";
const FILE = process.env.DIAG_ENV_FILE ?? "/etc/bbtech-diag/diag.env", STAGING = process.env.DIAG_STAGING_URL ?? "http://127.0.0.1:3001"; // ITMS staging on this server
const stop = (m) => { console.error(m); process.exit(1); };
const [command, id, name] = process.argv.slice(2);
const read = () => { try { return readFileSync(FILE, "utf8"); } catch (e) { return stop(e.code === "EACCES" ? "Run with sudo." : `Cannot read ${FILE}: ${e.code}`); } };
const get = (s, k) => (s.match(new RegExp(`^${k}=(.*)$`, "m"))?.[1] ?? "").trim().replace(/^'(.*)'$/, "$1");
const set = (s, values) => { let lines = s.split("\n").filter((l) => l && !Object.keys(values).some((k) => l.startsWith(k + "="))); for (const [k, v] of Object.entries(values)) if (v) lines.push(`${k}='${v}'`); return lines.join("\n") + "\n"; };
const save = (s) => {
  writeFileSync(FILE + ".new", s, { mode: 0o600 }); renameSync(FILE + ".new", FILE);
  if (!process.env.DIAG_ENV_FILE) execFileSync("systemctl", ["restart", "bbtech-diag"], { stdio: "inherit" });
};
let piped;
async function hidden(question) {
  if (!process.stdin.isTTY) { piped ??= (await text(process.stdin)).split("\n"); return piped.shift() ?? ""; }
  process.stderr.write(question); process.stdin.setRawMode(true); process.stdin.resume(); process.stdin.setEncoding("utf8");
  return new Promise((ok) => { let v = ""; const on = (chunk) => { for (const c of chunk) {
    if (c === "\r" || c === "\n") { process.stdin.off("data", on); process.stdin.setRawMode(false); process.stdin.pause(); process.stderr.write("\n"); return ok(v); }
    if (c === "\u0003") process.exit(130); if (c === "\u007f") v = v.slice(0, -1); else if (c >= " ") v += c;
  } }; process.stdin.on("data", on); });
}
const env = read(), people = JSON.parse(get(env, "DIAG_USERS") || "[]");
if (command === "list") { for (const p of people) console.log(`${p.id}  ${p.name}`); if (!people.length) console.log("No inspectors."); }
else if (command === "add") {
  if (!/^[A-Za-z0-9-]{1,60}$/.test(id ?? "") || !name?.trim() || name.length > 120 || /[\\\n]/.test(name)) stop('Usage: add <inspector id> "<name>"   (id: letters, digits, dashes)');
  const password = (await hidden("Password (at least 10 characters): ")).normalize("NFKC"); if (password.length < 10) stop("Use at least 10 characters.");
  if ((await hidden("Again: ")).normalize("NFKC") !== password) stop("The two passwords differ. Nothing was changed.");
  const salt = randomBytes(16), hash = `scrypt$32768$8$1$${salt.toString("base64url")}$${scryptSync(password, salt, 32, { N: 32768, r: 8, p: 1, maxmem: 1 << 27 }).toString("base64url")}`;
  const had = people.some((p) => p.id === id);
  save(set(env, { DIAG_USERS: JSON.stringify([...people.filter((p) => p.id !== id), { id, name: name.trim().replaceAll("'", "\u2019"), hash }]) })); console.log(`${had ? "Changed" : "Added"}: ${id}`);
} else if (command === "remove") {
  if (!people.some((p) => p.id === id)) stop(`There is no inspector ${id}.`);
  save(set(env, { DIAG_USERS: JSON.stringify(people.filter((p) => p.id !== id)) })); console.log(`Removed: ${id}. Their sessions have ended.`);
} else if (command === "connect-staging") {
  const key = (await hidden("ITMS staging key: ")).trim(); if (!/^[\x21-\x26\x28-\x7e]{8,500}$/.test(key)) stop("That is not a key.");
  // An empty request: with a right key ITMS answers that fields are missing (400 or 422) and stores nothing.
  const res = await fetch(STAGING + "/api/devices/requests", { method: "POST", headers: { "Content-Type": "application/json", "x-itms-api-key": key }, body: "{}", signal: AbortSignal.timeout(15_000) }).catch(() => stop("ITMS staging does not answer. Nothing was changed."));
  if (res.status === 401 || res.status === 403) stop("ITMS staging does not accept this key. Nothing was changed.");
  if (res.status !== 400 && res.status !== 422) stop(`Unexpected answer from ITMS staging: HTTP ${res.status}. Nothing was changed.`);
  save(set(env, { HUB_BASE_URL: "", HUB_USB_KEY: "", ITMS_BASE_URL: STAGING, ITMS_API_KEY: key, ITMS_ENVIRONMENT: "staging" })); console.log("Connected to ITMS staging. The key was accepted; nothing was stored in ITMS.");
} else if (command === "disconnect-itms") {
  save(set(env, { HUB_BASE_URL: "", HUB_USB_KEY: "", ITMS_BASE_URL: "", ITMS_API_KEY: "", ITMS_ENVIRONMENT: "" })); console.log("Disconnected. Inspections wait on the inspected computers.");
} else stop('Usage: diag-admin.mjs list | add <id> "<name>" | remove <id> | connect-staging | disconnect-itms');
