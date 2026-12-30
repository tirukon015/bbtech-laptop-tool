import "server-only";
import { hostAllowed } from "@/lib/core/host";

export const json = (status: number, body: unknown) => Response.json(body, { status, headers: { "Cache-Control": "no-store" } });

/** Every change must come from this site's own pages. SameSite=Strict already keeps the cookie at home; this is the second lock. */
export function sameOrigin(req: Request): boolean {
  const origin = req.headers.get("origin"), host = req.headers.get("host");
  if (!origin || !host || !hostAllowed(host)) return false;
  try { return new URL(origin).host === host; } catch { return false; }
}

/** The body as text, or null when it is larger than allowed. Stops reading at the limit. */
export async function readLimited(req: Request, max: number): Promise<string | null> {
  if (Number(req.headers.get("content-length") ?? 0) > max || !req.body) return req.body ? null : "";
  const chunks: Uint8Array[] = [];
  let size = 0;
  for await (const chunk of req.body as unknown as AsyncIterable<Uint8Array>) {
    size += chunk.byteLength;
    if (size > max) return null;
    chunks.push(chunk);
  }
  return Buffer.concat(chunks).toString("utf8");
}

/** Counts in this server instance only: a brake, not a wall. A Cloudflare rate-limiting rule can be added in front (docs/DEPLOYMENT.md). */
const attempts = new Map<string, number[]>();
export function tooMany(key: string, max: number, windowMs: number, now = Date.now()): boolean {
  if (attempts.size > 5000) attempts.clear();
  const recent = (attempts.get(key) ?? []).filter((t) => now - t < windowMs);
  attempts.set(key, recent);
  return recent.length >= max;
}
export const countAttempt = (key: string, now = Date.now()) => attempts.set(key, [...(attempts.get(key) ?? []), now]);
/** Set by Cloudflare itself. The program listens on 127.0.0.1 only, so nobody else can send it. */
export const clientIp = (req: Request) => req.headers.get("cf-connecting-ip") ?? "unknown";
