"use client";
import { useCallback, useEffect, useRef, useState } from "react";
import type { ToolProps } from "./Tool";

const PATTERNS = [
  { name: "White", bg: "#fff" }, { name: "Black", bg: "#000" }, { name: "Grey", bg: "#808080" },
  { name: "Gradient", bg: "linear-gradient(90deg,#000,#fff)" }, { name: "Fine lines", bg: "repeating-linear-gradient(90deg,#000 0 1px,#fff 1px 2px)" },
  { name: "Grid", bg: "repeating-linear-gradient(0deg,transparent 0 49px,#fff 49px 50px),repeating-linear-gradient(90deg,#000 0 49px,#fff 49px 50px)" },
];
const COLOURS = [{ name: "Red", bg: "#f00" }, { name: "Green", bg: "#0f0" }, { name: "Blue", bg: "#00f" }, { name: "Cyan", bg: "#0ff" }, { name: "Magenta", bg: "#f0f" }, { name: "Yellow", bg: "#ff0" }, { name: "White", bg: "#fff" }];

export function ScreenTool({ onEvidence, colours }: ToolProps & { colours: boolean }) {
  const list = colours ? COLOURS : PATTERNS;
  const [at, setAt] = useState(-1), [seen, setSeen] = useState(0), box = useRef<HTMLDivElement>(null), shown = useRef(0);
  const close = useCallback(() => { setAt(-1); if (document.fullscreenElement) void document.exitFullscreen().catch(() => {}); }, []);
  // Each pattern must stay long enough to be looked at: a double click does not count two of them.
  const go = useCallback((d: number) => { if (d > 0 && Date.now() - shown.current < 400) return; setAt((n) => { const x = n + d; if (x >= list.length) { queueMicrotask(close); return n; } return Math.max(0, x); }); }, [close, list.length]);
  useEffect(() => { if (at < 0) return; shown.current = Date.now(); setSeen((s) => Math.max(s, at + 1)); box.current?.focus(); }, [at]);
  useEffect(() => { const f = () => { if (!document.fullscreenElement) setAt(-1); }; document.addEventListener("fullscreenchange", f); return () => document.removeEventListener("fullscreenchange", f); }, []);
  useEffect(() => { if (seen) onEvidence({ ready: seen === list.length, missing: `Only ${seen} of ${list.length} ${colours ? "colours" : "patterns"} were shown. View all of them.`, detail: `${colours ? "Colours" : "Patterns"} viewed ${seen}/${list.length}.`, measurements: { viewed: seen, total: list.length, resolution: `${Math.round(screen.width * devicePixelRatio)} x ${Math.round(screen.height * devicePixelRatio)}` } }); }, [seen, list.length, colours, onEvidence]);
  function start() { setAt(0); void document.documentElement.requestFullscreen?.().catch(() => {}); }
  return (
    <div className="tool">
      <div className="row"><button className="btn primary" onClick={start}>Show full screen</button><span role="status">{seen}/{list.length} viewed</span></div>
      <p className="muted small">Click or press the space bar for the next one, esc to stop. Set the brightness to maximum first.</p>
      {at >= 0 && <div ref={box} tabIndex={-1} className="pattern" role="dialog" aria-label={`Pattern ${list[at]!.name}`} style={{ background: list[at]!.bg }} onClick={() => go(1)}
        onKeyDown={(e) => { if (e.key === "Escape") close(); else if (e.key === "ArrowLeft") go(-1); else if ([" ", "Enter", "ArrowRight"].includes(e.key)) { e.preventDefault(); go(1); } }}><span>{list[at]!.name} · {at + 1}/{list.length}</span></div>}
    </div>
  );
}
