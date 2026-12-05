# Architecture decision log

Newest last. Each entry: decision, reason, alternatives rejected.

| # | Date | Decision | Reason |
|---|---|---|---|
| D1 | 2026-12-05 | Work on branch `impl/platform-v2` from tag `v1.6.0`; nothing is pushed without the owner's approval. | `v1.6.0` is the latest audited source; `main` is two versions behind. |
| D2 | 2026-12-05 | Keep C#/WPF on .NET Framework 4.7.2 for the client and ASP.NET Core 8 + PostgreSQL for the server. | Both exist and pass their tests; the client runs on a clean Windows 10/11 with nothing to install. |
| D3 | 2026-12-05 | Default route to ITMS is relay through the BBTech server; the user-facing "Send to ITMS" also uses the relay. No ITMS credential on any USB. | Owner instruction, Part 13. |
| D4 | 2026-12-05 | Reporting calendar is Asia/Kuala_Lumpur, week starts Monday. | Owner instruction, Part 16. |
| D5 | 2026-12-05 | Default hardware checklist: Keyboard, Touchpad, Display, Screen Colour, Battery Health, SSD Health. Camera, Microphone, Speaker, Network, Ports and the remaining existing tests move to Advanced Testing. | Owner instruction, Part 4; the reference screenshots show nine cards, the six are the stated default. |
| D6 | 2026-12-05 | Server tests run against a private local PostgreSQL 17 cluster (`127.0.0.1:5433`, data outside the repository, password in git-ignored `server/.env`). | Docker Desktop was not running; PostgreSQL binaries were already installed. No production data involved. |
| D7 | 2026-12-05 | Sealed records are stored on the USB as readable canonical JSON protected by SHA-256, not encrypted. | Any at-rest key would sit in the EXE on the same stick and protect nothing; offline JSON export and QR must work from the USB alone. Protection comes from the per-USB revocable server key, the receipt check, and physical custody. Rejected: encrypting to the server's public key (breaks offline export/QR). |
| D8 | 2026-12-05 | New API is `/v2` beside the existing `/v1`; migration 006 is additive. | The v1 sync and its tests keep working while the desktop moves over. |
| D9 | 2026-12-05 | One credential per USB generation. Reissuing after a format keeps the registration id, bumps the generation, disables the old key. | The registration id stays stable for reporting; a lost or copied old key stops working. |
| D10 | 2026-12-05 | Only first revisions of Hardware inspections are queued for ITMS automatically (`itms.relay.auto_modes`); corrections and Software/QC records wait for "Send to ITMS". The relay itself is off until switched on (`itms.relay.enabled`). | ITMS keeps the first body under a request id; a correction is a new ITMS request and should be a deliberate act. Nothing can reach ITMS before the staging key (H1) exists. |
| D11 | 2026-12-05 | Cleanup removes a local record only with a verified receipt and past the retention period from the server's heartbeat; the ledger is kept. | Owner rule: never delete unbacked-up records. The kept ledger lets a restore check the hash and lets corrections follow a cleaned original. |
