using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BBTech.Core.Identity;
using BBTech.Core.Integration;
using BBTech.Core.Security;

namespace BBTech.Core.Storage
{
    public sealed class QcOpenResult
    {
        public QcRepository Repository { get; set; }
        public KeyState KeyState { get; set; }
        public JournalReadStats Stats { get; set; }
        public string Message { get; set; } = "";
        /// <summary>True when no QC store exists on this laptop (it was never tested here).</summary>
        public bool NoStore { get; set; }
        public bool Ok => Repository != null;
    }

    /// <summary>The operator recorded on an inspection (a snapshot: later renames never change history).</summary>
    public sealed class OperatorSnapshot
    {
        public string OperatorId { get; set; }
        public string Name { get; set; }
        public string Role { get; set; }
    }

    /// <summary>
    /// Local, encrypted QC history of the laptop it runs on (Device → Inspections → TestResults).
    ///
    /// Source of truth: the encrypted journal in the laptop's protected data folder. All changes are
    /// appended and flushed immediately (each test result is persisted the moment it is recorded).
    /// Completed inspections are immutable: later writes to them are rejected. Starting a new QC session
    /// always creates a new inspection; earlier ones are never overwritten or deleted.
    /// </summary>
    public sealed class QcRepository
    {
        private readonly EncryptedJournal _journal;
        private readonly object _sync = new object();
        private readonly Func<DateTime> _clock;

        private readonly Dictionary<string, DeviceRecord> _devices = new Dictionary<string, DeviceRecord>();
        private readonly Dictionary<string, InspectionRecord> _inspections = new Dictionary<string, InspectionRecord>();
        private readonly Dictionary<string, Dictionary<string, TestResultRecord>> _results = new Dictionary<string, Dictionary<string, TestResultRecord>>();
        private readonly List<TestResultRecord> _allResults = new List<TestResultRecord>();
        private readonly Dictionary<string, SyncRecord> _sync2 = new Dictionary<string, SyncRecord>();
        private readonly Dictionary<string, WifiProvisionRecord> _wifi = new Dictionary<string, WifiProvisionRecord>(StringComparer.Ordinal);

        public string Folder { get; }

        /// <summary>
        /// True when the history was written by a newer version of the tool: it can be shown, but
        /// nothing is written (an older version must not change data it does not fully understand).
        /// </summary>
        public bool IsReadOnly { get; private set; }

        /// <summary>Name of the one-time backup made before the first write over an older schema version.</summary>
        public const string BackupPrefix = "qc.journal.schema-v";

        private QcRepository(string folder, EncryptedJournal journal, Func<DateTime> clock)
        {
            Folder = folder;
            _journal = journal;
            _clock = clock ?? (() => DateTime.Now);
        }

        /// <summary>Opens (or creates) the store in <paramref name="folder"/>.</summary>
        /// <param name="createIfMissing">false for read-only lookups (DETECT): nothing is created on a laptop that was never tested.</param>
        public static QcOpenResult Open(string folder, IMachineKeyProtector machine, DeviceIdentity identity, Func<DateTime> clock = null, bool createIfMissing = true)
        {
            string journalPath = Path.Combine(folder, EncryptedJournal.FileName);
            if (!createIfMissing && !File.Exists(journalPath) && !File.Exists(Path.Combine(folder, KeyVault.KeyFileName)))
                return new QcOpenResult { NoStore = true, Message = "No QC inspection found for this device." };
            Directory.CreateDirectory(folder);
            bool hasData = EncryptedJournal.HasData(journalPath);

            var unlock = KeyVault.Open(folder, machine, identity, hasData);
            if (!unlock.Ok)
                return new QcOpenResult { KeyState = unlock.State, Message = unlock.Message };

            var journal = new EncryptedJournal(journalPath, new EnvelopeCrypto(unlock.Key));
            var repo = new QcRepository(folder, journal, clock);
            var records = journal.ReadAll(out var stats);
            int oldest = QcSchema.Current, newest = 0;
            foreach (var r in records)
            {
                JournalEntry e;
                try { e = Json.FromBytes<JournalEntry>(r); }
                catch { stats.Corrupted++; continue; }
                if (e == null) { stats.Corrupted++; continue; }
                int v = QcSchema.VersionOf(e);
                oldest = Math.Min(oldest, v);
                newest = Math.Max(newest, v);
                repo.Apply(QcSchema.Upgrade(e));
            }

            string msg = unlock.Message;
            if (newest > QcSchema.Current)
            {
                repo.IsReadOnly = true;
                msg = (msg + " This QC history was saved by a newer version of BBTech Laptop Tool. It is shown, but this version will not change it.").Trim();
            }
            else if (oldest < QcSchema.Current)
            {
                BackupOlderSchema(journalPath, oldest);
            }
            if (stats.Corrupted > 0) msg = (msg + " " + stats.Corrupted + " damaged history record(s) could not be read and were skipped.").Trim();
            return new QcOpenResult { Repository = repo, KeyState = unlock.State, Stats = stats, Message = msg };
        }

        /// <summary>
        /// Keeps a copy of a journal that contains entries of an older schema version before anything is
        /// appended in the new version. Upgrades never rewrite the file, so this is an extra safety net.
        /// Best effort: a failed backup is not a reason to stop QC work.
        /// </summary>
        private static void BackupOlderSchema(string journalPath, int oldestVersion)
        {
            try
            {
                string backup = Path.Combine(Path.GetDirectoryName(journalPath), BackupPrefix + oldestVersion + ".bak");
                if (!File.Exists(backup)) File.Copy(journalPath, backup);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        // ---- Replay (rebuilds the in-memory view; enforces immutability of completed inspections) ----

        private void Apply(JournalEntry e)
        {
            switch (e.Kind)
            {
                case JournalEntry.KindDevice when e.Device != null:
                    _devices[e.Device.DeviceId] = e.Device;
                    break;
                case JournalEntry.KindInspection when e.Inspection != null:
                    if (_inspections.TryGetValue(e.Inspection.InspectionId, out var existing) && !existing.IsOpen) break; // immutable
                    _inspections[e.Inspection.InspectionId] = e.Inspection;
                    break;
                case JournalEntry.KindResult when e.Result != null:
                    if (e.Result.Deleted)
                    {
                        var target = _allResults.FirstOrDefault(r => r.TestResultId == e.Result.TestResultId);
                        if (target != null) target.Deleted = true;
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(e.Result.DeviceId) && !string.IsNullOrEmpty(e.Result.InspectionId) && _inspections.TryGetValue(e.Result.InspectionId, out var linkedInsp))
                        {
                            e.Result.DeviceId = linkedInsp.DeviceId;
                            if (string.IsNullOrEmpty(e.Result.OperatorName)) e.Result.OperatorName = linkedInsp.OperatorNameSnapshot;
                            if (string.IsNullOrEmpty(e.Result.Department)) e.Result.Department = linkedInsp.OperatorRoleSnapshot ?? "QC";
                        }
                        var target = _allResults.FirstOrDefault(r => r.TestResultId == e.Result.TestResultId);
                        if (target != null)
                        {
                            int idx = _allResults.IndexOf(target);
                            _allResults[idx] = e.Result;
                        }
                        else
                        {
                            _allResults.Add(e.Result);
                        }
                    }
                    if (!string.IsNullOrEmpty(e.Result.InspectionId))
                    {
                        if (_inspections.TryGetValue(e.Result.InspectionId, out var insp) && !insp.IsOpen) break; // immutable
                        if (!_results.TryGetValue(e.Result.InspectionId, out var map)) _results[e.Result.InspectionId] = map = new Dictionary<string, TestResultRecord>();
                        map[e.Result.TestId] = e.Result;
                    }
                    break;
                case JournalEntry.KindSync when e.Sync != null:
                    _sync2[e.Sync.SyncId] = e.Sync;
                    break;
                case JournalEntry.KindWifi when e.Wifi != null:
                    _wifi[e.Wifi.Ssid] = e.Wifi;
                    break;
            }
        }

        private void Write(JournalEntry e)
        {
            if (IsReadOnly) throw new InvalidOperationException("This QC history was saved by a newer version of BBTech Laptop Tool and cannot be changed by this version.");
            e.SchemaVersion = QcSchema.Current;
            e.At = _clock();
            _journal.Append(Json.ToBytes(e)); // persisted (flushed) before the in-memory view changes
            Apply(e);
        }

        // ---- Devices ----

        public List<DeviceRecord> Devices { get { lock (_sync) return _devices.Values.ToList(); } }

        public MatchResult FindDevice(DeviceIdentity identity)
        {
            lock (_sync) return DeviceMatcher.Match(identity, _devices.Values);
        }

        /// <summary>
        /// Creates a device record for this laptop. Call only after FindDevice returned NotFound,
        /// or (with <paramref name="identityNote"/>) after staff confirmed a conflict.
        /// </summary>
        public DeviceRecord RegisterDevice(DeviceIdentity id, DeviceSpecs specs, string identityNote = null, string preferredDeviceId = null)
        {
            if (id == null || !id.HasStrongIdentifier) throw new InvalidOperationException("A device needs at least one stable identifier.");
            lock (_sync)
            {
                // Never silently create a second record for a laptop that already has history: that would
                // split its inspections. A conflict may only be overridden explicitly (with a note).
                var existing = DeviceMatcher.Match(id, _devices.Values);
                if (existing.Status == MatchStatus.Matched || (existing.Status == MatchStatus.Conflict && string.IsNullOrWhiteSpace(identityNote)))
                    throw new InvalidOperationException("This laptop already has a device record (" + existing.Status + ").");
                var now = _clock();
                var d = new DeviceRecord
                {
                    // Stable id from the hardware identity: the same physical laptop gets the same id again after a
                    // clean Windows install (which wipes this local store) and on the server. A record created
                    // despite an identity conflict gets a random id so it can never collide.
                    // (preferredDeviceId: the id this laptop already had before its local store was wiped.)
                    DeviceId = !string.IsNullOrWhiteSpace(preferredDeviceId) && !_devices.ContainsKey(preferredDeviceId) ? preferredDeviceId
                             : string.IsNullOrWhiteSpace(identityNote) ? StableDeviceId(id) : Guid.NewGuid().ToString("N"),
                    SerialNumber = id.SerialNumber, SystemUuid = id.SystemUuid, BoardSerial = id.BoardSerial,
                    SerialHash = id.SerialHash, UuidHash = id.UuidHash, BoardSerialHash = id.BoardSerialHash,
                    HardwareFingerprint = id.Fingerprint,
                    Manufacturer = id.Manufacturer, Model = id.Model, ModelNumber = id.ModelNumber,
                    Specs = specs, IdentityNote = identityNote, CreatedAt = now, UpdatedAt = now,
                };
                Write(new JournalEntry { Kind = JournalEntry.KindDevice, Device = d });
                return d;
            }
        }

        /// <summary>Refreshes the latest hardware summary and fills identifiers that were missing before.</summary>
        public DeviceRecord UpdateDevice(string deviceId, DeviceIdentity id, DeviceSpecs specs)
        {
            if (id == null) throw new ArgumentNullException(nameof(id));
            lock (_sync)
            {
                if (deviceId == null || !_devices.TryGetValue(deviceId, out var old)) throw new InvalidOperationException("Unknown device.");
                var d = Clone(old);
                d.Specs = specs ?? old.Specs;
                if (d.SerialHash == null && id.SerialHash != null) { d.SerialHash = id.SerialHash; d.SerialNumber = id.SerialNumber; }
                if (d.UuidHash == null && id.UuidHash != null) { d.UuidHash = id.UuidHash; d.SystemUuid = id.SystemUuid; }
                if (d.BoardSerialHash == null && id.BoardSerialHash != null) { d.BoardSerialHash = id.BoardSerialHash; d.BoardSerial = id.BoardSerial; }
                d.HardwareFingerprint = id.Fingerprint ?? d.HardwareFingerprint;
                d.UpdatedAt = _clock();
                Write(new JournalEntry { Kind = JournalEntry.KindDevice, Device = d });
                return d;
            }
        }

        // ---- Inspections ----

        public InspectionRecord StartInspection(string deviceId, OperatorSnapshot op, string appVersion, DeviceSpecs specs,
                                                string testMode = null, IEnumerable<string> selectedTests = null)
        {
            if (op == null || string.IsNullOrWhiteSpace(op.Name)) throw new InvalidOperationException("An operator must be selected.");
            lock (_sync)
            {
                if (deviceId == null || !_devices.ContainsKey(deviceId)) throw new InvalidOperationException("Unknown device.");
                var now = _clock();
                var i = new InspectionRecord
                {
                    InspectionId = Guid.NewGuid().ToString("N"),
                    DeviceId = deviceId,
                    Number = _inspections.Values.Count(x => x.DeviceId == deviceId) + 1,
                    OperatorId = op.OperatorId,
                    OperatorNameSnapshot = op.Name,
                    OperatorRoleSnapshot = op.Role,
                    Status = InspectionStatus.InProgress,
                    AppVersion = appVersion,
                    Specs = specs,
                    TestMode = testMode,
                    SelectedTests = selectedTests?.ToList(),
                    StartedAt = now, CreatedAt = now, UpdatedAt = now,
                };
                Write(new JournalEntry { Kind = JournalEntry.KindInspection, Inspection = i });
                return i;
            }
        }

        /// <summary>Records the test mode and the exact set of selected tests of an open inspection (persisted immediately).</summary>
        public InspectionRecord UpdateTestSelection(string inspectionId, string testMode, IEnumerable<string> selectedTests)
        {
            lock (_sync)
            {
                var insp = Clone(RequireOpen(inspectionId));
                insp.TestMode = testMode;
                insp.SelectedTests = selectedTests?.ToList();
                insp.UpdatedAt = _clock();
                Write(new JournalEntry { Kind = JournalEntry.KindInspection, Inspection = insp });
                return insp;
            }
        }

        /// <summary>The unfinished inspection of a device (e.g. after a crash), or null.</summary>
        public InspectionRecord GetOpenInspection(string deviceId)
        {
            lock (_sync)
                return _inspections.Values.Where(i => i.DeviceId == deviceId && i.IsOpen).OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Number).FirstOrDefault();
        }

        /// <summary>Test status labels that may be stored (see TestText.Label).</summary>
        public static readonly string[] ResultStatuses = { "NOT TESTED", "TESTING", "PASS", "FAIL", "SKIPPED", "WARNING", "COULD NOT CHECK" };

        private static bool IsFinished(string status) => status != "NOT TESTED" && status != "TESTING";

        /// <summary>Records one test's current state; persisted immediately.</summary>
        public TestResultRecord SaveResult(string inspectionId, string testId, string testName, string status, bool required, string comment, string details = null)
        {
            if (string.IsNullOrWhiteSpace(testId)) throw new ArgumentException("A test id is required.", nameof(testId));
            if (Array.IndexOf(ResultStatuses, status) < 0) throw new ArgumentException("Unknown test status: " + status, nameof(status));
            lock (_sync)
            {
                RequireOpen(inspectionId);
                var now = _clock();
                _results.TryGetValue(inspectionId, out var map);
                TestResultRecord prev = null;
                map?.TryGetValue(testId, out prev);
                bool finished = IsFinished(status);
                var r = new TestResultRecord
                {
                    TestResultId = prev?.TestResultId ?? Guid.NewGuid().ToString("N"),
                    InspectionId = inspectionId,
                    TestId = testId,
                    TestName = testName,
                    Status = status,
                    Required = required,
                    Comment = comment ?? "",
                    Details = details,
                    StartedAt = prev?.StartedAt ?? (status == "NOT TESTED" ? (DateTime?)null : now),
                    CompletedAt = finished ? now : (DateTime?)null,
                };
                if (_inspections.TryGetValue(inspectionId, out var linkedInsp))
                {
                    r.DeviceId = linkedInsp.DeviceId;
                    r.OperatorName = linkedInsp.OperatorNameSnapshot;
                    r.Department = linkedInsp.OperatorRoleSnapshot ?? "QC";
                }
                Write(new JournalEntry { Kind = JournalEntry.KindResult, Result = r });
                return r;
            }
        }

        /// <summary>
        /// Records a completed or updated test result for a department (Hardware, QC) on a device.
        /// Each test run creates a new test record preserving full historical traceability (Test #1, Test #2...).
        /// </summary>
        public TestResultRecord RecordTest(string deviceId, string testId, string testName, string status, string operatorName, string department, string comment = null, string details = null, string inspectionId = null, string operatorId = null, DateTime? startedAt = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("A device id is required.", nameof(deviceId));
            if (string.IsNullOrWhiteSpace(testId)) throw new ArgumentException("A test id is required.", nameof(testId));
            if (Array.IndexOf(ResultStatuses, status) < 0) throw new ArgumentException("Unknown test status: " + status, nameof(status));
            lock (_sync)
            {
                var now = _clock();
                bool finished = IsFinished(status);
                var r = new TestResultRecord
                {
                    TestResultId = Guid.NewGuid().ToString("N"),
                    DeviceId = deviceId,
                    InspectionId = inspectionId,
                    TestId = testId,
                    TestName = testName,
                    Status = status,
                    Required = true,
                    Comment = comment ?? "",
                    Details = details,
                    OperatorName = string.IsNullOrWhiteSpace(operatorName) ? "Technician" : operatorName.Trim(),
                    OperatorId = operatorId,
                    Department = string.IsNullOrWhiteSpace(department) ? "Hardware" : department.Trim(),
                    // 2.15: the moment the test really began, when the caller measured it (the test window opened). Only for
                    // a finished result and never later than its end; otherwise, as before, the moment of saving.
                    StartedAt = finished && startedAt.HasValue && startedAt.Value <= now ? startedAt.Value : now,
                    CompletedAt = finished ? now : (DateTime?)null,
                };
                Write(new JournalEntry { Kind = JournalEntry.KindResult, Result = r });
                return r;
            }
        }

        /// <summary>Returns the latest non-deleted test result for a device, test, and optional department.</summary>
        public TestResultRecord GetLatestTestResult(string deviceId, string testId, string department = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(testId)) return null;
            lock (_sync)
            {
                return _allResults
                    .Where(r => !r.Deleted && r.DeviceId == deviceId && r.TestId == testId &&
                                (department == null || string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue)
                    .FirstOrDefault();
            }
        }

        /// <summary>Returns the chronological history of all runs of a test on a device, newest first.</summary>
        public List<TestResultRecord> GetTestHistory(string deviceId, string testId, string department = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || string.IsNullOrWhiteSpace(testId)) return new List<TestResultRecord>();
            lock (_sync)
            {
                return _allResults
                    .Where(r => !r.Deleted && r.DeviceId == deviceId && r.TestId == testId &&
                                (department == null || string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue)
                    .ToList();
            }
        }

        /// <summary>Deterministic device id for a physical laptop ("bbt-" + 32 hex of its identity fingerprint).</summary>
        public static string StableDeviceId(DeviceIdentity id)
        {
            string fp = id?.Fingerprint;
            if (string.IsNullOrEmpty(fp)) return Guid.NewGuid().ToString("N");
            return "bbt-" + (fp.Length > 32 ? fp.Substring(0, 32) : fp);
        }

        /// <summary>
        /// Restores history for this laptop (from the USB carry file or the server) after the local store was
        /// lost, e.g. by a clean Windows install. Only records not already present are appended; ids, times,
        /// operators and results are kept exactly; they are attached to <paramref name="deviceId"/>.
        /// Returns how many records were restored.
        /// </summary>
        public int ImportHistory(string deviceId, IEnumerable<TestResultRecord> records)
        {
            if (string.IsNullOrWhiteSpace(deviceId) || records == null) return 0;
            lock (_sync)
            {
                if (!_devices.ContainsKey(deviceId)) throw new InvalidOperationException("Unknown device.");
                var known = new HashSet<string>(_allResults.Select(r => r.TestResultId));
                int n = 0;
                foreach (var r in records.Where(r => r != null && !string.IsNullOrEmpty(r.TestResultId) && !string.IsNullOrEmpty(r.TestId))
                                         .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue))
                {
                    if (!known.Add(r.TestResultId)) continue;
                    if (Array.IndexOf(ResultStatuses, r.Status) < 0) continue;
                    var copy = Clone(r);
                    copy.DeviceId = deviceId;
                    copy.InspectionId = null;
                    Write(new JournalEntry { Kind = JournalEntry.KindResult, Result = copy });
                    n++;
                }
                return n;
            }
        }

        /// <summary>The complete, chronological, non-deleted history of a laptop (every department, every event).</summary>
        public List<TestResultRecord> GetDeviceHistory(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return new List<TestResultRecord>();
            lock (_sync)
            {
                return _allResults.Where(r => !r.Deleted && r.DeviceId == deviceId)
                                  .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).ToList();
            }
        }

        /// <summary>
        /// 2.15: every row of a laptop in the order of the journal, deleted ones included (marked <c>Deleted</c>, content
        /// as recorded). For the upload of test records to the Hub; screens use <see cref="GetDeviceHistory"/>.
        /// </summary>
        public List<TestResultRecord> GetDeviceRows(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return new List<TestResultRecord>();
            lock (_sync) return _allResults.Where(r => r.DeviceId == deviceId).Select(r => Clone(r)).ToList();
        }

        /// <summary>Returns all latest results across tests for a device in a department.</summary>
        public List<TestResultRecord> GetLatestDepartmentResults(string deviceId, string department = null)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return new List<TestResultRecord>();
            lock (_sync)
            {
                return _allResults
                    .Where(r => !r.Deleted && r.DeviceId == deviceId &&
                                (department == null || string.Equals(r.Department, department, StringComparison.OrdinalIgnoreCase)))
                    .GroupBy(r => r.TestId)
                    .Select(g => g.OrderByDescending(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).First())
                    .ToList();
            }
        }

        /// <summary>Admin delete: flags a test record as deleted. Normal technicians cannot call this without admin PIN.</summary>
        public bool DeleteTestResult(string testResultId)
        {
            if (string.IsNullOrWhiteSpace(testResultId)) return false;
            lock (_sync)
            {
                var existing = _allResults.FirstOrDefault(r => r.TestResultId == testResultId && !r.Deleted);
                if (existing == null) return false;
                // The final QC decision is the gate record: never deletable (a new decision supersedes it).
                if (Testing.LifecycleEvents.IsStageEvent(existing.TestId) || Testing.LifecycleEvents.IsEvidence(existing.TestId)) return false;
                var tombstone = Clone(existing);
                tombstone.Deleted = true;
                Write(new JournalEntry { Kind = JournalEntry.KindResult, Result = tombstone });
                return true;
            }
        }

        /// <summary>Finishes an inspection. It becomes immutable history.</summary>
        public InspectionRecord CompleteInspection(string inspectionId, string overallStatus)
        {
            if (overallStatus != "PASS" && overallStatus != "FAIL" && overallStatus != "INCOMPLETE")
                throw new ArgumentException("Unknown overall result: " + overallStatus, nameof(overallStatus));
            lock (_sync)
            {
                var insp = Clone(RequireOpen(inspectionId));
                var now = _clock();
                insp.Status = InspectionStatus.Completed;
                insp.OverallStatus = overallStatus;
                insp.CompletedAt = now;
                insp.UpdatedAt = now;
                Write(new JournalEntry { Kind = JournalEntry.KindInspection, Inspection = insp });
                // Future ITMS sync bookkeeping (no network activity).
                Write(new JournalEntry
                {
                    Kind = JournalEntry.KindSync,
                    Sync = NewSyncRecord(SyncEntity.Inspection, inspectionId, now),
                });
                return insp;
            }
        }

        /// <summary>Closes an unfinished inspection that will not be resumed. It is KEPT as history.</summary>
        public InspectionRecord AbandonInspection(string inspectionId)
        {
            lock (_sync)
            {
                var insp = Clone(RequireOpen(inspectionId));
                insp.Status = InspectionStatus.Abandoned;
                insp.OverallStatus = "INCOMPLETE";
                insp.UpdatedAt = _clock();
                Write(new JournalEntry { Kind = JournalEntry.KindInspection, Inspection = insp });
                return insp;
            }
        }

        public InspectionRecord GetInspection(string inspectionId)
        {
            if (inspectionId == null) return null;
            lock (_sync) return _inspections.TryGetValue(inspectionId, out var i) ? i : null;
        }

        public List<TestResultRecord> GetResults(string inspectionId)
        {
            if (inspectionId == null) return new List<TestResultRecord>();
            lock (_sync)
                return _results.TryGetValue(inspectionId, out var map) ? map.Values.ToList() : new List<TestResultRecord>();
        }

        /// <summary>All inspections of a device, newest first, with their results.</summary>
        public List<InspectionView> GetHistory(string deviceId)
        {
            lock (_sync)
                return _inspections.Values.Where(i => i.DeviceId == deviceId)
                    .OrderByDescending(i => i.StartedAt).ThenByDescending(i => i.Number)
                    .Select(i => new InspectionView { Inspection = i, Results = GetResults(i.InspectionId) })
                    .ToList();
        }

        public List<SyncRecord> SyncRecords { get { lock (_sync) return _sync2.Values.ToList(); } }

        // ---- ITMS transmission state (bookkeeping only; no network code exists) ----

        /// <summary>The latest transmission record of an entity, or null when none exists yet.</summary>
        public SyncRecord GetSyncRecord(string entityType, string entityId)
        {
            if (entityType == null || entityId == null) return null;
            lock (_sync) return FindSync(entityType, entityId);
        }

        /// <summary>Chronological submission history of an entity (newest first). Never deletes past records.</summary>
        public List<SyncRecord> GetSyncHistory(string entityType, string entityId)
        {
            if (entityType == null || entityId == null) return new List<SyncRecord>();
            lock (_sync)
            {
                return _sync2.Values
                    .Where(r => r.EntityType == entityType && r.EntityId == entityId)
                    .OrderByDescending(r => r.UpdatedAt ?? r.LastAttemptAt ?? DateTime.MinValue)
                    .ToList();
            }
        }

        /// <summary>The transmission record of a device; created in state LOCAL on first use.</summary>
        public SyncRecord GetOrCreateDeviceSync(string deviceId)
        {
            lock (_sync)
            {
                if (deviceId == null || !_devices.ContainsKey(deviceId)) throw new InvalidOperationException("Unknown device.");
                var existing = FindSync(SyncEntity.Device, deviceId);
                if (existing != null) return existing;
                var r = NewSyncRecord(SyncEntity.Device, deviceId, _clock());
                Write(new JournalEntry { Kind = JournalEntry.KindSync, Sync = r });
                return r;
            }
        }

        /// <summary>
        /// Creates a new submission record for a laptop that was already submitted, allowing multiple
        /// submissions over time without deleting or overwriting previous submissions.
        /// </summary>
        public SyncRecord CreateNewDeviceSync(string deviceId)
        {
            lock (_sync)
            {
                if (deviceId == null || !_devices.ContainsKey(deviceId)) throw new InvalidOperationException("Unknown device.");
                var r = NewSyncRecord(SyncEntity.Device, deviceId, _clock());
                Write(new JournalEntry { Kind = JournalEntry.KindSync, Sync = r });
                return r;
            }
        }

        /// <summary>
        /// Moves a transmission record to a new state (persisted immediately). Only the transitions of
        /// <see cref="TransmissionState"/> are allowed; ITMS_RECEIVED needs the ITMS receipt.
        /// Marking an entity READY_TO_SEND from LOCAL creates the request id of the send operation.
        /// </summary>
        public SyncRecord TransitionSync(string syncId, string to, string error = null, string receipt = null)
        {
            lock (_sync)
            {
                if (syncId == null || !_sync2.TryGetValue(syncId, out var current)) throw new InvalidOperationException("Unknown transmission record.");
                // A new send operation gets a new request id; retries keep the existing one.
                string requestId = current.SyncStatus == TransmissionState.Local && to == TransmissionState.ReadyToSend
                    ? Integration.ItmsSubmission.NewRequestId() : null;
                var next = TransmissionState.Transition(current, to, _clock(), error, receipt, requestId);
                Write(new JournalEntry { Kind = JournalEntry.KindSync, Sync = next });
                return next;
            }
        }

        private SyncRecord FindSync(string entityType, string entityId) =>
            _sync2.Values
                .Where(r => r.EntityType == entityType && r.EntityId == entityId)
                .OrderByDescending(r => r.UpdatedAt ?? r.LastAttemptAt ?? DateTime.MinValue)
                .FirstOrDefault();

        private static SyncRecord NewSyncRecord(string entityType, string entityId, DateTime now) => new SyncRecord
        {
            SyncId = Guid.NewGuid().ToString("N"),
            EntityType = entityType,
            EntityId = entityId,
            SyncStatus = TransmissionState.Local,
            UpdatedAt = now,
        };

        // ---- Wi-Fi provisioning state of this laptop (no passwords) ----

        public WifiProvisionRecord GetWifiState(string ssid)
        {
            if (string.IsNullOrEmpty(ssid)) return null;
            lock (_sync) return _wifi.TryGetValue(ssid, out var w) ? w : null;
        }

        public void SetWifiState(WifiProvisionRecord record)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            if (string.IsNullOrEmpty(record.Ssid)) throw new ArgumentException("A provisioning record needs an SSID.", nameof(record));
            lock (_sync) Write(new JournalEntry { Kind = JournalEntry.KindWifi, Wifi = record });
        }

        // ---- helpers ----

        private InspectionRecord RequireOpen(string inspectionId)
        {
            if (inspectionId == null || !_inspections.TryGetValue(inspectionId, out var insp)) throw new InvalidOperationException("Unknown inspection.");
            if (!insp.IsOpen) throw new InvalidOperationException("This inspection is completed and can no longer be changed.");
            return insp;
        }

        private static T Clone<T>(T value) => Json.FromBytes<T>(Json.ToBytes(value));
    }
}
