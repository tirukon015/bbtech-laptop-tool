"use client";
import { useEffect, useState } from "react";
import { latestSubmission, newInspection, overallOf, primaryFields, type Inspection } from "@/lib/core/inspection";
import { UNKNOWN } from "@/lib/core/format";
import { APP_VERSION } from "@/lib/core/version";
import { addInspection, allInspections, deleteInspection, onChange } from "@/lib/client/db";
import { useApp, useBar } from "./AppFrame";
import { Icon } from "./icons";
import { Status, SubmissionChip, when } from "./ui";

/** Home has two modules, DETECT and TEST, like the Laptop Tool. Both work on this computer's open inspection. */
export function Home() {
  const { session, online, waiting } = useApp();
  const [list, setList] = useState<Inspection[] | null>(null), [error, setError] = useState(""), [history, setHistory] = useState(false), [itms, setItms] = useState("");
  useEffect(() => {
    const load = () => void allInspections().then(setList).catch(() => setError("This browser does not allow BBTech DIAG to save data. Use a normal (not private) window."));
    load();
    return onChange(load);
  }, []);
  useEffect(() => { const f = () => setHistory(location.hash === "#history"); f(); addEventListener("hashchange", f); return () => removeEventListener("hashchange", f); }, []);
  useEffect(() => { void fetch("/api/itms/status").then((r) => r.json()).then((s: { ready?: boolean; label?: string }) => setItms(s.ready ? s.label ?? "Ready" : "Not set up yet")).catch(() => setItms("Not confirmed")); }, [session.id]);
  useBar(history ? "History" : "BBTech DIAG", history ? "/" : "");

  /** This inspector's newest inspection goes on while it is not in ITMS; otherwise a new one begins. */
  async function go(step: "device" | "tests", fresh = false) {
    try {
      const last = fresh ? undefined : (await allInspections()).filter((i) => i.inspector.id === session.id).sort((a, b) => b.createdAt.localeCompare(a.createdAt))[0];
      // Detect, send, then test is one computer's normal way: TEST stays with the computer of this working day even after it was sent.
      const open = last && (latestSubmission(last)?.state !== "RECEIVED" || (step === "tests" && Date.now() - Date.parse(last.createdAt) < 12 * 3600_000)) ? last : undefined;
      const i = open ?? newInspection({ id: session.id, name: session.name });
      if (!open) await addInspection(i);
      location.href = `/inspection?id=${i.id}#${step}`;
    } catch { setError("The inspection could not be saved on this computer. Use a normal (not private) window."); }
  }
  if (history) return <History list={list} onNew={() => void go("device", true)} />;
  return (
    <div className="home">
      <img src="/logo-tile.png" alt="" width={96} height={96} />
      <h1>BBTech DIAG</h1><p className="muted">Choose what you want to do</p>
      {error && <p className="note bad" role="alert">{error}</p>}
      <div className="modules">
        <button className="tile module" onClick={() => void go("device")}><span className="disc"><Icon n="detect" size={28} /></span><b>DETECT</b><i>Read this computer</i><span>Brand, model, processor, memory, storage, SSD and battery health. Copy, export, QR Code or send to ITMS.</span></button>
        <button className="tile module" onClick={() => void go("tests")}><span className="disc"><Icon n="test" size={28} /></span><b>TEST</b><i>Check this computer</i><span>Keyboard, trackpad, display, colours, battery, SSD and more. Condition, photos and repairs.</span></button>
      </div>
      <a className="tile wide-tile" href="#history"><span className="disc s"><Icon n="history" size={20} /></span><span className="grow"><b>History</b><span>{list?.length ? `${list.length} inspection(s) saved on this computer${waiting ? `, ${waiting} waiting for ITMS` : ""}.` : "Inspections saved on this computer."}</span></span><Icon n="right" size={16} /></a>
      <footer>{[`Version ${APP_VERSION}`, session.name, online ? "Online" : "Offline: results are saved on this computer", `Send to ITMS: ${itms || "checking"}`, ...(waiting ? [`${waiting} waiting for ITMS`] : [])].join("   ·   ")}</footer>
    </div>
  );
}

function History({ list, onNew }: { list: Inspection[] | null; onNew: () => void }) {
  const [find, setFind] = useState("");
  const title = (i: Inspection) => { const p = primaryFields(i); return p.model && p.model !== UNKNOWN ? `${p.brand} ${p.model}` : "Computer not read yet"; };
  const shown = list?.filter((i) => { const p = primaryFields(i); return `${p.brand} ${p.model} ${p.serial_number} ${i.inspector.name}`.toLowerCase().includes(find.trim().toLowerCase()); });
  return (
    <div className="page">
      <div className="row"><h1 className="grow">History</h1><input type="search" aria-label="Search inspections" placeholder="Model, serial or inspector" value={find} onChange={(e) => setFind(e.target.value)} /><button className="btn primary" onClick={onNew}><Icon n="play" /> New inspection</button></div>
      {shown?.length ? <section className="card flush"><ul className="list">{shown.map((i) => { const s = latestSubmission(i), p = primaryFields(i); return (
        <li key={i.id}><a href={`/inspection?id=${i.id}`}><b>{title(i)}</b><span className="muted small">{p.serial_number ? `S/N ${p.serial_number}` : "No serial number"} · {i.inspector.name} · {when(i.createdAt)}</span></a>
          <Status value={overallOf(i)} /><SubmissionChip s={s} />
          <button className="link" aria-label={`Remove ${title(i)}`} onClick={() => { if (confirm(s?.state === "RECEIVED" ? "Remove this inspection from this computer? It stays in ITMS." : "This inspection is NOT in ITMS. Remove it for good?")) void deleteInspection(i.id); }}>Remove</button></li>); })}</ul></section>
        : <p className="muted">{list?.length ? `Nothing matches “${find}”.` : "No inspections on this computer yet."}</p>}
    </div>
  );
}
