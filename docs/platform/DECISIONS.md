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
