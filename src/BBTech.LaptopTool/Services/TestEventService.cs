using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// 2.15: every test attempt goes to the Inspection Hub, not only the last result of each test in a sealed
    /// inspection. This class copies the laptop's journal rows into the USB's queue of test records
    /// (<see cref="TestEventOutbox"/>); the sync pass sends them. It only reads the journal: it changes no result, no
    /// sealed inspection and nothing that is sent to ITMS, and a failure here never stops a test from being saved.
    /// </summary>
    internal static class TestEventService
    {
        private static readonly object Gate = new object();

        public static TestEventOutbox Outbox => new TestEventOutbox(PlatformRecordService.Root);

        /// <summary>A row recorded or deleted just now.</summary>
        public static void Live(InspectionManager mgr, string testResultId) =>
            Queue(mgr, new[] { testResultId }, TestEventOrigin.Live, null, "a new test record");

        /// <summary>
        /// The laptop was met: every row of its journal that the Hub does not have yet is queued, as an older row
        /// (rows that just came back from the USB's carried copy are marked as such).
        /// </summary>
        public static void Backfill(InspectionManager mgr, ICollection<string> fromCarrier) =>
            Queue(mgr, null, TestEventOrigin.Journal, fromCarrier, "this laptop's earlier test records");

        private static void Queue(InspectionManager mgr, ICollection<string> onlyIds, string origin, ICollection<string> fromCarrier, string what)
        {
            QcRepository repo; string deviceId; BBTech.Core.Models.DetectionResult detection;
            try
            {
                repo = QcStoreService.Current; deviceId = mgr?.Device?.DeviceId; detection = mgr?.Detection;
                // Only a USB that is registered with the Hub can send; on any other, nothing is queued. The rows stay in the
                // laptop's journal and are queued the next time a registered USB meets the laptop.
                if (repo == null || deviceId == null || detection == null || InspectionManager.PreviewHistory != null || !PlatformRecordService.IsEnrolled) return;
            }
            catch (Exception ex) { AppLog.Warn("Test records were not queued for the Hub: " + ex.Message); return; }

            bool live = origin == TestEventOrigin.Live;
            Task.Run(() =>
            {
                try
                {
                    lock (Gate)
                    {
                        var context = new TestEventContext
                        {
                            Laptop = InspectionSealer.LaptopFrom(detection),
                            ToolVersion = AppPaths.Version,
                            UsbRegistrationId = PlatformRecordService.Registration?.RegistrationId.ToString(),
                            WorkstationId = MachineIdentity.Computer?.Id,
                            Origin = origin,
                            OriginOf = fromCarrier == null || fromCarrier.Count == 0 ? (Func<TestResultRecord, string>)null
                                : r => fromCarrier.Contains(r.TestResultId) ? TestEventOrigin.Carrier : TestEventOrigin.Journal,
                            // What applies today is true for a row recorded today, and only for that.
                            Definitions = live ? MasterDataService.TestDefinitions : null,
                            DepartmentCode = live ? (Func<string, string>)DepartmentCode : null,
                        };
                        int n = Outbox.Enqueue(deviceId, TestEventBuilder.Build(repo.GetDeviceRows(deviceId), context, onlyIds));
                        if (n > 0 && !live) AppLog.Info("Test records queued for the Hub: " + n + " (" + what + ").");
                    }
                }
                catch (Exception ex) { AppLog.Warn("Test records were not queued for the Hub (" + what + "): " + ex.GetType().Name + ": " + ex.Message); }
            });
        }

        private static string DepartmentCode(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return null;
            var d = PlatformRecordService.Staff.Departments.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(x.Code, name, StringComparison.OrdinalIgnoreCase));
            return d?.Code;
        }

        /// <summary>Sends what waits. Called by the sync pass after everything else; never throws.</summary>
        public static async Task UploadAsync(PlatformSyncClient client, SyncPassResult result, System.Threading.CancellationToken ct)
        {
            try
            {
                await client.UploadTestEventsAsync(Outbox, result, ct).ConfigureAwait(false);
                if (result.TestEventsSent > 0 || result.TestEventsRejected > 0 || result.TestEventMessage != null)
                    AppLog.Info("Test records: " + result.TestEventsSent + " sent, " + result.TestEventsPending + " waiting, " + result.TestEventsRejected + " refused" +
                                (result.TestEventMessage == null ? "" : " (" + result.TestEventMessage + ")"));
                else if (result.TestEventsUnsupported && result.TestEventsPending > 0)
                    AppLog.Info("The Inspection Hub does not take test records yet: " + result.TestEventsPending + " wait on the USB.");
            }
            catch (Exception ex) { AppLog.Warn("Test records were not sent to the Hub this time: " + ex.GetType().Name + ": " + ex.Message); }
        }
    }
}
