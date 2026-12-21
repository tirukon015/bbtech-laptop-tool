using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BBTech.Core.Audit;
using BBTech.Core.Identity;
using BBTech.Core.Models;
using BBTech.Core.Settings;
using BBTech.Core.Storage;
using BBTech.Core.Sync;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    public enum InspectionReadiness
    {
        /// <summary>Device resolved; results will be saved to the laptop's history.</summary>
        Ready,
        /// <summary>An unfinished inspection exists: ask Resume / Start new.</summary>
        NeedsResumeDecision,
        /// <summary>Identifiers conflict with stored records: ask before creating a separate record.</summary>
        NeedsConflictDecision,
        /// <summary>No serial/UUID/board serial: testing works but cannot be saved to history.</summary>
        NoIdentifiers,
        /// <summary>The protected store could not be opened.</summary>
        StoreUnavailable,
    }

    /// <summary>
    /// QC workflow on top of the laptop's encrypted store: resolves the physical device, starts an
    /// inspection for the selected operator, persists every test result immediately, recovers
    /// unfinished inspections and completes inspections (which then become immutable history).
    /// </summary>
    public sealed class InspectionManager
    {
        public DetectionResult Detection { get; private set; }
        public DeviceIdentity Identity { get; private set; }
        public MatchResult Match { get; private set; }
        public DeviceRecord Device { get; private set; }
        public InspectionRecord Current { get; private set; }
        public InspectionRecord PendingOpen { get; private set; }
        public string StoreMessage { get; private set; } = "";

        private QcRepository Repo => QcStoreService.Current;
        public bool CanSave => Repo != null && Device != null;

        public async Task<InspectionReadiness> InitializeAsync()
        {
            Detection = await DetectionSession.GetOrDetectAsync();
            Identity = IdentityFactory.From(Detection);
            var open = await QcStoreService.OpenAsync(Identity);
            if (!open.Ok) { StoreMessage = open.Message; return InspectionReadiness.StoreUnavailable; }
            StoreMessage = open.Message;

            var readiness = await Task.Run(() => ResolveDevice());
            if (Device != null) await RestoreHistoryAsync();
            // 2.15: this laptop's earlier test records are queued for the Hub (in the background; nothing here depends on it).
            if (Device != null) TestEventService.Backfill(this, _restoredFromCarrier);
            return readiness;
        }

        private CarriedHistory _carried;
        private HashSet<string> _restoredFromCarrier;
        /// <summary>How many records were restored for this laptop at start (0 = nothing was missing).</summary>
        public int RestoredRecords { get; private set; }

        private InspectionReadiness ResolveDevice()
        {
            {
                Match = Repo.FindDevice(Identity);
                switch (Match.Status)
                {
                    case MatchStatus.NoIdentifiers:
                        return InspectionReadiness.NoIdentifiers;
                    case MatchStatus.Conflict:
                        return InspectionReadiness.NeedsConflictDecision;
                    case MatchStatus.NotFound:
                        // Unknown here: maybe new, maybe its local store was wiped by a Windows install.
                        // If the USB carries its history, keep the id it already had.
                        _carried = HistoryCarrier.Load(AppPaths.CarryDir, Identity);
                        Device = Repo.RegisterDevice(Identity, IdentityFactory.SpecsFrom(Detection), null, _carried?.DeviceId);
                        AppLog.Info(_carried != null ? "Device record re-created; its history will be restored from the USB" : "New device record created");
                        return InspectionReadiness.Ready;
                    default:
                        Device = Repo.UpdateDevice(Match.Device.DeviceId, Identity, IdentityFactory.SpecsFrom(Detection));
                        PendingOpen = Repo.GetOpenInspection(Device.DeviceId);
                        return PendingOpen != null ? InspectionReadiness.NeedsResumeDecision : InspectionReadiness.Ready;
                }
            }
        }

        /// <summary>
        /// Brings back history the laptop lost (a clean Windows install wipes its local store): first from the
        /// USB carry file, then from the BBTech server when reachable. Only missing records are added.
        /// </summary>
        private async Task RestoreHistoryAsync()
        {
            try
            {
                var carried = _carried ?? HistoryCarrier.Load(AppPaths.CarryDir, Identity);
                // 2.15: which rows come back from the USB's copy now (for the origin of the test records sent to the Hub).
                if (carried != null)
                {
                    var here = new HashSet<string>(Repo.GetDeviceRows(Device.DeviceId).Select(r => r.TestResultId));
                    _restoredFromCarrier = new HashSet<string>(carried.Records.Where(r => r != null && r.TestResultId != null && !here.Contains(r.TestResultId)).Select(r => r.TestResultId));
                }
                int n = carried == null ? 0 : Repo.ImportHistory(Device.DeviceId, carried.Records);

                var api = UsbSyncService.CreateClient();
                if (UsbSyncService.LegacyInUse && api.IsConfigured)
                {
                    var remote = await api.GetDeviceHistoryAsync(Device.DeviceId);
                    if (remote != null && remote.Count > 0) n += Repo.ImportHistory(Device.DeviceId, remote.Select(r => r.ToRecord()));
                }
                RestoredRecords = n;
                if (n > 0)
                {
                    AppLog.Info("History restored for this laptop: " + n + " record(s)");
                    new AuditStore(AppPaths.AuditLogPath).Log(SettingsService.Store.CurrentOperator, AuditActions.DeviceDetected,
                        "Device:" + Device.DeviceId, null, "HISTORY_RESTORED", n + " record(s) restored after the local store was missing");
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("History restore failed: " + ex.Message);
            }
        }

        /// <summary>Staff confirmed: create a separate, clearly flagged device record despite the conflict.</summary>
        public void CreateDeviceDespiteConflict()
        {
            Device = Repo.RegisterDevice(Identity, IdentityFactory.SpecsFrom(Detection), "Created despite identity conflict: " + Match.Reason);
            AppLog.Warn("QC: device record created despite identity conflict");
        }

        /// <summary>Continue the unfinished inspection; returns its saved results.</summary>
        public List<TestResultRecord> ResumePending()
        {
            Current = PendingOpen;
            PendingOpen = null;
            AppLog.Info("QC: unfinished inspection resumed");
            return Repo.GetResults(Current.InspectionId);
        }

        /// <summary>Do not resume: the unfinished inspection is kept in history as ABANDONED.</summary>
        public void AbandonPending()
        {
            if (PendingOpen != null) Repo.AbandonInspection(PendingOpen.InspectionId);
            PendingOpen = null;
            AppLog.Info("QC: unfinished inspection kept as abandoned");
        }

        /// <summary>"Start over": the current inspection is kept in history as ABANDONED; the next result starts a new one.</summary>
        public void AbandonCurrent()
        {
            if (Current == null) return;
            Repo.AbandonInspection(Current.InspectionId);
            Current = null;
            AppLog.Info("QC: inspection closed as abandoned (start over)");
        }

        /// <summary>Starts the inspection on the first recorded result (snapshot of the current operator).</summary>
        private void EnsureInspection(OperatorRecord op, TestPlan plan)
        {
            if (Current != null) return;
            if (op == null) throw new InvalidOperationException("Select who is testing first.");
            Current = Repo.StartInspection(Device.DeviceId,
                new OperatorSnapshot { OperatorId = op.OperatorId, Name = op.Name, Role = op.Role },
                AppPaths.Version, IdentityFactory.SpecsFrom(Detection), plan.ModeName, plan.SelectedNames);
            AppLog.Info("QC: inspection #" + Current.Number + " started (" + plan.ModeLabel + ", " + plan.Selected.Count + " tests)");
        }

        /// <summary>Persists one test's state immediately (crash/power-loss safe).</summary>
        public void Record(TestItem item, OperatorRecord op, TestPlan plan)
        {
            if (!CanSave) return;
            EnsureInspection(op, plan);
            Repo.SaveResult(Current.InspectionId, item.Kind.ToString(), item.Name, item.StateLabel, item.Required, item.Notes);
            AppLog.Info("QC: result saved (" + item.Name + ")"); // status deliberately not logged
        }

        /// <summary>Records a change of test mode / selected tests on the open inspection (no-op before it starts).</summary>
        public void UpdateSelection(TestPlan plan)
        {
            if (!CanSave || Current == null) return;
            Current = Repo.UpdateTestSelection(Current.InspectionId, plan.ModeName, plan.SelectedNames);
            AppLog.Info("QC: test selection updated (" + plan.ModeLabel + ", " + plan.Selected.Count + " tests)");
        }

        /// <summary>Saves that a test was removed from the inspection: it is no longer counted.</summary>
        public void RecordDeselected(TestItem item)
        {
            if (!CanSave || Current == null) return;
            if (Repo.GetResults(Current.InspectionId).Any(r => r.TestId == item.Kind.ToString()))
                Repo.SaveResult(Current.InspectionId, item.Kind.ToString(), item.Name, "NOT TESTED", false, "Removed from this inspection");
        }

        /// <summary>The sealed record of the inspection completed last (null when sealing failed).</summary>
        public BBTech.Core.Records.StoredInspection LastSealed { get; private set; }

        /// <summary>
        /// A finished inspection whose sealed record could not be written (USB removed or full). Kept with its
        /// attribution so it can be sealed again with the same inspection id; it is never lost silently.
        /// </summary>
        private readonly List<Func<BBTech.Core.Records.StoredInspection>> _pendingSeals = new List<Func<BBTech.Core.Records.StoredInspection>>();
        public bool HasPendingSeal => _pendingSeals.Count > 0;

        private BBTech.Core.Records.StoredInspection SealOrKeepPending(Func<BBTech.Core.Records.StoredInspection> seal)
        {
            var stored = seal();
            if (stored == null) { _pendingSeals.Add(seal); AppLog.Warn("Sealed record not written; it will be retried (same inspection id)."); }
            return stored;
        }

        /// <summary>Tries every pending seal again, oldest first. Returns true when nothing is pending any more.</summary>
        public bool RetryPendingSeal()
        {
            foreach (var seal in _pendingSeals.ToList())
            {
                try
                {
                    var again = seal();
                    if (again != null) { LastSealed = again; _pendingSeals.Remove(seal); }
                }
                catch (Exception ex) { AppLog.Warn("Pending seal retry failed: " + ex.Message); }
            }
            return _pendingSeals.Count == 0;
        }

        public bool HasResults => Current != null && Repo.GetResults(Current.InspectionId).Any(r => r.Status != "NOT TESTED");

        /// <summary>
        /// Completes the current inspection; returns it (immutable from now on). The selected tests are
        /// recorded exactly and the overall result is calculated from them only.
        /// </summary>
        public InspectionRecord Complete(IEnumerable<TestItem> items, TestPlan plan, BBTech.Core.Records.FinishAttribution performedBy = null)
        {
            if (Current == null) throw new InvalidOperationException("No inspection in progress.");
            var selected = items.Where(i => plan.IsSelected(i.Kind)).ToList();
            Repo.UpdateTestSelection(Current.InspectionId, plan.ModeName, plan.SelectedNames);
            foreach (var i in selected) Repo.SaveResult(Current.InspectionId, i.Kind.ToString(), i.Name, i.StateLabel, true, i.Notes);
            string overall = TestText.Label(OverallResultCalculator.Calculate(selected));
            var done = Repo.CompleteInspection(Current.InspectionId, overall);
            Current = null;
            AppLog.Info("QC: inspection #" + done.Number + " completed");
            // The sealed record on the USB: what the server, the JSON export and the QR code use.
            LastSealed = PlatformRecordService.SealAndSave(done, Repo.GetResults(done.InspectionId), Detection, LatestInventory(),
                SettingsService.Store.CurrentOperator, BBTech.Core.Records.InspectionMode.Hardware, BBTech.Core.Testing.Departments.Hardware, null, performedBy);
            return done;
        }

        public InspectionView View(InspectionRecord insp) =>
            new InspectionView { Inspection = insp, Results = Repo?.GetResults(insp.InspectionId) ?? new List<TestResultRecord>() };

        /// <summary>
        /// Plain-language reason why results cannot be saved for this laptop, or null when they can.
        /// Dashboards show it instead of letting tests run and silently not saving them.
        /// </summary>
        public string SaveBlockedReason(InspectionReadiness readiness)
        {
            switch (readiness)
            {
                case InspectionReadiness.Ready:
                case InspectionReadiness.NeedsResumeDecision:
                    return CanSave ? null : "This laptop's record could not be opened.";
                case InspectionReadiness.NoIdentifiers:
                    return "This laptop has no serial number, UUID or board serial, so its results cannot be stored safely. Ask an administrator.";
                case InspectionReadiness.NeedsConflictDecision:
                    return "This laptop's identifiers match more than one stored laptop. Ask an administrator before testing. (" + (Match?.Reason ?? "") + ")";
                case InspectionReadiness.StoreUnavailable:
                    return "The BBTech data store could not be opened, so results cannot be saved. " + StoreMessage;
                default:
                    return "Results cannot be saved for this laptop.";
            }
        }

        /// <summary>
        /// Records one test result for a department, as the signed-in operator. Enforced here (not only in
        /// the UI): no signed-in operator, no permission for the department, or no stored laptop record
        /// throws, so a result is never silently dropped or attributed to someone else.
        /// Each call creates a new timestamped record (history is never overwritten), writes an audit
        /// entry, queues the record for USB sync and starts a background sync pass.
        /// </summary>
        /// <param name="startedAt">2.15: when the test really began (its window opened); null when no beginning was measured.</param>
        public TestResultRecord RecordDepartmentTest(string testId, string testName, string status, string department, string notes = null, string details = null, DateTime? startedAt = null)
        {
            var op = SettingsService.Store.CurrentOperator;
            BBTech.Core.Security.ResultAuthorization.EnsureRecord(op, department, testId);
            if (!CanSave) throw new InvalidOperationException("Results cannot be saved for this laptop. " + StoreMessage);
            department = BBTech.Core.Security.ResultAuthorization.Normalize(department);

            // Lifecycle order (Hardware → Software → QC, handovers, QC gate): enforced here, not only in the UI.
            string blocked = LaptopLifecycle.CheckEvent(Lifecycle(), department, testId, status, MasterDataService.Requirements);
            if (blocked != null) throw new InvalidOperationException(blocked);

            // FAIL → fix → retest PASS: the repair is recorded as its own event so the history never looks
            // as if the laptop was always fine. (Notes of the passing retest describe what was fixed.)
            var previous = Repo.GetLatestTestResult(Device.DeviceId, testId, department);
            bool isRetest = previous != null && previous.Status != "NOT TESTED" && previous.Status != "TESTING";
            if (LifecycleEvents.IsPlainTest(testId) && status == "PASS" && previous != null && previous.Status == "FAIL")
                Save(op, LifecycleEvents.RepairPrefix + testId, testName, "PASS", department,
                     string.IsNullOrWhiteSpace(notes) ? "Fixed and retested" : notes, "Previous failure: " + previous.Comment, false);

            return Save(op, testId, testName, status, department, notes, details, isRetest, startedAt);
        }

        private TestResultRecord Save(OperatorRecord op, string testId, string testName, string status, string department, string notes, string details, bool isRetest, DateTime? startedAt = null)
        {
            // 2.14 "Add Tester": a result names the employee who is testing now. Earlier records are never touched.
            var tester = TesterSession.Current;
            if (tester != null)
                details = InspectionSessions.StampTester(details, testId, tester.Name, tester.Ref ?? tester.EmployeeId,
                    SettingsService.Store.InGeneralTesting ? BBTech.Core.Records.WorkCategory.GeneralName : SettingsService.Store.SessionDepartmentName ?? department);
            // General Testing keeps its own results: marked here, so they never count for a department.
            if (SettingsService.Store.InGeneralTesting && testId != InspectionSessions.NewInspection) details = InspectionSessions.AsGeneral(details);
            var rec = Repo.RecordTest(Device.DeviceId, testId, testName, status, op.Name, department, notes, details, Current?.InspectionId, op.OperatorId, startedAt);
            AppLog.Info(string.Format("{0} saved: {1} -> {2} by {3}", department, testName, status, op.Name));
            TestEventService.Live(this, rec.TestResultId);   // 2.15: this attempt goes to the Hub too (queued; never blocks the save)
            try { HistoryCarrier.Save(AppPaths.CarryDir, Identity, Device.DeviceId, History()); }
            catch (Exception ex) { AppLog.Warn("USB history copy not updated: " + ex.Message); }

            try
            {
                var item = SyncQueueItem.FromTestResult(
                    Device.DeviceId, op.OperatorId, op.Name, department, testId, testName, status, notes, AppPaths.Version, rec.TestResultId);
                item.Timestamp = (rec.CompletedAt ?? rec.StartedAt)?.ToUniversalTime() ?? item.Timestamp; // same moment as the journal record, in UTC
                item.DeviceSerial = Device.SerialNumber;
                item.DeviceManufacturer = Device.Manufacturer;
                item.DeviceModel = (Device.Model + " " + Device.ModelNumber).Trim();
                item.Details = details;
                item.Checksum = item.ComputeChecksum();   // after Details: the evidence is covered by the tag
                if (UsbSyncService.LegacyInUse) new UsbSyncQueue(AppPaths.SyncQueuePath).Enqueue(item);

                new AuditStore(AppPaths.AuditLogPath).Log(op, AuditActions.ForRecord(department, testId, status, isRetest),
                    "Device:" + Device.DeviceId + " " + testName, null, status, (department + (string.IsNullOrEmpty(notes) ? "" : " | " + notes)));
            }
            catch (Exception ex)
            {
                // The result itself is stored in the encrypted journal; the queue/audit failure is logged.
                AppLog.Warn("Saved, but queueing for sync / audit failed: " + ex.Message);
            }

            UsbSyncService.TriggerInBackground(op);
            return rec;
        }

        // ------------------------------------------------------------------ technical evidence

        /// <summary>The latest stored technical snapshot of this laptop (null when none yet).</summary>
        public BBTech.Core.Models.TechnicalInventory LatestInventory() => BBTech.Core.Integration.ItmsTraceability.LatestInventory(History());

        /// <summary>
        /// Captures the laptop's technical record (identity, inventory, measured health, Windows/Office state)
        /// and stores it as a history record when it is the first one, when a part changed since the last one,
        /// or when the last one is older than 12 hours. A changed part also gets its own DEVICE_HARDWARE_CHANGED
        /// event ("Storage replaced: old → new"); the old snapshot stays in history. Runs in the background.
        /// </summary>
        private static readonly System.Threading.SemaphoreSlim SnapshotGate = new System.Threading.SemaphoreSlim(1, 1);

        /// <summary>
        /// Captures the laptop's technical record (identity, inventory, measured health, Windows/Office state).
        /// Stored when <paramref name="force"/> (a lifecycle moment: handover, QC decision, final check), when it is the
        /// first one, when a part changed, or when the last one is older than 12 hours. A changed part gets its own
        /// DEVICE_HARDWARE_CHANGED event with component / old / new / reason; the old snapshot stays in history.
        /// </summary>
        public async Task<BBTech.Core.Models.TechnicalInventory> CaptureSnapshotAsync(bool force = false, string stage = "PERIODIC")
        {
            var op = SettingsService.Store.CurrentOperator;
            if (!CanSave || op == null || Detection == null) return LatestInventory();
            string dept = BBTech.Core.Security.ResultAuthorization.Normalize(SettingsService.Store.CurrentDepartment);
            if (dept == null || BBTech.Core.Security.ResultAuthorization.CheckRecord(op, dept, LifecycleEvents.DeviceSnapshot) != null) return LatestInventory();
            await SnapshotGate.WaitAsync();
            try
            {
                var device = Device; var detection = Detection;
                var now = await Task.Run(() => BBTech.LaptopTool.Detect.InventoryCollector.Collect(detection, device));
                now.Stage = stage;
                var history = History();
                var lastRecord = history.LastOrDefault(r => r.TestId == LifecycleEvents.DeviceSnapshot);
                var last = lastRecord == null ? null : BBTech.Core.Models.TechnicalInventory.FromJson(lastRecord.Details);
                string signature = now.HardwareSignature();
                bool changed = last != null && BBTech.Core.Models.TechnicalInventory.StructuredChanges(last, now).Count > 0;
                bool stale = lastRecord == null || last == null || (DateTime.Now - (lastRecord.CompletedAt ?? DateTime.MinValue)).TotalHours >= 12;
                var gaps = BBTech.Core.Models.TechnicalInventory.ComparisonGaps(last, now);
                if (gaps.Count > 0) AppLog.Info("Parts that could not be compared (not a hardware change): " + string.Join("; ", gaps));
                if (!force && !changed && !stale) return last;

                if (changed)
                {
                    var changes = BBTech.Core.Models.TechnicalInventory.StructuredChanges(last, now);
                    // Why: the repair note(s) recorded since the previous snapshot, else "detected automatically".
                    var since = lastRecord.CompletedAt ?? DateTime.MinValue;
                    string reason = string.Join("; ", history.Where(r => LifecycleEvents.IsRepair(r.TestId) && (r.CompletedAt ?? DateTime.MinValue) >= since)
                                                             .Select(r => r.Comment).Where(c => !string.IsNullOrWhiteSpace(c)));
                    foreach (var c in changes) c.Reason = string.IsNullOrEmpty(reason) ? "detected automatically between snapshots" : reason;
                    string text = string.Join("; ", changes.Select(c => c.Describe()));
                    Save(op, LifecycleEvents.HardwareChanged, "Hardware changed", "PASS", dept, text,
                         System.Text.Encoding.UTF8.GetString(Json.ToBytes(changes)), false);
                    AppLog.Info("Hardware change detected: " + text);
                }
                Save(op, LifecycleEvents.DeviceSnapshot, "Technical snapshot (" + stage + ")", "PASS", dept, signature, now.Compact().ToJson(), false);
                // The full snapshot goes to the USB's own queue and from there to the Hub; a problem there never affects the record above.
                PlatformRecordService.SaveSnapshot(now, detection, Current?.InspectionId);
                return now;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Technical snapshot failed: " + ex.Message);
                return LatestInventory();
            }
            finally
            {
                SnapshotGate.Release();
            }
        }

        /// <summary>Evidence of what the hardware was at a lifecycle moment; runs in the background.</summary>
        private void SnapshotInBackground(string stage)
        {
            Task.Run(async () =>
            {
                try { await CaptureSnapshotAsync(true, stage); }
                catch (Exception ex) { AppLog.Warn("Stage snapshot failed: " + ex.Message); }
            });
        }

        // ------------------------------------------------------------------ lifecycle

        /// <summary>Every event recorded for this laptop, oldest first.</summary>
        public List<TestResultRecord> History() =>
            PreviewHistory != null ? PreviewHistory() :
            Repo == null || Device == null ? new List<TestResultRecord>() : Repo.GetDeviceHistory(Device.DeviceId);

        /// <summary>
        /// Screen check only (tests/BBTech.LaptopTool.RenderCheck): made-up records drawn in place of this laptop's own, so
        /// the screens can be looked at with every state and colour. Nothing in the program sets it, and nothing is saved
        /// from it: saving always goes to the laptop's real records.
        /// </summary>
        public static Func<List<TestResultRecord>> PreviewHistory { get; set; }

        /// <summary>Where this laptop is in the BBTech lifecycle (recomputed from its full history).</summary>
        public LifecycleState Lifecycle() => LaptopLifecycle.Evaluate(WorkHistory(), MasterDataService.Requirements);

        // ------------------------------------------------------------------ inspections of this laptop

        /// <summary>Every inspection of this laptop, oldest first; the last one is the latest.</summary>
        public List<InspectionSession> Inspections()
        {
            // Hardware is complete with its own default checklist (the tests its sealed record is made of), not with the
            // longer list of hardware checks QC wants to see before PASS.
            var all = InspectionSessions.Split(History(), MasterDataService.Requirements, LegacyGeneral(), TestCatalog.RequiredTests.Select(t => t.ToString()).ToList());
            // A Final QC entered in the Hub counts for E-Commerce here too, so the tool and the Hub show the same.
            try
            {
                var hub = BBTech.Core.Records.HubLaptopStatus.Load(PlatformRecordService.Root, BBTech.Core.Records.InspectionSealer.LaptopFrom(Detection).Identity.Key);
                if (hub != null && all.Count > 0) InspectionSessions.ApplyHubFinalQc(all.FirstOrDefault(x => x.IsLatest), hub.FinalQcOutcome, hub.FinalQcAtLocal, hub.FinalQcBy);
            }
            catch (Exception ex) { AppLog.Warn("The Hub's last answer about this laptop could not be read: " + ex.Message); }
            return all;
        }

        private HashSet<string> _generalInspectionIds;

        /// <summary>
        /// Records made in General Testing by 2.4.0 or older (no mark on them): recognised from the sealed General Testing
        /// inspections on the USB, whose ids are remembered, so they never count for a department.
        /// </summary>
        private HashSet<string> LegacyGeneral()
        {
            if (_generalInspectionIds == null)
            {
                try
                {
                    var general = PlatformRecordService.Store.All(out _)
                        .Where(x => { try { return x.Record.Document.Operator?.WorkCategory == BBTech.Core.Records.WorkCategory.General; } catch (Exception) { return false; } })
                        .Select(x => x.InspectionId.ToString());
                    _generalInspectionIds = BBTech.Core.Records.GeneralInspectionIndex.Remember(PlatformRecordService.Root, general);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Older General Testing inspections could not be listed: " + ex.Message);
                    _generalInspectionIds = BBTech.Core.Records.GeneralInspectionIndex.Load(PlatformRecordService.Root);
                }
            }
            return _generalInspectionIds.Count == 0 ? null : InspectionSessions.LegacyGeneral(History(), _generalInspectionIds);
        }

        /// <summary>Queues a note for the Hub (new inspection, Software saved). It is sent at the next sync and kept until confirmed.</summary>
        private void TellHub(string type, TestResultRecord record, InspectionSession session, BBTech.Core.Records.FinishAttribution by, string result, string note,
            (string From, string To, string Direction, string ToPerson, string Section)? extra = null)
        {
            try
            {
                var laptop = BBTech.Core.Records.InspectionSealer.LaptopFrom(Detection);
                if (!laptop.Identity.IsVerified) { AppLog.Info("Not reported to the Hub (" + type + "): this laptop has no verified identity."); return; }
                new BBTech.Core.Records.WorkEventOutbox(PlatformRecordService.Root).Enqueue(new BBTech.Core.Records.WorkEvent
                {
                    EventId = Guid.TryParse(record.TestResultId, out Guid g) ? g.ToString("D") : Guid.NewGuid().ToString("D"), Type = type,
                    IdentityKey = laptop.Identity.Key, IdentityMethod = laptop.Identity.Method, Manufacturer = laptop.Manufacturer ?? "", Model = laptop.Model ?? "", SerialNumber = laptop.SerialNumber ?? "",
                    SessionId = session.Id, PreviousSessionId = session.PreviousId, SessionNumber = session.Number,
                    OccurredAt = BBTech.Core.Records.RecordTime.Utc((record.CompletedAt ?? record.StartedAt ?? DateTime.Now).ToUniversalTime()),
                    Result = result ?? "", EmployeeRef = by?.Employee?.EmployeeId ?? "", EmployeeName = by?.Employee?.Name ?? record.OperatorName ?? "",
                    Department = by?.InspectionDepartment?.Name ?? record.Department ?? "", Note = note ?? "",
                    FromDepartment = extra?.From ?? "", ToDepartment = extra?.To ?? "", Direction = extra?.Direction ?? "", ToPerson = extra?.ToPerson ?? "", Section = extra?.Section ?? "",
                });
                UsbSyncService.TriggerInBackground(SettingsService.Store.CurrentOperator);
            }
            catch (Exception ex) { AppLog.Warn("Saved, but the note for the Hub (" + type + ") could not be queued: " + ex.Message); }
        }

        /// <summary>The inspection that new work belongs to.</summary>
        public InspectionSession LatestInspection() { var all = Inspections(); return all[all.Count - 1]; }

        /// <summary>
        /// The records the open screen works with: the latest inspection only, and either the departmental records or
        /// the General Testing records, never both. Earlier inspections stay in the history and are not shown as fresh results.
        /// </summary>
        public List<TestResultRecord> WorkHistory()
        {
            bool general = SettingsService.Store.InGeneralTesting;
            var legacy = LegacyGeneral();
            return LatestInspection().Records.Where(r => InspectionSessions.IsGeneral(r, legacy) == general || LifecycleEvents.IsEvidence(r.TestId) && r.TestId != LifecycleEvents.HardwareInspectionSaved && r.TestId != InspectionSessions.SoftwareInspectionSaved).ToList();
        }

        private static string Employee(BBTech.Core.Records.FinishAttribution by, string details) =>
            by?.Employee == null ? details : InspectionSessions.WithEmployee(details, by.Employee.Name, by.Employee.Ref ?? by.Employee.EmployeeId, by.InspectionDepartment?.Name);

        /// <summary>
        /// "Save as new inspection": starts a new inspection of the same laptop with a new id, linked to the one before.
        /// Nothing is copied and nothing is changed: every earlier record stays where it is, and the new inspection
        /// starts with every department pending. Identity and detected specification belong to the laptop and stay.
        /// </summary>
        public InspectionSession StartNewInspection(BBTech.Core.Records.FinishAttribution createdBy, string reason, string department)
        {
            if (createdBy?.Employee == null) throw new InvalidOperationException("Choose who starts the new inspection.");
            if (!CanSave) throw new InvalidOperationException("Results cannot be saved for this laptop. " + StoreMessage);
            var previous = LatestInspection();
            if (!previous.Records.Any(r => LifecycleEvents.IsPlainTest(r.TestId) || LifecycleEvents.IsStageEvent(r.TestId)))
                throw new InvalidOperationException("The current inspection has no results yet. Use it; a new one is not needed.");
            string id = Guid.NewGuid().ToString("D");
            string dept = BBTech.Core.Security.ResultAuthorization.Normalize(department);
            if (dept == null || dept == Departments.Ecommerce) dept = Departments.Qc;
            var marker = RecordDepartmentTest(InspectionSessions.NewInspection, "New inspection started", "PASS", dept, (reason ?? "").Trim(),
                Employee(createdBy, InspectionSessions.MarkerDetails(id, previous.Id)));
            Current = null;
            TellHub(BBTech.Core.Records.WorkEvent.NewInspection, marker, LatestInspection(), createdBy, "", (reason ?? "").Trim());
            AppLog.Info("New inspection " + id + " of device " + Device.DeviceId + " started by " + createdBy.Employee.Name + "; previous " + previous.Id);
            SnapshotInBackground("NEW_INSPECTION");
            return LatestInspection();
        }

        /// <summary>Software test ids recorded since the last saved Software inspection (the unsaved work).</summary>
        public HashSet<string> UnsavedSoftwareTests()
        {
            var history = WorkHistory();
            DateTime At(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;
            DateTime after = history.Where(r => r.TestId == InspectionSessions.SoftwareInspectionSaved).Select(At).DefaultIfEmpty(DateTime.MinValue).Max();
            return new HashSet<string>(history.Where(r => At(r) > after && r.Status != "NOT TESTED" && r.Status != "TESTING" && LifecycleEvents.IsPlainTest(r.TestId)
                && string.Equals(r.Department, Departments.Software, StringComparison.OrdinalIgnoreCase)).Select(r => r.TestId));
        }

        /// <summary>
        /// Ends the Software inspection: records who did it and when. Software then shows Completed (or Failed, or
        /// still in progress when required checks are missing), independently of Hardware and QC.
        /// </summary>
        public TestResultRecord SaveSoftwareInspection(BBTech.Core.Records.FinishAttribution performedBy)
        {
            if (performedBy == null && SettingsService.Store.InDepartmentSession) throw new InvalidOperationException("Choose who performed this inspection.");
            if (UnsavedSoftwareTests().Count == 0) throw new InvalidOperationException("No Software check has been recorded since the last saved inspection.");
            var gate = Lifecycle().Gate.Software;
            var saved = RecordDepartmentTest(InspectionSessions.SoftwareInspectionSaved, "Software inspection saved", "PASS", Departments.Software, null, Employee(performedBy, gate.Summary));
            // General Testing never counts for a department, so the Hub is told about departmental work only.
            if (!SettingsService.Store.InGeneralTesting) { var session = LatestInspection(); TellHub(BBTech.Core.Records.WorkEvent.SoftwareSaved, saved, session, performedBy, session.Software.Result, ""); }
            return saved;
        }

        public List<TimelineEntry> Timeline() => LaptopLifecycle.Timeline(History());

        /// <summary>The gate report QC uses (latest Hardware, Software and QC checklist results + handovers).</summary>
        public QcGateReport EvaluateQcGate() => Lifecycle().Gate;

        /// <summary>Hardware → READY_FOR_SOFTWARE, or Software → READY_FOR_QC. Refused while required work is open.</summary>
        public TestResultRecord HandOver(string department)
        {
            bool hw = string.Equals(department, Departments.Hardware, StringComparison.OrdinalIgnoreCase);
            var s = Lifecycle();
            var d = hw ? s.Gate.Hardware : s.Gate.Software;
            string snapshot = string.Format("{0} passed, {1} skipped, {2} reworked; by {3}", d.Passed.Count, d.Skipped.Count,
                s.PreviousIssues.Count(i => string.Equals(i.Department, department, StringComparison.OrdinalIgnoreCase)), string.Join(", ", d.Operators));
            SnapshotInBackground(hw ? "HARDWARE_HANDOVER" : "SOFTWARE_HANDOVER");
            return RecordDepartmentTest(hw ? LifecycleEvents.HardwareHandover : LifecycleEvents.SoftwareHandover,
                hw ? "Hardware ready for Software" : "Software ready for QC", "PASS", hw ? Departments.Hardware : Departments.Software,
                s.PendingReturn != null ? "After QC return: " + s.PendingReturn.Comment : "", snapshot);
        }

        /// <summary>QC FAIL: records the decision and sends the laptop back to the department that must fix it.</summary>
        public TestResultRecord ReturnFromQc(string targetDepartment, string reason, BBTech.Core.Records.FinishAttribution performedBy = null)
        {
            string target = BBTech.Core.Security.ResultAuthorization.Normalize(targetDepartment);
            if (target != Departments.Hardware && target != Departments.Software) throw new ArgumentException("Return to Hardware or Software.");
            if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Say what the problem is.");
            RecordQcDecision("FAIL", reason, performedBy);
            return RecordDepartmentTest(LifecycleEvents.QcReturn, "Returned to " + target, "FAIL", Departments.Qc, reason, target);
        }

        // ------------------------------------------------------------------ 2.11: handover in any direction, issue reports, who tested

        /// <summary>The department this session works for, by the names the lifecycle uses (Hardware, Software, QC, E-Commerce) or the Hub's own name for another department.</summary>
        public static string SessionDepartment()
        {
            var store = SettingsService.Store;
            return BBTech.Core.Security.ResultAuthorization.Normalize(BBTech.Core.Records.DepartmentWorkflow.ViewName(store.SessionWorkflow))
                   ?? BBTech.Core.Security.ResultAuthorization.Normalize(store.SessionDepartmentName) ?? store.SessionDepartmentName ?? store.CurrentDepartment ?? "";
        }

        /// <summary>
        /// Hands the laptop to another department: the next one, or back to any earlier one. One record is added (who,
        /// from, to, direction, reason, the previous and the new responsible person, what it is about); nothing earlier is
        /// changed. A department that had finished is open again until it saves its work once more.
        /// </summary>
        public TestResultRecord Transfer(string from, string to, string reason, BBTech.Core.Records.FinishAttribution initiatedBy, string toPerson = null, string related = null)
        {
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !op.Active) throw new UnauthorizedAccessException("Choose a department before handing a laptop over.");
            if (initiatedBy?.Employee == null) throw new InvalidOperationException("Choose who hands the laptop over.");
            if (SettingsService.Store.InGeneralTesting) throw new InvalidOperationException("General Testing has no departments, so there is nothing to hand over. Use Departmental Testing.");
            if (!CanSave) throw new InvalidOperationException("Results cannot be saved for this laptop. " + StoreMessage);
            string why = DepartmentTransfers.Check(from, to, reason);
            if (why != null) throw new ArgumentException(why);
            var session = LatestInspection();
            var sender = session.Departments.FirstOrDefault(d => string.Equals(d.Department, from, StringComparison.OrdinalIgnoreCase));
            string direction = DepartmentTransfers.DirectionOf(from, to);
            string details = Employee(initiatedBy, DepartmentTransfers.Details(from, to, sender?.CompletedBy, toPerson, related));
            var rec = Save(op, LifecycleEvents.Transfer, (direction == DepartmentTransfers.Backward ? "Returned to " : "Handed over to ") + to,
                direction == DepartmentTransfers.Backward ? "FAIL" : "PASS", from, (reason ?? "").Trim(), details, false);
            TellHub(BBTech.Core.Records.WorkEvent.Transfer, rec, LatestInspection(), initiatedBy, "", (reason ?? "").Trim(), (from, to, direction, toPerson ?? "", related ?? ""));
            AppLog.Info("Laptop handed over: " + from + " -> " + to + " (" + direction + ")");
            return rec;
        }

        /// <summary>
        /// A tester reports a problem with this laptop. It is kept in the laptop's history with the laptop, department,
        /// inspection section, the test's result at that moment, the reporter and the time, and queued for the Inspection Hub.
        /// </summary>
        public TestResultRecord ReportIssue(string department, string section, string testId, string description, BBTech.Core.Records.FinishAttribution reportedBy)
        {
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !op.Active) throw new UnauthorizedAccessException("Choose a department before reporting an issue.");
            if (reportedBy?.Employee == null) throw new InvalidOperationException("Choose who reports the issue.");
            if (string.IsNullOrWhiteSpace(description)) throw new ArgumentException("Describe the issue.");
            if (!CanSave) throw new InvalidOperationException("Results cannot be saved for this laptop. " + StoreMessage);
            var latest = string.IsNullOrEmpty(testId) ? null : GetLatestTestResult(testId, department);
            var rec = Save(op, LifecycleEvents.IssueReport, "Issue reported" + (string.IsNullOrWhiteSpace(section) ? "" : ": " + section.Trim()), "FAIL", department,
                description.Trim(), Employee(reportedBy, IssueReports.Details(section, testId, latest?.Status)), false);
            TellHub(BBTech.Core.Records.WorkEvent.IssueReport, rec, LatestInspection(), reportedBy, latest?.Status == "PASS" || latest?.Status == "FAIL" ? latest.Status : "",
                description.Trim(), ("", "", "", "", (section ?? "").Trim()));
            return rec;
        }

        /// <summary>2.13: the sales channel QC chose in the latest inspection ("FC" or "SHP"), or null when none was chosen yet.</summary>
        public string SalesChannel() => CanSave ? SalesChannels.ForLaptop(History()) : null;

        /// <summary>Who chose the current sales channel and when (null when none was chosen).</summary>
        public TestResultRecord SalesChannelRecord() => CanSave ? SalesChannels.CurrentRecord(SalesChannels.LatestInspection(History())) : null;

        /// <summary>
        /// QC chooses the sales channel of this laptop (FC or SHP). Only in the QC department and never in General Testing.
        /// Choosing the channel that is already chosen saves nothing, so the history has one record per real change.
        /// </summary>
        public TestResultRecord SetSalesChannel(string code)
        {
            string channel = SalesChannels.Normalize(code);
            if (channel == null) throw new ArgumentException("Choose FC or SHP.");
            var op = SettingsService.Store.CurrentOperator;
            if (op == null || !op.Active) throw new UnauthorizedAccessException("Choose a department before choosing the sales channel.");
            if (SettingsService.Store.InGeneralTesting) throw new InvalidOperationException("The sales channel is a QC decision. It cannot be chosen in General Testing.");
            if (!string.Equals(SessionDepartment(), Departments.Qc, StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException("Only QC chooses the sales channel.");
            if (!CanSave) throw new InvalidOperationException("Results cannot be saved for this laptop. " + StoreMessage);
            if (SalesChannel() == channel) return SalesChannelRecord();
            return Save(op, LifecycleEvents.SalesChannel, "Sales channel", "PASS", Departments.Qc, channel, null, false);
        }

        // ------------------------------------------------------------------ test selection and testers (2.14)

        /// <summary>
        /// Which tests this department shows in the inspection being worked on: read from the records every time, so it
        /// survives a restart and starts fresh with a new inspection. The default (required tests only) when none was chosen.
        /// </summary>
        public TestSelection Selection(string department)
        {
            try { return TestSelections.Current(History(), department, SettingsService.Store.InGeneralTesting); }
            catch (Exception ex) { AppLog.Warn("Test selection not read: " + ex.Message); return new TestSelection(department); }
        }

        /// <summary>
        /// Saves a changed selection as a record of its own. No result is changed or removed by it: a test taken out of
        /// the selection is only no longer shown, and its results stay in the history and in the saved inspection.
        /// </summary>
        public TestResultRecord SaveSelection(TestSelection next)
        {
            if (next == null) throw new ArgumentNullException(nameof(next));
            var op = SettingsService.Store.CurrentOperator;
            string department = BBTech.Core.Security.ResultAuthorization.Normalize(next.Department);
            if (department == null) throw new InvalidOperationException("Unknown department.");
            BBTech.Core.Security.ResultAuthorization.EnsureRecord(op, department, LifecycleEvents.TestSelection);
            if (!CanSave) throw new InvalidOperationException("Results cannot be saved for this laptop. " + StoreMessage);
            return Save(op, LifecycleEvents.TestSelection, TestSelections.RecordName, "PASS", department, next.Summary(), next.ToDetails(), false);
        }

        /// <summary>The custom tests this laptop already has for a department (any inspection), oldest first.</summary>
        public List<string> KnownCustomTests(string department)
        {
            try { return TestSelections.KnownCustomTests(History(), department); }
            catch (Exception ex) { AppLog.Warn("Custom tests not read: " + ex.Message); return new List<string>(); }
        }

        /// <summary>The selected tests of a department with their latest result, tester and time in the inspection being worked on.</summary>
        public SelectedTests ReviewSelection(IEnumerable<string> shown, IEnumerable<string> required, string department, Func<string, string> name) =>
            BBTech.Core.Testing.SelectedTests.Build(shown, required, department, WorkHistory(), History(), name);

        /// <summary>Everyone who contributed results to the inspection being worked on; <paramref name="unnamed"/> = results with no tester yet.</summary>
        public List<InspectionTester> Testers(out int unnamed) => InspectionTesters.Of(WorkHistory(), History(), out unnamed);

        /// <summary>The number of the inspection a record belongs to (1, 2, 3…), or null when it cannot be told.</summary>
        public int? InspectionNumberOf(TestResultRecord record)
        {
            if (record == null) return null;
            try { return Inspections().FirstOrDefault(s => s.Records.Any(r => r.TestResultId == record.TestResultId))?.Number; }
            catch (Exception ex) { AppLog.Warn("Inspection of a record not found: " + ex.Message); return null; }
        }

        /// <summary>Who actually performed this test (the employee named when its work was saved), never the person looking at it now.</summary>
        public TesterInfo TesterOf(TestResultRecord test) => TesterAttribution.For(test, History());

        /// <summary>The same lookup for many records, reading the history once.</summary>
        public Func<TestResultRecord, TesterInfo> TesterLookup()
        {
            var history = History();
            return r => TesterAttribution.For(r, history);
        }

        /// <summary>Final check before delivery: READY FOR DELIVERY (PASS) or HOLD (FAIL, with reason). Linked to the ITMS order reference if given.</summary>
        public TestResultRecord RecordDeliveryDecision(bool ready, string orderReference, string reason)
        {
            if (!ready && string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("Say why the laptop is on hold.");
            var check = RecordDepartmentTest(LifecycleEvents.DeliveryDecision, "Final delivery check", ready ? "PASS" : "FAIL", Departments.Qc,
                ready ? "" : reason, (orderReference ?? "").Trim());
            if (!SettingsService.Store.InGeneralTesting) TellHub(BBTech.Core.Records.WorkEvent.DeliveryCheck, check, LatestInspection(), null, ready ? "PASS" : "FAIL", ready ? "" : reason);
            return check;
        }

        /// <summary>
        /// Records the final QC decision. PASS is refused unless the gate allows it; FAIL is always allowed.
        /// The record carries a snapshot of what QC saw (Details), so the decision stays explainable later.
        /// </summary>
        public TestResultRecord RecordQcDecision(string outcome, string notes, BBTech.Core.Records.FinishAttribution performedBy = null)
        {
            if (performedBy == null && SettingsService.Store.InDepartmentSession) throw new InvalidOperationException("Choose who performed this inspection.");
            if (outcome != "PASS" && outcome != "FAIL") throw new ArgumentException("The decision must be PASS or FAIL.");
            // Not only in the dialog: a Departmental QC PASS by someone who is not a QC approver is refused here too.
            if (outcome == "PASS" && performedBy?.Employee != null && !SettingsService.Store.InGeneralTesting)
            {
                string refusal = PlatformRecordService.QcApprovers.PassRefusal(PlatformRecordService.Staff, performedBy.Employee);
                if (refusal != null)
                {
                    try { new AuditStore(AppPaths.AuditLogPath).Log(SettingsService.Store.CurrentOperator, AuditActions.QcDecisionRejected, "Device:" + Device?.DeviceId, null, "PASS", "Not a QC approver: " + performedBy.Employee.EmployeeId); } catch (Exception ex) { AppLog.Warn("Audit not written: " + ex.Message); }
                    throw new UnauthorizedAccessException(refusal);
                }
            }
            var report = EvaluateQcGate();
            if (outcome == "PASS" && !report.CanPass)
            {
                try { new AuditStore(AppPaths.AuditLogPath).Log(SettingsService.Store.CurrentOperator, AuditActions.QcDecisionRejected, "Device:" + Device?.DeviceId, null, "PASS", string.Join("; ", report.BlockingReasons)); } catch { }
                throw new InvalidOperationException("QC PASS is not possible yet:\n" + string.Join("\n", report.BlockingReasons));
            }
            string snapshot = string.Format("Hardware: {0} (by {1}); Software: {2} (by {3}); QC checklist: {4}",
                report.Hardware.Summary, string.Join(", ", report.Hardware.Operators),
                report.Software.Summary, string.Join(", ", report.Software.Operators),
                report.QcChecklist.Summary);
            var saved = RecordDepartmentTest(QcGate.QcDecisionTestId, "Final QC Decision", outcome, Departments.Qc, notes, Employee(performedBy, snapshot));
            SnapshotInBackground("QC_DECISION");   // what hardware the laptop had when QC decided
            SealSoftwareQc(saved, performedBy);
            return saved;
        }
        /// <summary>Hardware test ids recorded since the last saved Hardware inspection (the unsaved work).</summary>
        public HashSet<string> UnsavedHardwareTests()
        {
            var history = WorkHistory();
            DateTime At(TestResultRecord r) => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue;
            DateTime after = history.Where(r => !r.Deleted && r.TestId == LifecycleEvents.HardwareInspectionSaved).Select(At).DefaultIfEmpty(DateTime.MinValue).Max();
            // Results of an earlier inspection are never part of the one being saved now.
            DateTime started = LatestInspection().Number > 1 ? LatestInspection().StartedAt ?? DateTime.MinValue : DateTime.MinValue;
            if (started > after) after = started;
            return new HashSet<string>(history.Where(r => !r.Deleted && At(r) > after && r.Status != "NOT TESTED" && LifecycleEvents.IsPlainTest(r.TestId)
                && string.Equals(r.Department, Departments.Hardware, StringComparison.OrdinalIgnoreCase)).Select(r => r.TestId));
        }

        /// <summary>The default Hardware tests not yet recorded since the last saved Hardware inspection.</summary>
        public List<string> MissingDefaultHardwareTests()
        {
            var done = UnsavedHardwareTests();
            return TestCatalog.RequiredTests.Select(t => t.ToString()).Where(id => !done.Contains(id)).ToList();
        }

        /// <summary>
        /// Ends the current Hardware inspection: records the "saved" event and seals the Hardware results since the
        /// previous save onto the USB (mode HARDWARE). Default tests not run are recorded as NOT TESTED, so the
        /// sealed record is Incomplete. Returns the sealed record, or null when it could not be written to the USB
        /// (the results themselves stay in the laptop history either way).
        /// </summary>
        public BBTech.Core.Records.StoredInspection SaveHardwareInspection(BBTech.Core.Records.FinishAttribution performedBy = null)
        {
            if (performedBy == null && SettingsService.Store.InDepartmentSession) throw new InvalidOperationException("Choose who performed this inspection.");
            if (UnsavedHardwareTests().Count == 0) throw new InvalidOperationException("No Hardware test has been recorded since the last saved inspection.");
            RetryPendingSeal();   // an earlier inspection that could not be written goes first
            var missing = MissingDefaultHardwareTests();
            string summary = missing.Count == 0 ? "All default tests recorded" : "Not tested: " + string.Join(", ", missing);
            var saved = RecordDepartmentTest(LifecycleEvents.HardwareInspectionSaved, "Hardware inspection saved", "PASS", Departments.Hardware, null, Employee(performedBy, summary));
            var session = BBTech.Core.Records.InspectionSealer.HardwareSession(WorkHistory(), saved, AppPaths.Version, TestCatalog.RequiredTests.Select(t => t.ToString()), carryForward: true);
            if (session == null) throw new InvalidOperationException("No Hardware test has been recorded since the last saved inspection.");
            var hw = session.Value;
            LastSealed = SealOrKeepPending(() => PlatformRecordService.SealAndSave(hw.Inspection, hw.Results, Detection, LatestInventory(),
                SettingsService.Store.CurrentOperator, BBTech.Core.Records.InspectionMode.Hardware, Departments.Hardware, null, performedBy));
            return LastSealed;
        }

        /// <summary>
        /// The QC decision ends a Software/QC inspection: seal it onto the USB (mode SOFTWARE_QC) so it is backed up,
        /// counted on the dashboard and can be sent to ITMS on request. A failure here never undoes the decision.
        /// </summary>
        private void SealSoftwareQc(TestResultRecord decision, BBTech.Core.Records.FinishAttribution performedBy)
        {
            try
            {
                RetryPendingSeal();
                var session = BBTech.Core.Records.InspectionSealer.SoftwareQcSession(WorkHistory(), decision, AppPaths.Version);
                if (session == null) { AppLog.Warn("Software/QC inspection not sealed: the decision has no usable id."); return; }
                var qc = session.Value;
                LastSealed = SealOrKeepPending(() => PlatformRecordService.SealAndSave(qc.Inspection, qc.Results, Detection, LatestInventory(),
                    SettingsService.Store.CurrentOperator, BBTech.Core.Records.InspectionMode.SoftwareQc, Departments.Qc, null, performedBy));
            }
            catch (Exception ex) { AppLog.Error("Software/QC inspection could not be sealed; the decision is saved", ex); }
        }

        /// <summary>The latest result of a test in the inspection being worked on. A result of an earlier inspection is history, not a fresh result.</summary>
        public TestResultRecord GetLatestTestResult(string testId, string department = null)
        {
            if (Repo == null || Device == null) return null;
            return WorkHistory().LastOrDefault(r => r.TestId == testId && (department == null || string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Every stored run of a test, in every inspection of this laptop (newest first).</summary>
        public List<TestResultRecord> GetTestHistory(string testId, string department = null)
        {
            if (Repo == null || Device == null) return new List<TestResultRecord>();
            return Repo.GetTestHistory(Device.DeviceId, testId, department);
        }

        public List<TestResultRecord> GetLatestDepartmentResults(string department = null)
        {
            if (Repo == null || Device == null) return new List<TestResultRecord>();
            return WorkHistory().Where(r => department == null || string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase))
                .GroupBy(r => r.TestId).Select(g => g.Last()).ToList();
        }

        /// <summary>Admin delete (tombstone; history keeps it). Requires an identified operator with records.delete.</summary>
        public bool DeleteTestResult(TestResultRecord record, OperatorRecord actor)
        {
            if (record == null) return false;
            BBTech.Core.Security.ResultAuthorization.EnsureDelete(actor, record.TestId);
            if (Repo == null) return false;
            bool ok = Repo.DeleteTestResult(record.TestResultId);
            if (ok)
            {
                TestEventService.Live(this, record.TestResultId);   // 2.15: the Hub is told about the deletion; the attempt itself stays there
                try
                {
                    new AuditStore(AppPaths.AuditLogPath).Log(actor, AuditActions.RecordDeleted, "TestResult:" + record.TestResultId,
                        record.Status, "DELETED", record.Department + " / " + record.TestName + " by " + record.OperatorName);
                }
                catch (Exception ex) { AppLog.Warn("Delete audit failed: " + ex.Message); }
            }
            return ok;
        }
    }
}
