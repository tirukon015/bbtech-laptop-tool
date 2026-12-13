# Security (version 2.3.0)

Authoritative overview: [ARCHITECTURE.md §8](ARCHITECTURE.md). Vulnerability-reporting policy: root [SECURITY.md](../SECURITY.md).
Versions before 2.0 had an admin PIN, operator logins and a Settings window; they no longer exist.

## 0. Status summary

| Control | Status |
|---|---|
| Per-USB credential from a one-time enrollment code (256-bit, only SHA-256 stored server-side, encrypted on the USB) | IMPLEMENTED |
| No API key, server address, login or PIN typed on the desktop; no shared ITMS credentials in the EXE or on the USB | IMPLEMENTED |
| USB status (suspended / lost / retired / identity hold / computer approval) enforced on `/v2` and `/v1` | IMPLEMENTED (2.1.1 closes the `/v1` gap) |
| Enrollment / technician code limits (single use, expiry, attempt limits) | IMPLEMENTED |
| Hub administrator passwords: PBKDF2-HMAC-SHA256, 600,000 iterations, upgraded at sign-in; lockout | IMPLEMENTED (2.1.1) |
| Sessions: 256-bit tokens (hash stored), 8 h, HttpOnly, SameSite=Strict, CSRF tokens on every form | IMPLEMENTED |
| All dashboard output HTML-encoded; CSP `default-src 'none'`; no open redirects | IMPLEMENTED (2.1.1 fixes one unencoded field) |
| Per-inspection ownership checks (record download, events, ITMS re-queue) | IMPLEMENTED (2.1.1 adds events and ITMS) |
| HSTS behind the Cloudflare Tunnel | IMPLEMENTED (2.1.1) |
| Wi-Fi passwords encrypted at rest in the Hub (Data Protection), sent only to registered USBs | IMPLEMENTED (2.1.1 restricts recipients) |
| Updates verified by size and SHA-256 before install; previous version kept; never during an inspection | IMPLEMENTED |
| Dependency vulnerability scan (`dotnet list package --vulnerable --include-transitive`) | DONE 2026-12-06: none found (desktop and Hub) |
| Laptop history journal: AES-256 + HMAC, dual-locked key | IMPLEMENTED (§4) |
| nginx refuses requests not coming from the local tunnel | IMPLEMENTED 2026-12-06 (Hub site only; K24 fixed) |
| Per-administrator API keys (admin API identity is a header on a shared admin key) | NOT IMPLEMENTED (K26) |
| Code signing of the EXE | NOT IMPLEMENTED (needs a certificate) |
| External penetration test | NOT DONE |

## 1. Where secrets live

| Secret | Where | Never in |
|---|---|---|
| Database password | server: service account `.pgpass`; `/etc/bbtech-inspection-hub/hub.env` | repository, EXE, USB, logs |
| Data Protection keys | server: `/srv/data/bbtech-inspection-hub/keys` (mode 700) | repository, backups by default |
| USB credential | the USB (encrypted); only its SHA-256 in the Hub | logs, Hub pages |
| Administrator passwords | only PBKDF2 hashes in the Hub | anywhere in plain text |
| ITMS credentials | none issued; would go only in `hub.env` | EXE, USB |

`deploy/inspection-hub/.gitignore` ignores real env files; only `hub.env.example` (placeholders) is committed.
Release packages are scanned for secrets before publishing.

## 2. Security review 2026-12-06 (2.1.1)

A read-only review of `server/BBTech.Api` and `deploy/inspection-hub` found one high and several medium issues; all
code issues are fixed in 2.1.1 with regression tests (`server/BBTech.Api.Tests/SecurityReviewTests.cs`):

| Finding | Severity | Resolution |
|---|---|---|
| A USB credential could use `/v1` without the USB-status and computer checks | High | Fixed: `LegacyUsbGate` |
| A value reported by the USB (app version) was written to an admin page without encoding | Medium | Fixed: always encoded |
| nginx serves the Hub on port 80 to the LAN/Tailscale and sets forwarding headers unconditionally | Medium | Fixed 2026-12-06: Hub site allows only the local tunnel (K24) |
| Events / ITMS re-queue for another USB's inspection | Medium | Fixed: ownership check; `requested_by` set by the server |
| Admin API actor is a header on a shared admin key | Medium | Open (K26); only the Hub itself holds an admin key today |
| Legacy workstation keys could read Wi-Fi passwords | Low | Fixed |
| HSTS never sent; theme cookie not Secure behind the tunnel | Low | Fixed |
| PBKDF2 iterations below current guidance; per-account lockout only | Low | Iterations fixed; per-IP sign-in limit open (K26) |
| `restore.sh` database-name validation; overwrite while running | Low | Fixed |
| Real env files not git-ignored in `deploy/inspection-hub` | Low | Fixed |
| Unbounded growth of failed-enrollment rows | Low | Open (K27) |

## 2a. Hub sign-in, email and connected systems (2.3.0)

- Passwords are stored only as salted hashes; sessions, reset, confirmation and invitation tokens and integration keys only as SHA-256.
- Google sign-in uses the authorization code flow with PKCE, state and nonce on the server. The signature, issuer, audience, expiry and
  confirmed email are checked. It opens only an account that was connected while signed in, or by an invitation. It creates no account and
  gives no role.
- An invitation or reset link stops working as soon as the account gets a password any other way.
- Only a Super Admin can give the Super Admin role or change somebody who has it (before 2.3.0 any administrator could).
- A suspended, lost or retired USB is refused on the hardware routes, as it is for inspections.
- Sign-in attempts are counted before the password is checked, per account and per address (an IPv6 /64 counts as one address).
- Failed sign-ins are limited per account and per address. "Forgot password" gives the same answer whether or not the account exists.
- Every form carries an anti-forgery token. The content policy allows only the Hub's own style sheet and script, nothing inline.
- The Google client secret and the SMTP password are read from the environment file. They are never shown, logged or sent to a browser.
- An integration key opens only `/api/v1/hardware`, is read-only unless chosen otherwise, and is limited to 300 requests a minute.
- A remote request can only ask for a hardware scan. No command, file or script can be sent to a laptop.
- nginx writes full addresses to its access log, including single-use links from emails. Treat that log as confidential.
- An independent review of the 2.3.0 code on 2026-12-13 found no sign-in bypass, SQL injection or XSS. Nine of its ten findings are fixed
  with tests; the tenth is the nginx log above, which needs a change to the nginx configuration.

## 3. Logs

USB `BBTech Data\logs\app.log` and the Hub's journal: no passwords, keys, codes, Wi-Fi passwords or tokens.

## 4. Laptop history encryption – the dual-locked key

1. A random 64-byte data key (32 bytes encryption + 32 bytes MAC) encrypts every journal record.
2. The data key is never stored in plaintext. `qc.key` holds it wrapped twice:
   - **Machine lock:** Windows DPAPI, LocalMachine scope, with app-specific entropy. This is the normal unlock path, and it works for any Windows account on that installation.
   - **Recovery locks:** one wrap per stable hardware identifier (BIOS serial, system UUID, motherboard serial). Each uses a key derived with PBKDF2-SHA256 (60,000 iterations) from that identifier plus the application constant.
3. **Self-healing:** if DPAPI no longer works on the same physical laptop (for example, Windows restored or reinstalled while the data folder was kept), any one unchanged identifier unlocks the key. The machine lock is then re-created automatically.
4. **Different laptop:** neither lock opens the store, so it stays unreadable. It is never overwritten.
5. **Missing key file:** if a journal exists but its key file is gone, the app reports it and **does not overwrite** the journal.

Verified on the real store: neither file contains readable names, results, serial or model text, and the journal is not a readable or SQLite file.

### Honest security level (trade-off chosen by BBTech: reliable recovery on the same laptop)

- **Who can't read it:** normal users and customers. Text editors, SQLite browsers and file browsing show only ciphertext.
- **Copied off the laptop:** the files alone do not reveal the data. Someone would also need the original laptop's identifiers and the BBTech application.
- **Who could read it:** the app must read the history without anyone typing a password. So a determined, technical person with administrator access to that laptop and the BBTech EXE could decrypt it. No local-only design without a password can prevent that.
- **No plaintext secrets:** no password is hard-coded and no key sits in plaintext. The application constant is split and obfuscated in the EXE, but it is **not** a secret against reverse engineering; DPAPI and the hardware binding provide the protection.

## 5. Windows reset / reinstall / hardware changes

| Event | Effect |
|---|---|
| App closed, USB removed, laptop rebooted | History intact |
| Different Windows user account | History readable (LocalMachine DPAPI, Authenticated Users access) |
| Windows restored or reinstalled **while `C:\ProgramData\BBTech\LaptopTool` is kept or restored** | Recovered through the hardware lock; the machine lock is re-created |
| Motherboard replaced (new UUID and board serial), BIOS serial kept | Store still unlocks (serial lock). DETECT flags an **identity conflict** instead of showing history, as designed; an admin can review the records |
| **Windows "Reset this PC", clean reinstall, disk wiped or replaced** | **The local data folder is deleted. A local-only solution cannot recover it.** |

> **Important:** if Windows is completely wiped or reinstalled and the protected data folder is deleted, the QC history on that laptop is gone. No local-only design can guarantee recovery in that case. Since 1.7 every sealed inspection is also backed up to the bbtech Inspection Hub, which is the off-laptop copy ([ARCHITECTURE.md §6](ARCHITECTURE.md)).

