import { NextResponse, type NextRequest } from "next/server";
import { hostAllowed } from "@/lib/core/host";

/** One Content-Security-Policy per page, with a nonce: only this site's own scripts run. */
export function proxy(req: NextRequest) {
  if (!hostAllowed(req.headers.get("host"))) return new NextResponse("BBTECH DIAG is not served at this address.", { status: 421 });
  const nonce = btoa(crypto.randomUUID());
  const dev = process.env.NODE_ENV === "development";
  const csp = [
    "default-src 'none'", `script-src 'self' 'nonce-${nonce}'${dev ? " 'unsafe-eval'" : ""}`, "style-src 'self' 'unsafe-inline'", "img-src 'self' blob: data:", "media-src 'self' blob:", "font-src 'self'",
    `connect-src 'self'${dev ? " ws:" : ""}`, "worker-src 'self'", "manifest-src 'self'", "base-uri 'none'", "form-action 'self'", "frame-ancestors 'none'",
  ].join("; ");
  const headers = new Headers(req.headers);
  headers.set("x-nonce", nonce);
  headers.set("Content-Security-Policy", csp);
  const res = NextResponse.next({ request: { headers } });
  res.headers.set("Content-Security-Policy", csp);
  return res;
}
export const config = { matcher: ["/((?!_next/static|_next/image|api/|sw.js|manifest.webmanifest|.*\\.(?:woff2|webp|png|svg|ico)$).*)"] };
