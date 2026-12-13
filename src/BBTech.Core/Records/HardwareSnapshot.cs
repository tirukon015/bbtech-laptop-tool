using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using BBTech.Core.Models;
using BBTech.Core.Security;

namespace BBTech.Core.Records
{
    /// <summary>The identifiers sent with a snapshot or a claim. The Hub derives the laptop identity from them itself.</summary>
    public sealed class SnapshotLaptop
    {
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string SystemUuid { get; set; }
        public string BoardSerial { get; set; }
        public string AssetTag { get; set; }

        /// <summary>True when the Hub can recognise this laptop from what was read.</summary>
        public bool IsIdentified => LaptopIdentityKey.From(Manufacturer, SerialNumber, SystemUuid, BoardSerial).IsVerified;

        public static SnapshotLaptop From(DetectionResult d)
        {
            var s = d?.System;
            return new SnapshotLaptop
            {
                Manufacturer = Clean(s?.RawManufacturer), Model = Clean(s?.RawModel), SerialNumber = Clean(s?.SerialNumber),
                SystemUuid = Clean(s?.SystemUuid), BoardSerial = Clean(s?.BoardSerial), AssetTag = Clean(s?.FirmwareAssetTag),
            };
        }

        /// <summary>Missing values and firmware placeholders are sent as null, never as invented text.</summary>
        private static string Clean(string v) => string.IsNullOrWhiteSpace(v) || Parsing.BrandCatalog.IsPlaceholder(v) ? null : v.Trim();

        public Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["manufacturer"] = Clean(Manufacturer), ["model"] = Clean(Model), ["serial_number"] = Clean(SerialNumber),
            ["system_uuid"] = Clean(SystemUuid), ["board_serial"] = Clean(BoardSerial), ["asset_tag"] = Clean(AssetTag),
        };
    }

    /// <summary>One hardware snapshot exactly as it is uploaded. The inventory text is never re-written after its hash was taken.</summary>
    public sealed class HardwareSnapshot
    {
        public const string Schema = "bbtech.hardware-snapshot/1";

        public Guid SnapshotId { get; private set; }
        public string CapturedAt { get; private set; }
        public string Stage { get; private set; }
        public string CollectorVersion { get; private set; }
        public string InspectionId { get; private set; }
        public string ScanRequestId { get; private set; }
        public Dictionary<string, object> Laptop { get; private set; }
        public string InventoryJson { get; private set; }
        public string Sha256 { get; private set; }

        public static HardwareSnapshot Create(TechnicalInventory inventory, SnapshotLaptop laptop, string inspectionId = null, string scanRequestId = null, Guid? id = null)
        {
            if (inventory == null) throw new ArgumentNullException(nameof(inventory));
            string json = inventory.ToJson();
            return new HardwareSnapshot
            {
                SnapshotId = id ?? Guid.NewGuid(),
                CapturedAt = RecordTime.Utc(inventory.CapturedAt == default(DateTime) ? DateTime.UtcNow : inventory.CapturedAt),
                Stage = inventory.Stage ?? "", CollectorVersion = inventory.ToolVersion ?? "",
                InspectionId = Uuid(inspectionId), ScanRequestId = Uuid(scanRequestId),
                Laptop = (laptop ?? new SnapshotLaptop()).ToMap(), InventoryJson = json, Sha256 = Hash(json),
            };
        }

        /// <summary>The UUID in its usual form (existing inspection ids are stored without dashes); null when it is not one.</summary>
        private static string Uuid(string id) => Guid.TryParse(id, out var g) ? g.ToString("D") : null;

        public static string Hash(string inventoryJson) => CanonicalJson.Sha256Hex(new UTF8Encoding(false).GetBytes(inventoryJson ?? ""));

        public string ToJson() => CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schema"] = Schema, ["snapshot_id"] = SnapshotId.ToString("D"), ["captured_at"] = CapturedAt, ["stage"] = Stage,
            ["collector_version"] = CollectorVersion, ["inspection_id"] = InspectionId, ["scan_request_id"] = ScanRequestId,
            ["laptop"] = Laptop, ["inventory_json"] = InventoryJson, ["sha256"] = Sha256,
        });

        /// <summary>Reads a stored snapshot. Throws <see cref="FormatException"/> when it is damaged or its hash does not match.</summary>
        public static HardwareSnapshot FromJson(string json)
        {
            var m = CanonicalJson.Parse(json) as Dictionary<string, object> ?? throw new FormatException("A hardware snapshot must be an object.");
            if (CanonicalJson.Str(m, "schema") != Schema) throw new FormatException("Unsupported hardware snapshot schema.");
            if (!Guid.TryParse(CanonicalJson.Str(m, "snapshot_id"), out var id)) throw new FormatException("The snapshot has no valid id.");
            string inventory = CanonicalJson.Str(m, "inventory_json"), sha = CanonicalJson.Str(m, "sha256");
            if (string.IsNullOrEmpty(inventory) || Hash(inventory) != sha) throw new FormatException("The snapshot does not match its SHA-256.");
            return new HardwareSnapshot
            {
                SnapshotId = id, CapturedAt = CanonicalJson.Str(m, "captured_at"), Stage = CanonicalJson.Str(m, "stage"), CollectorVersion = CanonicalJson.Str(m, "collector_version"),
                InspectionId = CanonicalJson.Str(m, "inspection_id"), ScanRequestId = CanonicalJson.Str(m, "scan_request_id"),
                Laptop = CanonicalJson.Obj(m, "laptop"), InventoryJson = inventory, Sha256 = sha,
            };
        }
    }

    public static class SnapshotState
    {
        public const string Queued = "QUEUED";
        public const string Sent = "SENT";
        /// <summary>The Hub refused it for good (bad content, or another snapshot has this id). The file is kept.</summary>
        public const string Refused = "REFUSED";
    }

    /// <summary>A snapshot on the USB with its upload state.</summary>
    public sealed class StoredSnapshot
    {
        public HardwareSnapshot Snapshot { get; internal set; }
        public string Path { get; internal set; }
        public string State { get; internal set; } = SnapshotState.Queued;
        public int Attempts { get; internal set; }
        public string LastAttemptAt { get; internal set; }
        public string LastError { get; internal set; }
        public string LaptopId { get; internal set; }
        public string ReceivedAt { get; internal set; }

        /// <summary>The same waiting times as inspection uploads: 1, 2, 4 … up to 30 minutes after each failure in a row.</summary>
        public bool Due(DateTime nowUtc)
        {
            if (State != SnapshotState.Queued) return false;
            if (Attempts == 0 || !RecordTime.TryParse(LastAttemptAt, out var last)) return true;
            if (nowUtc < last) return true;   // the laptop's clock was set back
            return nowUtc >= last.AddMinutes(Math.Min(30, Math.Pow(2, Math.Min(Attempts, 6) - 1)));
        }
    }

    /// <summary>
    /// The queue of hardware snapshots on the USB: <c>hardware-snapshots\&lt;id&gt;.json</c> is written once and never
    /// changed; <c>&lt;id&gt;.state.json</c> holds the upload state. A damaged file is moved to quarantine, never deleted.
    /// </summary>
    public sealed class HardwareSnapshotStore
    {
        public const string Folder = "hardware-snapshots";
        private const string StateSuffix = ".state.json";
        private static readonly object Gate = new object();

        private readonly string _root;
        private readonly Func<DateTime> _clock;
        public string Dir => System.IO.Path.Combine(_root, Folder);

        public HardwareSnapshotStore(string root, Func<DateTime> clock = null)
        {
            if (string.IsNullOrWhiteSpace(root)) throw new ArgumentException("A data folder is required.", nameof(root));
            _root = root;
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        private static byte[] Utf8(string s) => new UTF8Encoding(false).GetBytes(s);
        private static string StatePath(string path) => path.Substring(0, path.Length - ".json".Length) + StateSuffix;

        /// <summary>Saves a snapshot and reads it back. Saving the same one again is harmless; different content under its id is refused.</summary>
        public StoredSnapshot Save(HardwareSnapshot snapshot)
        {
            if (snapshot == null) throw new ArgumentNullException(nameof(snapshot));
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                string path = System.IO.Path.Combine(Dir, snapshot.SnapshotId.ToString("D") + ".json");
                if (File.Exists(path))
                {
                    var existing = Load(path);
                    if (existing.Snapshot.Sha256 != snapshot.Sha256) throw new InvalidOperationException("A different snapshot is already saved under this id.");
                    return existing;
                }
                SafeFile.WriteAllBytesAtomic(path, Utf8(snapshot.ToJson()));
                var stored = Load(path);
                if (stored.Snapshot.Sha256 != snapshot.Sha256) throw new IOException("The snapshot read back from the USB does not match what was written.");
                return stored;
            }
        }

        private static StoredSnapshot Load(string path)
        {
            var s = new StoredSnapshot { Snapshot = HardwareSnapshot.FromJson(File.ReadAllText(path, Encoding.UTF8)), Path = path };
            string sp = StatePath(path);
            if (!File.Exists(sp)) return s;
            try
            {
                var m = CanonicalJson.Parse(File.ReadAllText(sp, Encoding.UTF8)) as Dictionary<string, object>;
                // A state that belongs to other content proves nothing: the snapshot is sent again (the Hub answers 200).
                if (m == null || CanonicalJson.Str(m, "sha256") != s.Snapshot.Sha256) return s;
                string state = CanonicalJson.Str(m, "state");
                s.State = state == SnapshotState.Sent || state == SnapshotState.Refused ? state : SnapshotState.Queued;
                s.Attempts = (int)Math.Max(0, Math.Min(int.MaxValue, CanonicalJson.Int(m, "attempts") ?? 0));
                s.LastAttemptAt = CanonicalJson.Str(m, "last_attempt_at");
                s.LastError = CanonicalJson.Str(m, "last_error");
                s.LaptopId = CanonicalJson.Str(m, "laptop_id");
                s.ReceivedAt = CanonicalJson.Str(m, "received_at");
            }
            catch (FormatException) { }
            return s;
        }

        private void SaveState(StoredSnapshot s)
        {
            lock (Gate) SafeFile.WriteAllBytesAtomic(StatePath(s.Path), Utf8(CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["sha256"] = s.Snapshot.Sha256, ["state"] = s.State, ["attempts"] = (long)s.Attempts, ["last_attempt_at"] = s.LastAttemptAt,
                ["last_error"] = s.LastError, ["laptop_id"] = s.LaptopId, ["received_at"] = s.ReceivedAt,
            })));
        }

        /// <summary>Every readable snapshot, oldest first.</summary>
        public List<StoredSnapshot> All()
        {
            var list = new List<StoredSnapshot>();
            lock (Gate)
            {
                if (!Directory.Exists(Dir)) return list;
                foreach (string f in Directory.GetFiles(Dir, "*.json").Where(f => !f.EndsWith(StateSuffix, StringComparison.OrdinalIgnoreCase)))
                {
                    try { list.Add(Load(f)); }
                    catch (FormatException ex) { Quarantine(f, ex.Message); }
                    catch (IOException) { }                  // unreadable right now (e.g. the stick was pulled); tried again later
                    catch (UnauthorizedAccessException) { }
                }
            }
            return list.OrderBy(s => s.Snapshot.CapturedAt, StringComparer.Ordinal).ThenBy(s => s.Snapshot.SnapshotId).ToList();
        }

        private void Quarantine(string path, string reason)
        {
            try
            {
                string dir = System.IO.Path.Combine(_root, UsbRecordStore.QuarantineFolder);
                Directory.CreateDirectory(dir);
                string target = System.IO.Path.Combine(dir, _clock().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 6) + "-" + System.IO.Path.GetFileName(path));
                File.Move(path, target);
                File.WriteAllText(target + ".reason.txt", reason ?? "", new UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public int PendingCount() => All().Count(s => s.State != SnapshotState.Sent);

        public void MarkSent(StoredSnapshot s, string laptopId, string receivedAt)
        {
            s.State = SnapshotState.Sent; s.LastAttemptAt = RecordTime.Utc(_clock()); s.LastError = null; s.LaptopId = laptopId; s.ReceivedAt = receivedAt;
            SaveState(s);
        }

        public void MarkFailed(StoredSnapshot s, string error, bool permanent)
        {
            if (permanent) s.State = SnapshotState.Refused;
            s.Attempts++; s.LastAttemptAt = RecordTime.Utc(_clock()); s.LastError = Short(error);
            SaveState(s);
        }

        private static string Short(string t) => string.IsNullOrEmpty(t) || t.Length <= 300 ? t : t.Substring(0, 300);

        /// <summary>Removes local copies the Hub has confirmed and that are older than the retention period. Nothing else is removed.</summary>
        public int Cleanup(RetentionPolicy policy)
        {
            int removed = 0;
            DateTime cutoff = _clock().AddDays(-(policy ?? new RetentionPolicy()).KeepDays);
            foreach (var s in All().Where(x => x.State == SnapshotState.Sent))
            {
                if (!RecordTime.TryParse(s.Snapshot.CapturedAt, out var at) || at >= cutoff) continue;
                lock (Gate)
                {
                    File.Delete(s.Path);
                    foreach (var f in new[] { s.Path + ".bak", StatePath(s.Path), StatePath(s.Path) + ".bak" }) if (File.Exists(f)) File.Delete(f);
                }
                removed++;
            }
            return removed;
        }
    }

    public enum ScanDecision { Run, Expired, NotAllowed }

    /// <summary>
    /// A request from the Hub to collect the hardware information again. It carries no command, path or script: the only
    /// operation this app knows is HARDWARE_SCAN, which runs the app's own collector.
    /// </summary>
    public sealed class ScanRequest
    {
        public const string HardwareScan = "HARDWARE_SCAN";

        public string RequestId { get; private set; }
        public string Operation { get; private set; }
        public DateTime? ExpiresAtUtc { get; private set; }
        /// <summary>Who asked, as plain text for the notice.</summary>
        public string RequestedBy { get; private set; }
        /// <summary>This laptop's clock minus the Hub's, so a wrong laptop clock cannot expire or revive a request.</summary>
        public TimeSpan ClockOffset { get; private set; }

        /// <summary>Reads the request; null when it has no usable id (then there is nothing to answer).</summary>
        public static ScanRequest FromMap(Dictionary<string, object> m, TimeSpan clockOffset = default(TimeSpan))
        {
            if (m == null || !Guid.TryParse(CanonicalJson.Str(m, "request_id"), out var id)) return null;
            DateTime? expires = null;
            if (DateTimeOffset.TryParse(CanonicalJson.Str(m, "expires_at"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var e)) expires = e.UtcDateTime;
            string by = new string((CanonicalJson.Str(m, "requested_by") ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
            return new ScanRequest
            {
                RequestId = id.ToString("D"), Operation = CanonicalJson.Str(m, "operation") ?? "", ExpiresAtUtc = expires,
                RequestedBy = by.Length == 0 ? "An administrator" : by.Length > 80 ? by.Substring(0, 80) : by, ClockOffset = clockOffset,
            };
        }

        /// <summary>An unknown operation is refused before anything else; a request without a readable expiry counts as expired.</summary>
        public ScanDecision Decide(DateTime localUtcNow) =>
            !string.Equals(Operation, HardwareScan, StringComparison.Ordinal) ? ScanDecision.NotAllowed
            : ExpiresAtUtc == null || localUtcNow - ClockOffset >= ExpiresAtUtc.Value ? ScanDecision.Expired : ScanDecision.Run;
    }
}
