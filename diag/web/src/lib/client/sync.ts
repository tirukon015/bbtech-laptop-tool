import { latestSubmission, type Inspection, type Submission } from "@/lib/core/inspection";
import { buildItmsPayload } from "@/lib/core/payload";
import { allInspections, getInspection, updateInspection } from "./db";

/** Retry delay after failed attempts, as the Windows tool: 1, 2, 4 ... minutes, at most 30. */
export const backoffMs = (attempts: number) => Math.min(30, 2 ** Math.max(0, attempts - 1)) * 60_000;
export const isDue = (s: Submission, now = Date.now()) => s.state === "PENDING" && s.category !== "DESTINATION_CHANGED" && (!s.nextAttemptAt || Date.parse(s.nextAttemptAt) <= now);

/** Whether pressing Send continues the waiting request, or makes a new one. */
export function nextRequest(i: Inspection): { reuse: true } | { reuse: false; requestId: string; updates: string | null } {
  const last = latestSubmission(i);
  if (last?.state === "PENDING" && last.category !== "DESTINATION_CHANGED") return { reuse: true };
  const received = i.submissions.findLast((s) => s.state === "RECEIVED");
  return { reuse: false, requestId: last ? crypto.randomUUID() : i.id, updates: received?.requestId ?? null };
}

/** Saves the request with its exact text before anything is sent. */
export async function queueSubmission(id: string): Promise<void> {
  const i = await getInspection(id);
  if (!i) throw new Error("This inspection is no longer on this computer.");
  const next = nextRequest(i);
  if (next.reuse) { await updateInspection(id, (x) => patchLast(x, { nextAttemptAt: null })); return; }
  const completed = { ...i, completedAt: i.completedAt ?? new Date().toISOString() };
  const payload = await buildItmsPayload(completed, next.requestId, next.updates);
  await updateInspection(id, (x) => {
    // Another tab may have queued it in the meantime: one inspection never gets two waiting requests.
    if (nextRequest(x).reuse) return x;
    const s: Submission = {
      requestId: next.requestId, payload, updatesRequestId: next.updates, state: "PENDING", category: "", message: "Waiting to be sent.", httpStatus: null, receipt: "", traceability: "",
      destination: "", attempts: 0, createdAt: new Date().toISOString(), lastAttemptAt: null, nextAttemptAt: null, receivedAt: null,
    };
    return { ...x, completedAt: completed.completedAt, submissions: [...x.submissions, s] };
  });
}

const patchLast = (i: Inspection, p: Partial<Submission>): Inspection => ({ ...i, submissions: i.submissions.map((s, n) => (n === i.submissions.length - 1 ? { ...s, ...p } : s)) });

export type SyncResult = "ok" | "signed-out" | "offline";
interface Answer { outcome: { state: Submission["state"]; category: string; message: string; httpStatus: number | null; retryable: boolean; receipt: string; traceability: Submission["traceability"] }; destination: string; label: string }

async function sendOne(i: Inspection): Promise<SyncResult> {
  const s = latestSubmission(i)!;
  const mine = (change: (x: Submission) => Partial<Submission>) => updateInspection(i.id, (x) => (latestSubmission(x)?.requestId === s.requestId ? patchLast(x, change(latestSubmission(x)!)) : x));
  let res: Response, body: Partial<Answer> & { error?: string };
  try {
    res = await fetch("/api/itms/submit", { method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ payload: s.payload, destination: s.destination }) });
    body = await res.json();
  } catch {
    await mine((x) => ({ category: "OFFLINE", message: "No connection. The inspection is saved here and sent when the connection is back.", attempts: x.attempts + 1, lastAttemptAt: new Date().toISOString(), nextAttemptAt: new Date(Date.now() + backoffMs(x.attempts + 1)).toISOString() }));
    return "offline";
  }
  if (res.status === 401) { await mine(() => ({ category: "SIGNED_OUT", message: body.error ?? "Sign in again to send this inspection.", nextAttemptAt: null })); return "signed-out"; }
  const o = body.outcome;
  if (!o) {
    await mine((x) => ({ category: "SERVER_ERROR", message: "BBTECH DIAG could not process the request. It is tried again.", attempts: x.attempts + 1, lastAttemptAt: new Date().toISOString(), nextAttemptAt: new Date(Date.now() + backoffMs(x.attempts + 1)).toISOString() }));
    return "ok";
  }
  await mine((x) => {
    const attempts = x.attempts + 1, at = new Date();
    return {
      state: o.state, category: o.category, message: o.message, httpStatus: o.httpStatus, receipt: o.receipt, traceability: o.traceability, attempts, lastAttemptAt: at.toISOString(),
      destination: x.destination || (o.category === "DESTINATION_CHANGED" ? "" : body.destination ?? ""),
      nextAttemptAt: o.state === "PENDING" ? new Date(at.getTime() + (o.retryable ? backoffMs(attempts) : 30 * 60_000)).toISOString() : null, receivedAt: o.state === "RECEIVED" ? at.toISOString() : null,
    };
  });
  return "ok";
}

async function pass(only?: string): Promise<SyncResult> {
  for (const i of await allInspections()) {
    const s = latestSubmission(i);
    if (!s || s.state !== "PENDING" || (only ? i.id !== only : !isDue(s))) continue;
    const r = await sendOne(i);
    if (r !== "ok") return r;
  }
  return "ok";
}

let running: Promise<SyncResult> | null = null;
/** Sends what is due. Only one tab sends at a time; ITMS would recognise a repeated request id anyway. */
export async function sync(only?: string): Promise<SyncResult> {
  if (running) { await running; if (!only) return "ok"; }
  const work = () => pass(only);
  running = (navigator.locks ? navigator.locks.request("bbtech-diag-sync", work) : work()) as Promise<SyncResult>;
  try { return await running; } finally { running = null; }
}
