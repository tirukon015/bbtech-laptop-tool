using System;
using System.IO;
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

        public static UsbRegistrationInfo Registration => Store.ReadRegistration();

        public static PlatformSyncClient CreateClient()
        {
            var s = SettingsService.Store;
            return new PlatformSyncClient(s.EffectiveBbtechApiUrl, s.EffectiveBbtechApiKey);
        }

        /// <summary>
        /// Puts this USB's own server credential onto the stick using a one-time code from an administrator: the key
        /// goes into the encrypted settings, the registration into usb.json (no secret). Returns a message for the user.
        /// </summary>
        public static async Task<string> EnrollAsync(string serverUrl, string code)
        {
            var result = await PlatformSyncClient.EnrollAsync(serverUrl, code, AppPaths.Version);
            SettingsService.Store.SetBbtechApiConfig(serverUrl, result.ApiKey);
            Store.WriteRegistration(new UsbRegistrationInfo
            {
                RegistrationId = result.RegistrationId, Generation = result.Generation, Label = result.Label ?? "",
                RegisteredAt = RecordTime.Utc(DateTime.UtcNow),
            });
            AppLog.Info("USB enrolled as " + result.RegistrationId + " generation " + result.Generation + ".");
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
            DetectionResult detection, TechnicalInventory inventory, OperatorRecord op, string mode, string department, string mismatchReason = null)
        {
            try
            {
                var reg = Registration;
                var doc = InspectionSealer.Build(inspection, results, detection, inventory,
                    InspectionSealer.Attribution(OperatorFrom(op), department, mismatchReason),
                    reg?.Source, MasterDataService.TestDefinitions, mode, AppPaths.Version,
                    (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.Now).TotalMinutes);
                var stored = Store.Save(SealedInspection.Seal(doc), op?.Name);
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
                var result = await client.SyncAsync(Store, AppPaths.Version, runCleanup: OnUsb, ct: ct).ConfigureAwait(false);
                var hb = result.Heartbeat;
                if (hb != null && hb.TestDefinitionsSha256 != null && hb.TestDefinitionsSha256 != MasterDataService.TestDefinitions.Sha256)
                {
                    var set = await client.FetchTestDefinitionsAsync(hb.TestDefinitionsSha256, ct).ConfigureAwait(false);
                    if (set != null)
                    {
                        Directory.CreateDirectory(Root);
                        BBTech.Core.Security.SafeFile.WriteAllBytesAtomic(Path.Combine(Root, "test-definitions.json"), new System.Text.UTF8Encoding(false).GetBytes(set.ToJson()));
                        AppLog.Info("Test definitions updated to version " + set.Version + ".");
                    }
                }
                return result;
            }
            finally { Interlocked.Exchange(ref _syncRunning, 0); }
        }

        public static void TriggerSyncInBackground()
        {
            Task.Run(async () =>
            {
                try
                {
                    var client = CreateClient();
                    if (!client.IsConfigured) return;
                    var r = await SyncNowAsync().ConfigureAwait(false);
                    if (r.Uploaded > 0 || r.Errors.Count > 0)
                        AppLog.Info("Server backup: " + r.Uploaded + " uploaded, " + r.Failed + " failed" + (r.Errors.Count > 0 ? " (" + string.Join("; ", r.Errors) + ")" : ""));
                }
                catch (Exception ex) { AppLog.Warn("Server backup pass failed; records stay on the USB: " + ex.Message); }
            });
        }
    }
}
