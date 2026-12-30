"use client";
import { useEffect, useState } from "react";
import { latestSubmission, newInspection, overallOf, primaryFields, type Inspection } from "@/lib/core/inspection";
import { UNKNOWN } from "@/lib/core/format";
import { addInspection, allInspections, deleteInspection, onChange } from "@/lib/client/db";
import { useApp } from "./AppFrame";
import { Status, SubmissionChip, when } from "./ui";

export function Home() {
  const { session } = useApp();
  const [list, setList] = useState<Inspection[] | null>(null), [error, setError] = useState(""), [find, setFind] = useState("");
  useEffect(() => {
    const load = () => void allInspections().then(setList).catch(() => setError("This browser does not allow BBTECH DIAG to save data. Use a normal (not private) window."));
    load();
    return onChange(load);
  }, []);
  async function start() {
    const i = newInspection({ id: session.id, name: session.name });
    try { await addInspection(i); location.href = `/inspection?id=${i.id}`; } catch { setError("The inspection could not be saved on this computer. Use a normal (not private) window."); }
  }
  const title = (i: Inspection) => { const p = primaryFields(i); return p.model && p.model !== UNKNOWN ? p.model : "Device not read yet"; };
  const shown = list?.filter((i) => { const p = primaryFields(i); return `${p.model} ${p.serial_number} ${i.inspector.name}`.toLowerCase().includes(find.trim().toLowerCase()); });
  return (
    <div className="page narrow">
      <section className="hero">
        <h1>Inspect this computer</h1>
        <p className="muted">Reads the hardware, guides you through the tests for this model and sends the result to ITMS.</p>
        <button className="btn primary big" onClick={start}>Start inspection</button>
        {error && <p className="note bad" role="alert">{error}</p>}
      </section>
      {!!list?.length && (
        <section>
          <div className="row"><h2 className="grow">Inspections on this computer</h2>{list.length > 5 && <input type="search" aria-label="Search inspections" placeholder="Model, serial or inspector" value={find} onChange={(e) => setFind(e.target.value)} />}</div>
          <ul className="list">
            {shown!.map((i) => { const s = latestSubmission(i), p = primaryFields(i); return (
              <li key={i.id}>
                <a href={`/inspection?id=${i.id}`}><b>{title(i)}</b><span className="muted small">{p.serial_number || "No serial number"} · {i.inspector.name} · {when(i.createdAt)}</span></a>
                <Status value={overallOf(i)} /><SubmissionChip s={s} />
                <button className="btn small quiet" aria-label={`Remove ${title(i)}`} onClick={() => { if (confirm(s?.state === "RECEIVED" ? "Remove this inspection from this computer? It stays in ITMS." : "This inspection is NOT in ITMS. Remove it for good?")) void deleteInspection(i.id); }}>Remove</button>
              </li>); })}
          </ul>
          {shown!.length === 0 && <p className="muted">Nothing matches “{find}”.</p>}
        </section>
      )}
    </div>
  );
}
