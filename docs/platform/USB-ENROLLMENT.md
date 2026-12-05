# USB enrollment and portability (version 2.0)

## Identity

| Layer | What it is | Used for |
|---|---|---|
| BBTECH registration id (`BBT-USB-…`) | Assigned by the Hub when an administrator registers the USB | The USB's identity everywhere (records, sync, Hub pages) |
| USB credential | A unique secret issued at enrollment; the Hub keeps only its hash; stored encrypted on the stick | Authenticating every call; revocable (new generation on re-enrollment) |
| Hardware evidence | Manufacturer, product, hardware serial, volume serial, size, file system | Detecting that the credential is used from a different stick (the Hub then holds the USB) |
| Computer id | Hashed SMBIOS UUID, board serial and MachineGuid | Recording which computers a USB was used on; binding when the policy is on |

A serial number is never the sole authentication. USB identity and computer identity are separate: moving a USB to
another computer never creates a new USB identity.

## Onboarding a new USB

1. Administrator: Hub → USB devices → *Register a USB* → **Create enrollment code**.
2. Copy `BBTech-Laptop-Tool-2.0.0.exe` to the stick and start it.
3. Enter the code → **Activate**. The app receives the registration id and credential, then downloads departments,
   employees, test configuration and Wi-Fi networks. Nothing else is typed: no Hub address (built in; a test Hub can
   be entered under *Advanced*), no API key, no PIN.

A code works once and expires after 15 minutes. Without one, an unknown USB cannot register itself.

## Using the USB on any computer

- Plug it in and start the EXE from the stick, or start a copy of the EXE on the computer: it finds the plugged-in
  BBTECH USB's `BBTech Data` folder by itself.
- The computer is recorded in Hub → Activations. With `activation.require_computer_approval = true` (off by default)
  a new computer waits for approval instead.
- Pending records upload from whichever computer the USB is on; records with the same inspection id are never
  stored twice, and a new inspection of the same laptop is a new record.

## Offline

The app works offline for `activation.offline_days` after its last confirmed check, on the same stick (a copied
stick never inherits it). With binding on, only on the confirmed computer. Revocation is known at the next connection.

## Lost, replaced or formatted USB

- Lost: Hub → the USB → status *lost*: every call is refused.
- Formatted or replaced: create a new enrollment code for the same USB and enroll the stick (USB & Sync → Recovery).
  The old credential stops working; backed-up inspections are restored from the Hub.
- Before formatting: USB & Sync → *Before formatting* shows what is not backed up (needs a technician code to record it).
