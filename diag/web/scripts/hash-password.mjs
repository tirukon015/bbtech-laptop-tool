// Prints one entry for DIAG_USERS. Usage: npm run user:hash -- BBE-0001 "Inspector Name"   (asks for the password)
import { randomBytes, scryptSync } from "node:crypto";
import { createInterface } from "node:readline/promises";
const [id, name] = process.argv.slice(2);
if (!id || !name) { console.error('Usage: npm run user:hash -- <inspector id> "<name as ITMS shows it>"'); process.exit(1); }
const rl = createInterface({ input: process.stdin, output: process.stderr });
const password = (await rl.question("Password (at least 10 characters): ")).normalize("NFKC");
rl.close();
if (password.length < 10) { console.error("Use at least 10 characters."); process.exit(1); }
const salt = randomBytes(16);
const hash = scryptSync(password, salt, 32, { N: 32768, r: 8, p: 1, maxmem: 128 * 1024 * 1024 });
console.log(JSON.stringify({ id, name, hash: `scrypt$32768$8$1$${salt.toString("base64url")}$${hash.toString("base64url")}` }));
