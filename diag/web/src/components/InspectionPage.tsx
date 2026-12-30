"use client";
import { useEffect, useState } from "react";
import { checklistOf, overallOf, primaryFields } from "@/lib/core/inspection";
import { UNKNOWN } from "@/lib/core/format";
import { Status, useInspection } from "./ui";
import { DeviceStep } from "./DeviceStep";
import { TestsStep } from "./TestsStep";
import { ConditionStep, ServiceStep } from "./ConditionStep";
import { SummaryStep } from "./SummaryStep";

const STEPS = ["device", "tests", "condition", "service", "summary"] as const;
type Step = (typeof STEPS)[number];
const NAMES: Record<Step, string> = { device: "Device", tests: "Tests", condition: "Condition", service: "Service", summary: "Summary" };
const fromHash = (): Step => STEPS.find((s) => s === location.hash.slice(1).split("/")[0]) ?? "device";

export function InspectionPage() {
  const [i, change] = useInspection();
  const [step, setStep] = useState<Step>("device");
  useEffect(() => { const read = () => { setStep(fromHash()); scrollTo(0, 0); }; read(); addEventListener("hashchange", read); return () => removeEventListener("hashchange", read); }, []);
  if (i === undefined) return <p className="center muted" role="status">Loading…</p>;
  if (i === null) return <div className="page narrow"><h1>Inspection not found</h1><p className="muted">It is not on this computer, or it was removed.</p><a className="btn primary" href="/">Back to inspections</a></div>;
  const p = primaryFields(i), items = checklistOf(i).filter((t) => t.applicable), done = items.filter((t) => i.results[t.id] && i.results[t.id]!.status !== "NOT TESTED").length;
  const next = STEPS[STEPS.indexOf(step) + 1];
  return (
    <div className="page">
      <a className="back" href="/">‹ All inspections</a>
      <div className="row head"><div className="grow"><h1>{p.model === UNKNOWN ? "New inspection" : p.model}</h1><p className="muted">{[p.serial_number, p.cpu !== UNKNOWN && p.cpu, p.ram !== UNKNOWN && p.ram, p.storage !== UNKNOWN && p.storage].filter(Boolean).join(" · ") || "Read the device to begin."}</p></div><Status value={overallOf(i)} /></div>
      <nav className="steps" aria-label="Inspection steps">{STEPS.map((s) => <a key={s} href={`#${s}`} aria-current={s === step ? "step" : undefined}>{NAMES[s]}{s === "tests" && <small>{done}/{items.length}</small>}</a>)}</nav>
      {step === "device" && <DeviceStep i={i} change={change} />}
      {step === "tests" && <TestsStep i={i} change={change} />}
      {step === "condition" && <ConditionStep i={i} change={change} />}
      {step === "service" && <ServiceStep i={i} change={change} />}
      {step === "summary" && <SummaryStep i={i} change={change} />}
      {next && <div className="row end"><a className="btn primary" href={`#${next}`}>Continue to {NAMES[next].toLowerCase()}</a></div>}
    </div>
  );
}
