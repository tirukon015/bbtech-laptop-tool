import { readFile } from "node:fs/promises";
import { agentFile } from "@/lib/server/env";
import { json } from "@/lib/server/http";
import { currentSession } from "@/lib/server/session";

/** The Mac agent, for signed-in inspectors. One fixed file of this server; nothing in the request chooses it. */
export async function GET() {
  if (!(await currentSession())) return json(401, { error: "Sign in to continue." });
  const file = agentFile();
  if (!file) return json(404, { error: "The agent is not on this server yet." });
  return new Response(new Uint8Array(await readFile(file)), { headers: { "Content-Type": "application/zip", "Content-Disposition": 'attachment; filename="BBTECH-DIAG-agent.zip"', "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" } });
}
