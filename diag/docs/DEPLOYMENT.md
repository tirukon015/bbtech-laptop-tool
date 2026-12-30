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

The installer returns to the previous version when the new one does not answer. To go back by hand, point `current` to the older folder and restart
the service.

## Settings

1. **Inspectors:** `npm run user:hash -- BBE-0001 "Inspector Name"` prints one entry. Put all entries in one line:
   `DIAG_USERS='[{...},{...}]'`. The name is what ITMS shows as the tester. Remove `TEST-0001` before real use.
2. **ITMS, one of two ways:**
   * **Through the Hub (recommended).** In the Hub, register a USB named "BBTECH DIAG", assign its ITMS website (staging first) and make an enrolment
     code. Then `npm run hub:enroll -- https://inspection.neksdev.tech <code>` prints the two lines for `diag.env`. A Super Admin can stop DIAG there at any time.
   * **Directly:** `ITMS_BASE_URL=https://vcitms.neksdev.tech`, `ITMS_API_KEY=...`, `ITMS_ENVIRONMENT=...`
3. `sudo systemctl restart bbtech-diag`, then `curl http://127.0.0.1:3120/api/health`: both `sign_in` and `itms` must be set up.

## ITMS address (checked 2026-12-30, without a key)

ITMS is the Vercel project `inventoryms`. `https://vcitms.neksdev.tech/api/devices/requests` answers 401 without a key, as it should.
`https://itms.bbtech.com.my/api/devices/requests` answers **404**: that address shows another deployment without this function. Do not use it for DIAG.

## Public address

`https://diag.bbtech.com.my`, through the tunnel `8c2a4e27-6fbc-4add-9587-9e9756977bf0` in the Cloudflare account that owns `bbtech.com.my`.
`neksdev.tech` is not used for DIAG.

1. In Cloudflare, look at the tunnel's connectors and addresses. **If it already serves other sites from another machine, make a new tunnel for DIAG
   instead**: a second connector gets part of the traffic of every address on the tunnel, and those sites are not on this server.
   (For a new tunnel, change the id in `deploy/connect-tunnel.sh`.)
2. Run `sudo diag/deploy/connect-tunnel.sh` on the server and paste the tunnel's token.
3. In the tunnel, add the public hostname `diag.bbtech.com.my` with the service `http://127.0.0.1:3120`. Cloudflare makes the DNS record.

The agent accepts `https://diag.bbtech.com.my` only. For another address build it with `EXTRA_ORIGIN`.
Recommended in Cloudflare: a rate limit for `POST /api/login`.

## The Mac agent

On a Mac with Xcode: `macos-agent/Packaging/build.sh`. For other people's Macs it must be signed and notarized, otherwise macOS blocks it:

    SIGN_IDENTITY="Developer ID Application: ..." NOTARY_PROFILE=<profile> macos-agent/Packaging/build.sh

This needs an Apple Developer account and **has not been done**. Put the finished file on an HTTPS address and set `AGENT_DOWNLOAD_URL`.
