# Deployment readiness checklist

Nothing is deployed. Every item needs the owner's approval before execution.

| Item | Status |
|---|---|
| Server builds and passes tests locally | Baseline only |
| Public hostname chosen | `inspection.neksdev.tech` (owner decision D18); DNS record does not exist yet (checked 2026-12-05) |
| Host checked read-only (tunnel → Nginx :80 → app; port 5080 free; no .NET needed) | Done, see `INSPECTION_HUB_DEPLOYMENT.md` |
| Self-contained Linux build (`deploy/inspection-hub/publish.sh`) | Builds locally; not run on the host |
| Production settings run locally (branding, Host filter, 404, health) | Passed locally |
| Dedicated Linux user, directories under `/srv/apps`, `/srv/data`, `/etc` | Prepared, awaiting approval (H3) |
| Database and role separate from ITMS | Prepared, awaiting approval (H3) |
| systemd unit and Nginx site prepared (not installed) | Prepared in `deploy/inspection-hub/` |
| Public hostname on the Cloudflare tunnel and DNS route | Prepared snippet; awaiting approval (H3) |
| Backup job and restore test | Not started |
| Rollback procedure | Not started |
| Signed client release | Awaiting decision |
