using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.FinalTesting;
using BBTech.Core.Identity;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Storage;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// "Final Testing before delivery": the existing ITMS laptop is updated directly from this program, through the
    /// same permission as Send to ITMS (the Inspection Hub says whether this USB may send, and where; the address and
    /// key stay in memory). Nothing of a Final Testing record goes to the Inspection Hub. Since 2.16 nobody signs in:
    /// the tester and the person who ships are employees of the Inspection Hub's list, chosen like at Finish Inspection.
    /// Tests run from the Final Testing screen are ordinary test results of this laptop (General Testing) and go to
    /// the Hub like every other test attempt.
    /// </summary>
    public static class FinalTestingService
    {
        private static FinalTestingWorkflow _workflow;
        private static string _workflowRoot;

        public static FinalTestingStore Store => Workflow.Store;

        /// <summary>One workflow per data folder, so "already being sent" is known to every screen.</summary>
        public static FinalTestingWorkflow Workflow
        {
            get
            {
                string root = PlatformRecordService.Root;
                if (_workflow == null || _workflowRoot != root) { _workflow = new FinalTestingWorkflow(new FinalTestingStore(root)); _workflowRoot = root; }
                return _workflow;
            }
        }

        /// <summary>The employee chosen as tester in this visit of the screen; offered first for the next laptop. Null until someone is chosen.</summary>
        public static FinalPerson Tester { get; private set; }
        /// <summary>The employee who records shipments in this visit of the screen. May be the tester.</summary>
        public static FinalPerson Shipper { get; private set; }

        public static void SetTester(FinalPerson who) { Tester = who; if (who != null) AppLog.Info("Final Testing: tester chosen (employee " + who.EmployeeId + (who.Ecommerce ? ")." : ", outside the E-Commerce team, name confirmed).")); }
        public static void SetShipper(FinalPerson who) { Shipper = who; if (who != null) AppLog.Info("Final Testing: shipment employee chosen (employee " + who.EmployeeId + (who.Ecommerce ? ")." : ", outside the E-Commerce team, name confirmed).")); }

        /// <summary>The names chosen on the screen are not carried to another screen. Called when the workflow is left.</summary>
        public static void EndSession() { Tester = null; Shipper = null; }

        /// <summary>
        /// Runs one of the tool's normal tests for a Final Testing. The result is recorded as General Testing (so it
        /// never counts for, or disturbs, a department's inspection) and names the tester of the Final Testing. The
        /// session that was open before (a department's, or none) is put back afterwards.
        /// </summary>
        public static T AsFinalTester<T>(FinalPerson tester, Func<T> work)
        {
            var store = SettingsService.Store;
            bool had = store.InDepartmentSession, general = had && store.InGeneralTesting;
            string code = store.SessionDepartmentCode, name = store.SessionDepartmentName, workflow = store.SessionWorkflow;
            var testerBefore = TesterSession.Current;
            try
            {
                if (!general) store.StartGeneralSession();
                if (tester != null && tester.HasName)
                    TesterSession.Set(new BBTech.Core.Records.DirectoryEmployee { EmployeeId = tester.EmployeeId, Ref = tester.EmployeeRef.Length > 0 ? tester.EmployeeRef : tester.EmployeeId, Name = tester.Name.Trim() });
                return work();
            }
            finally
            {
                try
                {
                    TesterSession.Set(testerBefore);
                    if (had && !general) store.StartDepartmentSession(code, name, workflow);
                    else if (!had) store.ResetSession();
                }
                catch (Exception ex) { AppLog.Warn("The session before the Final Testing test could not be put back: " + ex.Message); }
            }
        }

        public static string ComputerReference { get { try { return MachineIdentity.Computer.Reference ?? ""; } catch (Exception) { return ""; } } }
        public static string UsbId { get { try { return PlatformRecordService.Registration?.RegistrationId.ToString() ?? ""; } catch (Exception) { return ""; } } }

        /// <summary>The way to ITMS, or why there is none now.</summary>
        public sealed class Connection
        {
            public FinalTestingClient Client { get; set; }
            public ItmsAuthorization Auth { get; set; }
            /// <summary>Null when ITMS may be reached; otherwise the sentence for the screen. Nothing is sent then.</summary>
            public string Problem { get; set; }
            public bool Ready => Problem == null && Client != null;
        }

        /// <summary>
        /// Asks the Inspection Hub (unless it answered a moment ago) and returns the client for this USB's ITMS website.
        /// The same gate as Send to ITMS: not activated, not permitted, expired or without connection details means no sending.
        /// </summary>
        /// <param name="record">When given: the record must belong to the ITMS website this USB sends to now.</param>
        public static async Task<Connection> ConnectAsync(FinalTestingRecord record = null, CancellationToken ct = default(CancellationToken))
        {
            ItmsAuthorization auth;
            try { auth = await ItmsService.ConfirmAsync(ct, freshForSeconds: 15).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("ITMS permission check failed: " + ex.Message); auth = ItmsService.Authorization; }
            var c = new Connection { Auth = auth };
            if (!PlatformRecordService.IsEnrolled) { c.Problem = "This USB is not activated. A Super Admin activates it in the Inspection Hub and chooses its ITMS website."; return c; }
            if (auth.Check(DateTime.UtcNow) != ItmsGate.Ready) { c.Problem = auth.Describe(DateTime.UtcNow); return c; }
            if (record != null && !record.IsFor(auth))
            {
                c.Problem = "This Final Testing was saved for " + (record.ProfileName.Length > 0 ? record.ProfileName : "another ITMS website") + ", and this USB now sends to " + auth.DestinationText +
                            ". It is never moved to another ITMS website.";
                return c;
            }
            c.Client = FinalTestingClient.For(auth, null, line => AppLog.Info(line));
            c.Client.ToolVersion = AppPaths.Version;
            return c;
        }

        /// <summary>After any answer: a refused key is forgotten, so the Hub's current one is fetched at the next contact.</summary>
        public static void Note<T>(FinalReply<T> reply) where T : class
        {
            if (reply != null && !reply.Ok && reply.Code == FinalCode.Unauthorized) ItmsService.ForgetCredential();
        }

        /// <summary>
        /// The results this program already has for this laptop, for what is shown beside the checklist. Read only:
        /// no device record is created and nothing is changed. Empty when the laptop has no records here.
        /// </summary>
        public static List<TestResultRecord> ToolHistory(DetectionResult d)
        {
            try
            {
                if (InspectionManager.PreviewHistory != null) return InspectionManager.PreviewHistory();
                if (d == null) return new List<TestResultRecord>();
                var identity = IdentityFactory.From(d);
                if (!identity.HasStrongIdentifier) return new List<TestResultRecord>();
                var repo = QcStoreService.Current;
                if (repo == null) { if (!QcStoreService.Open(identity).Ok) return new List<TestResultRecord>(); repo = QcStoreService.Current; }
                var match = repo?.FindDevice(identity);
                if (match?.Device == null || match.Status == MatchStatus.Conflict) return new List<TestResultRecord>();
                return repo.GetDeviceHistory(match.Device.DeviceId) ?? new List<TestResultRecord>();
            }
            catch (Exception ex) { AppLog.Warn("This laptop's earlier test results could not be read for Final Testing: " + ex.Message); return new List<TestResultRecord>(); }
        }
    }
}
