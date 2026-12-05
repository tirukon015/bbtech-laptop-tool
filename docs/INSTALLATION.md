# Installation and USB preparation (version 2.1.1)

> Use **2.1.1 or later**. Desktop versions 1.8.0 and 2.0.0 cannot activate a USB (thread error on the activation
> screen), and 2.1.0 is superseded by 2.1.1. Versions before 1.8 used a local admin PIN and Settings window that no
> longer exist; do not follow instructions from those versions.

Everything administrative is done in the **bbtech Inspection Hub** (`https://inspection.neksdev.tech/dashboard`).
The desktop app has no settings to prepare and no keys, PINs or addresses to type.

## What you need

- A USB stick (FAT32/exFAT/NTFS, at least 8 GB free recommended).
- `BBTech-Laptop-Tool-2.1.1.exe` from the GitHub release, checked against `SHA256SUMS.txt`:
  `Get-FileHash .\BBTech-Laptop-Tool-2.1.1.exe -Algorithm SHA256` must equal the value in the file.
- A Hub administrator account.
- Laptops with Windows 10/11 x64 and .NET Framework 4.7.2 or later (built into Windows 10 1803+).

## Prepare a new BBTECH USB

1. Copy the EXE to the root of the stick (rename it `BBTech Laptop Tool.exe` if you like; the name does not matter).
2. Hub → **USB devices** → *Register a USB* (give it a label) → open it → **Create enrollment code**.
   The code is shown once, works once and expires after 15 minutes.
3. Plug the stick into any laptop, start the EXE from the stick, enter the code → **Activate**.
4. The app downloads departments, employees, the test configuration and Wi-Fi networks, and shows the start screen.

The stick now works on any compatible computer (unless the administrator turned on computer approval in Settings).
Every computer it is used on appears in Hub → Activations. See [platform/USB-ENROLLMENT.md](platform/USB-ENROLLMENT.md).

## Upgrade an existing USB

Copy the new EXE over the old one on the stick (close the app first), or use USB & Sync → **Updates** in the app
(a technician code from the Hub is needed; the download is verified against the Hub's SHA-256 and the previous version
is kept for undo). The USB keeps its identity, its credential and all records. Updates are never installed while an
inspection screen is open.

## Running the EXE from a computer instead of the stick

A copy of the EXE on a computer finds the plugged-in BBTECH USB's `BBTech Data` folder by itself. Plug the USB in
**before** starting the app (KNOWN_ISSUES K19).

## What is on the stick

`BBTech Data\` is created on first use: `platform\` (registration, encrypted credential, sealed inspections, receipts,
cached configuration), `config\` (encrypted settings), `logs\`. Do not edit or delete these files. Before formatting a
stick use USB & Sync → *Before formatting* (shows anything not yet backed up).

## Server (bbtech Inspection Hub)

Deployment, backup and restore: [platform/INSPECTION_HUB_DEPLOYMENT.md](platform/INSPECTION_HUB_DEPLOYMENT.md) and
[SERVER.md](SERVER.md).
