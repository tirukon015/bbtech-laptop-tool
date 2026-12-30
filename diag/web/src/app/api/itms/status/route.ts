import { json } from "@/lib/server/http";
import { currentSession } from "@/lib/server/session";
import { destination } from "@/lib/server/destination";

export async function GET() {
  if (!(await currentSession())) return json(401, { error: "Sign in to continue." });
  const d = await destination();
  return json(200, d.ok ? { ready: true, destination: d.destination.id, label: d.destination.label } : { ready: false, code: d.code, message: d.message });
}
