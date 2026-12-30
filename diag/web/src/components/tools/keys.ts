export interface Key { code: string; label: string; w?: number; optional?: boolean }
const k = (code: string, label: string, w?: number, optional?: boolean): Key => ({ code, label, w, optional });
const letters = (s: string) => [...s].map((c) => k(`Key${c}`, c));
const isMac = (platform: string) => platform === "macos";

/** By physical position, so the test works in every keyboard language. Keys the system keeps for itself, or that not every model has, are optional. */
export function keyRows(platform: string, numpad: boolean): Key[][] {
  const mac = isMac(platform);
  const rows: Key[][] = [
    [k("Escape", "esc", 1.4, true), ...Array.from({ length: 12 }, (_, n) => k(`F${n + 1}`, `F${n + 1}`, 1, true))],
    [k("Backquote", "`"), ...[..."1234567890"].map((d) => k(`Digit${d}`, d)), k("Minus", "-"), k("Equal", "="), k("Backspace", mac ? "delete" : "Backspace", 1.6)],
    [k("Tab", "tab", 1.6), ...letters("QWERTYUIOP"), k("BracketLeft", "["), k("BracketRight", "]"), k("Backslash", "\\")],
    [k("CapsLock", "caps", 1.8), ...letters("ASDFGHJKL"), k("Semicolon", ";"), k("Quote", "'"), k("Enter", mac ? "return" : "Enter", 1.8)],
    [k("ShiftLeft", "shift", 2), k("IntlBackslash", "§", 1, true), ...letters("ZXCVBNM"), k("Comma", ","), k("Period", "."), k("Slash", "/"), k("ShiftRight", "shift", 2)],
    mac ? [k("ControlLeft", "control", 1.2), k("AltLeft", "option", 1.2), k("MetaLeft", "command", 1.4), k("Space", "space", 5), k("MetaRight", "command", 1.4), k("AltRight", "option", 1.2)]
      : [k("ControlLeft", "Ctrl", 1.2), k("MetaLeft", "Win", 1.2, true), k("AltLeft", "Alt", 1.2), k("Space", "Space", 5), k("AltRight", "Alt", 1.2, true), k("ControlRight", "Ctrl", 1.2, true)],
    [k("ArrowLeft", "←"), k("ArrowUp", "↑"), k("ArrowDown", "↓"), k("ArrowRight", "→")],
  ];
  if (numpad) rows.push([..."0123456789"].map((d) => k(`Numpad${d}`, `num ${d}`)), [["Decimal", "."], ["Add", "+"], ["Subtract", "-"], ["Multiply", "*"], ["Divide", "/"], ["Enter", "enter"]].map(([c, l]) => k(`Numpad${c}`, `num ${l}`)));
  return rows;
}
export function keyboardEvidence(rows: Key[][], seen: ReadonlySet<string>) {
  const needed = rows.flat().filter((x) => !x.optional), left = needed.filter((x) => !seen.has(x.code));
  const got = needed.length - left.length, extra = rows.flat().filter((x) => x.optional && seen.has(x.code)).length;
  return {
    ready: left.length === 0, missing: `${left.length} key(s) were not received: ${left.slice(0, 12).map((x) => x.label).join(" ")}${left.length > 12 ? " …" : ""}. Press them, or record Fail.`,
    detail: `${got}/${needed.length} keys received.`,
    measurements: { keys_received: got, keys_expected: needed.length, optional_keys_received: extra, ...(left.length > 0 && left.length <= 20 && { keys_missing: left.map((x) => x.code).join(" ") }) },
  };
}
