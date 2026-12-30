"use client";
import { useEffect, useRef, useState } from "react";
import qrcode from "qrcode-generator";
import type { Inspection } from "@/lib/core/inspection";
import { qrPayload, qrText } from "@/lib/core/share";
import { saveFile, useCopy } from "./ui";

/** "Offline inspection QR code": the same data and format as the Laptop Tool's, for the scanner in ITMS. */
export function QrWindow({ i, onClose }: { i: Inspection; onClose: () => void }) {
  const box = useRef<HTMLDialogElement>(null), [qr, setQr] = useState<{ path: string; n: number; text: string } | null>(null), [error, setError] = useState(""), [done, copy] = useCopy();
  useEffect(() => { box.current?.showModal(); void qrText(qrPayload(i)).then((text) => {
    const q = qrcode(0, "M"); q.addData(text, "Byte"); q.make();
    const n = q.getModuleCount(); let path = "";
    for (let y = 0; y < n; y++) for (let x = 0; x < n; x++) if (q.isDark(y, x)) path += `M${x + 4} ${y + 4}h1v1h-1z`;
    setQr({ path, n: n + 8, text });
  }).catch(() => setError("The QR code could not be made.")); }, []); // eslint-disable-line
  const svg = qr && <svg xmlns="http://www.w3.org/2000/svg" viewBox={`0 0 ${qr.n} ${qr.n}`} shapeRendering="crispEdges" role="img" aria-label="Inspection QR code"><path fill="#fff" d={`M0 0h${qr.n}v${qr.n}H0z`} /><path fill="#000" d={qr.path} /></svg>;
  return (
    <dialog ref={box} onClose={onClose} aria-label="QR Code"><div className="in">
      {svg && <div className="qr">{svg}</div>}{error && <p className="note bad" role="alert">{error}</p>}
      <h1 style={{ fontSize: 20 }}>Offline inspection QR code</h1>
      <p className="muted">Where to scan it: in ITMS open Devices, Inspection Queue, press Physical Scanner or Camera Scanner, then scan this code. No internet is needed on this computer.</p>
      <div className="row end"><button className="btn" disabled={!qr} onClick={() => void copy(qr!.text)}>{done ? "Copied!" : "Copy data"}</button><button className="btn" disabled={!qr} onClick={(e) => saveFile(`qr-${i.id}.svg`, "image/svg+xml", e.currentTarget.closest(".in")!.querySelector(".qr")!.innerHTML)}>Save image…</button><button className="btn primary" onClick={() => box.current?.close()}>Close</button></div>
    </div></dialog>
  );
}
