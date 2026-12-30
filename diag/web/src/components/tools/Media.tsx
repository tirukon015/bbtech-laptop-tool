"use client";
import { useEffect, useRef, useState } from "react";
import type { ToolProps } from "./Tool";

const why = (e: unknown, what: string) => {
  const n = e instanceof DOMException ? e.name : "";
  return n === "NotAllowedError" ? `Access to the ${what} was not allowed. Allow it for this website in Safari, Settings, Websites, and in System Settings, Privacy & Security.`
    : n === "NotFoundError" || n === "OverconstrainedError" ? `No ${what} was found. If the computer should have one, record Fail.`
    : n === "NotReadableError" ? `The ${what} is used by another program. Close it and try again.` : `The ${what} could not be opened.`;
};

export function CameraTool({ onEvidence }: ToolProps) {
  const video = useRef<HTMLVideoElement>(null), stream = useRef<MediaStream | null>(null);
  const [error, setError] = useState(""), [on, setOn] = useState(false), [devices, setDevices] = useState<MediaDeviceInfo[]>([]), [device, setDevice] = useState(""), [info, setInfo] = useState("");
  const stop = () => { stream.current?.getTracks().forEach((t) => t.stop()); stream.current = null; };
  useEffect(() => stop, []);
  async function start(id = device) {
    stop(); setError(""); setInfo("");
    try {
      const s = await navigator.mediaDevices.getUserMedia({ video: id ? { deviceId: { exact: id } } : { width: { ideal: 1920 } } });
      stream.current = s; setOn(true);
      const v = video.current!; v.srcObject = s; await v.play();
      setDevices((await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === "videoinput" && d.deviceId));
    } catch (e) { stop(); setOn(false); setError(why(e, "camera")); }
  }
  useEffect(() => {
    if (!on) return;
    const c = document.createElement("canvas"); c.width = 32; c.height = 18;
    let last = "", moving = 0;
    const timer = setInterval(() => {
      const v = video.current, g = c.getContext("2d", { willReadFrequently: true });
      if (!v?.videoWidth || !g || !stream.current) return;
      g.drawImage(v, 0, 0, 32, 18);
      const px = g.getImageData(0, 0, 32, 18).data; let sum = 0;
      for (let n = 0; n < px.length; n += 4) sum += (px[n]! + px[n + 1]! + px[n + 2]!) / 3;
      const brightness = Math.round(sum / (px.length / 4)), now = px.slice(0, 400).join();
      if (now !== last) moving += 1; last = now;
      const name = stream.current.getVideoTracks()[0]?.label ?? "Camera", ready = moving >= 3 && brightness > 4;
      setInfo(`${name}, ${v.videoWidth} × ${v.videoHeight}`);
      onEvidence({ ready, missing: brightness <= 4 ? "The picture is black. Uncover the camera; if it stays black, record Fail." : "Wait for a live picture.", detail: `Live picture from ${name}, ${v.videoWidth} x ${v.videoHeight}.`, measurements: { camera: name, width: v.videoWidth, height: v.videoHeight, brightness, live_frames: moving } });
    }, 400);
    return () => clearInterval(timer);
  }, [on, device, onEvidence]);
  return (
    <div className="tool"><div className="row"><button className="btn primary" onClick={() => void start()}>{on ? "Restart camera" : "Start camera"}</button>{on && <button className="btn" onClick={() => { stop(); setOn(false); }}>Stop</button>}
      {devices.length > 1 && <select aria-label="Camera" value={device} onChange={(e) => { setDevice(e.target.value); void start(e.target.value); }}>{devices.map((d) => <option key={d.deviceId} value={d.deviceId}>{d.label}</option>)}</select>}<span role="status" className="muted">{info}</span></div>
      {error && <p className="note bad" role="alert">{error}</p>}
      <video ref={video} playsInline muted className={on ? "" : "hidden"} /><p className="muted small">The picture is only shown here. It is not saved or sent.</p></div>
  );
}

export function SpeakerTool({ onEvidence }: ToolProps) {
  const ctx = useRef<AudioContext | null>(null), [played, setPlayed] = useState<Record<string, boolean>>({}), [now, setNow] = useState(""), [error, setError] = useState("");
  useEffect(() => () => void ctx.current?.close(), []);
  useEffect(() => { if (Object.keys(played).length) onEvidence({ ready: !!played.left && !!played.right, missing: "Play and listen to both channels first.", detail: `Played: ${Object.keys(played).join(", ")}. Judged by the inspector's ear.`, measurements: { left: !!played.left, right: !!played.right, sweep: !!played.sweep } }); }, [played, onEvidence]);
  async function play(what: "left" | "right" | "sweep") {
    try {
      const a = (ctx.current ??= new AudioContext()); await a.resume();
      const o = a.createOscillator(), g = a.createGain(), p = a.createStereoPanner(), t = a.currentTime, d = what === "sweep" ? 5 : 1.6;
      p.pan.value = what === "left" ? -1 : what === "right" ? 1 : 0;
      if (what === "sweep") { o.frequency.setValueAtTime(80, t); o.frequency.exponentialRampToValueAtTime(12000, t + d); } else o.frequency.value = 660;
      g.gain.setValueAtTime(0, t); g.gain.linearRampToValueAtTime(0.25, t + 0.05); g.gain.setValueAtTime(0.25, t + d - 0.1); g.gain.linearRampToValueAtTime(0, t + d);
      o.connect(g).connect(p).connect(a.destination); setNow(what); setError("");
      o.onended = () => { setNow(""); setPlayed((x) => ({ ...x, [what]: true })); };
      o.start(t); o.stop(t + d);
    } catch { setError("Sound could not be played in this browser."); }
  }
  return <div className="tool"><div className="row">{([["left", "Left channel"], ["right", "Right channel"], ["sweep", "Low to high sweep"]] as const).map(([k, l]) => <button key={k} className="btn" disabled={!!now} onClick={() => void play(k)}>{now === k ? "Playing…" : `${played[k] ? "✓ " : ""}${l}`}</button>)}</div>{error && <p className="note bad" role="alert">{error}</p>}<p className="muted small">Set the volume to about half. Listen for rattling, crackling or a silent side.</p></div>;
}

export function MicrophoneTool({ onEvidence }: ToolProps) {
  const [on, setOn] = useState(false), [error, setError] = useState(""), [clip, setClip] = useState(""), [level, setLevel] = useState(0), stopRef = useRef<() => void>(() => {});
  useEffect(() => () => stopRef.current(), []);
  useEffect(() => () => { if (clip) URL.revokeObjectURL(clip); }, [clip]);
  async function start() {
    setError(""); setClip("");
    try {
      const s = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false } });
      const a = new AudioContext(); await a.resume();
      const an = a.createAnalyser(); an.fftSize = 8192; /* 170 ms: longer than the 100 ms between two looks, so no short sound is missed */ a.createMediaStreamSource(s).connect(an);
      const rec = typeof MediaRecorder === "undefined" ? null : new MediaRecorder(s), parts: Blob[] = [], buf = new Float32Array(an.fftSize), name = s.getAudioTracks()[0]?.label ?? "Microphone";
      let peak = 0, loud = 0;
      if (rec) { rec.ondataavailable = (e) => parts.push(e.data); rec.onstop = () => { if (parts.some((p) => p.size)) setClip(URL.createObjectURL(new Blob(parts, { type: rec.mimeType }))); }; rec.start(); }
      const timer = setInterval(() => {
        an.getFloatTimeDomainData(buf); let m = 0; for (const v of buf) m = Math.max(m, Math.abs(v));
        peak = Math.max(peak, m); if (m > 0.02) loud += 1; setLevel(m);
        onEvidence({ ready: loud >= 3, missing: "Almost no sound was received. Speak louder, check the input level; if it stays silent, record Fail.", detail: `Sound received by ${name}, peak ${Math.round(peak * 100)}%.`, measurements: { microphone: name, peak_percent: Math.round(peak * 100) } });
      }, 100);
      const end = setTimeout(() => stopRef.current(), 10_000);
      stopRef.current = () => { stopRef.current = () => {}; clearInterval(timer); clearTimeout(end); if (rec?.state === "recording") rec.stop(); s.getTracks().forEach((t) => t.stop()); void a.close(); setOn(false); setLevel(0); };
      setOn(true);
    } catch (e) { setError(why(e, "microphone")); }
  }
  return <div className="tool"><div className="row"><button className="btn primary" onClick={() => (on ? stopRef.current() : void start())}>{on ? "Stop" : "Record 10 seconds"}</button><meter aria-label="Input level" min={0} max={1} value={Math.min(1, level * 2)} /></div>{error && <p className="note bad" role="alert">{error}</p>}{clip && <audio controls src={clip} />}<p className="muted small">The recording stays in this page and is gone when you leave it.</p></div>;
}
