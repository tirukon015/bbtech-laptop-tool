import type { AgentReport } from "./report";
import type { Capabilities, Presence } from "./capabilities";
import { batteryPercent, driveVerdict, judgedDrives } from "./health";

export const STATUSES = ["PASS", "WARNING", "FAIL", "NOT TESTED", "NOT AVAILABLE", "NOT APPLICABLE", "MANUAL VERIFICATION REQUIRED"] as const;
export type TestStatus = (typeof STATUSES)[number];
export type TestCategory = "Display" | "Input" | "Audio and camera" | "Power" | "Performance" | "Storage" | "Connectivity" | "Condition";
export type TestMethod = "interactive" | "agent" | "manual";
/** The screen that runs a test. "result" = nothing to run, only an observation to record. */
export type TestTool = "keyboard" | "pointer" | "pattern" | "colour" | "camera" | "speaker" | "microphone" | "network" | "result";

export interface TestDefinition {
  /** The Windows tool's id where it has the test (HardwareTest), otherwise "Custom:<title>" as the Windows tool names added tests. */
  id: string;
  name: string;
  category: TestCategory;
  /** Part of the Windows default checklist: it must have a result before the inspection is complete. */
  mandatory: boolean;
  tool: TestTool;
  help: string;
  needs: (c: Capabilities) => Presence;
  missing?: string;
}

const always = (): Presence => "yes";
export const CATALOG: readonly TestDefinition[] = [
  { id: "Display", name: "Display", category: "Display", mandatory: true, tool: "pattern", needs: (c) => c.display, help: "Look for dead or stuck pixels, lines, uneven backlight and flicker on each pattern." },
  { id: "ScreenColour", name: "Screen Colour", category: "Display", mandatory: true, tool: "colour", needs: (c) => c.display, help: "Each full-screen colour must be even, without tints or patches." },
  { id: "Keyboard", name: "Keyboard", category: "Input", mandatory: true, tool: "keyboard", needs: (c) => c.keyboard, help: "Press every key once. Keys light up when the computer receives them." },
  { id: "Touchpad", name: "Trackpad", category: "Input", mandatory: true, tool: "pointer", needs: (c) => c.trackpad, missing: "No trackpad on this device.", help: "Move, click, right-click, scroll with two fingers and pinch." },
  { id: "Mouse", name: "Mouse", category: "Input", mandatory: false, tool: "pointer", needs: () => "external", help: "Move, both buttons and the scroll wheel of a connected mouse." },
  { id: "Speaker", name: "Speakers", category: "Audio and camera", mandatory: false, tool: "speaker", needs: (c) => c.speakers, missing: "No built-in speakers reported.", help: "Listen to the left channel, the right channel and the sweep." },
  { id: "Headphone", name: "Headphone output", category: "Audio and camera", mandatory: false, tool: "speaker", needs: () => "external", help: "Connect headphones, then listen to each channel." },
  { id: "Microphone", name: "Microphone", category: "Audio and camera", mandatory: false, tool: "microphone", needs: (c) => c.microphone, missing: "No microphone reported.", help: "Speak while the level moves, then play the recording back." },
  { id: "Camera", name: "Camera", category: "Audio and camera", mandatory: false, tool: "camera", needs: (c) => c.camera, missing: "No camera reported.", help: "Check focus, colour and spots in the live picture." },
  { id: "Battery", name: "Battery health", category: "Power", mandatory: true, tool: "result", needs: (c) => c.battery, missing: "This device has no internal battery.", help: "Measured by the diagnostic agent: full charge capacity against design capacity." },
  { id: "Custom:Charging", name: "Charging", category: "Power", mandatory: false, tool: "result", needs: (c) => c.battery, missing: "This device has no internal battery.", help: "Connect the charger: the battery must start charging. Read the device again to update the values." },
  { id: "Custom:Power and startup", name: "Power and startup", category: "Power", mandatory: false, tool: "result", needs: always, help: "The computer starts normally, without error sounds, restarts or a flashing folder." },
  { id: "Custom:Processor load", name: "Processor load", category: "Performance", mandatory: false, tool: "result", needs: always, help: "The agent loads every core for a short time and checks each calculation." },
  { id: "Ram", name: "Memory", category: "Performance", mandatory: false, tool: "result", needs: always, help: "The agent writes and verifies patterns in free memory. This is not a complete memory test." },
  { id: "Custom:Thermal and stability", name: "Thermal and stability", category: "Performance", mandatory: false, tool: "result", needs: always, help: "The thermal state after load. Also listen for fan noise and watch for freezing." },
  { id: "Storage", name: "Storage health", category: "Storage", mandatory: true, tool: "result", needs: always, help: "Judged from the values the system drive reports." },
  { id: "Custom:Storage speed", name: "Storage speed", category: "Storage", mandatory: false, tool: "result", needs: always, help: "The agent writes, reads back and verifies a temporary file." },
  { id: "WiFi", name: "Wi-Fi", category: "Connectivity", mandatory: false, tool: "network", needs: (c) => c.wifi, missing: "No Wi-Fi adapter reported.", help: "Connected by Wi-Fi, the computer must reach the internet." },
  { id: "Bluetooth", name: "Bluetooth", category: "Connectivity", mandatory: false, tool: "result", needs: (c) => c.bluetooth, missing: "No Bluetooth adapter reported.", help: "Turn Bluetooth on and connect or find a device." },
  { id: "Usb", name: "USB and ports", category: "Connectivity", mandatory: false, tool: "result", needs: always, help: "Connect a known-good device to every port. A listed controller does not prove a port works." },
  { id: "Custom:External display", name: "External display", category: "Connectivity", mandatory: false, tool: "result", needs: () => "external", help: "Connect a monitor and check that it is recognised." },
  { id: "PhysicalInspection", name: "Physical inspection", category: "Condition", mandatory: false, tool: "result", needs: always, help: "Your overall verdict on the body, after filling in Condition. Cosmetic marks alone are not a hardware failure." },
];

export interface ChecklistItem extends TestDefinition { applicable: boolean; required: boolean; external: boolean; naReason: string }

/**
 * The checklist of one computer. A test for hardware it cannot have is NOT APPLICABLE and never shown as a failure.
 * Mandatory tests of separate parts (a Mac mini's monitor and keyboard) become optional: they are not this device.
 */
export function checklistFor(c: Capabilities): ChecklistItem[] {
  return CATALOG.map((t) => {
    const presence = t.needs(c);
    return { ...t, applicable: presence !== "no", external: presence === "external", required: t.mandatory && presence !== "no" && presence !== "external" , naReason: presence === "no" ? (t.missing ?? "This device does not have this hardware.") : "" };
  });
}

export interface TestResult {
  /** Identifies this attempt everywhere it is sent. A repeated test is a new attempt. */
  attemptId: string;
  testId: string;
  status: TestStatus;
  method: TestMethod;
  startedAt: string | null;
  completedAt: string;
  measurements: Record<string, string | number | boolean>;
  detail: string;
  remarks: string;
  inspector: string;
  inspectorId: string;
}

export type OverallResult = "PASS" | "FAIL" | "INCOMPLETE";

/** Port of OverallResultCalculator: selected tests are the required ones and every other test that was given a result. */
export function overallResult(items: ChecklistItem[], results: Record<string, TestResult>): OverallResult {
  const selected = items.filter((i) => i.applicable && (i.required || (results[i.id] && results[i.id]!.status !== "NOT TESTED" && results[i.id]!.status !== "NOT APPLICABLE")));
  const status = selected.map((i) => results[i.id]?.status ?? "NOT TESTED");
  if (status.includes("FAIL")) return "FAIL";
  return status.length > 0 && status.every((s) => s === "PASS" || s === "WARNING") ? "PASS" : "INCOMPLETE";
}

/** Why a result may not be recorded, or null. Port of MeasuredResultRules: a pass needs a measurement. */
export function blockedReason(testId: string, status: TestStatus, r: AgentReport | null): string | null {
  if (testId === "Battery") {
    const pct = r ? batteryPercent(r) : null;
    if ((status === "PASS" || status === "WARNING") && pct == null)
      return r?.battery?.present ? "The battery's health could not be measured. Record Not available." : "No battery was detected. Record Not available, or Fail if the battery is missing or dead.";
    if (status === "NOT AVAILABLE" && pct != null) return `The battery health was measured (${Math.floor(pct)}%). Record the measured result.`;
  }
  if (testId === "Storage") {
    const drives = r ? judgedDrives(r).map(driveVerdict) : [];
    const has = (...s: string[]) => drives.some((d) => s.includes(d.status));
    const unread = drives.length === 0 || has("Unknown", "Not Supported");
    if (status === "PASS" && has("Critical")) return "The measured drive health is Critical. Record Fail.";
    if (status === "PASS" && has("Warning")) return "The measured drive health is Warning. Record Warning.";
    if (status === "WARNING" && has("Critical")) return "The measured drive health is Critical. Record Fail.";
    if ((status === "PASS" || (status === "WARNING" && !has("Warning"))) && unread) return "The system drive's health could not be measured. Record Not available.";
    if (status === "NOT AVAILABLE" && !unread) return "The system drive's health was measured. Record the measured result.";
  }
  return null;
}

export interface Suggestion { status: TestStatus; detail: string; measurements: Record<string, string | number | boolean>; startedAt?: string }

/**
 * What the agent's measurements point to. Only checks the agent really performed can suggest a pass; the inspector
 * confirms every one. Battery follows the Windows screen's bands (80 and 60 percent).
 */
export function suggestionFor(testId: string, r: AgentReport): Suggestion | null {
  const diag = (id: string) => r.diagnostics.find((d) => d.id === id);
  const fromDiag = (id: string): Suggestion | null => { const d = diag(id); return d ? { status: d.result, detail: d.detail, measurements: d.measurements, startedAt: d.started_at } : null; };
  switch (testId) {
    case "Battery": {
      if (r.agent.version === "manual") return null;
      const pct = batteryPercent(r), b = r.battery;
      if (!b?.present) return { status: "MANUAL VERIFICATION REQUIRED", detail: "No battery was detected in this laptop.", measurements: {} };
      const m: Suggestion["measurements"] = {};
      if (b.cycle_count != null) m.cycle_count = b.cycle_count;
      if (b.design_capacity_mah != null) m.design_capacity_mah = b.design_capacity_mah;
      if (b.full_charge_capacity_mah != null) m.full_charge_capacity_mah = b.full_charge_capacity_mah;
      if (pct == null) return { status: "NOT AVAILABLE", detail: "The battery did not report its capacities.", measurements: m };
      m.health_percent = pct;
      const service = /service|replace|poor/i.test(b.condition ?? "");
      return { status: pct < 60 ? "FAIL" : pct < 80 || service ? "WARNING" : "PASS", detail: `Health ${Math.floor(pct)}%${b.cycle_count != null ? `, ${b.cycle_count} cycles` : ""}${b.condition ? `, condition ${b.condition}` : ""}`, measurements: m };
    }
    case "Custom:Charging": {
      const b = r.battery;
      if (!b?.present || b.external_connected == null) return null;
      if (!b.external_connected) return { status: "NOT TESTED", detail: "No charger is connected.", measurements: {} };
      const ok = b.is_charging === true || b.fully_charged === true;
      return { status: ok ? "PASS" : "MANUAL VERIFICATION REQUIRED", detail: b.is_charging ? "Charging." : b.fully_charged ? "Connected and fully charged." : "Connected, not charging. macOS may be holding the charge; check again later.", measurements: { ...(b.adapter_watts != null && { adapter_watts: b.adapter_watts }) } };
    }
    case "Storage": {
      const drives = judgedDrives(r);
      if (!drives.length) return null;
      const v = drives.map(driveVerdict);
      const worst = (["Critical", "Warning", "Unknown", "Not Supported", "Healthy"] as const).map((s) => v.find((x) => x.status === s)).find(Boolean)!;
      const m: Suggestion["measurements"] = { status: worst.status };
      if (worst.healthPercent != null) m.health_percent = worst.healthPercent;
      if (worst.powerOnHours != null) m.power_on_hours = worst.powerOnHours;
      if (worst.temperatureC != null) m.temperature_c = worst.temperatureC;
      return { status: worst.status === "Critical" ? "FAIL" : worst.status === "Warning" ? "WARNING" : worst.status === "Healthy" ? "PASS" : "NOT AVAILABLE", detail: worst.reason, measurements: m };
    }
    case "Custom:Processor load": return fromDiag("Cpu");
    case "Ram": return fromDiag("Memory");
    case "Custom:Storage speed": return fromDiag("StoragePerformance");
    case "Custom:Thermal and stability": return fromDiag("Thermal");
    case "Bluetooth": return r.peripherals.bluetooth?.present ? { status: "MANUAL VERIFICATION REQUIRED", detail: `Adapter found${r.peripherals.bluetooth.powered === false ? ", switched off" : ""}. Connect a device to confirm.`, measurements: {} } : null;
    case "Usb": return r.peripherals.usb_devices.length ? { status: "MANUAL VERIFICATION REQUIRED", detail: `${r.peripherals.usb_devices.length} USB device(s) connected: ${r.peripherals.usb_devices.slice(0, 5).map((d) => d.name).join(", ")}`, measurements: { usb_devices: r.peripherals.usb_devices.length } } : null;
    case "Custom:External display": { const n = r.displays.filter((d) => !d.builtin).length; return n ? { status: "MANUAL VERIFICATION REQUIRED", detail: `${n} external display(s) recognised.`, measurements: { external_displays: n } } : null; }
    default: return null;
  }
}
