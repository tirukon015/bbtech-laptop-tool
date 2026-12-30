import { gunzipSync } from "node:zlib";
import { readFileSync } from "node:fs";
import { expect, test } from "vitest";
import { newInspection } from "../../src/lib/core/inspection";
import { reportSchema } from "../../src/lib/core/report";
import { copyText, csvCell, csvText, qrPayload, qrText } from "../../src/lib/core/share";

const i = { ...newInspection({ id: "BBE-0001", name: "Inspector One" }), report: reportSchema.parse(JSON.parse(readFileSync(new URL("../fixtures/macbook-pro-m1.json", import.meta.url), "utf8"))) };

test("copy and CSV have the Laptop Tool's fields", () => {
  expect(copyText(i).split("\r\n").map((l) => l.split(":")[0])).toEqual(["Brand", "Model", "Model Number", "CPU", "Generation", "RAM", "Storage", "Battery Health", "SSD Health"]);
  expect(csvText(i).split("\r\n")).toHaveLength(3);
  expect([csvCell("=1+1"), csvCell('a,"b"'), csvCell("plain")]).toEqual(["'=1+1", '"a,""b"""', "plain"]);
});
test("the QR code carries the compact payload, compressed, and the same request each time", async () => {
  const json = qrPayload(i), text = await qrText(json);
  expect(text.startsWith("BBT1:")).toBe(true); expect(text.length).toBeLessThan(2331); // the most one code holds at level M
  expect(gunzipSync(Buffer.from(text.slice(5), "base64")).toString()).toBe(json);
  expect(JSON.parse(json)).toMatchObject({ schema_version: "1.0", request_id: i.id, source: "bbtech-qr-import", overall_result: "DETECTED", device: { brand: "Apple", serial_number: i.report.system.serial_number } });
  expect(qrPayload(i)).toBe(json);
});
