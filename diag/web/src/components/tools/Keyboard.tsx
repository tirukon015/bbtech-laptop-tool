"use client";
import { useEffect, useMemo, useState } from "react";
import type { ToolProps } from "./Tool";
import { keyboardEvidence, keyRows } from "./keys";

export function KeyboardTool({ onEvidence, report }: ToolProps) {
  const [on, setOn] = useState(false), [numpad, setNumpad] = useState(false), [seen, setSeen] = useState<ReadonlySet<string>>(new Set()), [down, setDown] = useState("");
  const rows = useMemo(() => keyRows(report.agent.platform, numpad), [report.agent.platform, numpad]);
  useEffect(() => {
    if (!on) return;
    const press = (e: KeyboardEvent) => {
      e.preventDefault(); e.stopPropagation();
      setDown(e.type === "keydown" ? e.code : "");
      // macOS sends only a key-up when Caps Lock is switched off.
      if (e.type === "keydown" || e.code === "CapsLock") setSeen((s) => (s.has(e.code) ? s : new Set(s).add(e.code)));
    };
    addEventListener("keydown", press, true); addEventListener("keyup", press, true);
    return () => { removeEventListener("keydown", press, true); removeEventListener("keyup", press, true); };
  }, [on]);
  useEffect(() => { if (seen.size) onEvidence(keyboardEvidence(rows, seen)); }, [seen, rows, onEvidence]);
  const e = keyboardEvidence(rows, seen);
  return (
    <div className="tool">
      <div className="row"><button className={`btn ${on ? "" : "primary"}`} onClick={(x) => { x.currentTarget.blur(); setOn(!on); }}>{on ? "Stop" : "Start keyboard test"}</button><label className="check"><input type="checkbox" checked={numpad} onChange={(x) => setNumpad(x.target.checked)} disabled={on} /> Has a number pad</label><span className="grow" /><span role="status">{e.detail}</span></div>
      <div className={`keyboard ${on ? "on" : ""}`} aria-label="Keyboard">{rows.map((r, n) => <div key={n}>{r.map((x) => <kbd key={x.code} style={{ flexGrow: x.w ?? 1 }} className={`${seen.has(x.code) ? "seen" : ""} ${down === x.code ? "down" : ""} ${x.optional ? "optional" : ""}`}>{x.label}</kbd>)}</div>)}</div>
      <p className="muted small">Dashed keys are optional: hold fn for F1 to F12. The fn, Touch ID and media keys never reach a web page; check them by hand. Do not press command with Q, W or tab.</p>
    </div>
  );
}
