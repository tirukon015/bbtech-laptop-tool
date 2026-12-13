# Security Policy

## Supported versions

| Version | Status |
|---|---|
| 2.3.1 | Current; supported |
| 2.1.1 to 2.3.0 | Still work with the Hub; update after the trial of 2.3.1 |
| 2.1.0 | Superseded |
| 2.0.0, 1.8.0 | Superseded: cannot activate a USB (activation defect) |
| 1.7.0 and earlier | Superseded: pre-Hub designs (admin PIN, desktop-side settings) |

## Reporting a problem

Report suspected security problems directly to the lead developer, Touhidul Islam Rukon (tirukon015@gmail.com). Do not open public issues.

Include the version, the Windows build, the steps to reproduce, and whether QC data, Wi-Fi credentials or the admin PIN could be exposed. **Never include real Wi-Fi passwords, PINs, serial numbers or customer data in a report.**

## What must never be committed

Wi-Fi passwords, admin PINs, settings files (`BBTech Data\config\settings.dat`), QC store files (`qc.journal`, `qc.key`), exported reports with real devices, logs from customer laptops, API keys or tokens.

The `.gitignore` excludes build outputs (`bin/`, `obj/`, `dist/`, `artifacts/`) and the imported third-party binaries (`third_party/`). Review `git status` and `git diff` before every commit and push.

## Security design

See [docs/SECURITY.md](docs/SECURITY.md) for the implemented mechanisms (encryption, key handling, admin PIN, Wi-Fi credential handling), the accepted trade-offs and the known limits.
