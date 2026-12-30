import { cookies } from "next/headers";
import { z } from "zod";
import { sessionSecret, users } from "@/lib/server/env";
import { clientIp, countAttempt, json, readLimited, sameOrigin, tooMany } from "@/lib/server/http";
import { authenticate, COOKIE, cookieOptions, createToken, SESSION_HOURS } from "@/lib/server/session";

const schema = z.object({ id: z.string().min(1).max(60), password: z.string().min(1).max(200) });
const WINDOW = 15 * 60_000;

export async function POST(req: Request) {
  if (!sameOrigin(req)) return json(403, { error: "This request did not come from BBTECH DIAG." });
  if (!sessionSecret() || users().length === 0) return json(503, { error: "Sign-in is not set up yet. An administrator must add the inspectors." });
  let input: unknown = null;
  try { input = JSON.parse((await readLimited(req, 4096)) || "null"); } catch { /* answered below */ }
  const body = schema.safeParse(input);
  if (!body.success) return json(400, { error: "Enter your inspector ID and password." });
  const byIp = `ip:${clientIp(req)}`, byId = `id:${body.data.id.trim().toLowerCase()}`;
  if (tooMany(byIp, 20, WINDOW) || tooMany(byId, 8, WINDOW)) return json(429, { error: "Too many wrong attempts. Wait 15 minutes and try again." });
  const user = await authenticate(body.data.id, body.data.password);
  if (!user) { countAttempt(byIp); countAttempt(byId); return json(401, { error: "The inspector ID or password is not correct." }); }
  const { token, session } = createToken(user);
  (await cookies()).set(COOKIE, token, { ...cookieOptions, maxAge: SESSION_HOURS * 3600 });
  return json(200, { session });
}
