using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;

namespace BBTech.Core.Storage
{
    /// <summary>
    /// Health status of a physical drive. Exactly six statuses exist (owner rule): Healthy, Warning,
    /// Critical, Unknown, Not Supported, Read Error. None of them is ever assumed: a status is either
    /// derived from values the drive / Windows reported, or it says why no values are available.
    ///
    /// Numeric values: 0 / 3 / 4 keep their earlier meaning. 1 was "Optimal" and is now Healthy.
    /// 2 ("Good") and 5 ("Failed") are retired; stored TEXT labels from older data ("OPTIMAL", "GOOD",
    /// "FAILED") are still read through <see cref="SsdHealthStatusText.Parse"/>.
    /// </summary>
    public enum SsdHealthStatus
    {
        /// <summary>No health value and no explanation of why it is missing.</summary>
        Unknown = 0,
        /// <summary>Health was measured (or reported Healthy by Windows) and no threshold was reached.</summary>
        Healthy = 1,
        /// <summary>Measured health 50-79 %, wear >= 80 %, or Windows reports Warning.</summary>
        Warning = 3,
        /// <summary>Measured health below 50 %, wear >= 95 %, or Windows reports Unhealthy / Failed.</summary>
        Critical = 4,
        /// <summary>The drive or its storage driver does not provide health values.</summary>
        NotSupported = 6,
        /// <summary>Reading the health values was attempted and failed (access denied, I/O error...).</summary>
        ReadError = 7,
    }

    /// <summary>The display / wire text of <see cref="SsdHealthStatus"/>, and the reader for stored labels.</summary>
    public static class SsdHealthStatusText
    {
        public const string Healthy = "Healthy";
        public const string Warning = "Warning";
        public const string Critical = "Critical";
        public const string Unknown = "Unknown";
        public const string NotSupported = "Not Supported";
        public const string ReadError = "Read Error";

        /// <summary>The six allowed status texts, in severity order for display.</summary>
        public static readonly string[] All = { Healthy, Warning, Critical, Unknown, NotSupported, ReadError };

        public static string Label(SsdHealthStatus status)
        {
            switch (status)
            {
                case SsdHealthStatus.Healthy: return Healthy;
                case SsdHealthStatus.Warning: return Warning;
                case SsdHealthStatus.Critical: return Critical;
                case SsdHealthStatus.NotSupported: return NotSupported;
                case SsdHealthStatus.ReadError: return ReadError;
                default: return Unknown;
            }
        }

        /// <summary>
        /// Reads a stored or reported status text. Accepts the six current labels in any case and the
        /// labels older versions stored ("OPTIMAL" / "GOOD" were the healthy range, "FAILED" was critical),
        /// so earlier history files stay readable. Anything unrecognised (including "" and the old
        /// "Operational" placeholder) is Unknown: it is never promoted to Healthy.
        /// </summary>
        public static SsdHealthStatus Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return SsdHealthStatus.Unknown;
            string t = new string(text.Where(char.IsLetter).ToArray()).ToUpperInvariant();
            switch (t)
            {
                case "HEALTHY":
                case "OPTIMAL":     // legacy label (health 90-100 %)
                case "GOOD":        // legacy label (health 80-89 %)
                    return SsdHealthStatus.Healthy;
                case "WARNING":
                    return SsdHealthStatus.Warning;
                case "CRITICAL":
                case "FAILED":      // legacy label
                case "UNHEALTHY":   // Windows MSFT_PhysicalDisk.HealthStatus wording
                    return SsdHealthStatus.Critical;
                case "NOTSUPPORTED":
                    return SsdHealthStatus.NotSupported;
                case "READERROR":
                    return SsdHealthStatus.ReadError;
                default:
                    return SsdHealthStatus.Unknown;
            }
        }

        /// <summary>Stored / reported text rewritten as one of the six labels ("OPTIMAL" becomes "Healthy").</summary>
        public static string Normalize(string text) => Label(Parse(text));

        /// <summary>
        /// Status from SMART / NVMe health-log numbers the drive itself reported. <paramref name="healthPercent"/>
        /// is null when the drive did not report wear / remaining life: the status then only follows the
        /// critical-warning flags and media errors, and is Unknown when none of those indicate a problem
        /// (an unread health value is never treated as 100 %).
        /// </summary>
        public static SsdHealthStatus FromSmart(int? healthPercent, int criticalWarning, ulong mediaErrors)
        {
            if (criticalWarning != 0 || mediaErrors > 50 || (healthPercent.HasValue && healthPercent.Value < 20)) return SsdHealthStatus.Critical;
            if ((healthPercent.HasValue && healthPercent.Value < 80) || mediaErrors > 0) return SsdHealthStatus.Warning;
            return healthPercent.HasValue ? SsdHealthStatus.Healthy : SsdHealthStatus.Unknown;
        }

        /// <summary>
        /// The status of a drive whose health values could NOT be read, from the explanation the native
        /// reader left in <see cref="StorageDevice.RawHealth"/> ("raw_health_reason"). The reason text is
        /// returned so it can be shown and stored next to the status.
        /// </summary>
        public static SsdHealthStatus WhenNotRead(IDictionary<string, string> rawHealth, out string reason)
        {
            string why = null;
            if (rawHealth != null) rawHealth.TryGetValue("raw_health_reason", out why);
            if (string.IsNullOrWhiteSpace(why))
            {
                reason = "no drive health values were read";
                return SsdHealthStatus.Unknown;
            }
            reason = why.Trim();
            return reason.StartsWith("NOT_SUPPORTED", StringComparison.OrdinalIgnoreCase)
                ? SsdHealthStatus.NotSupported
                : SsdHealthStatus.ReadError;
        }
    }

    /// <summary>
    /// Drive serial matching used before any third-party (HD Sentinel) health value is attached to a
    /// detected drive. A model name is NOT identity: two laptops with the same SSD model would otherwise
    /// share health data (e.g. an old HD Sentinel file left on the USB tool stick). Data is attached only
    /// when the serial numbers agree; without a serial on both sides nothing is attached.
    /// </summary>
    public static class DriveSerial
    {
        /// <summary>Minimum number of trailing characters that must agree when the two serial forms differ.</summary>
        public const int MinTailLength = 8;

        /// <summary>Letters and digits only, upper case ("00A0_7501_3CC4_631F." becomes "00A075013CC4631F").</summary>
        public static string Clean(string serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return "";
            return new string(serial.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
        }

        /// <summary>
        /// True when both serials are present and either equal (ignoring separators and case) or share the
        /// same last <see cref="MinTailLength"/> characters. The tail rule exists because Windows reports some
        /// NVMe serials in an EUI-64 style form ("00A0_7501_3CC4_631F.") while HD Sentinel reports the
        /// vendor form ("22453CC4631F"); both end in the same digits. Anything shorter never matches.
        /// </summary>
        public static bool Matches(string a, string b)
        {
            string x = Clean(a), y = Clean(b);
            if (x.Length == 0 || y.Length == 0) return false;
            if (x == y) return true;
            if (x.Length < MinTailLength || y.Length < MinTailLength) return false;
            return x.Substring(x.Length - MinTailLength) == y.Substring(y.Length - MinTailLength);
        }

        /// <summary>
        /// True when <paramref name="text"/> (a file name or section header) contains the drive's serial, or
        /// its last <see cref="MinTailLength"/> characters. Serials shorter than that never match.
        /// </summary>
        public static bool AppearsIn(string serial, string text)
        {
            string s = Clean(serial), t = Clean(text);
            if (s.Length < MinTailLength || t.Length == 0) return false;
            return t.Contains(s) || t.Contains(s.Substring(s.Length - MinTailLength));
        }
    }

    /// <summary>
    /// Order of drives wherever they are shown or sent to ITMS: the Windows system disk first. "System disk"
    /// is evidence (<see cref="StorageDevice.IsSystemDisk"/> = true, i.e. Windows reported that the disk hosts
    /// the partition Windows runs from), never "the first / largest drive". Without that evidence the given
    /// order is kept unchanged.
    /// </summary>
    public static class StorageOrdering
    {
        /// <summary>Stable: the system disk(s) first, all other drives in their original order.</summary>
        public static List<StorageDevice> SystemDiskFirst(IEnumerable<StorageDevice> devices)
        {
            var list = (devices ?? Enumerable.Empty<StorageDevice>()).Where(d => d != null).ToList();
            // OrderBy is a stable sort, so drives without the evidence keep their relative order.
            return list.OrderBy(d => d.IsSystemDisk == true ? 0 : 1).ToList();
        }

        /// <summary>Detection order: system disk, then other internal drives by size, then external drives.</summary>
        public static List<StorageDevice> ForDisplay(IEnumerable<StorageDevice> devices)
        {
            var list = (devices ?? Enumerable.Empty<StorageDevice>()).Where(d => d != null);
            return SystemDiskFirst(list.OrderBy(d => d.IsExternal).ThenByDescending(d => d.CapacityBytes));
        }

        /// <summary>
        /// Records the evidence: <paramref name="windowsDiskNumbers"/> are the disk numbers Windows reported as
        /// hosting the Windows partition (MSFT_Disk.IsBoot, or the disk behind the Windows drive letter).
        /// A drive whose number is in the set becomes IsSystemDisk = true, a drive with a known number not in
        /// the set false. When Windows gave no answer (null or empty set) or a drive's number is unknown,
        /// IsSystemDisk stays null (not determined): no drive is guessed to be the system disk.
        /// </summary>
        public static void MarkSystemDisk(IEnumerable<StorageDevice> devices, ICollection<int> windowsDiskNumbers)
        {
            if (devices == null || windowsDiskNumbers == null || windowsDiskNumbers.Count == 0) return;
            foreach (var d in devices)
            {
                if (d == null) continue;
                int n = DiskNumber(d.DeviceId);
                d.IsSystemDisk = n < 0 ? (bool?)null : windowsDiskNumbers.Contains(n);
            }
        }

        /// <summary>Windows disk number from "\\.\PHYSICALDRIVE2" or MSFT_PhysicalDisk.DeviceId "2"; -1 when not a disk number.</summary>
        public static int DiskNumber(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return -1;
            var m = System.Text.RegularExpressions.Regex.Match(deviceId, @"PHYSICALDRIVE(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success && int.TryParse(m.Groups[1].Value, out int num)) return num;
            return int.TryParse(deviceId.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int direct) ? direct : -1;
        }

        /// <summary>The system disk when known; otherwise the first internal drive; otherwise the first drive.</summary>
        public static StorageDevice Primary(IEnumerable<StorageDevice> devices)
        {
            var list = (devices ?? Enumerable.Empty<StorageDevice>()).Where(d => d != null).ToList();
            return list.FirstOrDefault(d => d.IsSystemDisk == true)
                ?? list.FirstOrDefault(d => !d.IsExternal)
                ?? list.FirstOrDefault();
        }
    }

    /// <summary>
    /// Drive type (SSD / HDD) from evidence only. Returns "" when nothing reliable says what the drive is:
    /// an unknown type is never reported as SSD.
    /// </summary>
    public static class DriveMediaType
    {
        public const string Ssd = "SSD";
        public const string Hdd = "HDD";

        /// <summary>MSFT_PhysicalDisk.SpindleSpeed value that means "unknown".</summary>
        public const long SpindleSpeedUnknown = uint.MaxValue;

        /// <summary>
        /// Evidence, strongest first:
        /// 1. Windows' own classification (MSFT_PhysicalDisk.MediaType 3 = HDD, 4 = SSD, 5 = SCM).
        /// 2. The bus: NVMe / SCM devices are solid state.
        /// 3. A reported spindle speed (> 0 rpm, not "unknown") means rotating media: HDD. This is checked
        ///    BEFORE the model name, so a spinning drive is never called SSD because of its name.
        /// 4. The model name explicitly says SSD / Solid State / NVMe (hybrid "SSHD" drives excluded).
        /// Otherwise "" (unknown).
        /// </summary>
        /// <param name="windowsMediaType">MSFT_PhysicalDisk.MediaType (0 = unspecified).</param>
        /// <param name="busType">MSFT_PhysicalDisk.BusType (17 = NVMe, 18 = SCM).</param>
        /// <param name="spindleSpeed">MSFT_PhysicalDisk.SpindleSpeed in rpm (0 or 4294967295 = not reported).</param>
        /// <param name="model">Drive model / friendly name.</param>
        public static string Classify(int windowsMediaType, int busType, long spindleSpeed, string model)
        {
            if (windowsMediaType == 3) return Hdd;
            if (windowsMediaType == 4 || windowsMediaType == 5) return Ssd;
            if (busType == 17 || busType == 18) return Ssd;
            if (spindleSpeed > 0 && spindleSpeed != SpindleSpeedUnknown) return Hdd;
            if (ModelSaysSolidState(model)) return Ssd;
            return "";
        }

        /// <summary>True when the model name explicitly names a solid-state drive (not a hybrid SSHD).</summary>
        public static bool ModelSaysSolidState(string model)
        {
            string m = model ?? "";
            if (m.IndexOf("SSHD", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("Hybrid", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return m.IndexOf("SSD", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("Solid State", StringComparison.OrdinalIgnoreCase) >= 0
                || m.IndexOf("NVMe", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }

    /// <summary>
    /// Rules for when a previous SSD health scan may be reused. A scan the user explicitly requested
    /// (Re-scan) always reads the drives again.
    /// </summary>
    public static class SsdScanPolicy
    {
        /// <summary>How long an automatic (not user-requested) scan of the SAME detection may be reused.</summary>
        public static readonly TimeSpan AutomaticReuseWindow = TimeSpan.FromSeconds(30);

        /// <summary>
        /// True only when the scan was not requested by the user, a result exists for the same detection
        /// (same laptop session), and it is younger than <see cref="AutomaticReuseWindow"/>.
        /// </summary>
        public static bool CanReuseCachedResult(bool userRequestedRescan, bool hasCachedResult, bool sameDetection, DateTime lastScanAt, DateTime now)
        {
            if (userRequestedRescan || !hasCachedResult || !sameDetection) return false;
            var age = now - lastScanAt;
            return age >= TimeSpan.Zero && age < AutomaticReuseWindow;
        }

        /// <summary>
        /// Whether an HD Sentinel XML report already on disk may be used instead of running HD Sentinel.
        /// Never for a user-requested rescan; otherwise only when the file was written within the last
        /// <paramref name="maxAge"/>.
        /// </summary>
        public static bool CanUseExistingReport(bool userRequestedRescan, DateTime reportWrittenAt, DateTime now, TimeSpan maxAge)
        {
            if (userRequestedRescan) return false;
            var age = now - reportWrittenAt;
            return age >= TimeSpan.Zero && age < maxAge;
        }

        /// <summary>
        /// Forgets every health value a previous scan put on the drive, so a rescan shows only what it
        /// reads now (a value that cannot be re-read becomes absent, not stale). Identity fields (model,
        /// serial, capacity, bus, media type, Windows health from detection) are kept.
        /// </summary>
        public static void ClearMeasuredHealth(StorageDevice d)
        {
            if (d == null) return;
            d.WearPercentUsed = null;
            d.PowerOnHours = null;
            d.TemperatureC = null;
            d.HealthPercent = null;
            d.PerformancePercent = null;
            d.PowerOnTime = "";
            d.Temperature = "";
            d.HealthAssessment = "";
            d.DiagnosticDetails = "";
            d.HealthSource = "";
            d.RawHealth = new Dictionary<string, string>();
        }
    }

    /// <summary>
    /// Normalized health report for a single physical drive.
    /// </summary>
    public sealed class PhysicalSsdHealthResult
    {
        public int DiskIndex { get; set; } = 0;
        public string Model { get; set; } = "";
        public string SerialNumber { get; set; } = "";
        public string BusType { get; set; } = "";
        /// <summary>"SSD", "HDD" or "" when the drive type is not known (never assumed to be SSD).</summary>
        public string MediaType { get; set; } = "";
        public long CapacityBytes { get; set; }
        public string CapacityLabel { get; set; } = "";
        public bool IsExternal { get; set; }
        /// <summary>True when Windows reported this disk hosts the Windows partition; null when not determined.</summary>
        public bool? IsSystemDisk { get; set; }
        public string DeviceId { get; set; } = "";
        public string WindowsHealth { get; set; } = "";

        // Health & Performance metrics
        public int? HealthPercent { get; set; }
        public int? PerformancePercent { get; set; }
        public SsdHealthStatus Status { get; set; } = SsdHealthStatus.Unknown;
        public string StatusLabel { get; set; } = SsdHealthStatusText.Unknown;
        /// <summary>Why the status is what it is (which value decided it, or why no value was available).</summary>
        public string StatusReason { get; set; } = "";

        // Temperature & Lifespan
        public string Temperature { get; set; } = "";
        public int? TemperatureC { get; set; }
        public string PowerOnTime { get; set; } = "";
        public long? PowerOnHours { get; set; }
        public int? WearPercentUsed { get; set; }

        // Diagnostic details and attribution
        public string DiagnosticDetails { get; set; } = "";
        public string DataSource { get; set; } = "";
        public bool HasSmartErrors { get; set; }

        public string DisplayTitle
        {
            get
            {
                string ext = IsExternal ? "[External] " : "";
                string modelName = string.IsNullOrWhiteSpace(Model) ? "Unknown drive" : Model;
                string cap = string.IsNullOrWhiteSpace(CapacityLabel) ? "" : " (" + CapacityLabel + (string.IsNullOrWhiteSpace(BusType) ? "" : " " + BusType) + ")";
                return ext + modelName + cap;
            }
        }

        /// <summary>
        /// Status from measured values. Health 80-100 % is Healthy, 50-79 % Warning, below 50 % Critical;
        /// Windows "Unhealthy" / "Failed" is always Critical. Without a health percentage, NVMe wear and then
        /// the Windows health status decide. Nothing measured: Unknown (the caller adds the reason).
        /// </summary>
        public static SsdHealthStatus EvaluateStatus(int? healthPercent, string windowsHealth = null, int? wearPercent = null)
        {
            if (windowsHealth != null && (windowsHealth.Equals("Unhealthy", StringComparison.OrdinalIgnoreCase) || windowsHealth.Equals("Failed", StringComparison.OrdinalIgnoreCase)))
            {
                return SsdHealthStatus.Critical;
            }

            if (healthPercent.HasValue)
            {
                int h = healthPercent.Value;
                if (h >= 80) return SsdHealthStatus.Healthy;
                if (h >= 50) return SsdHealthStatus.Warning;
                return SsdHealthStatus.Critical;
            }

            if (wearPercent.HasValue)
            {
                // NVMe wear percentage used according to specification
                if (wearPercent.Value >= 95) return SsdHealthStatus.Critical;
                if (wearPercent.Value >= 80) return SsdHealthStatus.Warning;
                if (windowsHealth != null && windowsHealth.Equals("Healthy", StringComparison.OrdinalIgnoreCase)) return SsdHealthStatus.Healthy;
            }

            if (windowsHealth != null)
            {
                if (windowsHealth.Equals("Warning", StringComparison.OrdinalIgnoreCase)) return SsdHealthStatus.Warning;
                if (windowsHealth.Equals("Healthy", StringComparison.OrdinalIgnoreCase)) return SsdHealthStatus.Healthy;
            }

            return SsdHealthStatus.Unknown;
        }

        public static string GetStatusLabel(SsdHealthStatus status) => SsdHealthStatusText.Label(status);
    }

    /// <summary>
    /// Overall output of the SSD Health Detection Engine.
    /// </summary>
    public sealed class SsdHealthEngineResult
    {
        public bool Success { get; set; }
        public string SummaryMessage { get; set; } = "";
        public string ProviderUsed { get; set; } = "";
        public List<PhysicalSsdHealthResult> Disks { get; set; } = new List<PhysicalSsdHealthResult>();
        public SsdHealthStatus OverallStatus { get; set; } = SsdHealthStatus.Unknown;
        /// <summary>HD Sentinel report entries that matched no detected drive by serial number (their values were NOT used).</summary>
        public int UnmatchedReportEntries { get; set; }
        /// <summary>When the drives were read (local time).</summary>
        public DateTime ScannedAt { get; set; } = DateTime.Now;

        public bool AnyBadDrives => Disks.Exists(d => !d.IsExternal && d.Status == SsdHealthStatus.Critical);
        public bool AnyWarningDrives => Disks.Exists(d => !d.IsExternal && d.Status == SsdHealthStatus.Warning);
        public bool AllHealthy => Disks.Count > 0 && Disks.TrueForAll(d => d.IsExternal || d.Status == SsdHealthStatus.Healthy);
    }

    /// <summary>
    /// Pure, deterministic matching and normalization logic between detected physical drives and diagnostic reports.
    /// </summary>
    public static class SsdHealthMatcher
    {
        public static SsdHealthEngineResult Correlate(
            IEnumerable<StorageDevice> discoveredDevices,
            IEnumerable<BBTech.Core.Parsing.HdSentinelDisk> hdsDisks,
            string providerName = null,
            DetectionResult detection = null)
        {
            var result = new SsdHealthEngineResult
            {
                ProviderUsed = !string.IsNullOrWhiteSpace(providerName) ? providerName : "Integrated SSD Health Engine",
                Success = true,
            };

            // System disk first (evidence-based; see StorageOrdering), the others in detection order.
            var devList = StorageOrdering.SystemDiskFirst(discoveredDevices);
            var hdsList = hdsDisks != null ? new List<BBTech.Core.Parsing.HdSentinelDisk>(hdsDisks) : new List<BBTech.Core.Parsing.HdSentinelDisk>();
            var usedHds = new HashSet<BBTech.Core.Parsing.HdSentinelDisk>();

            int index = 1;
            foreach (var d in devList)
            {
                var h = FindMatchingHdsDisk(d, hdsList, usedHds);
                if (h != null) usedHds.Add(h);

                var r = new PhysicalSsdHealthResult
                {
                    DiskIndex = index++,
                    Model = !string.IsNullOrWhiteSpace(d.Model) ? d.Model : (h != null && !string.IsNullOrWhiteSpace(h.Model) ? h.Model : "Unknown drive"),
                    SerialNumber = d.SerialNumber,
                    BusType = d.BusType,
                    // The detected type only. An unknown type stays "" and is never shown as SSD.
                    MediaType = d.MediaType ?? "",
                    CapacityBytes = d.CapacityBytes,
                    CapacityLabel = d.CapacityLabel,
                    IsExternal = d.IsExternal,
                    IsSystemDisk = d.IsSystemDisk,
                    DeviceId = d.DeviceId,
                    WearPercentUsed = d.WearPercentUsed,
                    PowerOnHours = d.PowerOnHours,
                    TemperatureC = d.TemperatureC,
                    WindowsHealth = d.WindowsHealth,
                };

                if (h != null)
                {
                    r.HealthPercent = h.HealthPercent;
                    r.PerformancePercent = h.PerformancePercent;
                    r.Temperature = !string.IsNullOrWhiteSpace(h.Temperature) ? h.Temperature : (d.TemperatureC != null ? d.TemperatureC + " °C" : "");
                    r.PowerOnTime = !string.IsNullOrWhiteSpace(h.PowerOnTime) ? h.PowerOnTime : (d.PowerOnHours != null ? d.PowerOnHours + " hours" : "");
                    r.DiagnosticDetails = !string.IsNullOrWhiteSpace(h.Description) ? h.Description : "Health report collected via HD Sentinel Pro.";
                    r.DataSource = !string.IsNullOrWhiteSpace(providerName) ? providerName : "HD Sentinel Pro (v6.30)";
                    r.Status = PhysicalSsdHealthResult.EvaluateStatus(h.HealthPercent, d.WindowsHealth, d.WearPercentUsed);
                    r.StatusReason = h.HealthPercent.HasValue
                        ? "HD Sentinel health " + h.HealthPercent.Value + "% (matched by drive serial number)"
                        : "HD Sentinel report matched by serial number but gave no health value";

                    // Sync back to StorageDevice instance
                    d.HealthPercent = h.HealthPercent;
                    d.PerformancePercent = h.PerformancePercent;
                    d.PowerOnTime = r.PowerOnTime;
                    d.Temperature = r.Temperature;
                    d.HealthAssessment = PhysicalSsdHealthResult.GetStatusLabel(r.Status);
                    d.DiagnosticDetails = r.DiagnosticDetails;
                    d.HealthSource = r.DataSource;
                }
                else if (d.HealthPercent.HasValue)
                {
                    // Drive was enriched directly via Native NVMe/ATA IOCTL or HD Sentinel persistent telemetry
                    r.HealthPercent = d.HealthPercent.Value;
                    r.PerformancePercent = d.PerformancePercent;
                    r.Temperature = !string.IsNullOrWhiteSpace(d.Temperature) ? d.Temperature : (d.TemperatureC != null ? d.TemperatureC + " °C" : "");
                    r.PowerOnTime = !string.IsNullOrWhiteSpace(d.PowerOnTime) ? d.PowerOnTime : (d.PowerOnHours != null ? d.PowerOnHours + " hours" : "");
                    r.DataSource = !string.IsNullOrWhiteSpace(d.HealthSource) ? d.HealthSource : "Hardware Diagnostic Telemetry";
                    r.DiagnosticDetails = !string.IsNullOrWhiteSpace(d.DiagnosticDetails) ? d.DiagnosticDetails : string.Format("Drive health: {0}%.", d.HealthPercent.Value);
                    r.Status = PhysicalSsdHealthResult.EvaluateStatus(d.HealthPercent.Value, d.WindowsHealth, d.WearPercentUsed);
                    r.StatusReason = "measured health " + d.HealthPercent.Value + "% (" + r.DataSource + ")";

                    // Sync back to StorageDevice instance
                    d.HealthAssessment = PhysicalSsdHealthResult.GetStatusLabel(r.Status);
                    d.DiagnosticDetails = r.DiagnosticDetails;
                    d.HealthSource = r.DataSource;
                }
                else
                {
                    // Fallback to Windows native SMART / NVMe reliability counters
                    r.Status = PhysicalSsdHealthResult.EvaluateStatus(null, d.WindowsHealth, d.WearPercentUsed);
                    string windowsSays = HasWindowsHealth(d.WindowsHealth) ? d.WindowsHealth : "not reported";

                    // Compute health percentage from NVMe standard wear counter (100 - % wear)
                    if (d.WearPercentUsed.HasValue)
                    {
                        int hp = Math.Max(0, Math.Min(100, 100 - d.WearPercentUsed.Value));
                        r.HealthPercent = hp;
                        d.HealthPercent = hp;
                        r.DataSource = "Windows Storage Reliability API (NVMe)";
                        r.DiagnosticDetails = string.Format("NVMe health: {0}% (wear consumed: {1}%). Windows health status: {2}.",
                            hp, d.WearPercentUsed.Value, windowsSays);
                        r.StatusReason = "wear used " + d.WearPercentUsed.Value + "% (Windows reliability counter)";
                    }
                    else
                    {
                        // No measured wear / health value: never fabricate one.
                        r.HealthPercent = null;
                        d.HealthPercent = null;
                        r.DataSource = "Windows Basic Storage API";
                        string reason;
                        if (r.Status == SsdHealthStatus.Unknown)
                        {
                            // Nothing Windows said decides it either: say WHY the drive's own values are missing.
                            r.Status = SsdHealthStatusText.WhenNotRead(d.RawHealth, out reason);
                        }
                        else
                        {
                            SsdHealthStatusText.WhenNotRead(d.RawHealth, out reason);
                            reason = "Windows health status " + d.WindowsHealth + "; drive SMART / NVMe health values not read (" + reason + ")";
                        }
                        r.StatusReason = reason;
                        r.DiagnosticDetails = string.Format("Windows health status: {0}. Drive health values (SMART / NVMe log) were not read: {1}.",
                            windowsSays, reason);
                    }

                    r.Temperature = d.TemperatureC != null ? d.TemperatureC + " °C" : "";
                    r.PowerOnTime = d.PowerOnHours != null ? d.PowerOnHours + " hours" : "";

                    // Sync back to StorageDevice instance
                    d.HealthAssessment = PhysicalSsdHealthResult.GetStatusLabel(r.Status);
                    d.DiagnosticDetails = r.DiagnosticDetails;
                    d.HealthSource = r.DataSource;
                }

                r.StatusLabel = PhysicalSsdHealthResult.GetStatusLabel(r.Status);
                result.Disks.Add(r);
            }

            // HD Sentinel entries that matched no detected drive by serial number are NOT reported as drives
            // of this laptop: they may be stale or come from another machine (a report left on the USB stick).
            result.UnmatchedReportEntries = hdsList.Count(h => !usedHds.Contains(h));

            // Determine overall health status
            if (result.AnyBadDrives)
            {
                result.OverallStatus = SsdHealthStatus.Critical;
                result.SummaryMessage = "Critical health degradation detected on one or more drives. Hardware replacement recommended.";
            }
            else if (result.AnyWarningDrives)
            {
                result.OverallStatus = SsdHealthStatus.Warning;
                result.SummaryMessage = "Drive wear or minor warning detected. Monitor drive closely.";
            }
            else if (result.AllHealthy)
            {
                result.OverallStatus = SsdHealthStatus.Healthy;
                result.SummaryMessage = "All internal drives report Healthy.";
            }
            else
            {
                result.OverallStatus = SsdHealthStatus.Unknown;
                result.SummaryMessage = "Storage health check completed; the health of one or more drives could not be determined.";
            }
            if (result.UnmatchedReportEntries > 0)
            {
                result.SummaryMessage += string.Format(" {0} HD Sentinel report entr{1} did not match a detected drive by serial number and {2} ignored.",
                    result.UnmatchedReportEntries, result.UnmatchedReportEntries == 1 ? "y" : "ies", result.UnmatchedReportEntries == 1 ? "was" : "were");
            }

            // Set top-level SsdHealth on DetectionResult if provided: the system disk's health.
            if (detection != null)
            {
                var prime = result.Disks.Find(d => d.IsSystemDisk == true)
                    ?? result.Disks.Find(d => !d.IsExternal)
                    ?? (result.Disks.Count > 0 ? result.Disks[0] : null);
                detection.SsdHealth = prime == null ? DetectionResult.Unknown : SummaryText(prime);
            }

            return result;
        }

        /// <summary>"96% (Healthy)" when a health percentage was measured or derived from measured wear; otherwise the status label alone.</summary>
        public static string SummaryText(PhysicalSsdHealthResult disk)
        {
            if (disk == null) return DetectionResult.Unknown;
            string label = SsdHealthStatusText.Label(disk.Status);
            int? hp = disk.HealthPercent
                ?? (disk.WearPercentUsed.HasValue ? Math.Max(0, Math.Min(100, 100 - disk.WearPercentUsed.Value)) : (int?)null);
            return hp.HasValue ? hp.Value + "% (" + label + ")" : label;
        }

        private static bool HasWindowsHealth(string windowsHealth) =>
            !string.IsNullOrWhiteSpace(windowsHealth) && !windowsHealth.Equals("Unknown", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The HD Sentinel report entry for a detected drive, matched by serial number ONLY (see
        /// <see cref="DriveSerial.Matches"/>). Disk number, model name or "there is only one disk" are not
        /// identity and are not used: a report entry without a matching serial is not attached.
        /// </summary>
        private static BBTech.Core.Parsing.HdSentinelDisk FindMatchingHdsDisk(
            StorageDevice dev,
            List<BBTech.Core.Parsing.HdSentinelDisk> hdsList,
            HashSet<BBTech.Core.Parsing.HdSentinelDisk> used)
        {
            if (hdsList.Count == 0 || string.IsNullOrWhiteSpace(dev.SerialNumber)) return null;
            return hdsList.Find(h => !used.Contains(h) && DriveSerial.Matches(dev.SerialNumber, h.SerialNumber));
        }
    }
}
