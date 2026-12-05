# Deployment readiness checklist

Nothing is deployed. Every item needs the owner's approval before execution.

| Item | Status |
|---|---|
| Server builds and passes tests locally | Baseline only |
| Dedicated Linux user, directories under `/srv/apps`, `/srv/data`, `/etc` | Not started |
| Database and role separate from ITMS | Not started |
| systemd unit and Nginx site prepared (not installed) | Not started |
| Public hostname on the Cloudflare tunnel | Awaiting approval |
| Backup job and restore test | Not started |
| Rollback procedure | Not started |
| Signed client release | Awaiting decision |
