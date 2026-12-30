/** Line icons in the style of the Laptop Tool's (its icon font exists on Windows only). Drawn here; 24 × 24. */
const P = {
  detect: "M15 15l6 6M10 17a7 7 0 100-14 7 7 0 000 14z", test: "M4 4h16v16H4zM6 14l3-1 2-6 3 10 2-5h2", back: "M20 12H4m7-7l-7 7 7 7", down: "M5 9l7 7 7-7", right: "M9 5l7 7-7 7",
  send: "M3 4l18 8-18 8 3-8zM6 12h9", again: "M20 11a8 8 0 10-2 6M20 5v6h-6", copy: "M8 8h12v13H8zM16 8V3H4v13h4", qr: "M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h2v2h-2zM18 18h2v2h-2zM18 14h2M14 18v2",
  history: "M4 12a8 8 0 108-8 8 8 0 00-7 4M4 4v4h4M12 8v5l3 2", play: "M7 4l12 8-12 8z", pass: "M4 13l5 5L20 6", fail: "M5 5l14 14M19 5L5 19", warn: "M12 3l10 18H2zM12 10v5M12 18v.5", ring: "M12 20a8 8 0 100-16 8 8 0 000 16z", ask: "M12 21a9 9 0 100-18 9 9 0 000 18zM9.500 9.500a2.500 2.500 0 115 0c0 2-2.500 2-2.500 4M12 17v.5", skip: "M5 5l9 7-9 7zM18 5v14",
  person: "M12 12a4 4 0 100-8 4 4 0 000 8zM4 21c0-4 3-7 8-7s8 3 8 7", camera: "M3 7h4l2-3h6l2 3h4v13H3zM12 17a4 4 0 100-8 4 4 0 000 8z", wrench: "M14 6a5 5 0 016-1l-3 3 2 2 3-3a5 5 0 01-7 6l-8 8-3-3 8-8a5 5 0 012-4z", report: "M6 3h9l4 4v14H6zM9 11h7M9 15h7", download: "M12 3v12m-5-5l5 5 5-5M4 20h16",
  Keyboard: "M2 6h20v12H2zM6 10h.5M10 10h.5M14 10h.5M18 10h.5M7 14h10", Touchpad: "M3 4h18v16H3zM3 14h18M12 14v6", Display: "M3 4h18v13H3zM8 21h8M12 17v4", ScreenColour: "M12 3a9 9 0 100 18c2 0 2-2 1-3s0-3 2-3h3c2 0 3-2 3-3 0-5-4-9-9-9zM8 9v.5M12 7v.5M16 9v.5M7 13v.5", Battery: "M2 8h17v9H2zM22 11v3M5 11h8v3H5z", Storage: "M3 8h18v8H3zM6 12h6M17 12v.5",
  Mouse: "M7 9a5 5 0 0110 0v6a5 5 0 01-10 0zM12 4v6", Speaker: "M4 9h4l5-5v16l-5-5H4zM16 9a4 4 0 010 6M19 6a8 8 0 010 12", Headphone: "M4 14v-2a8 8 0 0116 0v2M4 14h4v6H4zM16 14h4v6h-4z", Microphone: "M12 15a3 3 0 003-3V6a3 3 0 00-6 0v6a3 3 0 003 3zM6 11a6 6 0 0012 0M12 17v4", WiFi: "M2 9a15 15 0 0120 0M5.500 13a10 10 0 0113 0M9 16.500a5 5 0 016 0M12 20v.5",
  Bluetooth: "M6 7l12 10-6 5V2l6 5L6 17", Usb: "M12 21V4M9 7l3-4 3 4M12 17l-5-3v-3M12 14l5-3V8", Ram: "M3 7h18v10H3zM7 7v6M11 7v6M15 7v6M6 17v3M18 17v3", PhysicalInspection: "M7 4h10v17H7zM10 4V2h4v2M10 10h4M10 14h4", power: "M12 3v9M6 6a8 8 0 1012 0", heat: "M12 14V4a2 2 0 10-4 0v10a4 4 0 104 0zM16 6h3M16 10h3", chip: "M7 7h10v10H7zM10 3v4M14 3v4M10 17v4M14 17v4M3 10h4M3 14h4M17 10h4M17 14h4",
} as const;
export type IconName = keyof typeof P;
export const Icon = ({ n, size = 14 }: { n: IconName; size?: number }) => <svg aria-hidden width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={size > 20 ? 1.6 : 2} strokeLinecap="round" strokeLinejoin="round"><path d={P[n]} /></svg>;

const CUSTOM: Record<string, [IconName, string]> = { "Custom:Charging": ["power", "#16A34A"], "Custom:Power and startup": ["power", "#475569"], "Custom:Processor load": ["chip", "#4F46E5"], "Custom:Thermal and stability": ["heat", "#B91C1C"], "Custom:Storage speed": ["Storage", "#B45309"], "Custom:External display": ["Display", "#0369A1"], Camera: ["camera", "#0F766E"] };
/** The tile colour of each test: TestEntry.ToneFor in the Laptop Tool. */
const TONE: Record<string, string> = { Keyboard: "#2563EB", Touchpad: "#7C3AED", Display: "#0891B2", ScreenColour: "#DB2777", Battery: "#16A34A", Storage: "#D97706", Microphone: "#9333EA", Speaker: "#EA580C", WiFi: "#0284C7", Usb: "#475569", Ram: "#4F46E5", Headphone: "#C2410C", Bluetooth: "#1D4ED8", Mouse: "#64748B", PhysicalInspection: "#78716C" };
export function TestIcon({ id }: { id: string }) {
  const [n, c] = CUSTOM[id] ?? [(id in P ? id : "wrench") as IconName, TONE[id] ?? "#64748B"];
  return <span className="icon" style={{ background: c }}><Icon n={n} size={18} /></span>;
}
