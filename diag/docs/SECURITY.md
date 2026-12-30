# Security review, 1.0.0

| Risk | What protects against it | Checked by |
|---|---|---|
| ITMS key seen by a user | Only the server has it. It is never in a page, answer or log | unit and browser tests |
| Another website uses the agent | The report goes only to websites built into the agent, by exact comparison | Swift tests, built agent |
| A forged or repeated report | One-time number, one-time key (HMAC-SHA256), 15 minutes, used once | unit and browser tests |
| The agent runs commands for a website | It knows two fixed actions, "identify" and "diagnose". No path, command or address is taken from outside | Swift tests |
| Another website sends in the inspector's name | `SameSite=Strict` cookie and a check of the origin | browser tests |
| Stolen or old sessions | `HttpOnly`, `Secure`, 12 hours; ends when the password changes or the person is removed | unit tests |
| Guessed passwords | scrypt; 8 attempts per person and 20 per address in 15 minutes (counted in memory) | unit tests |
| Injected scripts | Content-Security-Policy with a nonce per page; no `eval`; React escapes all text | browser tests |
| Wrong data in ITMS | Strict check of every request; only configured inspectors; checksum of the evidence | unit tests |
| DIAG reached under another name | Every name but `diag.bbtech.com.my` is refused | unit tests, installed service |
| Break-in through the service | Own user without rights, read-only system, loopback only | installed service |

`npm audit`: no known vulnerabilities in the shipped packages (2026-12-30).

**Known and accepted**

* A signed-in inspector controls their own browser and could send false results. DIAG records who sent them; it cannot prove they are true.
* Inspections and photos are on the inspected Mac until removed. Use "Remove data from this computer" before the Mac is sold.
* In Hub mode DIAG is one registration: the Hub can stop DIAG as a whole, not a single inspector. Inspectors are removed in `DIAG_USERS`.
* The agent is not signed or notarized yet. Do not tell staff to switch off Gatekeeper.
