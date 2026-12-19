# Third-party notices

## Lucide icons (Inspection Hub)

Icon shapes in `server/BBTech.Api/HubIcons.cs` are from [Lucide](https://lucide.dev).

> ISC License
>
> Copyright (c) for portions of Lucide are held by Cole Bemis 2013-2022 as part of Feather (MIT). All other copyright (c) for Lucide are
> held by Lucide Contributors 2022.
>
> Permission to use, copy, modify, and/or distribute this software for any purpose with or without fee is hereby granted, provided that the
> above copyright notice and this permission notice appear in all copies.
>
> THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
> MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY
> DAMAGES WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION,
> ARISING OUT OF OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.

## Tools inside the "with tools" desktop package

These programs are not in this repository. They come from BBTech's own toolkit (`TEST-Laptop.zip`, see
`build/import-toolkit.ps1`) and are embedded in the EXE only by a local release build. For 2.4.0-rc1 and 2.4.2-rc1 they were taken
unchanged from the embedded resources of BBTech's 1.6.0 release EXE. They are started as separate programs and are
not modified.

| Tool | Maker | Used for | Licence to check before wider use |
|---|---|---|---|
| Hard Disk Sentinel | H.D.S. Hungary | SSD/HDD health, temperature, power-on time | **Commercial.** Check that BBTech's licence covers use from USB sticks on many laptops. Its EULA (`hds_eula_en.txt`) travels inside the package |
| BatteryInfoView | NirSoft | Battery design/full capacity, cycles | Freeware; may be distributed unchanged with all its files and without charge |
| Free PC Audit | MIS Utilities | Optional full system audit | Freeware; check the terms for business use |
| Speaker test video | from BBTech's toolkit | Left/right speaker test | Source and rights not recorded; replace or confirm |

The "no tools" EXE and the CI build contain none of these. Do not publish the "with tools" EXE on the public
repository or any public site.

## Urbanist font (Inspection Hub)

`server/BBTech.Api/Assets/urbanist.woff2` is the Urbanist typeface (Latin subset, variable weight 400 to 700),
Copyright 2020 The Urbanist Project Authors (https://github.com/coreyhu/Urbanist), licensed under the
[SIL Open Font License, Version 1.1](https://openfontlicense.org). The font is served by the Hub itself; no request
goes to a font service.

## Libraries (NuGet)

| Package | Used by | Licence |
|---|---|---|
| Npgsql 8.0.5 | Hub | PostgreSQL Licence |
| MailKit 5.1.0 | Hub (email) | MIT |
| Microsoft.IdentityModel.Protocols.OpenIdConnect 8.25.0 | Hub (Google sign-in) | MIT |
| Microsoft.Bcl.Cryptography 10.0.16 | Core | MIT |
| xunit, Microsoft.NET.Test.Sdk, Microsoft.AspNetCore.Mvc.Testing | tests only | Apache 2.0 / MIT |

The desktop program has no other third-party library; QR Codes, JSON and encryption are its own code on .NET
Framework 4.7.2.

## Build tools (not shipped)

| Tool | Used by | Licence |
|---|---|---|
| jsign 7.7 (Emmanuel Bourg) | `build/sign.sh`, to sign the Windows program at release time. Downloaded at build time and checked against a pinned SHA-256; not part of any package | Apache 2.0 |
