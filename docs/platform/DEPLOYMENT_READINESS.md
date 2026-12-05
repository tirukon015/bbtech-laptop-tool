# Deployment readiness checklist

> **Subsystem reference.** The current system is described in [ARCHITECTURE.md](../ARCHITECTURE.md) (version 2.1.1), which
> wins where this document differs. Mentions of operator logins, an admin PIN, a Settings window or desktop-to-ITMS
> sending refer to versions before 2.0.

**Deployed 2026-12-05** with the owner's approval: https://inspection.neksdev.tech (see the deployment record in `INSPECTION_HUB_DEPLOYMENT.md`). ITMS relay not configured.

| Item | Status |
|---|---|
| Server builds and passes tests locally | 93 server tests pass, including the 18-step end-to-end test |
| Public hostname chosen | `inspection.neksdev.tech` (owner decision D18); DNS record does not exist yet (checked 2026-12-05) |
| Host checked read-only (tunnel → Nginx :80 → app; port 5080 free; no .NET needed) | Done, see `INSPECTION_HUB_DEPLOYMENT.md` |
| Self-contained Linux build (`deploy/inspection-hub/publish.sh`) | Builds locally; not run on the host |
| Production settings run locally (branding, Host filter, 404, health) | Passed locally |
| Dedicated Linux user, directories under `/srv/apps`, `/srv/data`, `/etc` | Prepared, awaiting approval (H3) |
| Database and role separate from ITMS | Prepared, awaiting approval (H3) |
| systemd unit and Nginx site prepared (not installed) | Prepared in `deploy/inspection-hub/` |
| Public hostname on the Cloudflare tunnel and DNS route | Prepared snippet; awaiting approval (H3) |
| Backup job and restore test | `backup.sh`, `restore.sh` written and tested locally; nightly cron entry prepared; restore test on the host before go-live |
| Rollback procedure | Written (`INSPECTION_HUB_DEPLOYMENT.md`, Rollback) |
| Signed client release | Awaiting decision |
| Health check | `healthcheck.sh` (local and public), packaged with each release |
| Release store writable by the service | `Hub__ReleaseStore` under `/srv/data` in `hub.env.example` |
| Old ITMS keys from USBs rotated | Awaiting decision (H9) |
| Deployment to `inspection.neksdev.tech` | Done 2026-12-05; public checks passed |
