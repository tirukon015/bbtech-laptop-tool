# Code signing and the Windows "unrecognized app" notice

## What was found (2026-12-19)

| Checked | Result |
|---|---|
| `BBTech Laptop Tool.exe` 2.7.0 (with tools) | **No digital signature at all** |
| `BBTech-Laptop-Tool-2.7.0-no-tools.exe` (local and the copy on GitHub, same SHA-256) | **No digital signature at all** |
| Signing configuration in the repository, build scripts or CI before this change | None |
| Bundled Free PC Audit | Signed by its vendor (MIS Utilities) |
| Bundled Hard Disk Sentinel | Signed by its vendor (Janos Mathe); its driver library by Intel |
| Bundled BatteryInfoView | Unsigned as its vendor (NirSoft) ships it |
| Program manifest | `asInvoker`: the program does not ask for administrator rights at start |
| Separate updater program | None. The program updates itself; there is one EXE |

Cause of the notice: the program is unsigned, so Windows shows "Unknown publisher" and Microsoft Defender SmartScreen has
nothing to attach a reputation to. SmartScreen checks a program that carries the "downloaded from the internet" mark
(a browser download, for example from GitHub or a chat program). A file the Laptop Tool's own updater writes to a USB
does not carry that mark.

The bundled tools are not the cause of this notice: they sit inside the EXE and are unpacked only when a test needs
them. They are third-party programs and are not re-signed or altered; BBTech's signature covers the BBTech program as a
whole and makes no claim about who wrote them. BatteryInfoView, being unsigned, is the one most likely to draw a
separate antivirus remark when it is unpacked.

## What is now in place

| Part | What it does |
|---|---|
| `build/sign.sh` | Signs with Authenticode, SHA-256 and an RFC 3161 timestamp through a signing service. Stops with a clear message when signing is not configured. Refuses a certificate file for a release |
| `build/verify-release.ps1` | The release gate, on Windows: asks Windows for the signature status, publisher, timestamp and certificate chain, compares the SHA-256, and writes `release-verification.md`. Any failure stops the release |
| `.github/workflows/release-windows.yml` | For a release tag: test, build, sign, verify with Windows, start the signed program, checksum, and only then attach the file and the report to the GitHub release |
| `.github/workflows/ci.yml` (signing rehearsal) | On every change: the same sign and verify steps with a throwaway certificate, and proof that the gate refuses an unsigned file, a changed file and another publisher's file |
| `build/release-with-tools.sh` | On the build server: the with-tools EXE, signed with the same certificate, checked against the certificate Windows verified for the tag, then published to the Hub |
| Hub (`publish-release`) | The stable channel takes only a program validly signed by the expected publisher. An unsigned build can go to `preview` only and is shown as "Unsigned" |
| Laptop Tool updater | A signed program installs only an update signed by the same publisher, checked by Windows itself, in addition to the size and SHA-256 check |
| `BBTech.Api verify-release <exe> ["publisher"]` | The same check from the command line |

## What you need to do once

1. **Buy an organisation-validated (OV) code-signing certificate** in the company's exact legal name. That name is what
   Windows shows as the publisher. The certificate authority will verify the company (registration documents, a phone
   call). Choose a plan with **cloud signing**, so the private key stays with the provider and GitHub can sign without a
   USB token:

   | Provider | Product to ask for | `BBTECH_SIGN_PROVIDER` |
   |---|---|---|
   | SSL.com | OV code signing with eSigner | `ESIGNER` |
   | DigiCert | Code signing with KeyLocker | `DIGICERTONE` |
   | Any CA, key held in Azure Key Vault (Premium, HSM) | OV code signing, CSR made in the vault | `AZUREKEYVAULT` |

   An EV certificate is not needed: since 2024 Microsoft treats EV and OV the same for SmartScreen. Microsoft's own
   signing service (Azure Artifact Signing) would be the cheapest, but at the time of writing it accepts organisations
   only in the USA, Canada, the EU and the UK, so it is not open to a Malaysian company.

2. **Give GitHub access to the signing service.** In the repository: Settings › Environments › New environment
   `release-signing`, then add:

   | Kind | Name | Value |
   |---|---|---|
   | Secret | `BBTECH_SIGN_PROVIDER` | from the table above |
   | Secret | `BBTECH_SIGN_KEYSTORE` | eSigner: leave the provider's default address or the one they give you. DigiCert: the KeyLocker host. Azure: the vault name |
   | Secret | `BBTECH_SIGN_STOREPASS` | eSigner: `username\|password`. DigiCert: `API key\|client certificate file\|its password`. Azure: an access token or `tenant\|client id\|client secret` |
   | Secret | `BBTECH_SIGN_KEYPASS` | eSigner only: the TOTP secret |
   | Secret | `BBTECH_SIGN_ALIAS` | the certificate's name at the provider |
   | Variable | `BBTECH_PUBLISHER` | the organisation name exactly as on the certificate |

   Optionally add yourself as a required reviewer of the environment: then no release is signed without your click.

3. **Tell the Hub the publisher name** (once): `BBTech.Api set-release-publisher "<name on the certificate>"`.

4. For the with-tools build, the same values go once into `/etc/bbtech-release/signing.env` on the build server
   (owner root, mode 600), one per line as `NAME='value'`, plus `BBTECH_PUBLISHER='...'`.

Nothing else changes per release: push the tag, the workflow signs and verifies, then `build/release-with-tools.sh vX.Y.Z`.

## What a certificate does and does not do

| | Before | With a valid signature |
|---|---|---|
| File Properties › Digital Signatures | absent | the company's name, "This digital signature is OK" |
| Administrator prompt (when a test needs it) | "Publisher: Unknown" on a yellow bar | the company's name on a blue bar |
| Tampering | undetectable by Windows | Windows refuses the file |
| SmartScreen "unrecognized app" | shown | **may still be shown for a new certificate and each new file, until Microsoft has built reputation** |

Microsoft documents that reputation is earned per publisher certificate and per file from real-world use, that it can take
weeks, and that there is no way to submit a file to SmartScreen for review for consumer PCs. No certificate type removes
the notice on day one. What shortens or avoids it, all without switching any protection off:

1. **Sign every release with the same certificate.** Reputation attaches to the publisher and carries over to new files.
2. **Distribute through the Hub's updater.** USBs take updates from the Hub; a file written that way has no
   "downloaded from the internet" mark, so SmartScreen has nothing to ask about. The first copy onto a new USB should
   likewise come from the Hub's release folder or a company file share, not from a browser download.
3. **If company laptops are managed (Microsoft Intune or Group Policy):** an administrator may submit the signed file
   through the Microsoft Security Intelligence portal (https://www.microsoft.com/wdsi/filesubmission, "Software
   developer") and may distribute it from a trusted intranet location. That portal is also where a wrong antivirus
   detection of the program or of a bundled tool is reported.
4. On Windows 11 with Smart App Control switched on, an unsigned program is blocked outright. Signing is the fix for
   that; there is nothing to click through.

## Not verified yet

The pipeline is proven end to end with a throwaway certificate on Windows (CI). With the real certificate these remain
to be seen on a clean Windows PC: the publisher name in Properties and in the administrator prompt, and what SmartScreen
does on first run of a browser-downloaded copy.
