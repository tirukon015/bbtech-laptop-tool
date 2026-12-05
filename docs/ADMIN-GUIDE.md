# Admin Guide

## Activation (every new USB)

1. Hub → **USB devices** → *Register a USB* (label, department) → open it → **Create enrollment code** (shown once,
   15 minutes).
2. On the computer that will use it: start the app → **Activate this USB** → Hub address + code → **Activate**.
   The code is your authorization: this computer is activated with it.
3. Create the USB's **admin PIN** when asked (only possible now, or later with a PIN reset code).

Using the USB on another computer shows **Waiting for administrator approval** with a computer reference
(e.g. `CDC1-0B34`). Approve the computer with the same reference in Hub → **Activations**; **Revoke** (with a reason)
stops a computer at its next connection.

Policies (Hub → Settings): `activation.require_computer_approval` (default true), `activation.max_computers_per_usb`
(0 = no limit), `activation.offline_days` (default 7; 0 = must reach the Hub at every start),
`updates.minimum_version`.

If the app's folder is copied to another stick, the Hub **holds** that USB (`USB_IDENTITY_CHANGED`) and refuses
every call from it. The USB's page shows what changed; **Accept the stick now in use** only if the change is
expected, otherwise mark the USB lost and enroll the real stick again.

## Departments and employees

Only in the Hub (Departments, Employees). See [OPERATOR-MANAGEMENT.md](OPERATOR-MANAGEMENT.md). The desktop shows the
received list read-only in Settings → *Departments & employees*.

## Admin PIN (per USB)

- Protects Settings, USB management, formatting preparation, recovery actions and update install/undo.
- Stored only as a salted PBKDF2 hash in the USB's encrypted settings; never in plain text, never built into the EXE.
- Wrong PINs lock it for 1 minute, then 5, 30 minutes, then 2 hours; the lockout survives a restart. Every failure,
  lockout, change and reset is reported to the Hub (USB events).
- Forgotten PIN: Hub → the USB's page → **Create PIN reset code** (30 minutes, once, for that USB only) → in the app
  choose *Use a reset code* at the PIN prompt. The app needs internet to check it.
- The PIN protects the app's admin functions on that USB. It does not protect against someone with full control of
  Windows; the Hub login is a separate boundary.

## Approved software

Only packages in the master configuration can be installed. A package needs a SHA-256 checksum **or** a trusted
publisher (Authenticode, exact `O=`/`CN=` match), a plain `.exe`/`.msi` name, safe arguments and HTTPS downloads.
Put installers in `BBTech Data\installers\` on the USB.

## Records

- Admins (`records.delete`) can delete a wrong Hardware/Software/QC checklist record; it becomes a tombstone and
  the deletion is audited. **Final QC decisions can never be deleted.**
- Settings → **Audit Logs** shows the local audit trail (hash-chained).
- USB & Sync shows each inspection's backup state: Pending, Uploading, Backup confirmed, Retry required, Integrity
  failure, Server rejected. Only a verified Hub receipt counts as a backup.
