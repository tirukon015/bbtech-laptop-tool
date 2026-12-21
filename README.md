# BBTech Laptop Tool

BBTech's **laptop lifecycle, traceability and QC system**. A portable Windows tool (one EXE on a USB drive, no installation) plus a bbtech Inspection Hub (API + PostgreSQL).

| | |
|---|---|
| **Organization** | BBTech |
| **Lead Developer / System Architect** | Touhidul Islam Rukon ([@tirukon015](https://github.com/tirukon015)) |
| **Platform** | Windows 10 / Windows 11, x64 |
| **Version** | 2.14.0 (see [CHANGELOG](CHANGELOG.md) and [release notes](docs/RELEASE-2.14.0.md)) |
| **Status** | The production state of the Inspection Hub is in the last entry of [docs/platform/INSPECTION_HUB_DEPLOYMENT.md](docs/platform/INSPECTION_HUB_DEPLOYMENT.md). The Windows Laptop Tool is **not code-signed yet** (no certificate): releases 2.10.0 to 2.12.0 carry it as an unsigned preview (2.8.0 and 2.9.0 carry none), and the Hub's stable update channel, which takes only signed programs, still offers 2.2.0. Automated tests: 323 Hub and 1,382 Laptop Tool tests on every change. Acceptance on real laptops and USBs, and a real ITMS submission, are still to be done. Every open item: [docs/ISSUE-REGISTER.md](docs/ISSUE-REGISTER.md). **Architecture: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)** · documentation index: [docs/README.md](docs/README.md) |

---

## Purpose

```text
USB activated once with a code from the bbtech Inspection Hub → works on any compatible computer →
start screen: General Testing (Hardware / Software-QC) or Departmental Work (Hub-configured) → Finish Inspection:
"Who performed this inspection?" (Hub employee list) → sealed on the USB → automatic backup with a receipt →
ITMS through the Hub's relay
```

**The bbtech Inspection Hub website is the only administration system** (activations, USBs, employees, departments,
tests, checklists, Wi-Fi, updates, policies, audit). The desktop app is a simple tool for employees: no
administration screens, no PIN, no keys or addresses to type.

The tool is not ITMS: ITMS stays the business system and only receives laptops whose final QC decision is PASS.

## Key features (implemented)

| Area | What it does | Details |
|---|---|---|
| **Lifecycle** | One permanent record per laptop: Hardware (fail / repair / retest) → Software → QC → ready for E-Commerce → final delivery check; QC returns laptops to the right department; full timeline; stage order enforced on the tool and the server | [LIFECYCLE](docs/LIFECYCLE.md) |
| **Technical evidence** | Identity, every RAM module, raw NVMe/SMART drive health, battery capacities, GPU, display, network, TPM, Windows/Office state, each with its source; UNKNOWN when not exposed; part replacements tracked; all stored in the bbtech Inspection Hub | [LIFECYCLE](docs/LIFECYCLE.md#technical-evidence) |
| **Activation and employees** | One-time enrollment code per USB; portable across computers (binding optional); employees and departments only in the Hub; General Testing for everyone, Departmental Work as context; performer chosen at Finish with a cross-department acknowledgement; Hub technician codes for protected local operations | [USB-ENROLLMENT](docs/platform/USB-ENROLLMENT.md) · [ADMIN-GUIDE](docs/ADMIN-GUIDE.md) · [Technician guide](docs/OPERATOR-GUIDE.md) |
| **Hardware** | 16 cards (battery, SSD, RAM, display, keyboard, touchpad, mouse, sound, headphone, microphone, camera, USB, Wi-Fi, Bluetooth, physical, other); every run saved with operator, id, device, time; history kept | [TEST-QC](docs/TEST-QC.md) |
| **Software** | Drivers (no Device Manager), display, keyboard, mouse, scroll, hotkeys, touchpad, audio, microphone, camera; approved installers only (checksum / Microsoft signature); Windows / Office activation status (Microsoft licensing) | [ADMIN-GUIDE](docs/ADMIN-GUIDE.md) |
| **QC gate** | Latest Hardware + Software results (who, when, missing, failed, skipped); configurable required/optional tests; QC PASS only when everything required passed; decisions permanent | [TEST-QC](docs/TEST-QC.md) |
| **bbtech Inspection Hub** | ASP.NET Core API + PostgreSQL: users, permissions, test definitions, approved software, laptop models, results, QC decisions, audit; server re-checks every record | [SERVER](docs/SERVER.md) |
| **USB sync** | Sealed records on the USB are the queue; a local copy is removed only after a matching server receipt; idempotent, retry backoff | [ARCHITECTURE §6](docs/ARCHITECTURE.md) |
| **Audit** | Hash-chained, keyed local audit log uploaded to the server's append-only table | [SECURITY](docs/SECURITY.md) |
| **Detect / identity** | Specs for listing, stable physical-device identity (serial, UUID, board serial) | [DETECT](docs/DETECT.md) · [DEVICE-IDENTITY](docs/DEVICE-IDENTITY.md) |
| **ITMS** | Sends a laptop only when its latest QC decision is PASS (server-checked when online) | [ITMS-INTEGRATION](docs/ITMS-INTEGRATION.md) |

## System requirements

- **Supported:** Windows 10 x64 (1803 or newer) and Windows 11 x64. Verified on Windows 11 (build 26200). Windows 10 is **not yet verified** on real hardware.
- **Runtime:** .NET Framework 4.7.2 or newer, which is built into supported Windows versions. Nothing to install.
- **No internet, Node.js, Python or Visual Studio** is needed on the laptop being inspected.

## Portable usage

1. Copy `dist\release\BBTech Laptop Tool.exe` to the USB drive (keep the USB's existing `BBTech Data\`). See [docs/INSTALLATION.md](docs/INSTALLATION.md).
2. An administrator activates the USB once with a one-time code from the bbtech Inspection Hub. Afterwards it works on any compatible computer, and offline for the number of days the administrator allows. See [docs/platform/USB-ENROLLMENT.md](docs/platform/USB-ENROLLMENT.md).
3. Employees: General Testing or a department → test → Finish Inspection → choose your name. See [docs/OPERATOR-GUIDE.md](docs/OPERATOR-GUIDE.md).

## Documentation

| Topic | Document |
|---|---|
| Architecture | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) |
| Installation / USB preparation | [docs/INSTALLATION.md](docs/INSTALLATION.md) |
| Building | [docs/BUILD.md](docs/BUILD.md) |
| Testing and results | [docs/TESTING.md](docs/TESTING.md) |
| Development guide | [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) |
| DETECT · TEST/QC · Device identity | [docs/DETECT.md](docs/DETECT.md) · [docs/TEST-QC.md](docs/TEST-QC.md) · [docs/DEVICE-IDENTITY.md](docs/DEVICE-IDENTITY.md) |
| Data storage · Security | [docs/DATA-STORAGE.md](docs/DATA-STORAGE.md) · [docs/SECURITY.md](docs/SECURITY.md) |
| Operators · Wi-Fi · Reports | [docs/OPERATOR-MANAGEMENT.md](docs/OPERATOR-MANAGEMENT.md) · [docs/WIFI-MANAGER.md](docs/WIFI-MANAGER.md) · [docs/REPORTS.md](docs/REPORTS.md) |
| Troubleshooting · Performance | [docs/TROUBLESHOOTING.md](docs/TROUBLESHOOTING.md) · [docs/PERFORMANCE.md](docs/PERFORMANCE.md) |
| Release process · ITMS | [docs/RELEASE.md](docs/RELEASE.md) · [docs/ITMS-INTEGRATION.md](docs/ITMS-INTEGRATION.md) |
| Lifecycle · technical evidence · ITMS gap report | [docs/LIFECYCLE.md](docs/LIFECYCLE.md) · [docs/TRACEABILITY-GAP-REPORT.md](docs/TRACEABILITY-GAP-REPORT.md) |
| Server · USB sync | [docs/SERVER.md](docs/SERVER.md) · [docs/USB-SYNC.md](docs/USB-SYNC.md) |
| Technician guide · Admin guide | [docs/OPERATOR-GUIDE.md](docs/OPERATOR-GUIDE.md) · [docs/ADMIN-GUIDE.md](docs/ADMIN-GUIDE.md) |
| Audit and production readiness | [docs/AUDIT-2026-11-25.md](docs/AUDIT-2026-11-25.md) |
| Development log | [docs/development/](docs/development/) |
| Authorship and development evidence | [AUTHORS.md](AUTHORS.md) · [CONTRIBUTORS.md](CONTRIBUTORS.md) · [docs/PROJECT-OWNERSHIP.md](docs/PROJECT-OWNERSHIP.md) |
| Security policy | [SECURITY.md](SECURITY.md) |

## Development

- **Stack:** C# / WPF, .NET Framework 4.7.2 (`net472`). Built with the .NET SDK 8. Tests use xUnit.
- **Build:** `powershell -ExecutionPolicy Bypass -File build\build.ps1` produces `dist\release\BBTech Laptop Tool.exe`. See [docs/BUILD.md](docs/BUILD.md).
- **Tests:** 771 client tests (`tests/BBTech.Core.Tests`) and 23 server tests against PostgreSQL (`server/BBTech.Api.Tests`), all passing on 2026-11-25. See [docs/TESTING.md](docs/TESTING.md).
- **Server:** `server/` (ASP.NET Core 8 + PostgreSQL 17 via Docker). See [docs/SERVER.md](docs/SERVER.md).
- **Repository:** private GitHub repository `tirukon015/bbtech-laptop-tool`.
- **Third-party tools:** BatteryInfoView, Hard Disk Sentinel and Free PC Audit are embedded from the BBTech toolkit. `Activation.bat` from that toolkit is excluded and never used.

## Author

**Touhidul Islam Rukon**, Lead Developer / System Architect, BBTech
GitHub: [tirukon015](https://github.com/tirukon015) · Email: tirukon015@gmail.com

The implementation was produced with an AI coding assistant (Claude Code) working under the lead developer's direction. See [AUTHORS.md](AUTHORS.md) and [docs/PROJECT-OWNERSHIP.md](docs/PROJECT-OWNERSHIP.md).

## License

No license has been selected. This is a private BBTech repository; do not redistribute without BBTech's permission.
