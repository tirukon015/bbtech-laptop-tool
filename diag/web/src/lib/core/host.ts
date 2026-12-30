/**
 * DIAG_HOST names the one public address (diag.bbtech.com.my). Every other name is refused, except this computer's own for checks.
 * Not set (development, tests): any name.
 */
export function hostAllowed(host: string | null, configured = process.env.DIAG_HOST): boolean {
  const only = configured?.trim().toLowerCase();
  if (!only) return true;
  const h = (host ?? "").toLowerCase();
  return h === only || /^(localhost|127\.0\.0\.1)(:\d+)?$/.test(h);
}
