# BBTech Laptop Tools: issue register

Started 2026-12-19 against `main` at `f8be7b9` (release 2.9.0), updated for release 2.10.0 the same day.

How it was made: every document, release note, known-issues list, test and the code on `main` was read; the
production web server log was read for real errors; GitHub issues and pull requests were checked. Items fixed in
2.10.0 say "Fixed in 2.10.0" and name the test that proves it. Items not touched by 2.10.0 keep the status found in
the review; they were not re-checked one by one.

Status words:

* **Verified (test)**: a named automated test proves it.
* **Verified (record)**: proved by a recorded production or manual check in the repository.
* **Confirmed (code)**: the code was read and behaves as described; not reproduced by running it.
* **Unconfirmed**: stated in a document only, or depends on production state that was not read.
* **Needs a real device**: the code and its tests are done; it still has to be tried on a real laptop, USB or printer.

CI on `main` at `f8be7b9`: Hub suite 299 passed; Laptop Tool core suite (on Windows) 1281 passed; render check passed.
GitHub issue tracker: empty. Open pull requests before 2.10.0: none.

---

## 1. Fixed and verified

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| FV-01 | Simultaneous wrong passwords could each be checked before lockout counted them | RELEASE-2.8.0.md:70 | Verified (test) | `SecurityHardeningTests.ManySignInsAtOnce_GetNoMoreGuessesThanOneAtATime` | Closed |
| FV-02 | Sessions lasted 8 h even when unattended | RELEASE-2.8.0.md:71 | Verified (test) | `SecurityHardeningTests.ASessionNobodyUses_EndsBeforeItsLifetimeDoes` | Closed (update ARCHITECTURE.md, see DOC-03) |
| FV-03 | Credentials, accounts, updates, Hub settings changeable by any administrator | RELEASE-2.8.0.md:72; INTEGRATIONS.md:36-38 | Verified (test) | `SecurityHardeningTests.CredentialsAccountsUpdatesAndHubSettings_AreASuperAdmins_OnTheServer`; `IntegrationPlatformTests.EveryNewPage_Loads_ShowsNoKey_AndOnlyASuperAdminCanChangeAnything` | Closed |
| FV-04 | A USB key could send a "correction" of another USB's inspection | RELEASE-2.8.0.md:74 | Verified (test) | `SecurityHardeningTests.ARecordIsCorrected_OnlyFromTheUsbThatMadeIt` | Closed |
| FV-05 | Keyless enrollment route had no rate limit | RELEASE-2.8.0.md:76 | Verified (test) | `SecurityHardeningTests.RedeemingEnrollmentCodes_IsLimitedByAddress` | Closed |
| FV-06 | No two-step sign-in | RELEASE-2.8.0.md:77 | Verified (test) | `TwoStepSignInTests` (3 tests incl. `WrongCodes_AreLimitedLikeWrongPasswords`) | Closed. Whether production admins have switched it on: unconfirmed |
| FV-07 | Last Super Admin could be locked out by retiring accounts | RELEASE-2.8.0.md:78 | Verified (test) | `SecurityHardeningTests.TheLastSuperAdmin_CannotBeRetired_AndARetiredAccountKeepsItsHistory` | Closed |
| FV-08 | Admin API could grant or switch off a Super Admin | SECURITY-FINDINGS.md rows 2, 3 | Verified (test) | `SecurityReviewTests` (named in SECURITY-FINDINGS.md) | Closed |
| FV-09 | Suspended USB kept access; activation code stayed valid after suspension | SECURITY-FINDINGS.md rows 4, 5 | Verified (test) | `SecurityReviewTests`, `UsbEnrollmentTests` | Closed |
| FV-10 | A program on the laptop could plant a file that ran with administrator rights | SECURITY-FINDINGS.md row 6 | Verified (test) | `PrivateFolderTests.AsAdministrator_OnlyAdministratorsAndWindowsMayOpenIt` | Closed |
| FV-11 | Email-link tokens could reach the nginx log | SECURITY-FINDINGS.md row 1; KNOWN_ISSUES K34 | Verified (test + record) | `AuthTests`; `deploy/inspection-hub/test-logging.sh` in CI; live token check in INSPECTION_HUB_DEPLOYMENT.md (2.3.1 section, step 5) | Closed |
| FV-12 | Old ITMS key stored on sticks by 1.x | KNOWN_ISSUES/HUMAN_ASSISTANCE H9 | Verified (test) for removal on start | `ItmsCredentialRemovalTests.AnOldItmsKey_IsRemoved_AndStaysRemovedAfterReopening` | Removal closed. Key rotation still open, see SD-09 |
| FV-13 | Two ITMS paths (relay and direct) could double-send the same laptop (audit A2, Critical) | Audit 2026-12-18 §6.3 A2; RELEASE-2.5.0; RELEASE-2.9.0 | Verified (test) | `HubApiEnvironmentsTests.OnlyOneWay_SendsToItms_DirectOrRelay_NeverBoth`; `IntegrationPlatformTests.ALaptopAlreadyReceivedByDirectSending_IsNotSentAgainByTheRelay_AndASwitchedOffConnectionMakesItemsWait` | Closed in code. Real ITMS never involved (FNV-05) |
| FV-14 | Server-side request forgery through connection addresses | RELEASE-2.9.0.md:22-24; INTEGRATIONS.md §3 | Verified (test) | `IntegrationPlatformTests.InternalAddresses_AreRecognised`, `TheGuard_RefusesToConnectToThisServer_UnlessAuthorised_AndNeverFollowsARedirect`, `InternalAddresses_NeedASuperAdminsAuthorisation_WithAReason` | Closed |
| FV-15 | A staging profile could point at production; a queued request could change environment | API-ENVIRONMENTS.md "Environment safety" | Verified (test) | `HubApiEnvironmentsTests.OneAddress_CannotBeTwoEnvironments_SoStagingNeverPointsAtProduction`; `DirectItmsEnvironmentTests.A_request_stays_with_the_environment_it_was_first_sent_to` | Closed |
| FV-16 | Delivery retries unbounded; refusals retried | INTEGRATIONS.md §5 | Verified (test) | `IntegrationPlatformTests.Retries_AreBounded_ARefusalIsNotRetried_AndRetryAndCancelAreASuperAdmins` | Closed |
| FV-17 | Migration 026 had to be reversible | RELEASE-2.9.0.md:34-37 | Verified (test + record) | `Migration026Tests.Migration026_ReLabelsNothing_CanBeUndoneToThe025Schema_AndAppliedAgain`; production rehearsal in INSPECTION_HUB_DEPLOYMENT.md 2.9.0 step 2 | Closed |
| FV-18 | USB list had no actions; lifecycle controls hidden; no "remove" concept (audit U1, U2) | Audit 2026-12-18 §5.4 | Verified (test) | `HubMinimalUiTests.UsbLifecycle_IsReachableFromTheList_Confirmed_Audited_AndRetiredUsbsAreKeptButHidden` | Closed |
| FV-19 | Computer-row "Revoke" looked like removing the USB (audit U3) | Audit 2026-12-18 U3 | Confirmed (code) | `server/BBTech.Api/HubPages.cs:445` labels it "Block this computer" with an explanation. No dedicated test found | Add a page assertion if wanted |
| FV-20 | Employee figures grouped by free text, revisions counted twice, 500-row cap (audit §4, High) | Audit 2026-12-18 §4.2 | Verified (test) for the Performance pages | `HubMinimalUiTests.EmployeePerformance_CountsByEmployeeReference_AndLatestRevisionOnly`; `UsbGroupTests.ThePerformancePage_ShowsATrendAndPassRate_AndAnEmployeesPageShowsOutcomesPerDay` | Closed for Performance. The Analytics page still groups by name: KB-07 |
| FV-21 | Inspection history counted every revision | Audit 2026-12-18 §4.2 | Verified (test) | `HubMinimalUiTests.InspectionHistory_ListsCurrentRevisions_AndKeepsEveryRevisionTraceable`; `PlatformApiTests.Correction_IsStoredAsANewRevision_AndTheOriginalStays` | Closed |
| FV-22 | Laptop status recomputed for every laptop on every read (3.7 to 3.9 s at volume) | RELEASE-2.8.0.md:9-28 | Verified (test + record) | Drift check in `ApiFixture.cs:121` after every test class; migration `024_laptop_status_table.sql`; deployment record 2.8.0 step 4 "laptop status drift 0"; owner-provided production timing 10-20 ms average server time | Closed. No automated performance regression test exists (see PERF-08) |
| FV-23 | 1.8.0 and 2.0.0 could not activate a USB (thread error, K22) | KNOWN_ISSUES K22 | Verified (test) | `ActivationRegressionTests.NoDesktopCode_ReadsWpfControlValues_InsideTaskRun` | Closed |
| FV-24 | QC PASS by a non-approver accepted at save | CHANGELOG 2.4.2-rc1; commit 6792ba3 | Verified (test) | Windows render check `tests/BBTech.LaptopTool.RenderCheck/Program.cs:78-85` (save refused); `QcApproversTests`; `InspectionManager.cs:597` | Closed on the desktop. Hub `/v2` still stores and flags it (INC-08) |
| FV-25 | SSD health invented as 100 % or "Operational" promoted to Healthy | KNOWN_ISSUES K6 era; SsdHealthModels.cs:63 | Verified (test) for the matcher logic | `SsdHealthEngineTests.SsdHealthMatcher_NeverFabricates100Percent_WhenOnlyBasicOperationalStatusKnown`, `SsdHealthMatcher_NoValuesAndNoWindowsStatus_IsUnknown_NeverOperationalOrHealthy` | Closed in logic. Real drives: FNV-11. Windows-only "Healthy": KB-04 |
| FV-26 | Release update channel accepted unsigned programs; updater ignored publisher | RELEASE-2.8.0.md:92-97; CODE-SIGNING.md | Verified (test) with a throwaway certificate | `ReleaseSigningTests.TheStableChannel_TakesOnlyAProgramSignedByTheExpectedPublisher`; `AuthenticodeTests.ASignedProgram_TakesOnlyAnUpdateSignedByTheSamePublisher`, `OnWindows_TheSystemIsAsked_AndDoesNotTrustAThrowawayCertificate` | Closed in code. Real certificate: SD-01 |
| FV-27 | Flaky CI: nginx log test failed with "Address already in use" | CI run 50458388250 (2026-12-19, job `server`, step test-logging) | Verified (CI) | Fix in commit 096e34f ("proxy test asks the system for free ports"); every CI run on `main` since is green | Closed |
| FV-28 | nginx answered the Hub directly on LAN and Tailscale, bypassing Cloudflare (K24) | KNOWN_ISSUES K24 | Verified (record) 2026-12-06 and again at 2.3.1 | INSPECTION_HUB_DEPLOYMENT.md "nginx: Hub reachable only through the Cloudflare Tunnel" and 2.3.1 step 4 (direct access 403) | Re-check in the pending network audit (SD-12) |
| FV-29 | Nightly backup never ran (root-owned log, K28) | KNOWN_ISSUES K28 | Verified (record) 2026-12-06 | Cron one-shot check recorded in K28; a fresh verified backup is listed in every deployment record up to 2.9.0 | Current cron state not rechecked (read-only task) |

## 2. Fixed but not verified

| ID | Title | Source | Status | Evidence so far | Verification missing |
|---|---|---|---|---|---|
| FNV-01 | Touchpad test passed with an external mouse; no device detection (audit 2026-12-13 #1, #2) | AUDIT-2026-12-13.md:18-20; CHANGELOG 2.3.0 | Fixed (test) | `TouchpadTests` (e.g. `BothHalvesOfOnePad_BelongTogether_AndAMouseDoesNot`) with simulated input | Real laptops with Precision, Synaptics, ELAN, ALPS pads (HARDWARE-VALIDATION.md:27-30; K31) |
| FNV-02 | Keyboard test: Space or Enter could press PASS; buttons not keyboard-focusable | AUDIT-2026-12-13.md:23; CHANGELOG 2.3.0 | Fixed (claimed); test unconfirmed | Render check draws screens only | Real keyboard incl. Fn and media keys (HARDWARE-VALIDATION.md:31) |
| FNV-03 | Rescan did not rescan; Export exported nothing | AUDIT-2026-12-13.md:24; CHANGELOG 2.3.0 | Fixed (claimed) | `CsvExportTests` cover the format, not the button | Real device rows "Rescan after plugging in a USB device" and "Export CSV and JSON" (HARDWARE-VALIDATION.md:33-34) |
| FNV-04 | Two-finger scrolling raced through pages | CHANGELOG 2.4.2-rc1 | Fixed (test) | `WheelScrollTests` (5 tests) | A real touchpad |
| FNV-05 | Direct ITMS sending under Hub permission | ITMS-DIRECT-SUBMISSION.md; RELEASE-2.4.3.md:46 | Fixed (test) against a stub ITMS | `ItmsPermissionTests.EndToEnd_ThePermittedUsbSendsDirectlyToItms_TheHubOnlyLearnsTheOutcome_AndRevocationStopsIt`; `DirectItmsTests` | One real submission to ITMS staging (HUMAN_ASSISTANCE H1) |
| FNV-06 | ITMS connection test (empty request refused after key accepted) | RELEASE-2.5.0.md:48 | Fixed (test) against a stand-in | `ItmsPermissionTests.TestingTheConnection_SendsAnEmptyRequest_AndReportsInPlainWords`; `ConnectionsTests.ATestIsARealRequest_ToldInPlainWords_AndNeverSwitchesAConnectionOn` | Real ITMS address and key |
| FNV-07 | Employee performance reporting format and delivery | RELEASE-2.9.0.md:14-16 | Fixed (test) against stubs | `IntegrationPlatformTests.ThePerformancePayload_MatchesThePerformancePage_AndNamesAreSentOnlyWhenSwitchedOn` and 3 more | A real receiving system and its accepted format (INTEGRATIONS.md §8 items 4-7) |
| FNV-08 | Code-signing pipeline | CODE-SIGNING.md:101-105 | Fixed (CI rehearsal) | CI signing rehearsal with a throwaway certificate | A real OV certificate; publisher name and SmartScreen behaviour on a clean PC (SD-01, SD-02) |
| FNV-09 | Google sign-in and email (password reset, invitations) | KNOWN_ISSUES K32; AUTHENTICATION-SETUP.md | Fixed (test) against stand-ins | `AuthTests` (Google and Email tests) | Google client and SMTP settings on the live Hub (MI-06). Current live state unconfirmed |
| FNV-10 | Offline save, later upload, no duplicate laptop | REAL-DEVICE-TEST.md steps 9-10 | Fixed (test) | `UsbSyncEndToEndTests`, `PlatformEndToEndTests`, `UploadBackoffTests` | Real USB with network removed (REAL-DEVICE-TEST.md, never filled in) |
| FNV-11 | Fuller hardware collection with per-value status; unreadable never "removed" | CHANGELOG 2.3.0; HARDWARE-VALIDATION.md:3 | Fixed (test) with invented hardware | `HardwareSnapshotTests`, `HardwareOverviewTests`, `RealHardwarePipelineTests` | "Nothing on this page has been checked on a real laptop yet" (HARDWARE-VALIDATION.md:3). One laptop per vendor column |
| FNV-12 | HD Sentinel XML serial parsing and last-8 matching | KNOWN_ISSUES K4 | Fixed (test) for one Micron fixture | `SsdHealthEngineTests.SsdHealthMatcher_CorrelatesHdSentinelDisks_ToDiscoveredStorageDevices_BySerial` | Real HD Sentinel reports from several drives (H6) |
| FNV-13 | Bundled tools restored in the with-tools EXE | CHANGELOG 2.4.0-rc1 | Built, never started | RELEASE-2.7.0.md:48 "The with-tools EXE started on Windows" listed under Not checked | Start the with-tools EXE on Windows and run each tool-backed test |
| FNV-14 | Updater installs only a newer, verified, same-publisher update and can roll back | AppUpdater.cs; FV-26 | Fixed (test) | `UpdaterAndFormatTests`; `AuthenticodeTests` | Real update from 2.2.0 and back (HARDWARE-VALIDATION.md:38) |
| FNV-15 | Hub pages in Safari | RELEASE-2.7.0.md:47 | Fixed for WebKit 18.2 on Linux | Browser checks recorded in RELEASE-2.7.0 | Safari on a Mac or iPhone |
| FNV-16 | Signed-in Hub pages after each deploy | INSPECTION_HUB_DEPLOYMENT.md 2.4.3 step 7, 2.5.0 step 7, 2.6.0 step 7, 2.7.0 step 7 | Not done on live for 2.4.3 to 2.7.0; done with a temporary account for 2.8.0 (step 6); not stated for 2.9.0 | Records | Open the signed-in pages on the live Hub after 2.9.0 (unconfirmed) |
| FNV-17 | Desktop screens reviewed by a person (themes, activation, start screen) | KNOWN_ISSUES K12, K13, K18 | Checked by automation only | Render check screenshots | Owner click-through on real hardware |
| FNV-18 | 2.10.0 USB identity: id and name on the laptop screen; printed label with QR code | Release 2.10.0 | Tested in code; the QR codes were decoded from a print preview | `UsbIdentityTests`, `UsbNameFromHubTests` | Print one label sheet on the office printer and scan a label with a phone |
| FNV-19 | 2.10.0 ITMS readiness end to end | Release 2.10.0 | Tested against a stand-in ITMS | `ItmsReadinessTests`, `ItmsPermissionTests` (end to end) | After MI-01: one real submission from an authorised USB, then one refused from a USB without permission |

## 3. Known bugs

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| KB-01 | Laptop Tool says "Sending to ITMS is switched off in the Inspection Hub" when the real cause is an unconfigured connection (BBT-USB-0007 case) | Main engineer report; `server/BBTech.Api/Integrations.cs:580-582` | Fixed in 2.10.0 (test) | The Hub checks the connection (address, key, test, switch) before anything else about the connection and names the exact cause; the Laptop Tool shows the permission and the sending state separately. `ItmsReadinessTests` (4 tests) | Closed in code. Sending still needs MI-01 (address and key in Connections) |
| KB-02 | USB page shows "ALLOWED" from the stored flag, not the effective state the laptop gets | `server/BBTech.Api/HubApiPages.cs:233-236` (`UsbItms` reads `itms_submit` only) | Fixed in 2.10.0 (test) | USB page and USB list show the effective state from the same rule the laptop gets. `ItmsReadinessTests` | Closed |
| KB-03 | API & Environments "Enabled" checkbox can switch on a connection that never passed a test | `Program.cs:1046` passes `f["enabled"]` to `IntegrationStore.SaveAsync` (`Integrations.cs:137-195`), which requires only a credential (line 181). Only `SetEnabledAsync` (`Integrations.cs:297`, used by Connections `HubConnections.cs:272`) requires `last_test_ok` | Fixed in 2.10.0 (test) | The older API & Environments form refuses to switch a connection on unless its last test passed with the same address (409 TEST_REQUIRED). `ItmsPermissionTests`, `HubApiEnvironmentsTests` | Closed |
| KB-04 | A drive whose only evidence is Windows "Healthy" is reported Healthy (K1) | `src/BBTech.Core/Storage/SsdHealthModels.cs:413`; KNOWN_ISSUES K1 | Confirmed (code); open, owner decision | No drive-reported value behind the label | Owner decides: Healthy with a "Windows only" reason, or Unknown |
| KB-05 | Two SSD health scales: 20-49 % is Warning on the SMART path, Critical on the other (K2) | `SsdHealthModels.cs:99-104` (`FromSmart`: Critical below 20) vs `:396-398` (`EvaluateStatus`: Critical below 50); KNOWN_ISSUES K2 | Confirmed (code) | Same drive can be Warning in DETECT detail and Critical elsewhere | One agreed threshold, applied in both, with tests |
| KB-06 | HD Sentinel history can supply a health value that is days old (K3) | KNOWN_ISSUES K3; `HdSentinelDataService.cs:401` | Unconfirmed (doc), code path exists | `latestHealth` from history | Show the reading's age, or ignore stale history |
| KB-07 | Testing analytics "By employee" groups by free-text `operator_name` | `server/BBTech.Api/HubOperations.cs:245`; used by `Program.cs:1074` (Analytics page) and `Program.cs:667` (`/v2/admin/analytics`) | Confirmed (code) | Renamed staff split, namesakes merge (audit 2026-12-18 §4.2). The Performance pages were fixed (FV-20); this page was not | Group by `operator_employee_ref` joined to users, or point to Performance |
| KB-08 | Clock check flags only laptop clocks more than 24 h in the future | `server/BBTech.Api/Platform.cs:519`; comment in `Migrations/006_platform.sql:85-86` says "differed by more than a day" | Confirmed (code) | A laptop clock in the past is never flagged; trends use `completed_at` | Flag both directions |
| KB-09 | Plugging the USB in after the app started is not detected; only "Removable" drives are searched | `src/BBTech.LaptopTool/Services/AppPaths.cs:41-80` (search runs once in `Init`, `DriveType.Removable` only, first match wins); KNOWN_ISSUES K19 | Partly fixed in 2.10.0 (test) | An enrolled USB SSD that Windows reports as a fixed disk is found; a removable stick still comes first; the Windows drive and network drives never. `UsbDriveChoiceTests` (3). Plugging the USB in after start is still not watched | Try a USB SSD enclosure on a real laptop; watching for a USB plugged in later is still open |
| KB-10 | A seal that fails, followed by closing the app, leaves no sealed record (K30) | KNOWN_ISSUES K30 | Unconfirmed (doc), known limit | Results stay in local history but never reach the Hub | Retry pending seals at next start |
| KB-11 | Four relay rows in production stay PENDING while the relay is off | INSPECTION_HUB_DEPLOYMENT.md 2.9.0 step 2; INTEGRATIONS.md:118-120 | Unconfirmed (record) | Rows were left unchanged by design | Decide: cancel with a reason or keep; show them under Needs attention |
| KB-12 | The Laptop Tool 2.x called the older /v1 API, which the Hub refused every time; each saved test was queued and the whole queue sent again after every later test | Production web server log 13 to 19 Dec 2026: 23 uploads, 26 history and 8 configuration requests refused with 428; the Hub's /v1 tables hold 0 rows | Fixed in 2.10.0 (test) | A registered USB skips /v1 entirely; the queue already on a USB is kept untouched. `LegacyApiTests` (also proves that a /v1 call without the guard fails the build) | Closed. Found during this review |

## 4. Incomplete functionality

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| INC-01 | USB friendly name cannot be edited in the Hub web pages | `Program.cs` routes under `/usbs/{id}` (lines 996-1174): no label route; only admin API `PUT /v2/admin/usb/{id}` (`Program.cs:701`) | Fixed in 2.10.0 (test) | Rename on the USB page, audited (USB_RENAMED), at most 60 characters; the id never changes (database trigger, migration 027). `UsbIdentityTests` | Closed |
| INC-02 | Laptop Tool never refreshes the USB name after enrollment | `PlatformSyncClient.cs:209` reads `label` at enrollment only; `HeartbeatInfo` (`PlatformSyncClient.cs:70-94`) has no label although the Hub sends it (`Platform.cs:282`) | Fixed in 2.10.0 (test) | The heartbeat carries the name and the USB keeps it. `UsbNameFromHubTests` | Closed |
| INC-03 | USB ID and name are not shown prominently in the Laptop Tool | `MainWindow.xaml.cs:250` puts "BBTECH USB <id>" only in the status button tooltip; `UsbSyncWindow.cs:127` shows id and label in USB & Sync | Fixed in 2.10.0; needs a real device | USB id and name in the top bar, on the start screen, in USB & Sync and in the ITMS window | Look at it on a real laptop |
| INC-04 | Stable update channel offers Laptop Tool 2.2.0; 2.5.0 only on preview | Main engineer report; RELEASE-2.8.0.md:97 (stable takes only signed programs) | Confirmed (report) | No signed build exists, so stable cannot advance (see SD-03) | Signed release, then publish to stable |
| INC-05 | No BIOS check of any kind (M9) | Audit 2026-12-18 §9 | Unconfirmed whether still true; no BIOS gate found in `TestDefinitions` by audit | BIOS fields collected only | Business decision on BIOS policy |
| INC-06 | Missing or not-run required Hardware tests do not block QC PASS in independent mode | Audit 2026-12-18 §9 "Mandatory"; `HubMinimalUiTests.MandatoryTests_AreUnchanged_AndStillManagedFromTheHub` asserts the rules are unchanged | Confirmed by audit, unchanged since v1.7.0 | Only FAILED blocks | Business decision |
| INC-07 | Direct ITMS sending needs no inspection or QC result | `docs/ITMS-DIRECT-SUBMISSION.md:8` | Confirmed (doc on main) | "No inspection or QC result is needed first" | Business decision before ITMS goes live |
| INC-08 | Hub `/v2` stores a QC PASS from a non-approver and only flags it | Audit 2026-12-18 §9 (`Platform.cs` `qc_authorized=false`) | Unconfirmed on current line numbers | Desktop refuses (FV-24); Hub accepts | Decide: refuse or keep as flagged evidence |
| INC-09 | No duplicate-laptop-identity report or supervised merge (A9, M6) | Audit 2026-12-18 A9 | Confirmed (grep: no such page) | Same machine can get two identity keys | Report plus merge |
| INC-10 | Legacy `/v1` sync still built and triggered by the client | `src/BBTech.Core/Sync/BBTechApiClient.cs:72` (`/v1/sync/upload`); `App.xaml.cs:76` (`UsbSyncService.TriggerInBackground`) | Partly fixed in 2.10.0 (test) | A Hub-registered USB no longer calls /v1 (see KB-12). `LegacyApiTests`. The Hub still serves /v1 for setups not registered with it | Retire /v1 on the Hub once no unregistered setup is left |
| INC-11 | Snapshots compared only with the one directly before (K35) | KNOWN_ISSUES K35 | Unconfirmed (doc) | A part swapped around an unreadable scan is missed | Compare with the last good scan |
| INC-12 | Older `test_definitions` table still feeds the server QC gate next to versioned sets (K29) | KNOWN_ISSUES K29 | Unconfirmed (doc) | Two sources of required tests | One source |
| INC-13 | Failed enrollment attempts kept without a retention limit (K27) | KNOWN_ISSUES K27 | Unconfirmed (doc) | | Retention job |
| INC-14 | Sidebar counts and messages do not update while a page stays open | RELEASE-2.6.0.md:31; RELEASE-2.7.0.md:52 | Known limit | | Light polling or refresh on focus |
| INC-15 | No Laptop Tool EXE attached to v2.8.0 or v2.9.0; GitHub "Latest" (v2.9.0) has Hub files only | `gh release view` assets; CI runs 50466431406, 50473214298 | Confirmed | Release workflow stops: signing not configured | Signed build (SD-02) or a clearly labelled unsigned preview asset |

## 5. Missing integrations

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| MI-01 | ITMS production and staging connections: no address, no key, never tested or activated | RELEASE-2.9.0.md:39-43; INTEGRATIONS.md §8 items 1-3; deployment record 2.9.0 step 4 | Open | Root cause context for KB-01 | ITMS owner provides address and key per environment; add, test, save, activate |
| MI-02 | ITMS returns 503 to every tool submission when its service-role key is missing | HUMAN_ASSISTANCE H2 | Unconfirmed (current ITMS state unknown) | | Owner permits a present-or-absent check on ITMS |
| MI-03 | ITMS acceptance of WARNING, COULD NOT CHECK, NOT TESTED and of the JSON export file | KNOWN_ISSUES K5, K8 | Unverified | Contract lists PASS, FAIL, SKIPPED, NOT_RUN | ITMS staging test (H1) |
| MI-04 | ITMS side of the hardware history API not released in ITMS | KNOWN_ISSUES K33 | Open | | ITMS release and a Hub integration key |
| MI-05 | Employee performance receiving system | INTEGRATIONS.md §8 items 4-7 | Open | Format `bbtech.employee-performance/1` only proposed | Address, endpoint, sign-in, format agreement, written data-protection decision on names and departments |
| MI-06 | Google sign-in and SMTP email on the live Hub | KNOWN_ISSUES K32; deployment records 2.3.0 step 6, 2.3.1 step 6 | Unconfirmed for today (last record says not configured) | Without SMTP, a forgotten password still needs the server CLI | Owner provides Google client and SMTP settings |
| MI-07 | Cloud and custom connections are stored and tested only; nothing is sent to them | RELEASE-2.5.0.md:45; API-ENVIRONMENTS.md:79-81 | By design until a purpose is agreed | | Business decision on what to send |
| MI-08 | Code-signing service account (OV certificate with cloud signing, or Artifact Signing) | CODE-SIGNING.md:41-75; main engineer report | Open | CI log run 50473214298: "Missing in the environment 'release-signing': secret BBTECH_SIGN_PROVIDER, ... variable BBTECH_PUBLISHER" | Owner buys or verifies a certificate; secrets set in GitHub; `set-release-publisher` on the Hub |
| MI-09 | Off-server backup destination, schedule and encryption key | KNOWN_ISSUES K25; HUMAN_ASSISTANCE H12; DISASTER_RECOVERY.md:17-26 | Open (script and one verified restore exist) | | Owner chooses destination, schedule and a GPG public key |
| MI-10 | ITMS extension for detailed RAM, storage and SMART fields | HUMAN_ASSISTANCE H4 | Open | | Owner approval, ITMS staging work |

## 6. Security and distribution blockers

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| SD-01 | Windows EXE is unsigned: "Unknown publisher", SmartScreen warning, Smart App Control blocks it | KNOWN_ISSUES K36; CODE-SIGNING.md:7-8, :98; SECURITY-FINDINGS row 11 | Open, external | Pipeline ready (FNV-08); no certificate | Certificate (MI-08), then a signed tag build verified on a clean Windows 11 PC with Smart App Control on |
| SD-02 | Release workflow fails on every tag | CI runs 50466431406 (v2.8.0), 50473214298 (v2.9.0) | Confirmed | Job "Signing must be configured" exits 1 by design | Same as MI-08 |
| SD-03 | Fleet cannot get a newer Laptop Tool through the stable channel | INC-04; RELEASE-2.8.0.md:97 | Confirmed (by design until signed) | Stable is 2.2.0 | Signed release; publish to stable after the real-device trial |
| SD-04 | Hard Disk Sentinel is commercial; the with-tools EXE must not be published | RELEASE-2.4.3.md:48 | Open, licensing | GitHub carries no-tools EXEs only | Licence confirmation or keep with-tools internal |
| SD-05 | Admin API actor is a header on a shared admin key (K26, audit A4) | KNOWN_ISSUES K26; RELEASE-2.5.0 "named administrators" | Partly mitigated | 2.5.0 refuses an admin key with named administrators to anyone else; actor still self-declared otherwise | Per-person tokens, or confirm the admin API is unused in production |
| SD-06 | No read-only role: every Hub account is an administrator (audit A5, M4) | RELEASE-2.5.0.md:49; `Migrations/001_initial.sql:254-257`; `Auth/HubAccounts.cs:114` requires `IsAdmin` | Confirmed (code) | Super Admin vs Admin split exists since 2.8.0 | A viewer or manager role if management needs Hub access |
| SD-07 | Wi-Fi password is stored on laptops and sticks that use it | KNOWN_ISSUES K37; SECURITY-FINDINGS row 12 | Open (accepted risk) | | Separate inspection network, rotation |
| SD-08 | Computer id is self-reported; with approval off a USB can register any computer | KNOWN_ISSUES K38; deployment record 2.0.0 step 4 (`require_computer_approval = false`) | Current production setting unconfirmed | | Switch computer approval on, or accept |
| SD-09 | ITMS keys stored on sticks by older versions not rotated | HUMAN_ASSISTANCE H9 | Open | Removal on start is tested (FV-12); sticks never started with 2.x keep their copy | Rotate the old ITMS key on the ITMS side |
| SD-10 | Hub backups live on the Hub host only; off-server copies not scheduled or encrypted | KNOWN_ISSUES K25 | Partly fixed | | MI-09 |
| SD-11 | Data Protection key directory is not in the Hub backup | DISASTER_RECOVERY.md:14, :80; KNOWN_ISSUES K20 | Unconfirmed whether an offline copy exists | Loss makes saved connection keys and Wi-Fi passwords unreadable | Owner confirms an offline copy of the key directory |
| SD-12 | Network and firewall audit waiting for the owner's external port test | Main engineer report | Open, external | | Owner runs the external port test |
| SD-13 | Shared server has little free memory, mostly used by other services | Main engineer report | Open, availability risk | The Hub uses about 170 MB and is not swapped | Owner decision on the other projects' processes or more memory |
| SD-14 | A registered USB can read the inspection history of other USBs | SECURITY-FINDINGS row 14 | Accepted by design | Needed for restore and earlier results | None unless policy changes |
| SD-15 | First administrator password and its file on the server | INSPECTION_HUB_DEPLOYMENT.md deployment record 2026-12-05; HUMAN_ASSISTANCE H3 | Unconfirmed whether the password was changed and the file deleted | | Owner confirms |
| SD-16 | An infected laptop can change files on a stick | SECURITY-FINDINGS row 11 | Open until signing | SHA-256 from the Hub protects online updates only | SD-01, sticks with write-protect switch |

## 7. Performance

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| PERF-01 | Network round trip through Cloudflare dominates: about 65 ms per request, 150 to 210 ms on a fresh connection | Main engineer report; RELEASE-2.8.0.md:37-38 | Open (external part) | Hub server time 10-20 ms average | Fewer round trips per action (PERF-02) |
| PERF-02 | Every click is a full page reload; no prefetch | `server/BBTech.Api/Assets/hub.js` (12 KB; grep finds no prefetch, speculation rules or fetch navigation) | Fixed in 2.10.0 (test + measured) | Speculation rules prefetch a Hub link when the pointer rests on it; sign-in, sign-out, theme and downloads never. `SpeedTests`. Clicks 35 to 137 ms (PERFORMANCE-2.10.0.md) | Closed |
| PERF-03 | Cross-fade view transition on every navigation | `hub.css`: `@view-transition{navigation:auto}` and `animation-duration:.14s` | Fixed in 2.10.0 | Cross-fade removed from hub.css | Closed |
| PERF-04 | `/dashboard/itms` renders up to 500 rows without paging (about 358 KB at volume) | `Program.cs:1082-1087` (`HubQueries.ItmsAsync(c, state, 500)`); main engineer report | Fixed in 2.10.0 (test + measured) | 100 rows per page with page links; 359 KB to 83 KB, browser long tasks 59 to 0. `SpeedTests` | Closed |
| PERF-05 | `/dashboard/recovery` renders up to 500 USB events without paging | `Program.cs:1088-1093` | Open, low | Measured at volume: 69 KB, 6 ms server time; production has 59 events | Paging when the list grows |
| PERF-06 | Pages are `no-store`, which can stop browsers reusing pages on Back | RELEASE-2.8.0.md:36-37 | Unconfirmed impact | | Measure; consider `private, no-cache` for non-sensitive pages |
| PERF-07 | Laptop Tool start-up and detection not measured since 1.x | PERFORMANCE.md:17-29 (measured 2026-10-04) | Open | EXE about 48 MB then; slow USB 2.0 sticks never measured | Measure 2.9.x on real laptops and sticks |
| PERF-08 | No automated performance regression check for the Hub | RELEASE-2.8.0.md (manual measurement) | Open | FV-22 gains could regress silently | A volume test in CI or a scripted benchmark before each release |
| PERF-09 | Slowest remaining Hub pages at volume: Testing analytics this year 175 ms, Performance this year 152 ms | RELEASE-2.8.0.md:15-16 | Low | | Only if users complain |

Before and after (from RELEASE-2.8.0.md:9-19, server time, 60,004 inspections): Dashboard 1,243 to 25 ms; Laptop
status 3,697 to 35 ms; Final QC 3,910 to 26 ms; all 31 main pages 11,740 to 1,060 ms.

## 8. UI problems

| ID | Title | Source | Status | Evidence | Needed to close |
|---|---|---|---|---|---|
| UI-01 | Permission messages state a condition but not the fix or who can fix it | `Integrations.cs:610-619` (`ItmsPermission.Plain`) | Fixed in 2.10.0 (test) | Every refusal says what is missing, who can fix it and where (for example "A Super Admin can grant it on the USB's page in the Inspection Hub"); the USB page links straight to the step. `ItmsReadinessTests`, `ItmsPermissionTests` | Closed |
| UI-02 | Two pages manage the same connections with different rules (API & Environments and Connections) | RELEASE-2.8.0.md:60-61; KB-03 | Confirmed | Root of KB-03 and part of the KB-01 confusion | One place, the other read-only or merged |
| UI-03 | USB ID not prominent in the Laptop Tool | INC-03 | Fixed in 2.10.0; needs a real device | See INC-03 | See INC-03 |
| UI-04 | USB page shows flag, not effective ITMS state | KB-02 | Fixed in 2.10.0 (test) | See KB-02 | Closed |
| UI-05 | Lists capped at 500 rows with no notice on ITMS delivery and Storage and recovery | `Program.cs:1086`, `:1089`; AUDIT-2026-12-13.md:33 (finding 5) | Partly fixed in 2.10.0 | ITMS delivery and Laptop status now page through every row. Storage & recovery still shows the newest 500 without saying so | Paging or a note on Storage & recovery |
| UI-06 | On a phone the USB table scrolls sideways | RELEASE-2.4.3.md:49; HUB-MINIMAL-UI.md "Known limits" | Fixed in 2.10.0 (measured) | On a phone each USB is a card; no sideways scrolling at 390, 1280 or 1440 px wide (measured in Chromium) | Closed |
| UI-07 | Hub not checked with screen readers | HUB-MINIMAL-UI.md "Not tested" | Open | | Accessibility pass |
| UI-08 | Theme change rebuilds the window and may lose an unfinished test (K17) | KNOWN_ISSUES K17 | By design | | Confirm acceptable |
| UI-09 | GitHub "Latest" release has no Laptop Tool download | INC-15 | Confirmed | Employees or admins looking for the EXE find none | See INC-15 |

## 9. Documentation that no longer matches the application

| ID | File and line | What it says | What is true on `main` | Needed |
|---|---|---|---|---|
| DOC-01 | README.md:10-11 | Version 2.1.0; v2.1.1 is the current "Latest" release; 1114 client + 112 server tests | Version 2.9.0 (`Directory.Build.props:6`); Latest is v2.9.0; CI 1281 + 299 tests | Fixed in 2.10.0: version and status rewritten, with the unsigned state stated |
| DOC-02 | docs/README.md:1, :42-52 | "Documentation index (version 2.3.0)"; newest sections 2.4.2 and 2.4.0 | No links to INTEGRATIONS.md, API-ENVIRONMENTS.md, CODE-SIGNING.md, HUB-UI-2.6.md, REAL-DEVICE-TEST.md, RELEASE-2.4.3 to 2.9.0 | Fixed in 2.10.0: index lists the register, the newest releases, Connections, code signing, deployment and real-device tests |
| DOC-03 | docs/ARCHITECTURE.md:3, :33, :36, :135-137, :146 | "Authoritative ... version 2.1.1"; migrations 001 to 013; "The desktop never ... talks to ITMS"; relay off with no ITMS credentials; "8-hour sessions" | 26 migrations; the laptop sends directly to ITMS since 2.4.0 (ITMS-DIRECT-SUBMISSION.md:3); connections store encrypted keys (2.5.0+); 2 h idle limit since 2.8.0 | Partly fixed in 2.10.0: a corrections note at the top states what is true today; the full rewrite is still open |
| DOC-04 | docs/RELEASE.md:3, :40, :47-50 | Refers to 2.1.1; "deploy the API container"; "Not implemented: code signing; automated packaging in CI"; tag example v1.4.0 | Hub deployed as a self-contained tarball under systemd; signing pipeline and `release-windows.yml` exist (certificate missing) | Rewrite release process |
| DOC-05 | docs/BUILD.md:68 | "Directory.Build.props  Version (1.0.0)" | 2.9.0 | Fix |
| DOC-06 | docs/SECURITY.md:1, :25 | "Security (version 2.3.0)"; "Code signing of the EXE: NOT IMPLEMENTED" | Pipeline implemented, certificate missing; 2.8.0 security pass (two-step, idle timeout, Super Admin enforcement) not listed | Update |
| DOC-07 | docs/INSTALLATION.md:1, :13-14; docs/TROUBLESHOOTING.md:1 | Version 2.1.1; download `BBTech-Laptop-Tool-2.1.1.exe` | Latest EXE on GitHub is 2.7.0 no-tools (unsigned); stable channel 2.2.0 | Update with the real distribution path |
| DOC-08 | docs/ADMIN-GUIDE.md:1, :12-14 | "version 2.3"; sidebar groups Monitor, People & devices, Configuration, Data & system, Sign-in | Seven sections since 2.4.3, navy sidebar since 2.6.0; Connections, USB groups, two-step sign-in, queues not described | Rewrite for 2.9 |
| DOC-09 | docs/OPERATOR-GUIDE.md:1, :33 | "version 2.3"; sidebar with "Show icons only" | No sidebar since 2.4.2 (corrected only in the addendum at :114) | Rewrite body |
| DOC-10 | docs/HUB-MINIMAL-UI.md:3 | "Not deployed" | Deployed as 2.4.3 (INSPECTION_HUB_DEPLOYMENT.md 2.4.3 section) | Fixed in 2.10.0: says released and deployed as 2.4.3 |
| DOC-11 | docs/platform/INSPECTION_HUB_DEPLOYMENT.md:3, :11, :75 | "Status: prepared, not applied"; address "(planned)"; migrations 001 to 010 | Deployed since 2026-12-05; 26 migrations. The same file also contains internal network addresses (should not be in a public repository) | Fixed in 2.10.0: addresses removed here, in DISASTER_RECOVERY.md, offsite-pull.sh and a test (older commits keep them; history is not rewritten); header corrected |
| DOC-12 | docs/platform/DEPLOYMENT_READINESS.md:11-12 | 93 server tests; DNS record does not exist yet | 299 tests; live since 2026-12-05 | Mark historical |
| DOC-13 | docs/SERVER.md:42-43, :51 | Production deployment by Docker container; "schema version 1" | Production uses the systemd tarball (`deploy/inspection-hub/`); 26 migrations | Mark Docker as local-only |
| DOC-14 | RELEASE-2.8.0.md:57 vs docs/API-ENVIRONMENTS.md:19, :31 | 2.8.0: activation only after a successful test. API-ENVIRONMENTS: "Tick Enabled, save" after a credential | Both are true for different pages (KB-03) | Fix the code, then one wording |
| DOC-15 | docs/platform/KNOWN_ISSUES.md (last entry K38, 2026-12-13) | No entries for 2.4.x to 2.9.0 | KB-01, KB-02, KB-03, stable channel 2.2.0, release workflow failure are not listed | Update or replace by this register |
| DOC-16 | docs/platform/HUMAN_ASSISTANCE.md:15 (H5) | "Code-signing decision" open | Decision made and pipeline built; what is missing is buying or verifying a certificate and the GitHub secrets | Update |
| DOC-17 | docs/PERFORMANCE.md:3, :19-29 | Refers to 2.1.1; desktop figures from 2026-10-04; no Hub figures | Hub figures in RELEASE-2.8.0; desktop never re-measured | Update |
| DOC-18 | docs/platform/REQUIREMENTS_MATRIX.md:1 | "version 2.1.1, 2026-12-06" | Not maintained since | Update or mark historical |
| DOC-19 | docs/REAL-DEVICE-TEST.md:7 | Trial with 2.7.0 | Current is 2.9.0 (and 2.10.0 in progress) | Make version-neutral |
| DOC-20 | GitHub release v2.9.0 body, first line | Relative link `INTEGRATIONS.md` | Relative links in a release body do not point at `docs/` (unconfirmed: not clicked) | Use absolute links |
| DOC-21 | Subsystem banners in BUILD.md:3, TESTING.md:3, TEST-QC.md:26, USB-SYNC.md:5, SERVER.md:3, PERFORMANCE.md:3 | Point at ARCHITECTURE.md "version 2.1.1" as the authority | ARCHITECTURE.md itself is stale (DOC-03) | Update together with DOC-03 |

---

## 10. Branches and pull requests not merged

`git rev-list --count main..<branch>` for every local and remote branch. Never delete any of them.

| Branch or PR | Commits not on `main` | Content | Recommendation |
|---|---|---|---|
| `feat/2.10.0-permission-usb-id-speed` | The 2.10.0 work | ITMS readiness, USB identity, speed, legacy /v1 calls | Merged through its pull request |
| `origin/backup/local-work-2026-10-29` and `origin/backup/portfolio-2026-10-29` (same tip 88d70ac) | 2 (8946524 "backup: preserve local laptop tool work", 88d70ac "ci: add GitHub Actions workflow") | ItmsSendWindow, ItmsIntegrationTests, QcSchema, an early CI workflow | Already merged in another form: every file exists on `main` in a later version (`ItmsSendWindow.cs`, `ItmsIntegrationTests.cs`, `QcSchema.cs`, `.github/workflows/ci.yml`). Keep as historical backup |
| `origin/feat/offline-qr-sync` | 1 (58bfca8 "offline QR code generation and payload compression") | QrCodeEncoder, QrPayloadCompressor, QrCodeWindow, QrCodeTests | Already merged in another form (b13dad5, ce8f464 on `main`; all four files exist). Keep |
| PR #11 `feat/code-signing` (closed, not merged) | 0 on the remote branch; local branch has 096e34f, which is on `main` | Signing pipeline | Already merged in another form through PR #12 (0b1c199, 096e34f). Keep |
| PR #6 `design/v2.4.0-minimal-ui` (closed, not merged) | 0 (tip a1d2a5a is on `main`) | 2.4.2 desktop redesign | Already merged through PR #7. Keep |
| All other branches: `feat/v2.4.0`, `feat/v2.3.1`, `feat/laptop-tool-redesign`, `feat/inspection-hub-redesign`, `feat/hub-ui-noria-style`, `feat/hub-minimal-ui`, `feat/api-environments`, `feat/2.7.0-groups-dialogs-trends`, `feat/2.8.0-speed-connections-security`, `feat/2.9.0-integration-platform`, `feat/bbtech-design-foundation` (local only), `impl/platform-v2`, `fix/itms-integration-e2e`, `feat/itms-direct-submission` | 0 each | Fully contained in `main` | Stale but harmless. Keep |
| Extra worktree `/home/bb/projects/bbtech-laptop-tool-desktop` on `feat/laptop-tool-redesign` | 0; working tree clean | | Keep; no unsaved work |

No open pull requests. No GitHub issues. The agent worktree named in KNOWN_ISSUES K7 no longer exists.

---

## Counts

| Category | Items | Fixed or partly fixed in 2.10.0 |
|---|---|---|
| Fixed and verified (before 2.10.0) | 29 | 0 |
| Fixed but not verified | 19 | 0 |
| Known bugs | 12 | 5 |
| Incomplete functionality | 15 | 4 |
| Missing integrations | 10 | 0 |
| Security and distribution blockers | 16 | 0 |
| Performance | 9 | 3 |
| UI problems | 9 | 5 |
| Documentation mismatches | 21 | 5 |

What is left of a partly fixed item is in its row.
