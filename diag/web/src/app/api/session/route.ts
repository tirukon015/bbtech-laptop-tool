import { json } from "@/lib/server/http";
import { currentSession } from "@/lib/server/session";

export async function GET() {
  const session = await currentSession();
  return session ? json(200, { session }) : json(401, { error: "Sign in to continue." });
}
