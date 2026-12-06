# Troubleshooting (version 2.1.1)

There is no admin PIN or Settings window (removed in 2.0). Administration is in the bbtech Inspection Hub; protected
local operations need a one-time **technician code** created on the USB's page in the Hub.

## Desktop

| Symptom | Cause | What to do |
|---|---|---|
| Activation fails with "The calling thread cannot access this object…" | Desktop 1.8.0 or 2.0.0 | Replace the EXE with 2.1.1, ask for a new enrollment code |
| "This code is not valid for this USB, already used or expired" | Codes work once, for 15 minutes | Administrator creates a new code (Hub → USB devices → the USB) |
| "Too many wrong codes" | 5 wrong enrollment or technician codes in 15 minutes | Wait 15 minutes |
| "The bbtech Inspection Hub could not be reached" | No internet, or the Hub is down | Check the connection; Hub status: `https://inspection.neksdev.tech/health` |
| "Waiting for administrator approval" | The company enabled computer approval | Administrator approves the computer in Hub → Activations |
| "Connect to the internet" | Offline allowance used up | Connect once; records stay on the USB |
| "USB authorization problem" | USB lost/suspended/retired, or identity hold | Administrator checks the USB page in the Hub |
| "No employees have been received" | Employee list not yet synced | Connect to the internet; administrator adds employees in the Hub |
| "This department has no checklist yet" | Nothing published for it | Administrator publishes the checklist (Hub → Departments → Checklist) |
| Update refused: "An inspection screen is open" | Updates never interrupt work | Press **Start**, then install |
| "Backup pending" stays on | No connection, or the Hub refused a record | USB & Sync shows the state per record; Hub → Overview → *Needs attention* shows refused uploads |
| "Results cannot be saved" | The laptop has no usable serial, or matches two records | Call an administrator ([DEVICE-IDENTITY.md](DEVICE-IDENTITY.md)) |
| App started from a computer does not see the USB | USB plugged in after start | Close, plug in the USB, start again |

Logs: `BBTech Data\logs\app.log` on the USB (no passwords, keys or codes are written).

## Hub

| Symptom | What to do |
|---|---|
| Sign-in refused after several attempts | Lockout after repeated failures; wait 15 minutes |
| Wi-Fi network shows "enter it again" | The encryption key directory changed; re-enter the password |
| Overview → *Needs attention* lists a USB | Follow the reason shown (backup waiting, uploads refused, identity hold, storage low, approval) |
| System health shows a red line | See [platform/INSPECTION_HUB_DEPLOYMENT.md](platform/INSPECTION_HUB_DEPLOYMENT.md) |
