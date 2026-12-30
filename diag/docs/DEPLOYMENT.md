# Deployment

DIAG runs on the company server beside the Hub, as its own service. It has no database.

| Item | Place |
|---|---|
| Program | `/srv/apps/bbtech-diag/releases/<version>`, `current` points to the active one |
| Settings (root only) | `/etc/bbtech-diag/diag.env` |
| Service | `bbtech-diag`, own user, `127.0.0.1:3120` only |

## Install or update

    diag/deploy/package.sh
    sudo diag/deploy/install.sh diag/web/dist/bbtech-diag-<version>.tar.gz

The installer returns to the previous version when the new one does not answer. `sudo diag/deploy/rollback.sh` lists the installed versions;
with a version's name it goes back to that one. Settings are not changed by either. The service starts with the server and restarts after a crash.

## Settings (`diag/deploy/diag-admin.mjs`, on the server, with sudo)

| Command | What it does |
|---|---|
| `list` | Shows the inspectors |
| `add BBE-0001 "Inspector Name"` | Adds one, or sets a new password. The name is what ITMS shows as the tester |
| `remove TEST-0001` | Removes one and ends their sessions. Remove `TEST-0001` before real use |
| `connect-staging` | Asks for the ITMS staging key, tries it with an empty request (nothing is stored), then saves it |
| `disconnect-itms` | Inspections then wait on the inspected computers |

Passwords and keys are asked for and never shown. Check: `curl http://127.0.0.1:3120/api/health`.

## ITMS

**Staging** runs on this server, so DIAG calls it at `http://127.0.0.1:3001` and nothing leaves the machine. Its key is the value of
`ITMS_LAPTOP_TOOL_API_KEY` (or `ITMS_API_KEY`) in the staging ITMS settings, `/etc/bbtech-tracker/bbtech-tracker.env`.
After connecting, prove it with one computer named `DIAGTEST...`, which the check sends twice to show there is no duplicate:

    cd diag/web && STAGING=1 BROWSER=chromium BASE=http://localhost:3120 ID=... PASSWORD=... node scripts/live-check.mjs

**Production** is deliberately not in the admin tool. It is connected after the staging test and the owner's approval, either with the production
address and key, or through the Inspection Hub (`npm run hub:enroll -- http://127.0.0.1:5080 <code>`), where a Super Admin can stop DIAG at any time.
In Hub mode the Hub supplies the ITMS address. Checked 2026-12-30: `https://itms.bbtech.com.my/api/devices/requests` answers 404; that deployment
cannot receive inspections.

## Public address

`https://diag.bbtech.com.my` is the only address. The program refuses every other name (HTTP 421) except `localhost` on the server.
It needs a tunnel **of its own** in the Cloudflare account that owns `bbtech.com.my`; the tunnel of the other sites on this server is not used.

1. Cloudflare, that account: **Networking, Tunnels**. Use the DIAG tunnel `8c2a4e27-6fbc-4add-9587-9e9756977bf0` if it serves nothing else;
   otherwise create one and change the id in `deploy/connect-tunnel.sh`.
2. In the tunnel, add the public hostname `diag.bbtech.com.my`, service `http://127.0.0.1:3120`. Cloudflare makes the DNS record and the certificate.
3. Copy the tunnel's install command, run `sudo diag/deploy/connect-tunnel.sh` on the server and paste it there. The script refuses a token of another
   tunnel, and keeps the connection only when `diag.bbtech.com.my` is the tunnel's one and only address. It changes nothing in Cloudflare.
   The address list arrives only after connecting, so look at the tunnel first: with other sites on it, some of their visitors would reach this server for a few seconds.

The agent accepts `https://diag.bbtech.com.my` only. For another address build it with `EXTRA_ORIGIN`.
Recommended in Cloudflare: a rate limit for `POST /api/login`.

## The Mac agent

On a Mac with Xcode: `macos-agent/Packaging/build.sh`. For other people's Macs it must be signed and notarized, otherwise macOS blocks it:

    SIGN_IDENTITY="Developer ID Application: ..." NOTARY_PROFILE=<profile> macos-agent/Packaging/build.sh

This needs an Apple Developer account and **has not been done**. Put the finished file on an HTTPS address and set `AGENT_DOWNLOAD_URL`.
