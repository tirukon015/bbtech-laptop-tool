import { json } from "@/lib/server/http";
import { agentFile, safeBaseUrl, sessionSecret, users } from "@/lib/server/env";
import { configuredMode } from "@/lib/server/destination";
import { APP_VERSION } from "@/lib/core/version";

/** For monitoring and for checking a deployment. Says what is set up, never a value. */
export function GET() {
  const signIn = !!sessionSecret() && users().length > 0, itms = configuredMode();
  return json(200, { ok: true, version: APP_VERSION, sign_in: signIn ? "ready" : "not configured", itms: itms === "none" ? "not configured" : itms, agent_url: safeBaseUrl(process.env.AGENT_DOWNLOAD_URL) ?? (agentFile() ? "/api/agent" : "") });
}
