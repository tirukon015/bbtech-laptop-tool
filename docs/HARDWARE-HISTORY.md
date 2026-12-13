# Hardware history, returns and the ITMS API

## How it works

The desktop app reads the laptop's hardware and stores a **snapshot** on the USB. The next sync sends it to the Hub. A snapshot is
never changed or deleted. The Hub compares each one with the one before and lists what differs, for a person to review.

| Change | Meaning |
|---|---|
| Replaced, Added, Removed | A part with another serial number, or a part more or less |
| More worn | Battery health or drive life dropped by 10 points or more |
| Not readable this time | The newer scan could not read it, or only in part. **Not** a missing part |
| Cannot be confirmed | Only one scan could read the serial number |
| BIOS changed | Can change how other parts are reported, so their certainty is lowered |

A difference is evidence, not a conclusion. It does not say who changed a part, and nothing here decides about warranty. A value
the laptop does not report is stored with the reason and never shown as a fault. Many batteries report no serial number or cycle count.

A laptop is recognised by its serial number, else its system UUID, else the mainboard serial, as for inspections. Never by a MAC
address alone.

## Asking for a scan

**Hardware history → a laptop → Request a scan.** The request waits up to 7 days until BBTech Laptop Tools is open on that laptop with
a registered USB and online. The laptop's page shows whether it is online now; the app asks every 2 minutes. The person there is told. The only thing that can be requested is this hardware scan: there is no way to
run a command on a laptop.

Not collected: files, documents, browsing history, passwords, product keys.

## Who owns which information

| Hub | ITMS |
|---|---|
| Hardware, scans, changes, inspections, test results | Stock, purchase, sale, customer, price, warranty decision |
| Return evidence and findings | The return or claim itself |

The Hub keeps only three reference numbers per laptop (asset, sale, warranty) and no customer data.

## API for ITMS

Base address `https://inspection.neksdev.tech/api/v1/hardware`. Create a key in **Connected systems**; it is shown once. Send it from the
ITMS **server**, never from a browser: `Authorization: Bearer bbi_…`. A read-only key can only use GET. Limit: 300 requests a minute per
key. Times are UTC.

| Request | Answer |
|---|---|
| `GET /devices?q=&offset=` | laptops by serial, asset number, model or part serial; 100 per page with `total` |
| `GET /devices/{id}` | the laptop, its references, its latest snapshot, `last_contact_at` and `online` (contact in the last 5 minutes) |
| `GET /devices/{id}/snapshots`, `/snapshots/{snapshot}` | all scans; one scan with its inventory |
| `GET /devices/{id}/changes` | detected changes and their review |
| `GET /devices/{id}/compare?from=&to=` | differences between two scans |
| `GET /devices/{id}/returns`, `GET /returns/{id}` | returns and findings; a single return also has `differences`, `references` and `original_inspection_id` |
| `GET /scan-requests/{id}` | state of a scan request |
| `POST /devices/{id}/scan-requests` `{reason}` | asks for a scan; 200 with the open one if there already is one |
| `POST /devices/{id}/returns` `{reference, reason}` | opens a return; 200 with the open one if there already is one |
| `POST /devices/{id}/references` `{kind, reference}` | `ASSET`, `SALE` or `WARRANTY` |

Errors are `{"error": "CODE", "message": "…"}`: 400 wrong input, 401 key, 403 read-only key, 404, 409 already done, 429 too many requests.

**The ITMS side** exists since 2026-12-13 in the ITMS repository (branch `feature/hub-hardware-history`, its
`docs/integrations/inspection-hub-hardware.md`): a Hardware tab on the device page, sync with retries, scan requests and returns. It is not
yet released in ITMS. Inspections continue to go from the Hub to ITMS through the relay described in `ITMS-INTEGRATION.md`.

## USB endpoints

`POST /v2/hardware/snapshots`, `POST /v2/hardware/scan-requests/claim` and `POST /v2/hardware/scan-requests/{id}/status` use the USB's own key and
the same activation checks as inspections. Sending a snapshot again is harmless: the same ID with the same SHA-256 is accepted once, with
another SHA-256 it is refused. Limits: 2 MB, 3,000 items, 200 replaceable parts per snapshot, 600 snapshots an hour per USB.
