import type { AgentReport, AgentStorage } from "./report";
import { batteryHealth } from "./format";

export type DriveStatus = "Healthy" | "Warning" | "Critical" | "Unknown" | "Not Supported";
export interface DriveVerdict { status: DriveStatus; healthPercent: number | null; wearPercent: number | null; temperatureC: number | null; powerOnHours: number | null; reason: string }

/**
 * A drive's health word. Port of SsdHealthModels.cs: FromSmart for values the drive reported, and the system's own
 * verdict (Windows "Healthy", macOS SMART "Verified") when it reported none. Nothing readable is Unknown, never Healthy.
 */
export function driveVerdict(d: AgentStorage): DriveVerdict {
  const raw = (key: string) => { const v = d.raw_health[key]; const n = v == null || v === "" ? NaN : Number(v); return Number.isFinite(n) ? n : null; };
  const wear = raw("percentage_used");
  const health = wear == null ? null : Math.max(0, Math.min(100, 100 - wear));
  const kelvin = raw("composite_temperature_k");
  const out = { healthPercent: health, wearPercent: wear, temperatureC: raw("temperature_c") ?? (kelvin != null && kelvin > 200 && kelvin < 400 ? kelvin - 273 : null), powerOnHours: raw("power_on_hours") };
  const verdict = (status: DriveStatus, reason: string): DriveVerdict => ({ status, reason, ...out });

  const critical = raw("critical_warning") ?? 0, media = raw("media_and_data_integrity_errors") ?? 0;
  const sectors = (raw("reallocated_sector_count") ?? 0) + (raw("current_pending_sector_count") ?? 0) + (raw("offline_uncorrectable_sector_count") ?? 0);
  if (/fail/i.test(d.smart_status ?? "")) return verdict("Critical", "The drive reports that it is failing (SMART).");
  if (critical !== 0) return verdict("Critical", `The drive raised a critical warning (${critical}).`);
  if (media > 50) return verdict("Critical", `${media} media errors.`);
  if (health != null && health < 20) return verdict("Critical", `${health}% life remaining.`);
  if (sectors >= 100) return verdict("Critical", `${sectors} bad or pending sectors.`);
  if (media > 0) return verdict("Warning", `${media} media errors.`);
  if (sectors > 0) return verdict("Warning", `${sectors} bad or pending sectors.`);
  if (health != null && health < 80) return verdict("Warning", `${health}% life remaining.`);
  if (health != null) return verdict("Healthy", `${health}% life remaining.`);
  if (/verified|healthy/i.test(d.smart_status ?? "")) return verdict("Healthy", "SMART status Verified. The drive gave no wear percentage.");
  if (/not supported/i.test(d.smart_status ?? "")) return verdict("Not Supported", "This drive does not report health values.");
  return verdict("Unknown", "No health values could be read.");
}

/** The drives the Storage result is about: the system drive when known, otherwise every internal drive. */
export function judgedDrives(r: AgentReport): AgentStorage[] {
  const internal = r.storage.filter((d) => !d.is_external);
  const system = internal.filter((d) => d.is_system_disk === true);
  return system.length ? system : internal;
}

export const batteryPercent = (r: AgentReport) =>
  r.battery?.present ? batteryHealth(r.battery.design_capacity_mah, r.battery.full_charge_capacity_mah) : null;
