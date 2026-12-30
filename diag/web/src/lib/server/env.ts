import "server-only";
import { existsSync } from "node:fs";
import { z } from "zod";

const userSchema = z.object({ id: z.string().min(1).max(60), name: z.string().min(1).max(120), hash: z.string().startsWith("scrypt$") });
export type User = z.infer<typeof userSchema>;

/** Read at each request: a changed variable takes effect with the next deployment, and tests can set their own. */
export function users(): User[] {
  const raw = process.env.DIAG_USERS?.trim();
  if (!raw) return [];
  try { return z.array(userSchema).parse(JSON.parse(raw)); }
  catch { console.error("DIAG_USERS is not valid: nobody can sign in. See .env.example."); return []; }
}

export function sessionSecret(): string | null {
  const s = process.env.SESSION_SECRET ?? "";
  return s.length >= 32 ? s : null;
}

/** ITMS and the Hub are reached over HTTPS only. Plain http is for a test server on this computer. */
export function safeBaseUrl(raw: string | undefined): string | null {
  try {
    const u = new URL((raw ?? "").trim());
    const loopback = ["localhost", "127.0.0.1", "[::1]"].includes(u.hostname);
    if (u.username || u.password || u.search || u.hash) return null;
    if (u.protocol !== "https:" && !(u.protocol === "http:" && loopback)) return null;
    return u.origin + u.pathname.replace(/\/+$/, "");
  } catch { return null; }
}

/** AGENT_FILE: the agent's zip on this server, given to signed-in inspectors by /api/agent. */
export function agentFile(): string | null {
  const f = process.env.AGENT_FILE?.trim();
  return f && existsSync(/* turbopackIgnore: true */ f) ? f : null;
}
