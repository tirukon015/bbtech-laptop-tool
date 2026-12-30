# BBTECH DIAG 1.0.0

One website for inspecting computers, opened in the browser of the computer being inspected. A small agent reads the hardware; the website guides the
tests, records the condition and sends the result to ITMS. macOS is supported now. Windows can follow with its own agent and the same website. The
Windows Laptop Tool is a separate program and was not changed.

| Folder | What it is |
|---|---|
| `web/` | The website and its server part (Next.js, TypeScript) |
| `macos-agent/` | The Mac agent (Swift, Apple silicon and Intel, macOS 10.15 or later) |
| `contract/` | Reference ITMS payload written by the Windows tool's own code, and the check against the real Hub |
| `deploy/` | Package, install and service files for the server |
| `docs/` | [Features and compatibility](docs/COMPATIBILITY.md) · [Deployment](docs/DEPLOYMENT.md) · [Security](docs/SECURITY.md) · [Tests and owner's checklist](docs/TESTING.md) · [Release notes](docs/RELEASE-1.0.0.md) |

## How it works

1. The inspector signs in and starts an inspection. The page opens `bbtechdiag://scan` with a one-time number and key.
2. The agent reads the Mac, runs short checks, and opens `/agent#...` on the website, in the same browser, with the signed report after the `#`.
   Browsers never send that part to a server. No port is opened and nothing listens on the Mac. (Safari does not let an HTTPS page call
   `http://127.0.0.1`, so a local web server would not work.)
3. The website builds the checklist from what the computer has. Everything is saved in the browser at once and works offline.
4. "Send to ITMS" stores the exact request first and then sends it through DIAG's server, which adds the key. A retry sends the same text and the same
   id, so ITMS never gets the computer twice.

## Development

`cd web && npm ci && npm run dev` (http://localhost:3100; settings in `.env.local`, see `.env.example`).
Tests: `npm test`, `npm run build && scripts/e2e.sh`, `../contract/hub-check/run.sh`. After a change of the ITMS payload in `src/BBTech.Core`:
`contract/generate.sh`, then `npm test`.
