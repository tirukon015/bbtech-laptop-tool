"use client";
import { useEffect, useRef, useState } from "react";
import type { ToolProps } from "./Tool";

const CELLS = 24;
export function PointerTool({ onEvidence, mouse }: ToolProps & { mouse: boolean }) {
  const area = useRef<HTMLDivElement>(null);
  const [done, setDone] = useState<Record<string, boolean>>({}), [cells, setCells] = useState<ReadonlySet<number>>(new Set());
  const mark = (k: string) => setDone((d) => (d[k] ? d : { ...d, [k]: true }));
  const steps: [string, string][] = [["click", "Click"], ["right", "Right-click"], ["double", "Double-click"], ["drag", "Press and drag"], ["scroll", "Scroll up and down"], ...(mouse ? [] : [["pinch", "Pinch to zoom (optional)"] as [string, string]])];
  useEffect(() => {
    const el = area.current!;
    // Not React handlers: the page must be able to stop its own scrolling and zooming here.
    const wheel = (e: WheelEvent) => { e.preventDefault(); if (e.ctrlKey) mark("pinch"); else if (e.deltaY < 0) mark("up"); else if (e.deltaY > 0) mark("down"); };
    const gesture = (e: Event) => { e.preventDefault(); mark("pinch"); };
    el.addEventListener("wheel", wheel, { passive: false }); el.addEventListener("gesturestart", gesture); el.addEventListener("gesturechange", gesture);
    return () => { el.removeEventListener("wheel", wheel); el.removeEventListener("gesturestart", gesture); el.removeEventListener("gesturechange", gesture); };
  }, []);
  const state: Record<string, boolean> = { ...done, scroll: !!done.up && !!done.down }, all = cells.size === CELLS;
  useEffect(() => {
    if (!cells.size && !Object.keys(done).length) return;
    const left = [...steps.filter(([k]) => k !== "pinch" && !state[k]).map(([, l]) => l.toLowerCase()), ...(all ? [] : ["move over the whole area"])];
    onEvidence({ ready: left.length === 0, missing: `Still to do: ${left.join(", ")}. If it does not work, record Fail.`, detail: `Movement ${cells.size}/${CELLS} zones; ${steps.filter(([k]) => state[k]).map(([, l]) => l.toLowerCase().replace(" (optional)", "")).join(", ") || "no buttons"}.`, measurements: { zones: cells.size, click: !!state.click, right_click: !!state.right, double_click: !!state.double, drag: !!state.drag, scroll: !!state.scroll, ...(!mouse && { pinch: !!state.pinch }) } });
  }, [done, cells]); // eslint-disable-line
  const start = useRef<{ x: number; y: number } | null>(null);
  return (
    <div className="tool">
      <ul className="ticks">{steps.map(([k, l]) => <li key={k} className={state[k] ? "done" : ""}>{state[k] ? "✓" : "○"} {l}</li>)}<li className={all ? "done" : ""}>{all ? "✓" : "○"} Move over every zone ({cells.size}/{CELLS})</li></ul>
      <div ref={area} className="pointer" aria-label="Pointer test area"
        onPointerMove={(e) => {
          const b = e.currentTarget.getBoundingClientRect(), x = Math.floor(((e.clientX - b.left) / b.width) * 6), y = Math.floor(((e.clientY - b.top) / b.height) * 4), n = Math.min(3, Math.max(0, y)) * 6 + Math.min(5, Math.max(0, x));
          setCells((s) => (s.has(n) ? s : new Set(s).add(n)));
          if (start.current && e.buttons === 1 && Math.hypot(e.clientX - start.current.x, e.clientY - start.current.y) > 60) mark("drag");
        }}
        onPointerDown={(e) => { if (e.button === 0) start.current = { x: e.clientX, y: e.clientY }; }} onPointerUp={() => { start.current = null; }}
        onClick={() => mark("click")} onDoubleClick={() => mark("double")} onContextMenu={(e) => { e.preventDefault(); mark("right"); }}>
        {Array.from({ length: CELLS }, (_, n) => <span key={n} className={cells.has(n) ? "seen" : ""} />)}
      </div>
      {!mouse && <p className="muted small">Press the corners as well: they must click like the middle.</p>}
    </div>
  );
}
