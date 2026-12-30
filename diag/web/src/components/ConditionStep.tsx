"use client";
import { useState } from "react";
import { CONDITION_FIELDS, DEFECT_TYPES, SERVICE_KINDS } from "@/lib/core/condition";
import type { Accessories, Defect, Inspection, ServiceKind } from "@/lib/core/inspection";
import { deletePhoto, savePhoto } from "@/lib/client/db";
import { useApp } from "./AppFrame";
import { Choice, PhotoImage, TextField, when, type Change } from "./ui";

const MAX_PHOTOS = 24;
async function shrink(file: File): Promise<Blob> {
  const url = URL.createObjectURL(file);
  try {
    const img = new Image(); img.src = url; await img.decode();
    const k = Math.min(1, 1600 / Math.max(img.naturalWidth, img.naturalHeight)), c = document.createElement("canvas");
    c.width = Math.round(img.naturalWidth * k); c.height = Math.round(img.naturalHeight * k);
    c.getContext("2d")!.drawImage(img, 0, 0, c.width, c.height); // redrawing also drops location and camera data
    return await new Promise((ok, no) => c.toBlob((b) => (b ? ok(b) : no(new Error("photo"))), "image/jpeg", 0.82));
  } finally { URL.revokeObjectURL(url); }
}
const YESNO = [{ value: "yes", label: "Yes" }, { value: "no", label: "No" }] as const;
const yn = (v: boolean | null) => (v == null ? "" : v ? "yes" : "no");

export function ConditionStep({ i, change }: { i: Inspection; change: Change }) {
  const [error, setError] = useState("");
  const acc = <K extends keyof Accessories>(k: K, v: Accessories[K]) => void change((x) => ({ ...x, accessories: { ...x.accessories, [k]: v } }));
  async function addPhotos(files: File[], defectId: string | null) {
    setError("");
    if (i.photos.length + files.length > MAX_PHOTOS) return setError(`An inspection holds up to ${MAX_PHOTOS} photos.`);
    for (const f of files) {
      try {
        const id = crypto.randomUUID(), blob = await shrink(f);
        await savePhoto({ id, inspectionId: i.id, type: "image/jpeg", data: await blob.arrayBuffer() });
        await change((x) => ({ ...x, photos: [...x.photos, { id, defectId, name: f.name, type: "image/jpeg", caption: "", createdAt: new Date().toISOString() }] }));
      } catch { setError(`${f.name} could not be added. Use a JPEG, PNG or HEIC photo.`); }
    }
  }
  const removePhoto = async (id: string) => { await change((x) => ({ ...x, photos: x.photos.filter((p) => p.id !== id) })); await deletePhoto(id); };
  const photos = (defectId: string | null) => (
    <div className="photos">{i.photos.filter((p) => p.defectId === defectId).map((p) => <figure key={p.id}><PhotoImage id={p.id} alt={p.name} /><button className="btn small" onClick={() => void removePhoto(p.id)} aria-label={`Remove photo ${p.name}`}>Remove</button></figure>)}
      <label className="btn small">Add photo<input type="file" accept="image/*" multiple className="hidden" onChange={(e) => { const f = [...(e.target.files ?? [])]; e.target.value = ""; void addPhotos(f, defectId); }} /></label></div>
  );
  return (
    <>
      <section className="card"><h2>Body</h2>
        {CONDITION_FIELDS.map((f) => <Choice key={f.key} label={f.label} value={i.condition[f.key]} options={f.options.map((o) => ({ value: o, label: o }))} onPick={(v) => void change((x) => ({ ...x, condition: { ...x.condition, [f.key]: v } }))} />)}
      </section>
      <section className="card"><h2>Defects</h2>
        {i.defects.map((d) => <article key={d.id} className="entry"><div className="row"><b className="grow">{d.type}{d.location && `, ${d.location}`} <span className="chip">{d.severity}</span></b><button className="btn small quiet" onClick={() => { void change((x) => ({ ...x, defects: x.defects.filter((y) => y.id !== d.id), photos: x.photos.map((p) => (p.defectId === d.id ? { ...p, defectId: null } : p)) })); }}>Remove</button></div>{d.description && <p>{d.description}</p>}{photos(d.id)}</article>)}
        <form className="grid" onSubmit={(e) => {
          e.preventDefault(); const form = e.currentTarget, f = new FormData(form), s = (k: string) => String(f.get(k) ?? "").trim();
          const d: Defect = { id: crypto.randomUUID(), type: s("type"), location: s("location"), severity: s("severity") as Defect["severity"], description: s("description"), createdAt: new Date().toISOString() };
          void change((x) => ({ ...x, defects: [...x.defects, d] })).then(() => form.reset());
        }}>
          <label>Defect<select name="type" required defaultValue=""><option value="" disabled>Choose…</option>{DEFECT_TYPES.map((t) => <option key={t}>{t}</option>)}</select></label>
          <label>Kind<select name="severity"><option>Cosmetic</option><option>Functional</option></select></label>
          <label>Where<input name="location" maxLength={120} placeholder="For example: left rear corner" /></label>
          <label>Description<input name="description" maxLength={500} /></label>
          <div><button className="btn">Add defect</button></div>
        </form>
      </section>
      <section className="card"><h2>Photos of the computer</h2><p className="muted">Photos stay on this computer and in the printed report. ITMS has no place for them yet.</p>{photos(null)}{error && <p className="note bad" role="alert">{error}</p>}</section>
      <section className="card"><h2>Grade and accessories</h2>
        <Choice label="Grade" value={i.grade} options={(["Grade A", "Grade B", "Grade C"] as const).map((g) => ({ value: g, label: g }))} onPick={(v) => void change((x) => ({ ...x, grade: v }))} />
        <Choice label="Charger included" value={yn(i.accessories.charger_included)} options={YESNO} onPick={(v) => acc("charger_included", v ? v === "yes" : null)} />
        {i.accessories.charger_included && <div className="grid">
          <TextField label="Charger brand" value={i.accessories.charger_manufacturer} onSave={(v) => acc("charger_manufacturer", v)} maxLength={80} />
          <TextField label="Charger power (W)" inputMode="numeric" value={i.accessories.charger_wattage?.toString() ?? ""} onSave={(v) => { const n = Number(v); acc("charger_wattage", v.trim() && n > 0 && n < 1000 ? n : null); }} />
          <TextField label="Connector" value={i.accessories.connector_type} onSave={(v) => acc("connector_type", v)} placeholder="USB-C or MagSafe" maxLength={80} /></div>}
        <Choice label="Bag included" value={yn(i.accessories.bag_included)} options={YESNO} onPick={(v) => acc("bag_included", v ? v === "yes" : null)} />
        <Choice label="Adapter or dongle included" value={yn(i.accessories.dongle_included)} options={YESNO} onPick={(v) => acc("dongle_included", v ? v === "yes" : null)} />
        <TextField label="Accessory notes" value={i.accessories.notes} onSave={(v) => acc("notes", v)} />
      </section>
    </>
  );
}

export function ServiceStep({ i, change }: { i: Inspection; change: Change }) {
  const { session } = useApp();
  return (
    <section className="card"><h2>Repair and service</h2><p className="muted">Apple does not share its repair history. Record what is documented as confirmed, and everything else as reported or observed.</p>
      {i.service.map((s) => <article key={s.id} className="entry"><div className="row"><b className="grow">{s.component} <span className={`chip ${s.kind === "Repair needed" ? "warn" : ""}`}>{s.kind}</span></b><button className="btn small quiet" onClick={() => void change((x) => ({ ...x, service: x.service.filter((y) => y.id !== s.id) }))}>Remove</button></div><p>{s.description}</p><p className="muted small">{s.evidence && `Evidence: ${s.evidence}. `}{s.inspector}, {when(s.createdAt)}</p></article>)}
      <form className="grid" onSubmit={(e) => {
        e.preventDefault(); const form = e.currentTarget, f = new FormData(form), s = (k: string) => String(f.get(k) ?? "").trim();
        const kind = s("kind") as ServiceKind, evidence = form.elements.namedItem("evidence") as HTMLInputElement;
        evidence.setCustomValidity(kind === "Confirmed repair history" && !s("evidence") ? "Confirmed history needs its evidence, for example an invoice number." : "");
        if (!form.reportValidity()) { evidence.addEventListener("input", () => evidence.setCustomValidity(""), { once: true }); return; }
        void change((x) => ({ ...x, service: [...x.service, { id: crypto.randomUUID(), kind, component: s("component"), description: s("description"), evidence: s("evidence"), createdAt: new Date().toISOString(), inspector: session.name, inspectorId: session.id }] })).then(() => form.reset());
      }}>
        <label>Kind of record<select name="kind" required defaultValue=""><option value="" disabled>Choose…</option>{SERVICE_KINDS.map((k) => <option key={k}>{k}</option>)}</select></label>
        <label>Component<input name="component" required maxLength={60} placeholder="For example: Battery" /></label>
        <label>Description<input name="description" required maxLength={500} /></label>
        <label>Evidence<input name="evidence" maxLength={300} placeholder="Invoice, label or photo" /></label>
        <div><button className="btn">Add record</button></div>
      </form>
    </section>
  );
}
