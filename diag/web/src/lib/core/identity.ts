/** Port of BBTech.Core Identity/DeviceIdentity.cs: which identifiers may identify a physical computer. */
const SERIAL_PLACEHOLDERS = new Set([
  "TOBEFILLEDBYOEM", "DEFAULTSTRING", "SYSTEMSERIALNUMBER", "CHASSISSERIALNUMBER", "BASEBOARDSERIALNUMBER",
  "SERIALNUMBER", "SERIAL", "NONE", "NA", "NOTAPPLICABLE", "NOTAVAILABLE", "NOTSPECIFIED", "UNKNOWN", "INVALID",
  "OEM", "EMPTY", "NULL", "DEFAULT", "123456789", "1234567890", "0123456789", "12345678", "ABCDEFGHIJ",
]);
const UUID_PLACEHOLDERS = new Set([
  "03000200-0400-0500-0006-000700080009", "00020003-0004-0005-0006-000700080009", "12345678-1234-5678-90AB-CDDEEFAABBCC",
]);

export function cleanSerial(raw: string | null | undefined): string | null {
  if (!raw?.trim()) return null;
  const s = raw.trim().replace(/\s+/g, " ").toUpperCase();
  const compact = s.replace(/[^A-Z0-9]/g, "");
  if (compact.length < 3 || SERIAL_PLACEHOLDERS.has(compact) || new Set(compact).size === 1) return null;
  return s;
}

export function cleanUuid(raw: string | null | undefined): string | null {
  const s = raw?.trim().toUpperCase() ?? "";
  if (!/^[0-9A-F]{8}(-[0-9A-F]{4}){3}-[0-9A-F]{12}$/.test(s) || UUID_PLACEHOLDERS.has(s)) return null;
  return new Set(s.replaceAll("-", "")).size === 1 ? null : s;
}

export interface Identifiers { serial_number?: string | null; system_uuid?: string | null; board_serial?: string | null }

export function hasStrongIdentifier(d: Identifiers): boolean {
  return cleanSerial(d.serial_number) !== null || cleanUuid(d.system_uuid) !== null || cleanSerial(d.board_serial) !== null;
}

/** One value per physical computer, to find an earlier inspection of it on this browser. Null when it has none. */
export function deviceKey(d: Identifiers): string | null {
  return cleanSerial(d.serial_number) ?? cleanUuid(d.system_uuid) ?? cleanSerial(d.board_serial);
}

export const isUuid = (v: unknown): v is string =>
  typeof v === "string" && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(v);
