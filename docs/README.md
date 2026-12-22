# Documentation index (version 2.12.0)

**Start here: [ARCHITECTURE.md](ARCHITECTURE.md)**, the single authoritative description of the system. Where any
other document differs from it, ARCHITECTURE.md is right.

## Current

| Topic | Document |
|---|---|
| **Every known issue and its state** | [ISSUE-REGISTER.md](ISSUE-REGISTER.md) |
| **Newest release (2.16.0)**: Final Testing by employee name (no sign-in), Request Mark as Sold, tests inside Final Testing | [RELEASE-2.16.0.md](RELEASE-2.16.0.md) |
| Final Testing before delivery, Update Existing Laptop, Mark as Shipped (2.15.0) | [RELEASE-2.15.0.md](RELEASE-2.15.0.md) |
| Newest release: API Connections, one ITMS website per USB | [RELEASE-2.12.0.md](RELEASE-2.12.0.md), guide [API-CONNECTIONS.md](API-CONNECTIONS.md) |
| Release before it: handover, keyboard layouts per model, who tested | [RELEASE-2.11.0.md](RELEASE-2.11.0.md) |
| 2.10.0: ITMS readiness, USB identity, speed | [RELEASE-2.10.0.md](RELEASE-2.10.0.md), measurements [PERFORMANCE-2.10.0.md](PERFORMANCE-2.10.0.md) |
| ITMS websites and USBs (current) | [API-CONNECTIONS.md](API-CONNECTIONS.md) |
| ITMS statuses, address guard, relay and performance reporting (unused since 2.12) | [INTEGRATIONS.md](INTEGRATIONS.md) |
| Code signing of the Windows program | [CODE-SIGNING.md](CODE-SIGNING.md) |
| Hub deployment and its records | [platform/INSPECTION_HUB_DEPLOYMENT.md](platform/INSPECTION_HUB_DEPLOYMENT.md) |
| Real-device acceptance steps | [REAL-DEVICE-TEST.md](REAL-DEVICE-TEST.md) |
| Earlier releases | [RELEASE-2.9.0.md](RELEASE-2.9.0.md), [RELEASE-2.8.0.md](RELEASE-2.8.0.md), [RELEASE-2.7.0.md](RELEASE-2.7.0.md) |
| System design (components, data flow, identities, sync, security, updates, backup, ITMS boundary) | [ARCHITECTURE.md](ARCHITECTURE.md) |
| Requirements and their status | [platform/REQUIREMENTS_MATRIX.md](platform/REQUIREMENTS_MATRIX.md) |
| Preparing USBs, upgrading | [INSTALLATION.md](INSTALLATION.md) |
| USB enrollment and portability | [platform/USB-ENROLLMENT.md](platform/USB-ENROLLMENT.md), [platform/ACTIVATION_AND_IDENTITY.md](platform/ACTIVATION_AND_IDENTITY.md) |
| Technicians' guide | [OPERATOR-GUIDE.md](OPERATOR-GUIDE.md) |
| Administrators' guide (the Hub) | [ADMIN-GUIDE.md](ADMIN-GUIDE.md), [OPERATOR-MANAGEMENT.md](OPERATOR-MANAGEMENT.md), [WIFI-MANAGER.md](WIFI-MANAGER.md) |
| Troubleshooting | [TROUBLESHOOTING.md](TROUBLESHOOTING.md) |
| Security | [SECURITY.md](SECURITY.md) |
| Google sign-in and email setup | [AUTHENTICATION-SETUP.md](AUTHENTICATION-SETUP.md) |
| Hardware history, returns, API for ITMS | [HARDWARE-HISTORY.md](HARDWARE-HISTORY.md) |
| What to check on real laptops | [HARDWARE-VALIDATION.md](HARDWARE-VALIDATION.md) |
| Security findings and their state | [SECURITY-FINDINGS.md](SECURITY-FINDINGS.md) |
| Interface design rules | [DESIGN-SYSTEM.md](DESIGN-SYSTEM.md) |
| Hub deployment, backup, restore | [platform/INSPECTION_HUB_DEPLOYMENT.md](platform/INSPECTION_HUB_DEPLOYMENT.md), [platform/DISASTER_RECOVERY.md](platform/DISASTER_RECOVERY.md) |
| ITMS interface (relay is off) | [ITMS-LAPTOP-TOOL-CONTRACT.md](ITMS-LAPTOP-TOOL-CONTRACT.md) |
| Test results, known issues, what needs a person | [platform/TEST_RESULTS.md](platform/TEST_RESULTS.md), [platform/KNOWN_ISSUES.md](platform/KNOWN_ISSUES.md), [platform/HUMAN_ASSISTANCE.md](platform/HUMAN_ASSISTANCE.md) |
| Release history | [../CHANGELOG.md](../CHANGELOG.md) |

## Subsystem references (older; marked at the top)

[DETECT.md](DETECT.md) · [DEVICE-IDENTITY.md](DEVICE-IDENTITY.md) · [LIFECYCLE.md](LIFECYCLE.md) · [TEST-QC.md](TEST-QC.md) ·
[DATA-STORAGE.md](DATA-STORAGE.md) · [REPORTS.md](REPORTS.md) · [SERVER.md](SERVER.md) · [BUILD.md](BUILD.md) ·
[DEVELOPMENT.md](DEVELOPMENT.md) · [TESTING.md](TESTING.md) · [RELEASE.md](RELEASE.md) · [PERFORMANCE.md](PERFORMANCE.md) ·
[PROJECT-OWNERSHIP.md](PROJECT-OWNERSHIP.md) · [platform/DECISIONS.md](platform/DECISIONS.md) (decision log) ·
[platform/LOCAL_TESTING.md](platform/LOCAL_TESTING.md) · [platform/DEPLOYMENT_READINESS.md](platform/DEPLOYMENT_READINESS.md)

## Historical (earlier designs and reviews; not current)

[MASTER-BLUEPRINT-START-HERE.md](MASTER-BLUEPRINT-START-HERE.md) · [AUDIT-2026-11-25.md](AUDIT-2026-11-25.md) ·
[IMPLEMENTATION_TRACKER.md](IMPLEMENTATION_TRACKER.md) · [TRACEABILITY-GAP-REPORT.md](TRACEABILITY-GAP-REPORT.md) ·
[ITMS-INTEGRATION.md](ITMS-INTEGRATION.md) · [SINGLE-QR-AND-SSD-HEALTH.md](SINGLE-QR-AND-SSD-HEALTH.md) · [USB-SYNC.md](USB-SYNC.md)

## 2.4.2

- [RELEASE-2.4.2.md](RELEASE-2.4.2.md): the design correction, inspections per laptop, departments in the Hub, limits, files, how to test
- [LAPTOP-STATUS-AND-FINAL-QC.md](LAPTOP-STATUS-AND-FINAL-QC.md): section "Inspections and departments", migration 020

## 2.4.0

- [RELEASE-2.4.0.md](RELEASE-2.4.0.md): what is new, known limits, files, how to install and test, production steps, test results
- [ITMS-DIRECT-SUBMISSION.md](ITMS-DIRECT-SUBMISSION.md): sending to ITMS, API management, routes, security
- [LAPTOP-STATUS-AND-FINAL-QC.md](LAPTOP-STATUS-AND-FINAL-QC.md): status, QC approvals, Final QC, hardware changes, migrations 018 and 019
- [LOCALIZATION.md](LOCALIZATION.md): languages
