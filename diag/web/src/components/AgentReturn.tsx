"use client";
import { useEffect, useRef, useState } from "react";
import { useBar } from "./AppFrame";
import { applyReport } from "@/lib/core/apply-report";
import { readReturn, type Pairing } from "@/lib/core/pairing";
import { getInspection, getPairing, updateInspection, usePairing as consumePairing } from "@/lib/client/db";

/** The agent opens this page with the report after "#". It is checked, saved into its inspection, and removed from the address. */
export function AgentReturn() {
  useBar("DETECT", "/");
  const [error, setError] = useState(""), done = useRef(false);
  useEffect(() => {
    if (done.current) return;
    done.current = true;
    const fragment = location.hash;
    history.replaceState(null, "", "/agent");
    void (async () => {
      const nonce = new URLSearchParams(fragment.slice(1)).get("n") ?? "";
      const pairing: Pairing | undefined = nonce ? await getPairing(nonce) : undefined;
      const r = await readReturn(fragment, (n) => (n === pairing?.nonce ? pairing : undefined));
      if (!r.ok) return setError(r.reason);
      const current = await getInspection(r.pairing.inspectionId);
      if (!current) return setError("The inspection this scan belongs to is no longer on this computer.");
      const checked = applyReport(current, r.report, "agent");
      if (!checked.ok) return setError(checked.reason);
      await updateInspection(current.id, (i) => { const x = applyReport(i, r.report, "agent"); return x.ok ? x.inspection : i; });
      await consumePairing(nonce); // one scan, one report: the same address does not work a second time
      location.replace(`/inspection?id=${current.id}`);
    })().catch(() => setError("The report could not be saved. Use a normal (not private) window."));
  }, []);
  return <div className="page narrow">{error ? <><h1>The report was not accepted</h1><p className="note bad" role="alert">{error}</p><a className="btn primary" href="/">Back to inspections</a></> : <section className="card" role="status"><h2>Detecting hardware</h2><div className="busy" /><p className="muted">Saving what the agent read…</p></section>}</div>;
}
