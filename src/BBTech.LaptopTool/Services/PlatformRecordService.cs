using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.Core.Settings;
using BBTech.Core.Storage;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// The sealed inspection records on this USB (BBTech Data\platform) and their sync with the BBTech server.
    /// The existing encrypted journal is still written; this store is what the server, JSON export and QR use.
    /// </summary>
    public static class PlatformRecordService
    {
        private static UsbRecordStore _store;
        private static int _syncRunning;

        public static string Root => Path.Combine(AppPaths.DataDir, "platform");

        public static UsbRecordStore Store => _store ?? (_store = new UsbRecordStore(Root));

        /// <summary>True when the store is on the USB itself rather than the laptop's fallback folder.</summary>
        public static bool OnUsb => !AppPaths.UsingFallbackStorage;

        /// <summary>Hardware snapshots waiting for, or confirmed by, the Hub.</summary>
        public static HardwareSnapshotStore Snapshots => new HardwareSnapshotStore(Root);

        /// <summary>Puts a hardware snapshot in the USB's queue. Returns false (with the reason logged) when it could not be saved.</summary>
        public static bool SaveSnapshot(TechnicalInventory inventory, DetectionResult detection, string inspectionId = null, string scanRequestId = null)
        {
            try
            {
                var s = Snapshots.Save(HardwareSnapshot.Create(inventory, SnapshotLaptop.From(detection), inspectionId, scanRequestId));
                AppLog.Info("Hardware snapshot " + s.Snapshot.SnapshotId.ToString("D") + " saved (" + inventory.Stage + ").");
                return true;
            }
            catch (Exception ex) { AppLog.Error("The hardware snapshot could not be saved on the USB", ex); return false; }
        }

        public static UsbRegistrationInfo Registration => Store.ReadRegistration();

        public static PlatformSyncClient CreateClient()
        {
            var s = SettingsService.Store;
            if (PlatformSyncClient.DefaultComputer == null) PlatformSyncClient.DefaultComputer = MachineIdentity.Computer;
            return new PlatformSyncClient(s.EffectiveBbtechApiUrl, s.EffectiveBbtechApiKey, HubHttp) { UsbIdentity = MachineIdentity.Usb, KnownWifiSha256 = s.Settings.HubWifiSha256 };
        }

        /// <summary>
        /// One connection pool to the Hub for the whole run. Every request used to open its own connection (name lookup,
        /// TCP and TLS handshake each time); now the connection stays open and is used again.
        /// </summary>
        private static readonly System.Net.Http.HttpClient HubHttp = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        /// <summary>True when this USB has a credential from the Hub. Reads no hardware.</summary>
        private static bool HasCredential()
        {
            var s = SettingsService.Store;
            return new PlatformSyncClient(s.EffectiveBbtechApiUrl, s.EffectiveBbtechApiKey, HubHttp).IsConfigured && Registration != null;
        }

        /// <summary>Who may record a Departmental QC PASS (the Hub's list; the QC department's employees until a 2.4.0 Hub has answered).</summary>
        /// <summary>
        /// New inspections and saved Software inspections waiting for the Hub, oldest first. One that the Hub confirmed is
        /// removed; the rest wait for the next sync. A Hub older than 2.4.2 does not know them: they wait quietly.
        /// </summary>
        private static async Task SendWorkEventsAsync(PlatformSyncClient client, CancellationToken ct)
        {
            try
            {
                var box = new WorkEventOutbox(Root);
                foreach (var e in box.All())
                {
                    bool old = false;
                    if (await client.SendWorkEventAsync(e, u => old = u, ct).ConfigureAwait(false)) { box.Remove(e.EventId); continue; }
                    if (old) AppLog.Info("The Inspection Hub is older than 2.4.2: " + box.Count + " note(s) about inspections wait on the USB.");
                    // A handover or issue report changes no department state, so it never holds the others back: a Hub older
                    // than 2.11 refuses it, and it waits on the USB until the Hub is updated.
                    if (WorkEvent.AddedIn211(e.Type)) continue;
                    break;   // keep the order: nothing later is sent before this one
                }
            }
            catch (Exception ex) { AppLog.Warn("Notes about inspections were not sent to the Hub this time: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>Raised when the Hub's answer about the laptop on the bench changed what is shown (for example a Final QC entered in the Hub).</summary>
        public static event Action HubLaptopStatusChanged;

        /// <summary>Asks the Hub about the laptop being worked on and remembers the answer. Quiet when offline or when the Hub does not know the laptop.</summary>
        private static async Task FetchHubLaptopStatusAsync(PlatformSyncClient client, CancellationToken ct)
        {
            try
            {
                var detection = DetectionSession.Current;
                if (detection == null) return;
                var identity = InspectionSealer.LaptopFrom(detection).Identity;
                if (!identity.IsVerified) return;
                var st = await client.GetLaptopWorkStatusAsync(identity.Key, ct).ConfigureAwait(false);
                if (st == null) return;
                var before = HubLaptopStatus.Load(Root, identity.Key);
                st.Save(Root);
                if (before == null || before.FinalQcAt != st.FinalQcAt || before.FinalQcOutcome != st.FinalQcOutcome || before.Overall != st.Overall) HubLaptopStatusChanged?.Invoke();
            }
            catch (Exception ex) { AppLog.Warn("The laptop's status was not read from the Hub this time: " + ex.GetType().Name + ": " + ex.Message); }
        }

        public static BBTech.Core.Records.QcApprovers QcApprovers => BBTech.Core.Records.QcApprovers.Load(Root);

        /// <summary>The departments and employees from the Hub (the built-in departments until the first sync).</summary>
        public static StaffDirectory Staff => Store.ReadDirectory() ?? StaffDirectory.BuiltIn();

        /// <summary>Raised after a sync applied a new department/employee list from the Hub.</summary>
        public static event Action DirectoryChanged;

        /// <summary>
        /// True when the open departmental session's department is no longer in the Hub's list (an administrator
        /// disabled or removed it). Work must not be sealed under it; the employee goes back to the start screen.
        /// </summary>
        public static bool SessionDepartmentWithdrawn
        {
            get
            {
                var s = SettingsService.Store;
                if (!s.InDepartmentSession || s.InGeneralTesting || string.IsNullOrEmpty(s.SessionDepartmentCode)) return false;
                var dir = Store.ReadDirectory();
                return dir != null && dir.Department(s.SessionDepartmentCode) == null;
            }
        }

        /// <summary>True when the Hub's directory has been received at least once.</summary>
        public static bool HasHubDirectory => Store.ReadDirectory() != null;

        /// <summary>The latest status for the header indicators; raised after every sync pass.</summary>
        public static PlatformStatus Status { get; private set; } = new PlatformStatus();
        public static event Action<PlatformStatus> StatusChanged;

        /// <summary>The activation decision from the last check (null before the first).</summary>
        public static ActivationDecision Activation { get; private set; }

        public static bool IsEnrolled => HasCredential();

        /// <summary>
        /// May this USB be used on this computer?
        ///
        /// A USB is activated once. When it was confirmed before and the administrator's offline rule still allows it
        /// (same stick, same computer where computers are bound, inside the offline allowance), the program opens at
        /// once from that saved activation and asks the Hub in the background; the Hub's answer then replaces the saved
        /// one, and a USB that was suspended, revoked or lost is stopped as soon as the answer arrives. The decision is
        /// marked as not yet confirmed until then.
        ///
        /// Without a usable saved activation the Hub is asked now with one request (not a whole sync pass). Records,
        /// configuration and updates follow in the background.
        /// </summary>
        /// <param name="useSaved">False for "Check again" on the activation screen: always ask the Hub.</param>
        public static async Task<ActivationDecision> CheckActivationAsync(bool useSaved = true)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!IsEnrolled)
            {
                Activation = new ActivationDecision { State = ActivationState.NotEnrolled, ComputerReference = MachineIdentity.Computer.Reference,
                    Message = "This USB has not been activated. An administrator activates it with a one-time code from the bbtech Inspection Hub." };
                Publish(null);
                return Activation;
            }
            if (useSaved)
            {
                ActivationDecision saved = null;
                try { saved = SavedDecision(); }
                catch (Exception ex) { AppLog.Warn("The saved activation could not be read: " + ex.Message); }
                if (saved != null && saved.MayWork)
                {
                    Activation = saved;
                    Publish(null);
                    AppLog.Info("[Start] Opened from this USB's saved activation after " + sw.ElapsedMilliseconds + " ms; the Hub is asked in the background.");
                    TriggerSyncInBackground(sw);
                    return saved;
                }
            }
            try
            {
                // One request, and no long wait when there is no connection: the offline rule decides then.
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
                {
                    var r = await CreateClient().CheckAsync(Store, AppPaths.Version, limit.Token).ConfigureAwait(false);
                    ApplyActivation(r);
                    Publish(r);
                }
            }
            catch (Exception ex) { AppLog.Warn("Activation check failed: " + ex.Message); }
            if (Activation == null || Activation.State == ActivationState.NotEnrolled || Activation.Unconfirmed) Activation = OfflineDecision();
            AppLog.Info("[Start] Activation answered after " + sw.ElapsedMilliseconds + " ms: " + Activation.State + ".");
            if (Activation.MayWork) TriggerSyncInBackground();
            return Activation;
        }

        private static ActivationDecision OfflineDecision() =>
            ActivationPolicy.Offline(SettingsService.Store.Authorization, MachineIdentity.Computer.Id, MachineIdentity.VolumeSerial, DateTime.UtcNow, AppPaths.Version);

        /// <summary>The saved activation under the offline rule. The computer is read only when the administrator binds USBs to computers.</summary>
        private static ActivationDecision SavedDecision()
        {
            var a = SettingsService.Store.Authorization;
            string computer = a != null && a.BindComputer ? MachineIdentity.Computer.Id : a?.ComputerId;
            return ActivationPolicy.FromSaved(a, computer, MachineIdentity.VolumeSerial, DateTime.UtcNow, AppPaths.Version);
        }

        private static void ApplyActivation(SyncPassResult r)
        {
            var store = SettingsService.Store;
            var computer = MachineIdentity.Computer;
            string minimum = r.Heartbeat?.MinimumVersion ?? store.Authorization.MinimumVersion;
            var online = ActivationPolicy.Online(r, computer, AppPaths.Version, minimum);
            if (online == null) { Activation = OfflineDecision(); return; }
            if (online.State == ActivationState.Activated || online.State == ActivationState.UpdateRequired)
                store.RecordAuthorization(computer.Id, MachineIdentity.VolumeSerial, DateTime.UtcNow, r.Heartbeat.OfflineDays, r.Heartbeat.MinimumVersion,
                                          bindComputer: r.Heartbeat.ComputerApprovalRequired);
            else if (online.State != ActivationState.ComputerPending)
                store.ClearAuthorization();
            if (Activation?.State != online.State) AppLog.Info("Activation: " + online.State + (string.IsNullOrEmpty(online.Message) ? "" : " - " + online.Message));
            Activation = online;
        }

        /// <summary>The name the Hub gives this USB now; offline, the last one it gave; before that, the name from enrollment.</summary>
        private static string UsbName(SyncPassResult r)
        {
            string fromHub = r?.Heartbeat?.Label;
            if (fromHub != null && r.Heartbeat.RegistrationId == Registration?.RegistrationId.ToString())
            {
                try { if (SettingsService.Store.RememberHubUsbLabel(fromHub)) AppLog.Info("USB name from the Hub: " + (fromHub.Length == 0 ? "(none)" : fromHub)); }
                catch (Exception ex) { AppLog.Warn("The USB name could not be saved: " + ex.Message); }
                return fromHub;
            }
            return SettingsService.Store.Settings.HubUsbLabel ?? Registration?.Label ?? "";
        }

        private static void Publish(SyncPassResult r)
        {
            try
            {
                var all = Store.All(out _);
                var st = new PlatformStatus
                {
                    Activated = Activation?.MayWork == true,
                    Offline = Activation?.State == ActivationState.OfflineAllowed && !Activation.Unconfirmed,
                    Confirming = Activation?.Unconfirmed == true,
                    UsbRecognized = Registration != null && OnUsb,
                    RegistrationId = Registration?.RegistrationId.ToString() ?? "",
                    UsbLabel = UsbName(r),
                    Internet = r?.Reachable == true || System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable(),
                    HubConnected = r?.Heartbeat != null,
                    ConfigUpToDate = r?.Heartbeat != null && (string.IsNullOrEmpty(r.Heartbeat.ConfigSha256) || r.Heartbeat.ConfigSha256 == Store.ReadConfig()?.Sha256)
                                     && (string.IsNullOrEmpty(r.Heartbeat.DirectorySha256) || r.Heartbeat.DirectorySha256 == Store.ReadDirectory()?.Sha256),
                    BackupPending = all.Count(x => x.Status.Backup != BackupState.Verified),
                    BackedUp = all.Count(x => x.Status.Backup == BackupState.Verified),
                    UsbProblem = Activation != null && (Activation.State == ActivationState.UsbBlocked || Activation.State == ActivationState.UsbHeld),
                    LastSyncUtc = r?.Heartbeat != null ? DateTime.UtcNow : Status.LastSyncUtc,
                    UpdateAvailable = r?.UpdateChecked == true ? r.UpdateOffered != null : Status.UpdateAvailable,
                    UpdateVersion = r?.UpdateChecked == true ? r.UpdateOffered?.Version ?? "" : Status.UpdateVersion,
                    Message = Activation?.Message ?? "",
                    Uploading = false,
                };
                Status = st;
                StatusChanged?.Invoke(st);
            }
            catch (Exception ex) { AppLog.Warn("Status could not be read: " + ex.Message); }
        }

        /// <summary>Marks the start of an upload pass for the indicators.</summary>
        private static void PublishUploading()
        {
            var st = Status.Copy();
            st.Uploading = true;
            Status = st;
            try { StatusChanged?.Invoke(st); } catch { }
        }

        /// <summary>The newer version the Hub offered at the last check (null when none). Installing it stays a separate, verified step.</summary>
        public static BBTech.Core.Records.ReleaseInfo UpdateOffer { get; private set; }

        /// <summary>Remembers that the Hub offers a newer version (from the Updates check).</summary>
        public static void SetUpdateAvailable(bool available)
        {
            var st = Status.Copy();
            st.UpdateAvailable = available;
            Status = st;
            try { StatusChanged?.Invoke(st); } catch { }
        }

        /// <summary>
        /// Puts this USB's own server credential onto the stick using a one-time code from an administrator: the key
        /// goes into the encrypted settings, the registration into usb.json (no secret). Returns a message for the user.
        /// </summary>
        public static async Task<string> EnrollAsync(string serverUrl, string code)
        {
            if (PlatformSyncClient.DefaultComputer == null) PlatformSyncClient.DefaultComputer = MachineIdentity.Computer;
            var result = await PlatformSyncClient.EnrollAsync(serverUrl, code, AppPaths.Version);
            SettingsService.Store.SetBbtechApiConfig(serverUrl, result.ApiKey);
            Store.WriteRegistration(new UsbRegistrationInfo
            {
                RegistrationId = result.RegistrationId, Generation = result.Generation, Label = result.Label ?? "",
                RegisteredAt = RecordTime.Utc(DateTime.UtcNow),
            });
            AppLog.Info("USB enrolled as " + result.RegistrationId + " generation " + result.Generation + ".");
            // The enrolling computer is activated by the administrator's code (there is no USB PIN since 2.0).
            SettingsService.Store.RecordAuthorization(MachineIdentity.Computer.Id, MachineIdentity.VolumeSerial, DateTime.UtcNow, 7, "");
            TriggerSyncInBackground();
            return "This USB is now " + result.RegistrationId + (string.IsNullOrEmpty(result.Label) ? "" : " (" + result.Label + ")") +
                   ". Any earlier key for it no longer works. Saved inspections will be backed up at the next sync.";
        }

        public static SealerOperator OperatorFrom(OperatorRecord op) => op == null ? null : new SealerOperator
        {
            EmployeeId = op.OperatorId ?? "", Name = op.Name, ListedDepartments = op.Departments, IsAdmin = op.IsAdmin,
        };

        /// <summary>
        /// Seals a completed inspection and saves it on the USB, then starts a background sync.
        /// Returns the stored record, or null with the reason logged; the journal copy is kept either way.
        /// </summary>
        public static StoredInspection SealAndSave(InspectionRecord inspection, System.Collections.Generic.IEnumerable<TestResultRecord> results,
            DetectionResult detection, TechnicalInventory inventory, OperatorRecord op, string mode, string department, string mismatchReason = null,
            FinishAttribution finish = null, TestDefinitionSet definitions = null)
        {
            try
            {
                var reg = Registration;
                // Platform 1.8: the department is the one chosen at start; the person is chosen at Finish Inspection.
                if (finish == null && SettingsService.Store.InDepartmentSession)
                    throw new InvalidOperationException("Who performed this inspection was not chosen.");
                var doc = InspectionSealer.Build(inspection, results, detection, inventory,
                    finish != null ? finish.ToOperator() : InspectionSealer.Attribution(OperatorFrom(op), department, mismatchReason),
                    reg?.Source, definitions ?? MasterDataService.TestDefinitions, mode, AppPaths.Version,
                    (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes);
                var stored = Store.Save(SealedInspection.Seal(doc), finish?.Employee.Name ?? op?.Name);
                if (finish != null)
                    AppLog.Info("Attributed to " + finish.Employee.EmployeeId + " in " + finish.InspectionDepartment.Code + (finish.DepartmentMismatch ? " (cross-department, acknowledged)" : ""));
                AppLog.Info("Inspection sealed and saved on " + (OnUsb ? "the USB" : "the fallback folder (USB not writable)") +
                            (reg == null ? " (USB not registered yet)" : " (" + reg.RegistrationId + ")"));
                TriggerSyncInBackground();
                return stored;
            }
            catch (Exception ex)
            {
                AppLog.Error("Inspection could not be sealed on the USB; the journal copy is kept", ex);
                return null;
            }
        }

        /// <summary>
        /// The newest sealed inspection on this USB for the laptop described by <paramref name="detection"/>,
        /// matched by verified identity only. Null when the laptop's identity is unverified or nothing is saved.
        /// </summary>
        public static StoredInspection LatestFor(DetectionResult detection)
        {
            try
            {
                var identity = InspectionSealer.LaptopFrom(detection).Identity;
                if (identity == null || !identity.IsVerified) return null;
                StoredInspection best = null; string bestAt = null;
                foreach (var s in Store.All(out _))
                {
                    var doc = s.Record.Document;
                    if (!identity.Equals(doc.Laptop.Identity)) continue;
                    if (best == null || string.CompareOrdinal(doc.CompletedAt, bestAt) > 0 || (doc.CompletedAt == bestAt && s.Record.Revision > best.Record.Revision))
                    { best = s; bestAt = doc.CompletedAt; }
                }
                return best;
            }
            catch (Exception ex) { AppLog.Warn("Saved inspections could not be read: " + ex.Message); return null; }
        }

        /// <summary>Records that a QR code was shown or a JSON file was exported for an inspection.</summary>
        public static void RecordEvent(InspectionId id, string type, string actor, string reference = null)
        {
            try
            {
                var s = Store.Latest(id);
                if (s == null) return;
                if (type == DeliveryEventType.QrGenerated) s.Ledger.RecordQrGenerated(DateTime.UtcNow, actor);
                else if (type == DeliveryEventType.JsonExported) s.Ledger.RecordJsonExported(DateTime.UtcNow, actor, reference);
                else return;
                Store.SaveLedger(s);
            }
            catch (Exception ex) { AppLog.Warn("Could not record " + type + ": " + ex.Message); }
        }

        public static async Task<SyncPassResult> SyncNowAsync(CancellationToken ct = default(CancellationToken))
        {
            if (Interlocked.Exchange(ref _syncRunning, 1) == 1) return new SyncPassResult { Reachable = true };
            try
            {
                var client = CreateClient();
                if (RemoteScanService.CanClaim) client.Laptop = MachineIdentity.Laptop;
                PublishUploading();
                // The Hub's answer about this USB is acted on as soon as it arrives, before records are uploaded.
                bool early = false;
                var result = await client.SyncAsync(Store, AppPaths.Version, runCleanup: OnUsb, ct: ct, checkUpdates: true, afterHeartbeat: r =>
                {
                    ApplyActivation(r);
                    ItmsService.ApplyPermission(r);
                    Publish(r);
                    PublishUploading();
                    early = true;
                }).ConfigureAwait(false);
                if (result.UpdateChecked) { UpdateOffer = result.UpdateOffered; if (result.UpdateOffered != null) AppLog.Info("The Hub offers version " + result.UpdateOffered.Version + " (install from USB & Sync → Updates; never during an inspection)."); }
                if (!early) ApplyActivation(result);
                // Test definitions are fetched, verified and stored by the sync pass itself (UsbRecordStore).
                if (result.TestDefinitionsApplied != null) AppLog.Info("Test configuration updated to version " + result.TestDefinitionsApplied.Version + ".");
                if (result.WifiReceived != null)
                {
                    try
                    {
                        int n = SettingsService.Store.ApplyHubWifi(result.WifiReceived);
                        AppLog.Info("BBTECH Wi-Fi list updated from the Hub: " + n + " network(s).");
                        try { await client.ReportUsbEventAsync("WIFI_APPLIED", n + " network(s)", ct).ConfigureAwait(false); } catch { }
                    }
                    catch (Exception ex) { AppLog.Warn("The Wi-Fi list from the Hub could not be stored: " + ex.Message); }
                }
                if (result.DirectoryApplied != null)
                {
                    AppLog.Info("Departments and employees updated from the Hub: " + result.DirectoryApplied.Departments.Count + " departments, " + result.DirectoryApplied.Employees.Count + " employees.");
                    try { DirectoryChanged?.Invoke(); } catch (Exception ex) { AppLog.Warn("Directory change not shown: " + ex.Message); }
                }
                if (result.SnapshotsUploaded > 0 || result.SnapshotMessage != null)
                    AppLog.Info("Hardware snapshots: " + result.SnapshotsUploaded + " sent, " + result.SnapshotsPending + " waiting" + (result.SnapshotMessage == null ? "" : " (" + result.SnapshotMessage + ")"));
                if (result.Heartbeat?.QcApprovers != null)
                {
                    try { BBTech.Core.Records.QcApprovers.FromHubList(result.Heartbeat.QcApprovers).Save(Root); }
                    catch (Exception ex) { AppLog.Warn("The list of QC approvers from the Hub could not be stored: " + ex.Message); }
                }
                await ItmsService.ApplySyncAsync(client, result, ct).ConfigureAwait(false);
                await SendWorkEventsAsync(client, ct).ConfigureAwait(false);
                await FetchHubLaptopStatusAsync(client, ct).ConfigureAwait(false);
                // 2.15: after everything else, so it can never hold back an inspection, a note or the laptop's status.
                if (result.Reachable && !result.UsbBlocked && result.Heartbeat != null) await TestEventService.UploadAsync(client, result, ct).ConfigureAwait(false);
                Publish(result);
                if (result.ScanRequested != null) RemoteScanService.Accept(result.ScanRequested);
                return result;
            }
            finally { Interlocked.Exchange(ref _syncRunning, 0); }
        }

        /// <summary>A sync pass that first waits (up to a minute) for a pass already running, so something just saved is included.</summary>
        public static async Task SyncWhenFreeAsync()
        {
            for (int i = 0; i < 30 && Volatile.Read(ref _syncRunning) == 1; i++) await Task.Delay(2000).ConfigureAwait(false);
            TriggerSyncInBackground();
        }

        public static void TriggerSyncInBackground(System.Diagnostics.Stopwatch sinceStart = null)
        {
            Task.Run(async () =>
            {
                try
                {
                    var client = CreateClient();
                    if (!client.IsConfigured) return;
                    var r = await SyncNowAsync().ConfigureAwait(false);
                    if (sinceStart != null) AppLog.Info("[Start] First sync pass finished " + sinceStart.ElapsedMilliseconds + " ms after the start: " + (Activation?.State.ToString() ?? "no answer") + ".");
                    if (r.Uploaded > 0 || r.Errors.Count > 0)
                        AppLog.Info("Server backup: " + r.Uploaded + " uploaded, " + r.Failed + " failed, " + r.Deferred + " waiting to retry" + (r.Errors.Count > 0 ? " (" + string.Join("; ", r.Errors) + ")" : ""));
                }
                catch (Exception ex) { AppLog.Warn("Server backup pass failed; records stay on the USB: " + ex.Message); }
            });
        }
    }
}
