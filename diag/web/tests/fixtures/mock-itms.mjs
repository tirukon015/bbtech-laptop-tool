// A stand-in for ITMS that behaves as docs describe contract 1.0. Test data only; it is never deployed.
import { createHash } from "node:crypto";
import { createServer } from "node:http";
export const TEST_KEY = "test-key-not-a-secret";
export function mockItms() {
  /** @type {{ mode: string, requests: any[], stored: Map<string, { no: number }>, delay: number }} */
  const state = { mode: "ok", requests: [], stored: new Map(), delay: 0 };
  const server = createServer(async (req, res) => {
    let text = ""; for await (const c of req) text += c;
    const send = (s, b) => { res.writeHead(s, { "Content-Type": "application/json" }); res.end(JSON.stringify(b)); };
    if (req.url === "/__mode" ) { Object.assign(state, JSON.parse(text)); return send(200, {}); }
    if (req.url === "/__state") return send(200, { requests: state.requests.map((r) => r.text), stored: state.stored.size });
    if (req.method !== "POST" || req.url !== "/api/devices/requests") return send(404, { error: "Not found" });
    if (req.headers["x-itms-api-key"] !== TEST_KEY || state.mode === "401") return send(401, { error: "Unauthorized" });
    state.requests.push({ text, headers: req.headers });
    if (state.mode === "503") return send(503, { error: "Maintenance" });
    if (state.mode === "422") return send(422, { success: false, error: "Validation failed", problems: ["device.model is unknown"] });
    if (state.mode === "html") { res.writeHead(200, { "Content-Type": "text/html" }); return res.end("<h1>login</h1>"); }
    const p = JSON.parse(text), sha = createHash("sha256").update(JSON.stringify(p.bbtech_traceability)).digest("hex");
    const had = state.stored.get(p.request_id);
    if (!had) state.stored.set(p.request_id, { no: 101 + state.stored.size });
    // "lost": ITMS stored it, but the answer never arrives.
    if (state.mode === "lost") return req.socket.destroy();
    send(had ? 200 : 201, { success: true, status: had ? "already_received" : "queued", request_no: state.stored.get(p.request_id).no, traceability_sha256: state.mode === "mismatch" ? "0".repeat(64) : sha });
  });
  return { state, server, listen: (port = 0) => new Promise((ok) => server.listen(port, "127.0.0.1", () => ok(`http://127.0.0.1:${server.address().port}`))), close: () => new Promise((ok) => { server.closeAllConnections(); server.close(ok); }) };
}
if (process.argv[2]) mockItms().listen(Number(process.argv[2])).then((u) => console.log("mock ITMS on " + u));
