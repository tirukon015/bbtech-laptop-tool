/** Ports of BBTech.Core Parsing/CapacityFormatter.cs, CpuParser.cs, HardwareFacts.cs and BatteryHealth. */
export const UNKNOWN = "Unknown";
const DRIVE_SIZES = [
  16, 32, 60, 64, 80, 120, 128, 160, 180, 200, 240, 250, 256, 275, 320, 360, 400, 480, 500, 512, 525, 640, 750, 800, 960, 1000, 1024,
  1200, 1500, 1600, 1920, 2000, 2048, 3000, 3840, 4000, 4096, 5000, 6000, 7680, 8000, 8192, 10000, 12000, 14000, 16000, 18000, 20000,
];

const trimNum = (n: number, digits: number) => String(Number(n.toFixed(digits)));

export function formatRam(bytes: number | null): string {
  if (!bytes || bytes <= 0) return UNKNOWN;
  const gb = bytes / 1024 ** 3;
  return gb < 1 ? `${Math.round(bytes / 1024 ** 2)} MB` : `${Math.round(gb)} GB`;
}

/** Drive size as printed on the box, e.g. 500277790720 -> "500 GB". */
export function formatDrive(bytes: number | null): string {
  if (!bytes || bytes <= 0) return UNKNOWN;
  const gb = bytes / 1e9;
  let best = 0, bestDiff = Infinity;
  for (const size of DRIVE_SIZES) {
    const diff = Math.abs(gb - size) / size;
    if (diff < bestDiff) { bestDiff = diff; best = size; }
  }
  if (bestDiff <= 0.05) return best < 1000 ? `${best} GB` : `${trimNum(best % 1024 === 0 ? best / 1024 : best / 1000, 2)} TB`;
  return gb >= 1000 ? `${trimNum(gb / 1000, 1)} TB` : `${Math.round(gb)} GB`;
}

/**
 * Apple sells "256 GB" and "512 GB" drives that report 251 and 500 GB, which the rule above would call 250 and 500 GB.
 * Apple's model name states the size it was sold as ("APPLE SSD AP0512Q"); it is used when the measured size agrees within 8%.
 */
export function driveLabel(model: string | null, bytes: number | null): string {
  const sold = Number(/^APPLE (?:SSD|HDD) [A-Z]{2}0*(\d{3,4})[A-Z]?/i.exec(model ?? "")?.[1] ?? 0);
  if (sold && bytes && Math.abs(bytes / 1e9 - sold) / sold <= 0.08) return formatDrive(sold * 1e9);
  return formatDrive(bytes);
}

export function storageInterface(bus: string | null): string {
  const b = (bus ?? "").trim();
  if (/nvme|apple fabric/i.test(b)) return "NVMe";
  if (/usb/i.test(b)) return "USB";
  if (/^s?ata$/i.test(b)) return b.toUpperCase();
  return b;
}

export function storageKind(media: string | null, iface: string, external: boolean): string {
  const m = (media ?? "").toUpperCase();
  if (external || iface === "USB") return m ? `USB ${m}` : "USB drive";
  if (m !== "SSD" && m !== "HDD") return iface === "NVMe" ? "NVMe SSD" : "";
  if (iface === "NVMe") return m === "SSD" ? "NVMe SSD" : m;
  return iface === "SATA" ? `SATA ${m}` : m;
}

/** Full charge capacity as a percentage of design capacity; null when the numbers cannot be right. */
export function batteryHealth(design: number | null, full: number | null): number | null {
  if (!design || !full || design <= 0 || full <= 0) return null;
  const pct = (full * 100) / design;
  return pct > 150 || pct < 1 ? null : Math.round(pct * 10) / 10;
}
/** Rounded down so health is never overstated (87.9 -> "87%"). */
export const formatBatteryHealth = (pct: number | null) => (pct == null ? UNKNOWN : `${Math.floor(pct + 1e-9)}%`);

const ordinal = (n: number) => `${n}${n % 100 >= 11 && n % 100 <= 13 ? "th" : ["th", "st", "nd", "rd"][n % 10] ?? "th"}`;

export interface CpuInfo { family: string; generation: string; modelCode: string; vendor: string }

/** Intel names as the Windows tool reads them; Apple Silicon as "M1 Pro", generation "M1". */
export function parseCpu(raw: string | null): CpuInfo {
  const name = (raw ?? "").replace(/\((R|TM|C)\)|®|™/gi, " ").replace(/@\s*[\d.]+\s*GHz/i, " ").replace(/\bCPU\b/i, " ").replace(/\s+/g, " ").trim();
  const none: CpuInfo = { family: UNKNOWN, generation: UNKNOWN, modelCode: "", vendor: "" };
  if (!name) return none;
  const apple = /\bApple\s+((M\d+|A\d+)(?:\s+(?:Pro|Max|Ultra))?)\b/i.exec(name);
  if (apple) return { family: apple[1]!, generation: apple[2]!.toUpperCase(), modelCode: "", vendor: "Apple" };
  const core = /\bCore\s*-?(i[3579])\b(?:[\s-]+(?:[MQX]\s+|M)?([A-Z]?)(\d{3,5})([A-Z]{0,2}\d?[A-Z]?))?/i.exec(name);
  if (core) {
    const digits = core[3] ?? "", letter = core[2] ?? "";
    let gen = 0;
    if (digits && !letter) gen = digits.length === 3 ? 1 : digits.length === 5 || digits[0] === "1" ? Number(digits.slice(0, 2)) : Number(digits[0]);
    return { family: core[1]!.toLowerCase(), generation: gen >= 1 && gen <= 14 ? `${ordinal(gen)} Gen` : UNKNOWN, modelCode: digits ? letter + digits + (core[4] ?? "") : "", vendor: "Intel" };
  }
  const m = /\bCore\s*(m[357]?)[\s-]+(\d)Y(\d{2})/i.exec(name);
  if (m) {
    const gen = Number(m[2]);
    return { family: m[1]!.length === 1 ? "Core M" : m[1]!.toLowerCase(), generation: gen >= 5 && gen <= 8 ? `${ordinal(gen)} Gen` : UNKNOWN, modelCode: `${m[2]}Y${m[3]}`, vendor: "Intel" };
  }
  for (const [re, family] of [[/\bXeon\b/i, "Xeon"], [/\bCore\s*2\b/i, "Core 2"]] as const) if (re.test(name)) return { ...none, family, vendor: "Intel" };
  return { ...none, vendor: /intel/i.test(name) ? "Intel" : /apple/i.test(name) ? "Apple" : "" };
}
