import { z } from "zod";

/**
 * The report a diagnostic agent returns ("bbtech.diag-agent/1"). One format for every platform: the macOS agent
 * produces it today, a Windows agent can produce it later without any change in the web application.
 * A value the computer does not expose is null (never a guess) and is named in `issues` with the reason.
 */
export const REPORT_FORMAT = "bbtech.diag-agent/1";

const text = (max = 300) => z.string().max(max);
const optText = (max = 300) => text(max).nullish().transform((v) => (v == null || v.trim() === "" ? null : v.trim()));
const num = z.number().finite().nullish().transform((v) => v ?? null);
const bool = z.boolean().nullish().transform((v) => v ?? null);
const list = <T extends z.ZodType>(item: T, max = 64) => z.array(item).max(max).default([]);

export const reportSchema = z.object({
  format: z.literal(REPORT_FORMAT),
  agent: z.object({ version: text(40), platform: z.enum(["macos", "windows"]), arch: text(40), translated: z.boolean().default(false) }),
  collected_at: z.string().max(40).refine((v) => !Number.isNaN(Date.parse(v)), "not a time"),
  system: z.object({
    manufacturer: optText(), model_name: optText(), marketing_name: optText(), model_identifier: optText(), model_number: optText(),
    serial_number: optText(), system_uuid: optText(), board_serial: optText(), board_id: optText(),
    chassis: z.enum(["laptop", "all_in_one", "desktop", "unknown"]).default("unknown"),
    os_name: optText(), os_version: optText(), os_build: optText(), firmware_version: optText(), computer_name: optText(),
    virtual_machine: z.boolean().default(false),
  }),
  cpu: z.object({
    name: optText(), vendor: optText(), architecture: optText(40), cores: num, performance_cores: num, efficiency_cores: num,
    threads: num, max_clock_mhz: num,
  }),
  memory: z.object({
    total_bytes: num, type: optText(), manufacturer: optText(), total_slots: num, upgradeable: bool,
    modules: list(z.object({ slot: optText(), capacity_bytes: num, speed_mhz: num, type: optText(), manufacturer: optText(), part_number: optText() })),
  }),
  storage: list(z.object({
    model: optText(), serial_number: optText(), firmware_version: optText(), capacity_bytes: num, free_bytes: num,
    media_type: z.enum(["SSD", "HDD"]).nullish().transform((v) => v ?? null), bus_type: optText(40),
    is_external: z.boolean().default(false), is_system_disk: bool, device_id: optText(60), smart_status: optText(60),
    health_source: optText(120), raw_health: z.record(z.string().max(80), z.string().max(80)).default({}),
  })),
  battery: z.object({
    present: z.boolean(), name: optText(), manufacturer: optText(), serial_number: optText(),
    design_capacity_mah: num, full_charge_capacity_mah: num, current_capacity_mah: num, voltage_mv: num, charge_percent: num,
    cycle_count: num, is_charging: bool, external_connected: bool, fully_charged: bool, condition: optText(60),
    maximum_capacity_percent: num, temperature_c: num, adapter_watts: num, adapter_name: optText(),
  }).nullish().transform((v) => v ?? null),
  gpus: list(z.object({ name: optText(), vendor: optText(), cores: num, vram_bytes: num })),
  displays: list(z.object({ name: optText(), builtin: z.boolean(), width_px: num, height_px: num, refresh_hz: num, size_inches: num })),
  peripherals: z.object({
    cameras: list(z.object({ name: text(), builtin: bool })), microphones: list(z.object({ name: text(), builtin: bool })),
    speakers: list(z.object({ name: text(), builtin: bool })), keyboards: list(z.object({ name: text(), builtin: bool })),
    pointing_devices: list(z.object({ name: text(), builtin: bool, kind: z.enum(["trackpad", "mouse", "unknown"]) })),
    usb_devices: list(z.object({ name: text(), vendor: optText(), speed: optText(60) }), 128),
    wifi: z.object({ present: z.boolean(), name: optText(), powered: bool }).nullish().transform((v) => v ?? null),
    bluetooth: z.object({ present: z.boolean(), name: optText(), powered: bool }).nullish().transform((v) => v ?? null),
    ethernet: list(text()), touch_id: bool, thunderbolt_ports: num,
  }),
  security: z.object({ secure_boot: optText(80), filevault: bool, activation_lock: bool, sip: bool }),
  thermal: z.object({ state: z.enum(["nominal", "fair", "serious", "critical"]).nullish().transform((v) => v ?? null), cpu_speed_limit_percent: num }),
  diagnostics: list(z.object({
    id: z.enum(["Cpu", "Memory", "StoragePerformance", "Thermal", "Network"]), result: z.enum(["PASS", "FAIL", "NOT AVAILABLE"]),
    started_at: text(40), duration_ms: z.number().finite().nonnegative(), detail: text(600),
    measurements: z.record(z.string().max(80), z.union([z.string().max(200), z.number().finite(), z.boolean()])).default({}),
  })),
  issues: list(z.object({ field: text(80), status: z.enum(["UNAVAILABLE", "UNSUPPORTED", "ERROR"]), reason: text(300) }), 100),
});

export type AgentReport = z.infer<typeof reportSchema>;
export type AgentStorage = AgentReport["storage"][number];
export type AgentDiagnostic = AgentReport["diagnostics"][number];

/** An empty report for a computer described by hand (no agent available). Nothing in it is assumed. */
export function emptyReport(platform: "macos" | "windows", now = new Date()): AgentReport {
  return reportSchema.parse({
    format: REPORT_FORMAT, agent: { version: "manual", platform, arch: "unknown" }, collected_at: now.toISOString(),
    system: {}, cpu: {}, memory: {}, peripherals: {}, security: {}, thermal: {},
    issues: [{ field: "hardware", status: "UNAVAILABLE", reason: "Entered by the inspector; no diagnostic agent was used." }],
  });
}
