# Security findings, Laptop Tool and Hub, 2.3.1

Two reviews of the source of 2.3.0, followed by reading every reported place in the code. Tests named here run in CI.

| # | Finding in 2.3.0 | Severity | State in 2.3.1 | Test |
|---|---|---|---|---|
| 1 | Tokens of email links could be written to the nginx log | Medium | Fixed | `AuthTests`, `test-logging.sh` |
| 2 | An administrator could give the Super Admin role through the admin API | High | Fixed | `SecurityReviewTests` |
| 3 | An administrator could switch a Super Admin off through the admin API | High | Fixed | `SecurityReviewTests` |
| 4 | A suspended USB kept access to most USB endpoints | Medium | Fixed | `SecurityReviewTests`, `UsbEnrollmentTests` |
| 5 | An activation code stayed valid after the USB was suspended | Medium | Fixed | `UsbEnrollmentTests` |
| 6 | A program already on the laptop could place a file that ran with administrator rights | High | Fixed | `PrivateFolderTests` |
| 7 | An installer could be swapped between check and start | Medium | Fixed for the installer itself; files beside it are not checked | Review only |
| 8 | The Hub address could be changed without authorisation | Medium | Fixed | Review only |
| 9 | One USB could register computers and events without limit | Low | Fixed | Review only |
| 10 | An update was not checked after it was copied | Medium | Fixed; not signed, see K36 | Download size limit: `UpdaterAndFormatTests`; check after the copy: review only |
| 11 | An infected laptop can change the files on the stick | Medium | **Open**, K36: needs code signing | – |
| 12 | Wi-Fi password on laptops and sticks | Medium | **Open**, K37: how the network is set up | – |
| 13 | A computer's id is self-reported | Low | **Open**, K38: switch approval on | – |
| 14 | A registered USB can read inspection history of other USBs | Low | **Accepted**: needed to restore a stick and to show earlier results | – |

In production, nobody could use 2 and 3: no computer there had the admin API switched on.

Found in order: role checks and CSRF on every Hub page, cookies, content policy, SQL parameters, one-time codes, ownership of uploads,
release files, CSV export, TLS and reading of untrusted data. `dotnet list package --vulnerable`: none.

**Code signing.** There is no certificate. Windows SmartScreen will warn about an unknown publisher; compare the SHA-256 with
`SHA256SUMS.txt`. With an OV or EV certificate, or Azure Trusted Signing, the EXE can be signed in CI after the tests
(`signtool sign /fd SHA256 /tr <timestamp server> /td SHA256`), and the updater can then also require the publisher.
