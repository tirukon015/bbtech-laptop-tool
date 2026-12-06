# Activation, identity and attribution (platform 1.8)

> **Version 2.0 changes:** USBs are portable by default (computer approval off; D32); the admin PIN is replaced by
> Hub technician codes (D31); the start screen has General Testing and Departmental Work (D33); there is no Hub
> address or key entry beyond *Advanced* at activation (D30). The current guides are
> [USB-ENROLLMENT.md](USB-ENROLLMENT.md) and [ADMIN-GUIDE.md](../ADMIN-GUIDE.md). The flow below is kept as the 1.8 record.

All registration is done by administrators in the **bbtech Inspection Hub**. The desktop app is activated by an
administrator, starts with **Choose your department**, and asks **Who performed this inspection?** only at Finish
Inspection. The Hub never depends on ITMS; ITMS is reached only through the Hub's relay.

## 1. Activation flow

```text
Start ─► activation check (background: Hub heartbeat with USB credential + computer id + USB evidence)
        ├─ not enrolled ............ "Activate this USB": Hub address + one-time code from an administrator
        │                            → USB credential issued, this computer ACTIVE, admin PIN created
        ├─ computer unknown ........ PENDING in Hub → Activations (approve by reference XXXX-XXXX) or auto-ACTIVE if
        │                            approval is switched off and the computer limit allows
        ├─ computer revoked ........ refused (COMPUTER_REVOKED)
        ├─ different stick ......... held (USB_IDENTITY_CHANGED) until an administrator accepts it
        ├─ USB suspended/lost/retired or key no longer valid ... refused; re-activation needs a new code
        ├─ Hub not reachable ....... allowed only for the same computer id and the same volume serial confirmed last
        │                            time, for `activation.offline_days` (0 = never), clock moved back = refused
        ├─ below minimum version ... "Update required"
        └─ OK ...................... "Choose your department"
```

The server decides: every `/v2` call with a USB credential passes `InstallationGate`, which requires the
`X-BBTech-Computer` header (428 without it), an ACTIVE installation for that USB (403 otherwise) and no identity
hold. The local confirmation only governs the offline allowance and is never trusted by the Hub.

No administrator credential, API secret or ITMS key is in the EXE or on the USB. The USB holds only its own
revocable credential (encrypted settings); re-enrollment issues a new one and stops the old.

## 2. Identity

### Computer

`ComputerIdentity` = SHA-256 over `bbtech-computer/1`, the SMBIOS UUID (`Win32_ComputerSystemProduct`), the board
serial (`Win32_BaseBoard`) and Windows' `MachineGuid`; vendor placeholders (all zeros/F, "To be filled by O.E.M.")
are ignored. Raw values never leave the computer; the computer name and model are sent for display only. No user
names or other personal data are read.

### USB (evidence)

Reported with each heartbeat: manufacturer, product, hardware serial, PnP device id, volume serial, size and file
system (WMI `Win32_LogicalDisk` → `Win32_DiskPartition` → `Win32_DiskDrive`). The **BBTECH registration id and its
credential** are the logical identity; the evidence detects changes:

| Situation | Behaviour |
|---|---|
| Authorized computer + registered USB | Normal operation |
| New computer | PENDING until approved in Hub → Activations (or policy) |
| New USB | Administrator enrollment (one-time code) |
| USB formatted | Credential erased → enroll with a new code → history restored from the Hub (new generation, new evidence) |
| USB replaced | New enrollment |
| Revoked / lost / retired USB | Every authorized call refused |
| USB on another computer | Computer approval required before use |
| App folder copied to another stick | Same credential, different hardware or volume serial within one generation → USB held until accepted |

Limits: some USB bridges report no hardware serial or a shared one; a held USB caused by such a stick is released by
an administrator. The evidence is not proof of identity on its own.

## 3. Department workflow and attribution

See [OPERATOR-MANAGEMENT.md](../OPERATOR-MANAGEMENT.md). Stored separately on every record and on the Hub:
inspection department (id and name), performer (id and name), the performer's registered departments, the mismatch
flag, the acknowledged override, the attribution time and the completion time.

## 4. Sync, backup and status

- Automatic: at start (activation check), after every saved inspection, when the network returns, and at the
  configured interval (default 15 minutes). Each pass: heartbeat → configuration (hash-checked) → employee directory
  (hash-checked) → uploads (idempotent, receipt verified) → events → ITMS status → cleanup (only with a receipt and
  the retention policy).
- Upload states per inspection: **Pending, Uploading, Backup confirmed, Retry required, Integrity failure, Server
  rejected**. Only a verified receipt is "Backup confirmed".
- Header indicators: Activated, USB recognized, Internet, Hub connected, Config up to date, Backup pending/completed,
  Update available, USB authorization problem.
- Rejected configuration or directory: the previous one stays; `CONFIG_REJECTED` / `DIRECTORY_REJECTED` reported.

## 5. API added in 1.8

| Route | Auth | Purpose |
|---|---|---|
| `POST /v2/usb/enroll` | one-time code | now also takes `computer_id`, `computer_name`, `computer_model`; activates that computer |
| `GET /v2/directory` | USB + activated computer | departments and active employees (`X-BBTech-Sha256`) |
| `POST /v2/usb/pin-reset` | USB + activated computer | redeem an admin PIN reset code for this USB |
| `POST /v2/usb/heartbeat` | USB + activated computer | now takes `usb_identity`; returns `directory_sha256`, `offline_days`, `minimum_version` |
| `GET/POST /v2/admin/departments` | admin key | list / add or edit (code, name, workflow, sort_order, active) |
| `POST /v2/admin/employees/{id}/active` | admin key | enable / disable |
| `GET /v2/admin/directory` | admin key | the directory as delivered |
| `GET /v2/admin/installations?usb=` | admin key | computers per USB |
| `POST /v2/admin/installations/{id}/status` | admin key | `ACTIVE`, or `REVOKED` with a reason |
| `POST /v2/admin/usb/{id}/pin-reset` | admin key | one-time PIN reset code (30 minutes) |
| `POST /v2/admin/usb/{id}/accept-identity` | admin key | release an identity hold |

Hub pages: **Activations**, **Departments**, **Employees** (edit, disable, department checkboxes), and on each USB's
page: computers, hardware evidence, identity hold, PIN reset code. Every change is audited.

## 6. Migration 011

Additive: department `active`/`workflow`/`updated_*` (existing departments mapped to their workflow; Delivery made
inactive), `installations`, `usb_devices.hardware_identity*` and `identity_hold`, `usb_pin_resets` (hash only),
`inspections.performer_department` and `department_override`, settings `activation.*` and `updates.minimum_version`.
Existing USBs keep working after the desktop update: their next connection registers the computer they run on
(pending if approval is required, so administrators should expect one approval per existing USB and computer, or
switch approval off for the changeover).
