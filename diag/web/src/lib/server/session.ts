import "server-only";
import { createHash, createHmac, randomBytes, scrypt, timingSafeEqual } from "node:crypto";
import { cookies } from "next/headers";
import { sessionSecret, users, type User } from "./env";

export const SESSION_HOURS = 12;
const secure = process.env.NODE_ENV === "production" && process.env.DIAG_INSECURE_COOKIE !== "local-test-only";
export const COOKIE = secure ? "__Host-diag" : "diag";
const N = 32768, R = 8, P = 1, LENGTH = 32;

const derive = (password: string, salt: Buffer, n = N, r = R, p = P) =>
  new Promise<Buffer>((ok, no) => scrypt(password.normalize("NFKC"), salt, LENGTH, { N: n, r, p, maxmem: 128 * 1024 * 1024 }, (e, key) => (e ? no(e) : ok(key))));

export async function verifyPassword(password: string, stored: string): Promise<boolean> {
  const [, n, r, p, salt, hash] = stored.split("$");
  if (!n || !r || !p || !salt || !hash) return false;
  const expected = Buffer.from(hash, "base64url");
  const actual = await derive(password, Buffer.from(salt, "base64url"), Number(n), Number(r), Number(p));
  return expected.length === actual.length && timingSafeEqual(expected, actual);
}

// An unknown name costs the same time as a wrong password, so the answer does not say which names exist.
const DUMMY = `scrypt$${N}$${R}$${P}$${randomBytes(16).toString("base64url")}$${randomBytes(LENGTH).toString("base64url")}`;
export async function authenticate(id: string, password: string): Promise<User | null> {
  const user = users().find((u) => u.id.toLowerCase() === id.trim().toLowerCase());
  const ok = await verifyPassword(password, user?.hash ?? DUMMY);
  return ok && user ? user : null;
}

/** Changes when the password changes, so old sessions end with it. */
const fingerprint = (u: User) => createHash("sha256").update(u.hash).digest("base64url").slice(0, 16);
const sign = (body: string, secret: string) => createHmac("sha256", secret).update(`bbtech-diag-session/1.${body}`).digest();

export interface Session { id: string; name: string; expiresAt: number }

export function createToken(u: User, now = Date.now()): { token: string; session: Session } {
  const secret = sessionSecret();
  if (!secret) throw new Error("SESSION_SECRET is missing or shorter than 32 characters.");
  const expiresAt = now + SESSION_HOURS * 3600_000;
  const body = Buffer.from(JSON.stringify({ i: u.id, f: fingerprint(u), e: expiresAt })).toString("base64url");
  return { token: `${body}.${sign(body, secret).toString("base64url")}`, session: { id: u.id, name: u.name, expiresAt } };
}

export function readToken(token: string | undefined, now = Date.now()): Session | null {
  const secret = sessionSecret();
  const [body, mac] = (token ?? "").split(".");
  if (!secret || !body || !mac) return null;
  const given = Buffer.from(mac, "base64url"), expected = sign(body, secret);
  if (given.length !== expected.length || !timingSafeEqual(given, expected)) return null;
  try {
    const { i, f, e } = JSON.parse(Buffer.from(body, "base64url").toString()) as { i: string; f: string; e: number };
    const user = users().find((u) => u.id === i);
    return user && fingerprint(user) === f && e > now ? { id: user.id, name: user.name, expiresAt: e } : null;
  } catch { return null; }
}

export const currentSession = async () => readToken((await cookies()).get(COOKIE)?.value);
export const cookieOptions = { httpOnly: true, sameSite: "strict", secure, path: "/" } as const;
