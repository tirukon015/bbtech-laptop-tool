import { cookies } from "next/headers";
import { json, sameOrigin } from "@/lib/server/http";
import { COOKIE, cookieOptions } from "@/lib/server/session";

export async function POST(req: Request) {
  if (!sameOrigin(req)) return json(403, { error: "This request did not come from BBTECH DIAG." });
  (await cookies()).set(COOKIE, "", { ...cookieOptions, maxAge: 0 });
  return json(200, { ok: true });
}
