import "fake-indexeddb/auto";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { addInspection, allInspections, clearAll, deleteInspection, getInspection, getPhoto, savePhoto, updateInspection } from "@/lib/client/db";
import { backoffMs, queueSubmission, sync } from "@/lib/client/sync";
import { latestSubmission } from "@/lib/core/inspection";
import { inspection } from "../fixtures/make";

const answers: any[] = [], sent: any[] = [];
const ok = (o: object, destination = "d1") => ({ status: 200, body: { outcome: { state: "RECEIVED", category: "", message: "", httpStatus: 201, retryable: false, receipt: "Request #1", traceability: "VERIFIED", ...o }, destination, label: "" } });
beforeEach(async () => {
  await clearAll(); answers.length = sent.length = 0;
  vi.stubGlobal("fetch", async (_: string, init: any) => { sent.push(JSON.parse(init.body)); const a = answers.shift() ?? ok({}); if (a === "offline") throw new TypeError(); return Response.json(a.body, { status: a.status }); });
});
afterEach(() => { vi.unstubAllGlobals(); vi.useRealTimers(); });
const last = async (id: string) => latestSubmission((await getInspection(id))!)!;

describe("offline queue", () => {
  it("retries with exactly the same text and id, then stops", async () => {
    const i = inspection(); await addInspection(i); await queueSubmission(i.id);
    answers.push("offline", ok({ state: "PENDING", retryable: true, category: "HTTP_503", receipt: "" }));
    expect(await sync(i.id)).toBe("offline"); expect(await last(i.id)).toMatchObject({ state: "PENDING", category: "OFFLINE", attempts: 1 });
    await sync(); expect(sent.length).toBe(1); // not due yet
    await sync(i.id); await sync(i.id);
    expect(await last(i.id)).toMatchObject({ state: "RECEIVED", receipt: "Request #1", attempts: 3, requestId: i.id });
    expect(new Set(sent.map((s) => s.payload)).size).toBe(1);
    await sync(); await sync(i.id); expect(sent.length).toBe(3);
  });
  it("sends what is due by itself", async () => {
    const i = inspection(); await addInspection(i); await queueSubmission(i.id); answers.push("offline"); await sync(i.id);
    vi.useFakeTimers({ now: Date.now() + 61_000, toFake: ["Date"] }); await sync(); expect((await last(i.id)).state).toBe("RECEIVED");
  });
  it("makes one request however often Send is pressed", async () => {
    const i = inspection(); await addInspection(i); await Promise.all([queueSubmission(i.id), queueSubmission(i.id), queueSubmission(i.id)]);
    expect((await getInspection(i.id))!.submissions.length).toBe(1);
  });
  it("sends a change after receipt as an update of the first request", async () => {
    const i = inspection(); await addInspection(i); await queueSubmission(i.id); await sync(i.id);
    await updateInspection(i.id, (x) => ({ ...x, remarks: "Changed" })); await queueSubmission(i.id);
    const s = await last(i.id), p = JSON.parse(s.payload); expect(s.requestId).not.toBe(i.id); expect(p.updates_request_id).toBe(i.id); expect(p.condition.notes).toContain("Changed");
  });
  it("keeps a waiting request with its ITMS website and sends a new one only when asked", async () => {
    const i = inspection(); await addInspection(i); await queueSubmission(i.id);
    answers.push(ok({ state: "PENDING", retryable: true, category: "HTTP_503" }, "d1"), ok({ state: "PENDING", category: "DESTINATION_CHANGED" }, "d1"));
    await sync(i.id); await sync(i.id); expect(sent[1].destination).toBe("d1");
    await sync(); expect(sent.length).toBe(2);
    await queueSubmission(i.id); expect((await getInspection(i.id))!.submissions.length).toBe(2);
  });
  it("waits for a new sign-in without losing the request", async () => {
    const i = inspection(); await addInspection(i); await queueSubmission(i.id); answers.push({ status: 401, body: { error: "ended" } });
    expect(await sync(i.id)).toBe("signed-out"); expect(await last(i.id)).toMatchObject({ state: "PENDING", category: "SIGNED_OUT" });
    await sync(); expect((await last(i.id)).state).toBe("RECEIVED");
  });
  it("keeps simultaneous changes, and removes photos with their inspection", async () => {
    const i = inspection(); await addInspection(i);
    await Promise.all([updateInspection(i.id, (x) => ({ ...x, remarks: "a" })), updateInspection(i.id, (x) => ({ ...x, grade: "Grade A" }))]);
    expect(await getInspection(i.id)).toMatchObject({ remarks: "a", grade: "Grade A" });
    await savePhoto({ id: "p", inspectionId: i.id, type: "image/jpeg", data: new ArrayBuffer(1) }); await deleteInspection(i.id);
    expect(await getPhoto("p")).toBeUndefined(); expect(await allInspections()).toEqual([]);
  });
  it("waits as long as the Windows tool", () => expect([1, 2, 3, 6, 20].map((n) => backoffMs(n) / 60_000)).toEqual([1, 2, 4, 30, 30]));
});
