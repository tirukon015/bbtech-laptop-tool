import { after } from "next/server";
import { z } from "zod";
import { MAX_PAYLOAD_BYTES } from "@/lib/core/payload";
import { users } from "@/lib/server/env";
import { destination, forgetCredential } from "@/lib/server/destination";
import { reportToHub } from "@/lib/server/hub-report";
import { json, readLimited, sameOrigin } from "@/lib/server/http";
import { checkPayload, sendToItms } from "@/lib/server/itms";
import { currentSession } from "@/lib/server/session";

export const maxDuration = 90;
const schema = z.object({ payload: z.string().min(2), destination: z.string().max(200).default("") });

/** Sends one inspection to ITMS. The text is forwarded unchanged; this route checks it, adds the key and reads the answer. */
export async function POST(req: Request) {
  if (!sameOrigin(req)) return json(403, { error: "This request did not come from BBTECH DIAG." });
  const session = await currentSession();
  if (!session) return json(401, { error: "Your session has ended. Sign in again; the inspection is kept." });
  // The payload travels as a JSON string, so its quotes are escaped: allow for that, then measure the real size.
  const raw = await readLimited(req, MAX_PAYLOAD_BYTES * 2 + 1024);
  const refused = (category: string, message: string, status = 422) => json(status, { outcome: { state: "REJECTED", category, message, httpStatus: null, retryable: false, receipt: "", traceability: "" }, destination: "", label: "" });
  if (raw == null) return refused("TOO_LARGE", "The inspection is larger than ITMS accepts (1 MB).", 413);
  let body;
  try { body = schema.parse(JSON.parse(raw)); } catch { return refused("INVALID", "The request could not be read.", 400); }
  if (Buffer.byteLength(body.payload, "utf8") > MAX_PAYLOAD_BYTES) return refused("TOO_LARGE", "The inspection is larger than ITMS accepts (1 MB).", 413);
  const checked = checkPayload(body.payload);
  if (!checked.ok) return refused("INVALID", checked.message);
  // An inspection may be sent by a colleague (the queue of a shared Mac), but only in the name of a real inspector.
  if (!users().some((u) => u.name === checked.payload.tested_by)) return refused("UNKNOWN_INSPECTOR", `"${checked.payload.tested_by}" is not an inspector of this website any more. Ask an administrator.`);

  const d = await destination();
  if (!d.ok) return json(200, { outcome: { state: "PENDING", category: d.code, message: d.message, httpStatus: null, retryable: d.retryable, receipt: "", traceability: "" }, destination: body.destination, label: "" });
  if (body.destination && body.destination !== d.destination.id)
    return json(200, { outcome: { state: "PENDING", category: "DESTINATION_CHANGED", message: `This inspection was made for another ITMS website and is not moved to ${d.destination.label} by itself. Send it again as a new request to use this one.`, httpStatus: null, retryable: false, receipt: "", traceability: "" }, destination: body.destination, label: d.destination.label });
  const outcome = await sendToItms(d.destination, body.payload, checked.payload);
  if (outcome.category === "UNAUTHORIZED") forgetCredential();
  after(() => reportToHub(checked.payload, outcome, d.destination, session));
  return json(200, { outcome, destination: d.destination.id, label: d.destination.label });
}
