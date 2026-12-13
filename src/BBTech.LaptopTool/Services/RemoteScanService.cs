using System;
using System.Threading.Tasks;
using BBTech.Core.Records;
using BBTech.LaptopTool.Detect;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// Hardware scans an administrator asks for in the Hub. They run only while the app is open and activated, never
    /// while a test is open, and the technician sees who asked. The request is a question, not a program: the only thing
    /// it can start is this app's own read-only collector. Nothing received from the Hub is executed.
    /// </summary>
    public static class RemoteScanService
    {
        private static readonly object Gate = new object();
        private static ScanRequest _waiting;
        private static bool _running;
        private static int _openTests;

        /// <summary>The text for the notice in the main window; empty when there is nothing to show.</summary>
        public static string Notice { get; private set; } = "";
        /// <summary>Raised on any thread when <see cref="Notice"/> changed.</summary>
        public static event Action NoticeChanged;

        /// <summary>True when a new request may be claimed: the app may be used here and no request is being handled.</summary>
        public static bool CanClaim
        {
            get { lock (Gate) return _waiting == null && !_running && PlatformRecordService.Activation?.MayWork == true; }
        }

        private static void Show(string text)
        {
            Notice = text ?? "";
            try { NoticeChanged?.Invoke(); } catch (Exception ex) { AppLog.Warn("Scan notice not shown: " + ex.Message); }
        }

        public static void DismissNotice() { lock (Gate) if (_running || _waiting != null) return; Show(""); }

        public static void TestOpened() { lock (Gate) _openTests++; }

        public static void TestClosed()
        {
            lock (Gate) _openTests = Math.Max(0, _openTests - 1);
            StartIfPossible();
        }

        /// <summary>The light check between full sync passes: only asks whether a scan was requested.</summary>
        public static void Poll()
        {
            if (!CanClaim || !System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable()) return;
            Task.Run(async () =>
            {
                try
                {
                    var client = PlatformRecordService.CreateClient();
                    if (!client.IsConfigured) return;
                    var request = await client.ClaimScanRequestAsync(MachineIdentity.Laptop).ConfigureAwait(false);
                    if (request != null) Accept(request);
                }
                catch (Exception ex) { AppLog.Warn("Scan request check failed: " + ex.Message); }
            });
        }

        public static void Accept(ScanRequest request)
        {
            if (request == null) return;
            switch (request.Decide(DateTime.UtcNow))
            {
                case ScanDecision.NotAllowed:
                    AppLog.Warn("The Hub asked for an operation this app does not have; nothing was run.");
                    Report(request, "FAILED", "This app only supports HARDWARE_SCAN. Nothing was run.");
                    return;
                case ScanDecision.Expired:
                    AppLog.Info("Scan request " + request.RequestId + " has expired and was ignored.");
                    return;
            }
            lock (Gate)
            {
                if (_waiting != null || _running) return;
                _waiting = request;
            }
            AppLog.Info("Hardware scan requested from the Hub: " + request.RequestId);
            StartIfPossible();
        }

        private static void StartIfPossible()
        {
            ScanRequest request; bool testOpen, expired;
            lock (Gate)
            {
                if (_waiting == null || _running) return;
                request = _waiting;
                testOpen = _openTests > 0;
                expired = request.Decide(DateTime.UtcNow) != ScanDecision.Run;
                if (expired || !testOpen) _waiting = null;
                if (!expired && !testOpen) _running = true;
            }
            if (expired) { AppLog.Info("Scan request " + request.RequestId + " expired while a test was open."); Show(""); return; }
            if (testOpen) { Show(request.RequestedBy + " asked for a hardware scan of this laptop. It starts when the open test is closed."); return; }
            Task.Run(() => RunAsync(request));
        }

        private static async Task RunAsync(ScanRequest request)
        {
            string result;
            try
            {
                Show(request.RequestedBy + " asked for a hardware scan of this laptop. Reading the hardware now; you can keep working.");
                await ReportAsync(request, "RUNNING", null).ConfigureAwait(false);
                var detection = await HardwareDetector.DetectAsync(null, forceRefresh: true).ConfigureAwait(false);
                var inventory = InventoryCollector.Collect(detection, null);
                inventory.Stage = "REMOTE_REQUEST";
                if (PlatformRecordService.SaveSnapshot(inventory, detection, null, request.RequestId))
                {
                    result = "Hardware scan for " + request.RequestedBy + " is finished. It is saved on the USB and sent to the Hub automatically.";
                    await PlatformRecordService.SyncWhenFreeAsync().ConfigureAwait(false);
                }
                else
                {
                    result = "The hardware scan for " + request.RequestedBy + " could not be saved on the USB.";
                    await ReportAsync(request, "FAILED", "The snapshot could not be saved on the USB.").ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Requested hardware scan failed", ex);
                result = "The hardware scan for " + request.RequestedBy + " did not finish. The Hub was told.";
                await ReportAsync(request, "FAILED", "The hardware scan did not finish (" + ex.GetType().Name + ").").ConfigureAwait(false);
            }
            finally { lock (Gate) _running = false; }
            Show(result);
        }

        private static void Report(ScanRequest request, string status, string error) => Task.Run(() => ReportAsync(request, status, error));

        /// <summary>Best effort: without a connection the Hub's own expiry ends the request.</summary>
        private static async Task ReportAsync(ScanRequest request, string status, string error)
        {
            try { await PlatformRecordService.CreateClient().ReportScanStatusAsync(request, status, error).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Scan status " + status + " could not be reported: " + ex.Message); }
        }
    }
}
