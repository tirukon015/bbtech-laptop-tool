import m1 from "./macbook-pro-m1.json";
import { reportSchema, type AgentReport } from "@/lib/core/report";
import { newInspection, type Inspection } from "@/lib/core/inspection";
import type { TestResult, TestStatus } from "@/lib/core/tests";

/** Simulated hardware. None of these values were read from a real computer. */
type Raw = Record<string, any>;
export const m1Raw = (): Raw => structuredClone(m1) as Raw;
export const report = (change: (r: Raw) => void = () => {}): AgentReport => { const r = m1Raw(); change(r); return reportSchema.parse(r); };

const desktop = (name: string, id: string, chassis: string, more: (r: Raw) => void = () => {}) => (r: Raw) => {
  Object.assign(r.system, { model_name: name, marketing_name: name, model_identifier: id, chassis });
  r.battery = null;
  r.peripherals.keyboards = [{ name: "Magic Keyboard", builtin: false }];
  r.peripherals.pointing_devices = [{ name: "Magic Mouse", builtin: false, kind: "mouse" }];
  more(r);
};
const intel = (cpu: string) => (r: Raw) => {
  r.agent.arch = "x86_64";
  r.cpu = { name: cpu, vendor: "Intel", architecture: "x86_64", cores: 4, threads: 8, max_clock_mhz: 2300 };
  r.memory = { total_bytes: 17179869184, type: "LPDDR3", manufacturer: null, total_slots: 2, upgradeable: false, modules: [0, 1].map((n) => ({ slot: `Bank ${n}`, capacity_bytes: 8589934592, speed_mhz: 2133, type: "LPDDR3", manufacturer: "Samsung", part_number: "K4E" })) };
};
const externalOnly = (r: Raw) => { r.displays = [{ name: "DELL U2720Q", builtin: false, width_px: 3840, height_px: 2160, refresh_hz: 60, size_inches: 27 }]; r.peripherals.cameras = []; r.peripherals.microphones = []; r.peripherals.touch_id = null; };

export const macs = {
  macbookProM1: () => report(),
  macbookAirM2: () => report((r) => Object.assign(r.system, { model_name: "MacBook Air", marketing_name: "MacBook Air (M2, 2022)", model_identifier: "Mac14,2" })),
  macbookProIntel: () => report((r) => { Object.assign(r.system, { model_identifier: "MacBookPro15,2", marketing_name: "MacBook Pro (13-inch, 2018, Four Thunderbolt 3 Ports)" }); intel("Intel(R) Core(TM) i5-8259U CPU @ 2.30GHz")(r); }),
  imacM3: () => report(desktop("iMac", "Mac15,4", "all_in_one", (r) => { r.cpu.name = "Apple M3"; r.displays[0].size_inches = 23.5; })),
  imacIntel: () => report((r) => { desktop("iMac", "iMac19,1", "all_in_one")(r); intel("Intel(R) Core(TM) i5-8500 CPU @ 3.00GHz")(r); r.storage[0] = { ...r.storage[0], model: "APPLE HDD ST1000DM003", bus_type: "SATA", media_type: "HDD", capacity_bytes: 1000204886016, raw_health: {}, smart_status: "Verified" }; }),
  macMiniM2: () => report(desktop("Mac mini", "Mac14,3", "desktop", externalOnly)),
  macStudio: () => report(desktop("Mac Studio", "Mac13,1", "desktop", externalOnly)),
};

let n = 0;
export function result(testId: string, status: TestStatus, more: Partial<TestResult> = {}): TestResult {
  n += 1;
  return { attemptId: `00000000-0000-4000-8000-${String(n).padStart(12, "0")}`, testId, status, method: "interactive", startedAt: null, completedAt: "2026-12-30T10:16:30", measurements: {}, detail: "", remarks: "", inspector: "Inspector One", inspectorId: "BBE-0001", ...more };
}
export function inspection(r: AgentReport = macs.macbookProM1(), results: TestResult[] = []): Inspection {
  const i = newInspection({ id: "BBE-0001", name: "Inspector One" }, new Date("2026-12-30T10:15:00"), "3f0c6a52-7d0e-4b60-9f0e-1f2d3c4b5a69");
  return { ...i, report: r, reportSource: "agent", results: Object.fromEntries(results.map((x) => [x.testId, x])), history: results };
}
