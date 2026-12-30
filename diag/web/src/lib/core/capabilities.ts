import type { AgentReport } from "./report";

/** What a computer has, decided from what it reported. Every checklist is generated from this and nothing else. */
export type DeviceKind = "MacBook Air" | "MacBook Pro" | "MacBook" | "iMac" | "iMac Pro" | "Mac mini" | "Mac Studio" | "Mac Pro" | "Laptop" | "Desktop" | "All-in-One" | "Unknown";
/** yes = built in or connected; external = this kind of computer uses a separate one; no = it cannot have one; unknown = not reported. */
export type Presence = "yes" | "external" | "no" | "unknown";

export interface Capabilities {
  kind: DeviceKind;
  chassis: "laptop" | "all_in_one" | "desktop" | "unknown";
  appleSilicon: boolean;
  battery: Presence; display: Presence; keyboard: Presence; trackpad: Presence; camera: Presence; microphone: Presence; speakers: Presence;
  wifi: Presence; bluetooth: Presence;
}

const LAPTOPS: DeviceKind[] = ["MacBook Air", "MacBook Pro", "MacBook", "Laptop"];
const AIOS: DeviceKind[] = ["iMac", "iMac Pro", "All-in-One"];
const DESKTOPS: DeviceKind[] = ["Mac mini", "Mac Studio", "Mac Pro", "Desktop"];

/**
 * Identifiers from 2022 on no longer name the product ("Mac14,2"). The agent reads the name from the computer
 * itself; this table is used only when that failed. An identifier that is not listed stays Unknown.
 */
const MAC_IDENTIFIERS: Record<string, DeviceKind> = Object.fromEntries((Object.entries({
  "Mac Studio": "13,1 13,2 14,13 14,14 15,14 16,9", "MacBook Air": "14,2 14,15 15,12 15,13 16,12 16,13",
  "MacBook Pro": "14,5 14,6 14,7 14,9 14,10 15,3 15,6 15,7 15,8 15,9 15,10 15,11 16,1 16,5 16,6 16,7 16,8",
  "Mac mini": "14,3 14,12 16,10 16,11", "iMac": "15,4 15,5 16,2 16,3", "Mac Pro": "14,8",
}) as [DeviceKind, string][]).flatMap(([kind, ids]) => ids.split(" ").map((id) => [`Mac${id}`, kind])));

const NAMES: [RegExp, DeviceKind][] = [
  [/macbook\s*air/i, "MacBook Air"], [/macbook\s*pro/i, "MacBook Pro"], [/macbook/i, "MacBook"], [/imac\s*pro/i, "iMac Pro"], [/imac/i, "iMac"],
  [/mac\s*mini/i, "Mac mini"], [/mac\s*studio/i, "Mac Studio"], [/mac\s*pro/i, "Mac Pro"],
];

export function classify(r: AgentReport): DeviceKind {
  const s = r.system;
  for (const source of [s.model_name, s.marketing_name, s.model_identifier])
    for (const [re, kind] of NAMES) if (source && re.test(source)) return kind;
  const known = MAC_IDENTIFIERS[s.model_identifier ?? ""];
  if (known) return known;
  return s.chassis === "laptop" ? "Laptop" : s.chassis === "all_in_one" ? "All-in-One" : s.chassis === "desktop" ? "Desktop" : "Unknown";
}

export function capabilitiesOf(r: AgentReport): Capabilities {
  const kind = classify(r);
  const chassis = LAPTOPS.includes(kind) ? "laptop" : AIOS.includes(kind) ? "all_in_one" : DESKTOPS.includes(kind) ? "desktop" : "unknown";
  const manual = r.agent.version === "manual";
  const p = r.peripherals;
  const listed = (found: boolean, whenMissing: Presence): Presence => (found ? "yes" : manual ? "unknown" : whenMissing);
  // A laptop whose battery is missing still has a battery bay: the test stays, and the missing part is a finding.
  const battery: Presence = chassis === "laptop" ? "yes" : chassis === "unknown" ? (r.battery?.present ? "yes" : "unknown") : "no";
  const builtInScreen = chassis === "laptop" || chassis === "all_in_one";
  return {
    kind, chassis, appleSilicon: /arm64/i.test(r.cpu.architecture ?? "") || /^Apple M/i.test(r.cpu.name ?? ""),
    battery,
    display: builtInScreen ? "yes" : chassis === "desktop" ? "external" : "unknown",
    keyboard: chassis === "laptop" ? "yes" : chassis === "unknown" ? "unknown" : "external",
    trackpad: chassis === "laptop" ? "yes" : p.pointing_devices.some((d) => d.kind === "trackpad") ? "external" : chassis === "unknown" ? "unknown" : "no",
    // A laptop or iMac is built with camera and microphone: not finding one is a finding, not "not applicable".
    camera: builtInScreen ? "yes" : listed(p.cameras.length > 0, "no"),
    microphone: builtInScreen ? "yes" : listed(p.microphones.length > 0, "no"),
    speakers: builtInScreen ? "yes" : listed(p.speakers.length > 0, "no"),
    wifi: p.wifi ? (p.wifi.present || builtInScreen ? "yes" : "no") : builtInScreen ? "yes" : "unknown",
    bluetooth: p.bluetooth ? (p.bluetooth.present || builtInScreen ? "yes" : "no") : builtInScreen ? "yes" : "unknown",
  };
}
