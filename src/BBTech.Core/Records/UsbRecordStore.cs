using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BBTech.Core.Security;

namespace BBTech.Core.Records
{
    /// <summary>What the USB knows about its own registration. Stored as usb.json; contains no secret.</summary>
    public sealed class UsbRegistrationInfo
    {
        public const string Schema = "bbtech-usb-registration/1";
        public UsbRegistrationId RegistrationId { get; set; }
        public int Generation { get; set; } = 1;
        public string Label { get; set; } = "";
        /// <summary>UTC time the registration was written to this USB.</summary>
        public string RegisteredAt { get; set; }

        public UsbSource Source => new UsbSource(RegistrationId, Generation);

        public string ToJson() => CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schema"] = Schema, ["registration_id"] = RegistrationId.ToString(), ["generation"] = (long)Generation,
            ["label"] = Label ?? "", ["registered_at"] = RegisteredAt,
        });

        public static UsbRegistrationInfo FromJson(string json)
        {
            var m = CanonicalJson.Parse(json) as Dictionary<string, object> ?? throw new FormatException("usb.json must be an object.");
            if (CanonicalJson.Str(m, "schema") != Schema) throw new FormatException("usb.json: unsupported schema.");
            if (!UsbRegistrationId.TryParse(CanonicalJson.Str(m, "registration_id"), out var id)) throw new FormatException("usb.json: invalid registration id.");
            long gen = CanonicalJson.Int(m, "generation") ?? 0;
            if (gen < 1 || gen > int.MaxValue) throw new FormatException("usb.json: invalid generation.");
            return new UsbRegistrationInfo { RegistrationId = id, Generation = (int)gen, Label = CanonicalJson.Str(m, "label") ?? "", RegisteredAt = CanonicalJson.Str(m, "registered_at") };
        }
    }

    /// <summary>One inspection revision on the USB, with its delivery ledger.</summary>
    public sealed class StoredInspection
    {
        public SealedInspection Record { get; internal set; }
        public DeliveryLedger Ledger { get; internal set; }
        public string RecordPath { get; internal set; }
        public string LedgerPath { get; internal set; }
        public DeliveryStatus Status => Ledger.Status();
        public InspectionId InspectionId => Ledger.InspectionId;
        public int Revision => Ledger.Revision;
    }

    /// <summary>A file in the records folder that could not be read or whose hash does not match.</summary>
    public sealed class DamagedRecordFile
    {
        public string Path { get; set; }
        public string Problem { get; set; }
    }

    /// <summary>
    /// The authoritative local store of inspections, on the USB itself (not on the laptop being inspected).
    ///
    /// Layout under the data folder:
    ///   usb.json                                    registration (no secret)
    ///   records\yyyy\MM\&lt;inspection-id&gt;.r&lt;rev&gt;.json         sealed envelope, never rewritten
    ///   records\yyyy\MM\&lt;inspection-id&gt;.r&lt;rev&gt;.ledger.json  delivery history, append-only in content
    ///   quarantine\                                 damaged files moved aside, never deleted
    ///
    /// Records are stored as readable canonical JSON protected by their SHA-256, not encrypted: an at-rest key
    /// would have to live in the EXE on the same stick, which protects nothing, and offline JSON export and
    /// QR must work from the USB alone. See docs/platform/DECISIONS.md D7.
    /// </summary>
    public sealed class UsbRecordStore
    {
        public const string RegistrationFile = "usb.json";
        public const string RecordsFolder = "records";
        public const string QuarantineFolder = "quarantine";
        private const string LedgerSuffix = ".ledger.json";

        private readonly object _lock = new object();
        private readonly Func<DateTime> _clock;

        public string Root { get; }
        public string RecordsDir => Path.Combine(Root, RecordsFolder);
        public string QuarantineDir => Path.Combine(Root, QuarantineFolder);

        public UsbRecordStore(string root, Func<DateTime> clock = null)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("A data folder is required.", nameof(root));
            Root = root;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        // ------------------------------------------------------------------ registration

        public UsbRegistrationInfo ReadRegistration()
        {
            string p = Path.Combine(Root, RegistrationFile);
            if (!File.Exists(p)) return null;
            try { return UsbRegistrationInfo.FromJson(File.ReadAllText(p, Encoding.UTF8)); }
            catch (FormatException) { return null; }
        }

        public void WriteRegistration(UsbRegistrationInfo info)
        {
            if (info == null || info.RegistrationId.IsEmpty) throw new ArgumentException("A registration id is required.", nameof(info));
            Directory.CreateDirectory(Root);
            if (string.IsNullOrEmpty(info.RegisteredAt)) info.RegisteredAt = RecordTime.Utc(_clock());
            SafeFile.WriteAllBytesAtomic(Path.Combine(Root, RegistrationFile), Utf8(info.ToJson()));
        }

        // ------------------------------------------------------------------ remote configuration

        public const string ConfigFile = "remote-config.json";

        /// <summary>The configuration last received from the bbtech Inspection Hub, or null (defaults apply).</summary>
        public EffectiveConfig ReadConfig()
        {
            string p = Path.Combine(Root, ConfigFile);
            try { return File.Exists(p) ? EffectiveConfig.FromJson(File.ReadAllText(p, Encoding.UTF8)) : null; }
            catch (IOException) { return null; }
        }

        public void WriteConfig(EffectiveConfig config)
        {
            Directory.CreateDirectory(Root);
            SafeFile.WriteAllBytesAtomic(Path.Combine(Root, ConfigFile), Utf8(config.ToJson()));
        }

        public const string DirectoryFile = "staff-directory.json";

        /// <summary>The Hub's departments and employees as last received and verified, or null.</summary>
        public StaffDirectory ReadDirectory()
        {
            string p = Path.Combine(Root, DirectoryFile);
            try { return File.Exists(p) ? StaffDirectory.FromJson(File.ReadAllText(p, Encoding.UTF8)) : null; }
            catch (IOException) { return null; }
            catch (FormatException) { return null; }
        }

        public void WriteDirectory(StaffDirectory directory)
        {
            Directory.CreateDirectory(Root);
            SafeFile.WriteAllBytesAtomic(Path.Combine(Root, DirectoryFile), Utf8(directory.ToJson()));
        }

        public const string TestDefinitionsFile = "test-definitions.json";

        /// <summary>The Hub's test definitions (General Testing and departmental checklists) as last received, or null.</summary>
        public TestDefinitionSet ReadTestDefinitions()
        {
            string p = Path.Combine(Root, TestDefinitionsFile);
            try { return File.Exists(p) ? TestDefinitionSet.FromJson(File.ReadAllText(p, Encoding.UTF8)) : null; }
            catch (IOException) { return null; }
            catch (FormatException) { return null; }
            catch (ArgumentException) { return null; }
        }

        public void WriteTestDefinitions(TestDefinitionSet set)
        {
            Directory.CreateDirectory(Root);
            SafeFile.WriteAllBytesAtomic(Path.Combine(Root, TestDefinitionsFile), Utf8(set.ToJson()));
        }

        // ------------------------------------------------------------------ before formatting

        /// <summary>
        /// What would be lost if this USB were erased now. Only a record with a verified server receipt is
        /// recoverable; everything else exists only here.
        /// </summary>
        public FormatReadiness FormatReadiness()
        {
            var all = All(out var damaged);
            var unbacked = all.Where(x => x.Status.Backup != BackupState.Verified).ToList();
            var backedAt = all.SelectMany(x => x.Ledger.Events).Where(e => e.Type == DeliveryEventType.BackupVerified && !string.IsNullOrEmpty(e.At)).Select(e => e.At).ToList();
            return new FormatReadiness
            {
                Registration = ReadRegistration(),
                TotalRecords = all.Count,
                OnUsb = all.Count(x => !x.Status.LocalCopyCleaned),
                BackedUp = all.Count - unbacked.Count,
                NotBackedUp = unbacked.Count,
                Damaged = damaged.Count,
                LastBackupAt = backedAt.Count == 0 ? null : backedAt.OrderBy(x => x, StringComparer.Ordinal).Last(),
                SnapshotsNotSent = new HardwareSnapshotStore(Root, _clock).PendingCount(),
                LocalOnly = unbacked.Select(x => x.Record.InspectionId + " r" + x.Record.Revision + " (" + x.Record.Document.CompletedAt + ")").ToList(),
            };
        }

        // ------------------------------------------------------------------ paths

        private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);

        private static string BaseName(InspectionId id, int revision) => id + ".r" + revision.ToString(CultureInfo.InvariantCulture);

        private string FolderFor(SealedInspection s)
        {
            var doc = s.Document;
            DateTime when = RecordTime.TryParse(doc.CompletedAt, out DateTime t) ? t : _clock();
            return Path.Combine(RecordsDir, when.ToString("yyyy", CultureInfo.InvariantCulture), when.ToString("MM", CultureInfo.InvariantCulture));
        }

        private IEnumerable<string> RecordFiles() =>
            Directory.Exists(RecordsDir)
                ? Directory.EnumerateFiles(RecordsDir, "*.json", SearchOption.AllDirectories).Where(f => !f.EndsWith(LedgerSuffix, StringComparison.OrdinalIgnoreCase))
                : Enumerable.Empty<string>();

        private string FindRecordFile(InspectionId id, int revision)
        {
            string name = BaseName(id, revision) + ".json";
            return RecordFiles().FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
        }

        private static string LedgerPathFor(string recordPath) => recordPath.Substring(0, recordPath.Length - ".json".Length) + LedgerSuffix;

        // ------------------------------------------------------------------ saving

        /// <summary>
        /// Writes a sealed inspection to the USB, reads it back, checks the hash and only then records
        /// "saved on USB". Saving the same record again is harmless; a different record under the same
        /// id and revision is refused.
        /// </summary>
        public StoredInspection Save(SealedInspection record, string actor)
        {
            if (record == null) throw new ArgumentNullException(nameof(record));
            lock (_lock)
            {
                string existing = FindRecordFile(record.InspectionId, record.Revision);
                if (existing != null)
                {
                    var stored = Load(existing);
                    if (stored.Record.Sha256 != record.Sha256)
                        throw new InvalidOperationException("A different record is already saved as revision " + record.Revision + " of inspection " + record.InspectionId + ".");
                    if (!stored.Status.SavedOnUsb) { stored.Ledger.RecordSavedOnUsb(_clock(), actor); SaveLedger(stored); }
                    return stored;
                }
                if (record.Revision > 1)
                {
                    // The previous revision's file may have been cleaned up; its ledger keeps the hash.
                    string previousHash = PreviousHash(record.InspectionId, record.Revision - 1);
                    if (previousHash == null) throw new InvalidOperationException("Revision " + (record.Revision - 1) + " of this inspection is not on this USB.");
                    if (previousHash != record.Document.SupersedesSha256)
                        throw new InvalidOperationException("This correction does not follow revision " + (record.Revision - 1) + " on this USB.");
                }

                string folder = FolderFor(record);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, BaseName(record.InspectionId, record.Revision) + ".json");
                SafeFile.WriteAllBytesAtomic(path, Utf8(record.ToEnvelopeJson()));

                // Read back from the device: a USB that silently drops writes must not produce "saved".
                var check = SealedInspection.Open(File.ReadAllText(path, Encoding.UTF8));
                if (check.Sha256 != record.Sha256) throw new IOException("The record read back from the USB does not match what was written.");

                var ledger = new DeliveryLedger(record);
                ledger.RecordSavedOnUsb(_clock(), actor);
                var result = new StoredInspection { Record = record, Ledger = ledger, RecordPath = path, LedgerPath = LedgerPathFor(path) };
                SaveLedger(result);
                return result;
            }
        }

        private string PreviousHash(InspectionId id, int revision)
        {
            var found = Find(id, revision);
            if (found != null) return found.Record.Sha256;
            if (!Directory.Exists(RecordsDir)) return null;
            string ledgerPath = Directory.EnumerateFiles(RecordsDir, BaseName(id, revision) + LedgerSuffix, SearchOption.AllDirectories).FirstOrDefault();
            if (ledgerPath == null) return null;
            try { return DeliveryLedger.FromJson(File.ReadAllText(ledgerPath, Encoding.UTF8)).RecordSha256; }
            catch (FormatException) { return null; }
        }

        public void SaveLedger(StoredInspection stored)
        {
            lock (_lock) SafeFile.WriteAllBytesAtomic(stored.LedgerPath, Utf8(stored.Ledger.ToJson()));
        }

        // ------------------------------------------------------------------ reading

        private StoredInspection Load(string recordPath)
        {
            var record = SealedInspection.Open(File.ReadAllText(recordPath, Encoding.UTF8));
            string ledgerPath = LedgerPathFor(recordPath);
            DeliveryLedger ledger = null;
            if (File.Exists(ledgerPath))
            {
                try
                {
                    ledger = DeliveryLedger.FromJson(File.ReadAllText(ledgerPath, Encoding.UTF8));
                    if (ledger.RecordSha256 != record.Sha256 || ledger.InspectionId != record.InspectionId || ledger.Revision != record.Revision) ledger = null;
                }
                catch (FormatException) { ledger = null; }
                if (ledger == null) Quarantine(ledgerPath, "ledger does not belong to its record");
            }
            // A missing or damaged ledger is rebuilt empty: the record exists, so it was saved, but nothing else is assumed.
            if (ledger == null)
            {
                ledger = new DeliveryLedger(record);
                ledger.RecordSavedOnUsb(File.GetLastWriteTimeUtc(recordPath), "recovered");
            }
            return new StoredInspection { Record = record, Ledger = ledger, RecordPath = recordPath, LedgerPath = ledgerPath };
        }

        public StoredInspection Find(InspectionId id, int revision)
        {
            lock (_lock)
            {
                string p = FindRecordFile(id, revision);
                if (p == null) return null;
                try { return Load(p); } catch (FormatException) { return null; }
            }
        }

        /// <summary>The newest revision of one inspection on this USB.</summary>
        public StoredInspection Latest(InspectionId id) =>
            All(out _).Where(s => s.Record.InspectionId == id).OrderByDescending(s => s.Record.Revision).FirstOrDefault();

        /// <summary>
        /// Every readable record. A file that cannot be opened or fails its hash is moved to the quarantine
        /// folder (never deleted) and reported in <paramref name="damaged"/>.
        /// </summary>
        public List<StoredInspection> All(out List<DamagedRecordFile> damaged)
        {
            var list = new List<StoredInspection>();
            damaged = new List<DamagedRecordFile>();
            lock (_lock)
            {
                foreach (string f in RecordFiles().ToList())
                {
                    try { list.Add(Load(f)); }
                    catch (Exception ex) when (ex is FormatException || ex is IOException || ex is InvalidOperationException || ex is ArgumentException || ex is InvalidCastException)
                    {
                        damaged.Add(new DamagedRecordFile { Path = Quarantine(f, ex.Message), Problem = ex.Message });
                    }
                }
            }
            return list.OrderBy(s => s.Record.Document.CompletedAt, StringComparer.Ordinal).ThenBy(s => s.Record.Revision).ToList();
        }

        private string Quarantine(string path, string reason)
        {
            try
            {
                Directory.CreateDirectory(QuarantineDir);
                string target = Path.Combine(QuarantineDir, _clock().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Path.GetFileName(path));
                int n = 1;
                while (File.Exists(target)) target = Path.Combine(QuarantineDir, _clock().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + (n++).ToString(CultureInfo.InvariantCulture) + "-" + Path.GetFileName(path));
                File.Move(path, target);
                File.WriteAllText(target + ".reason.txt", reason ?? "", new UTF8Encoding(false));
                return target;
            }
            catch (IOException) { return path; }
            catch (UnauthorizedAccessException) { return path; }
        }

        /// <summary>
        /// Ledgers whose record file was removed by cleanup. <see cref="StoredInspection.Record"/> is null for these;
        /// they are kept so the USB can still report what happened and knows which hash to accept on restore.
        /// </summary>
        public List<StoredInspection> CleanedLedgers()
        {
            var list = new List<StoredInspection>();
            if (!Directory.Exists(RecordsDir)) return list;
            lock (_lock)
            {
                foreach (string ledgerPath in Directory.EnumerateFiles(RecordsDir, "*" + LedgerSuffix, SearchOption.AllDirectories))
                {
                    string recordPath = ledgerPath.Substring(0, ledgerPath.Length - LedgerSuffix.Length) + ".json";
                    if (File.Exists(recordPath)) continue;
                    try { list.Add(new StoredInspection { Ledger = DeliveryLedger.FromJson(File.ReadAllText(ledgerPath, Encoding.UTF8)), RecordPath = recordPath, LedgerPath = ledgerPath }); }
                    catch (FormatException) { }
                }
            }
            return list;
        }

        /// <summary>Records that still need a verified server backup.</summary>
        public List<StoredInspection> PendingBackup() => All(out _).Where(s => s.Status.Backup != BackupState.Verified).ToList();

        // ------------------------------------------------------------------ storage

        /// <summary>Free and total bytes of the drive the store is on; null when the drive cannot be read.</summary>
        public (long Total, long Free)? DriveSpace()
        {
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Root)));
                return (d.TotalSize, d.AvailableFreeSpace);
            }
            catch (Exception ex) when (ex is IOException || ex is ArgumentException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>
        /// Circular storage: removes local copies of records that the server has verifiably backed up and that
        /// are older than the retention period. Nothing without a verified receipt is ever removed. The ledger is
        /// kept (it is small), so the USB still knows the record existed and where it went.
        /// </summary>
        public CleanupReport Cleanup(RetentionPolicy policy, bool dryRun)
        {
            if (policy == null) throw new ArgumentNullException(nameof(policy));
            var report = new CleanupReport { DryRun = dryRun };
            DateTime cutoff = _clock().AddDays(-policy.KeepDays);
            var records = All(out var damaged);
            foreach (var s in records)
            {
                if (s.Status.LocalCopyCleaned || !File.Exists(s.RecordPath)) continue;
                RecordTime.TryParse(s.Record.Document.CompletedAt, out DateTime completed);
                if (!s.Ledger.EligibleForCleanup(policy.RequireItmsAccepted)) { if (completed < cutoff) report.KeptUnsafe++; continue; }
                if (completed >= cutoff) { report.KeptRecent++; continue; }
                long size = new FileInfo(s.RecordPath).Length;
                report.Removed.Add(s.Record.InspectionId + " r" + s.Record.Revision);
                report.BytesFreed += size;
                if (dryRun) continue;
                s.Ledger.RecordLocalCopyCleaned(_clock(), "older than " + policy.KeepDays + " days", policy.Describe());
                SaveLedger(s);
                File.Delete(s.RecordPath);
                string bak = s.RecordPath + ".bak";
                if (File.Exists(bak)) File.Delete(bak);
            }
            report.Damaged = damaged.Count;
            return report;
        }

        /// <summary>Puts a record fetched from the server back on the USB, after checking it is the one the ledger names.</summary>
        public StoredInspection Restore(SealedInspection fromServer)
        {
            lock (_lock)
            {
                string existing = FindRecordFile(fromServer.InspectionId, fromServer.Revision);
                if (existing != null) return Load(existing);
                string ledgerPath = Directory.Exists(RecordsDir)
                    ? Directory.EnumerateFiles(RecordsDir, BaseName(fromServer.InspectionId, fromServer.Revision) + LedgerSuffix, SearchOption.AllDirectories).FirstOrDefault()
                    : null;
                DeliveryLedger ledger = null;
                if (ledgerPath != null)
                {
                    ledger = DeliveryLedger.FromJson(File.ReadAllText(ledgerPath, Encoding.UTF8));
                    if (ledger.RecordSha256 != fromServer.Sha256) throw new InvalidOperationException("The server copy does not match the hash this USB recorded.");
                }
                string folder = ledgerPath != null ? Path.GetDirectoryName(ledgerPath) : FolderFor(fromServer);
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, BaseName(fromServer.InspectionId, fromServer.Revision) + ".json");
                SafeFile.WriteAllBytesAtomic(path, Utf8(fromServer.ToEnvelopeJson()));
                if (ledger == null) { ledger = new DeliveryLedger(fromServer); }
                var stored = new StoredInspection { Record = fromServer, Ledger = ledger, RecordPath = path, LedgerPath = LedgerPathFor(path) };
                SaveLedger(stored);
                return stored;
            }
        }
    }

    /// <summary>The figures shown before a USB is formatted.</summary>
    public sealed class FormatReadiness
    {
        public UsbRegistrationInfo Registration { get; set; }
        public int TotalRecords { get; set; }
        public int OnUsb { get; set; }
        public int BackedUp { get; set; }
        public int NotBackedUp { get; set; }
        public int Damaged { get; set; }
        public string LastBackupAt { get; set; }
        /// <summary>Hardware snapshots the Hub has not confirmed; formatting loses them, so the person is told (inspections decide SafeToFormat).</summary>
        public int SnapshotsNotSent { get; set; }
        public List<string> LocalOnly { get; set; } = new List<string>();
        /// <summary>Records can be brought back from the server only for a registered USB.</summary>
        public bool RecoveryAvailable => Registration != null && !Registration.RegistrationId.IsEmpty;
        public bool SafeToFormat => NotBackedUp == 0 && Damaged == 0;
    }

    public sealed class RetentionPolicy
    {
        public int KeepDays { get; set; } = 30;
        public bool RequireItmsAccepted { get; set; }
        public string Describe() => "keep " + KeepDays + " days" + (RequireItmsAccepted ? ", ITMS acceptance required" : "") + ", verified server backup required";
    }

    public sealed class CleanupReport
    {
        public bool DryRun { get; set; }
        public List<string> Removed { get; } = new List<string>();
        public long BytesFreed { get; set; }
        /// <summary>Old enough to remove but kept because the server backup (or ITMS acceptance) is not proved.</summary>
        public int KeptUnsafe { get; set; }
        public int KeptRecent { get; set; }
        public int Damaged { get; set; }
    }
}
