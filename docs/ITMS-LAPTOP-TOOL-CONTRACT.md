# ITMS ↔ BBTech Laptop Tool Integration Contract

**Contract Version:** `1.1` (1.1 adds §3.4 traceability hash receipt)  
**Status:** Active  
**Compatible Versions:**
- ITMS: `v0.1.0+`
- BBTech Laptop Tool: `v1.0.0+`

---

## 1. Overview & Flow

```
+---------------------------------------+
|   BBTech Laptop Tool (Windows x64)   |
|   1. Hardware Detection (DETECT)     |
|   2. Optional QC Tests (TEST)        |
|   3. Click "Send to ITMS"            |
+---------------------------------------+
                   |
                   | HTTP POST /api/devices/requests
                   | Headers: x-itms-api-key / Bearer
                   v
+---------------------------------------+
|              ITMS API                 |
|   1. Authenticate (API key or session)|
|   2. Validate schema & size (<= 1 MB) |
|   3. Idempotency check (request_id)   |
|   4. Normalize hardware identity      |
|   5. Duplicate matching               |
|   6. Staging (device_requests table)  |
+---------------------------------------+
                   |
                   v
+---------------------------------------+
|          ITMS Review Queue            |
|   Authorized staff review inspection  |
|   - Approve -> create in main_device (RM250 default cost)
|   - Update  -> apply verified upgrades (RAM/SSD), preserve Barcode SKU, recalculate Group SKU
|   - Link    -> attach inspection to existing device without modifying specs
|   - Reject  -> record explicit rejection reason
+---------------------------------------+
```

---

## 2. Authentication & Authorization

### Endpoints and Access Levels

| Endpoint | Method | Role / Credential | Purpose |
|---|---|---|---|
| `/api/devices/requests` | `POST` | Laptop Tool API Key (`x-itms-api-key`) OR Approved User Session | Submit inspection to review queue |
| `/api/devices/requests` | `GET` | Approved ITMS User Session | List staged requests (paginated) |
| `/api/devices/requests/[id]` | `GET` | Approved ITMS User Session | Get inspection details & duplicate matches |
| `/api/devices/requests/[id]/review` | `POST` | Approved ITMS User Session | Review decision: Approve New (`create_new`), Update Existing (`update_existing`), Link Existing (`use_existing`), or Reject (`reject`) |

### Credential Transmission
- Header: `x-itms-api-key: <API_KEY>` or `Authorization: Bearer <API_KEY_OR_JWT>`
- Secrets must **never** be passed via query string or logged in server logs.
- The Laptop Tool credential has **submit-only** permission (cannot view full inventory, approve requests, or alter database records).

---

## 3. Submission Contract (`POST /api/devices/requests`)

### Maximum Payload Size
`1 MB` (1,048,576 bytes). Requests exceeding this limit return HTTP 413.

### Request Body Schema

```json
{
  "schema_version": "1.0",
  "request_id": "c1b560d6-329b-4546-acd6-f6a1d3ba1756",
  "source": "bbtech-laptop-tool",
  "tool_version": "1.0.0",
  "inspection_date": "2026-10-28",
  "inspection_time": "16:55:00",
  "inspection_id": "optional-inspection-uuid",
  "inspection_number": 1,
  "inspection_status": "COMPLETED",
  "tested_by": "Operator Name",
  "role": "QC",
  "overall_result": "PASS",
  "device": {
    "brand": "Lenovo",
    "model": "ThinkPad T480",
    "model_number": "20L5-S02C00",
    "cpu": "Intel Core i5-8350U",
    "generation": "8th Gen",
    "ram": "16 GB",
    "storage": "256 GB SSD",
    "battery_health": "85%",
    "serial_number": "PF123456",
    "system_uuid": "01234567-89AB-CDEF-0123-456789ABCDEF",
    "board_serial": "L1HF88800AB"
  },
  "tests": [
    {
      "test": "Keyboard",
      "status": "PASS",
      "required": true,
      "comment": "All keys responsive",
      "completed_at": "2026-10-28T16:50:00Z"
    }
  ],
  "details": {
    "os": "Windows 11 Pro 64-bit",
    "bios_version": "N24ET70W (1.45)",
    "storage_devices": [],
    "warnings": []
  }
}
```

### Required Fields
- `request_id`: Valid UUID v4. Client generates this per inspection session.
- `source`: Must be `"bbtech-laptop-tool"`, `"laptop_tool"`, or `"manual"`.
- `device`: Object containing detected fields.
- At least one strong hardware identifier:
  - `device.serial_number` (non-placeholder, >= 3 alphanumeric chars)
  - OR `device.system_uuid` (valid, non-placeholder UUID)
  - OR `device.board_serial` (non-placeholder, >= 3 alphanumeric chars)

### Allowed Test Statuses
- Overall: `PASS`, `FAIL`, `INCOMPLETE`, `DETECTED`, `UNKNOWN`
- Individual tests: `PASS`, `FAIL`, `SKIPPED`, `NOT_RUN`

### What the Laptop Tool sends through the bbtech Inspection Hub relay (platform v2)

Recorded here so ITMS can check its intake against it (open item K8: not yet verified on ITMS staging, H1).

**Individual test `status`:** `PASS`, `FAIL`, `WARNING`, `SKIPPED`, `COULD NOT CHECK`, `NOT TESTED`.

* `WARNING`: the part works with a condition the reviewer should see; counts as passed for the overall result.
* `COULD NOT CHECK`: the test needs a measurement that could not be taken (for example drive health not readable).
  Never a pass; the inspection is `INCOMPLETE` while a required test has this status.
* `NOT TESTED` corresponds to the `NOT_RUN` listed above.

**`storage_devices[]`** (first entry is the Windows system drive when that is known):

| Field | Type | Meaning |
|---|---|---|
| `model` | string | Drive model as reported by Windows |
| `health_assessment` | string | Exactly one of `HEALTHY`, `WARNING`, `CRITICAL`, `UNKNOWN`, `NOT SUPPORTED`, `READ ERROR`. Always present, so ITMS's `GOOD` default never applies. |
| `is_system_drive` | bool or null | `true`/`false` from evidence (the disk holding the Windows volume); `null` when it could not be determined. An external drive never decides the SSD Health result. |
| `health_percent`, `wear_percent`, `power_on_hours`, `temperature_c`, `capacity_bytes` | number | Present only when measured; never estimated. |
| `serial_number`, `media_type`, `bus_type`, `capacity_label`, `firmware_version` | string | Present only when known. |

---

### 3.4 Traceability record and hash receipt (contract 1.1, required for VERIFIED)

Since Laptop Tool 1.6.0 the body also carries:

| Field | Type | Meaning |
|---|---|---|
| `bbtech_traceability` | object | Full technical evidence (`schema: "bbtech-traceability/2"`): identity, motherboard, bios, cpu, memory, storage{device, health, raw_metrics}, battery, gpu, display, network, audio, camera, usb, bluetooth, tpm, security, windows, office, drivers, hardware_tests, repairs, software, qc, lifecycle, hardware_changes, snapshots, qc_pass_vs_current_hardware. |
| `traceability_sha256` | string (64 hex) | SHA-256 the laptop computed over the record. |

**Hash definition:** SHA-256 (lower-case hex) of the UTF-8 bytes of `JSON.stringify(body.bbtech_traceability)`:
compact JSON, keys in the order received. (Verified: re-serializing a real 93 KB laptop record this way in Node 24
gives exactly the laptop's hash.)

**ITMS MUST:**
1. Store `bbtech_traceability` unchanged with the request (e.g. a `jsonb` column `bbtech_traceability`).
2. Compute the hash **itself** from what it stored — never copy the client's `traceability_sha256` into the response.
3. Return it in the 200/201 response: `"traceability_sha256": "<hash of the stored record>"`. On an idempotent retry,
   return the hash stored with the original request.
4. Optionally reject with 422 `TRACEABILITY_HASH_MISMATCH` when its hash differs from the client's (corrupted in transit).

**Laptop Tool behaviour:**

| ITMS response | Result shown / stored | Counts as delivered? |
|---|---|---|
| no `traceability_sha256` | `UNCONFIRMED` (ITMS has not adopted contract 1.1) | yes, flagged |
| same hash | `VERIFIED` | yes |
| different hash | `MISMATCH` → transmission **FAILED** | **no** |

Reference handler (Next.js route, `app/api/devices/requests/route.ts`):

```ts
import { createHash } from "crypto";

const traceability = body.bbtech_traceability ?? null;
const stored = traceability === null ? null : JSON.stringify(traceability);
const storedSha = stored === null ? null : createHash("sha256").update(stored, "utf8").digest("hex");
if (storedSha && body.traceability_sha256 && storedSha !== String(body.traceability_sha256).toLowerCase())
  return NextResponse.json({ success: false, code: "TRACEABILITY_HASH_MISMATCH" }, { status: 422 });

// insert into device_requests (..., bbtech_traceability, traceability_sha256) values (..., traceability, storedSha)
return NextResponse.json({ success: true, status: "queued", request_no, traceability_sha256: storedSha }, { status: 201 });
```

The Laptop Tool test `ItmsReceiptIntegrationTests` runs this contract over real HTTP against a reference endpoint.

## 4. API Responses

### 201 Created (Success, New Submission)
```json
{
  "success": true,
  "status": "queued",
  "request_id": "c1b560d6-329b-4546-acd6-f6a1d3ba1756",
  "request_no": 1002,
  "item_id": "a90b4d45-...",
  "match_status": "NO_MATCH",
  "message": "Inspection received and queued for review as Request #1002."
}
```

### 200 OK (Idempotent Retry — Already Received)
When the same `request_id` is re-sent, no second record is created:
```json
{
  "success": true,
  "status": "already_received",
  "request_id": "c1b560d6-329b-4546-acd6-f6a1d3ba1756",
  "request_no": 1002,
  "item_id": "a90b4d45-...",
  "item_status": "ready",
  "message": "Inspection was already received as Request #1002."
}
```

### 400 / 422 Validation Error
```json
{
  "success": false,
  "error": "Validation failed",
  "code": "VALIDATION_ERROR",
  "request_id": "c1b560d6-329b-4546-acd6-f6a1d3ba1756",
  "problems": [
    "Hardware serial \"00000000\" is a firmware placeholder and can't identify a laptop"
  ]
}
```

### 401 Unauthorized
```json
{
  "success": false,
  "error": "Unauthorized: invalid or missing API key",
  "code": "UNAUTHORIZED"
}
```
