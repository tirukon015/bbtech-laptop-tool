"use client";
import { useEffect, useState } from "react";
import { primaryFields } from "@/lib/core/inspection";
import { UNKNOWN } from "@/lib/core/format";
import { copyText } from "@/lib/core/share";
import { useBar } from "./AppFrame";
import { CopyLink, useInspection } from "./ui";
import { DeviceStep } from "./DeviceStep";
import { TestsStep } from "./TestsStep";
import { ConditionStep, ServiceStep } from "./ConditionStep";
import { SummaryStep } from "./SummaryStep";

const TITLES = { device: "DETECT", tests: "Hardware Testing", condition: "Condition and photos", service: "Repair and service", summary: "Send to ITMS" } as const;
type Step = keyof typeof TITLES;
const read = () => { const [s, id] = location.hash.slice(1).split("/"); return { step: (s && s in TITLES ? s : "device") as Step, test: s === "tests" && id ? decodeURIComponent(id) : "" }; };

export function InspectionPage() {
  const [i, change] = useInspection();
  const [at, setAt] = useState<{ step: Step; test: string }>({ step: "device", test: "" });
  useEffect(() => { const f = () => { setAt(read()); scrollTo(0, 0); }; f(); addEventListener("hashchange", f); return () => removeEventListener("hashchange", f); }, []);
  useBar(TITLES[at.step], at.test || at.step === "condition" || at.step === "service" ? "#tests" : at.step === "summary" ? "#device" : "/");
  if (i === undefined) return <p className="center muted" role="status">Loading…</p>;
  if (i === null) return <div className="page narrow"><h1>Inspection not found</h1><p className="muted">It is not on this computer, or it was removed.</p><div><a className="btn primary" href="/">Go to Home</a></div></div>;
  const p = primaryFields(i), known = (v: string) => (v && v !== UNKNOWN ? v : "");
  return (
    <>
      {at.step !== "device" && !at.test && <div className="strip"><div className="grow"><b className="bold">{known(p.model) ? [known(p.brand), p.model].filter(Boolean).join(" ") : "This computer is not read yet"}</b><br /><span className="muted small">{[p.serial_number && `S/N ${p.serial_number}`, known(p.cpu), known(p.ram), known(p.storage)].filter(Boolean).join("  ·  ") || "Open DETECT first, so the right tests are shown."}</span></div>
        {p.serial_number && <CopyLink text={p.serial_number}>Copy serial</CopyLink>}<CopyLink text={copyText(i)}>Copy all</CopyLink><a className="link" href="#device">{known(p.model) ? "Show details" : "Open DETECT"}</a></div>}
      {at.step === "device" && <DeviceStep i={i} change={change} />}
      {at.step === "tests" && <TestsStep i={i} change={change} open={at.test} />}
      {at.step === "condition" && <div className="page"><ConditionStep i={i} change={change} /></div>}
      {at.step === "service" && <div className="page"><ServiceStep i={i} change={change} /></div>}
      {at.step === "summary" && <SummaryStep i={i} change={change} />}
    </>
  );
}
