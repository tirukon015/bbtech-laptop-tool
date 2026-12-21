using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BBTech.Core.Identity;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Records;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// Sending laptop specifications from DETECT straight to ITMS. The Inspection Hub assigns this USB one ITMS
    /// website and hands over only that website's address and key, which are kept in memory only: nothing about ITMS
    /// is typed, shown or stored on the USB, and nobody can choose another destination here. Laptops that could not be
    /// sent wait on the USB, one request each, and go out to the same ITMS website when it can be reached.
    /// </summary>
    public static class ItmsService
    {
        private static readonly object Gate = new object();
        private static ItmsAuthorization _auth = ItmsAuthorization.Unknown();
        private static int _queueRunning;
        /// <summary>When the Hub last answered a question about this USB's ITMS permission in this run (heartbeat or permission request).</summary>
        private static DateTime _hubAnsweredUtc = DateTime.MinValue;

        /// <summary>What the Hub last said. Never null.</summary>
        public static ItmsAuthorization Authorization { get { lock (Gate) return _auth; } }
        /// <summary>Raised (on any thread) when the permission or the waiting list changed.</summary>
        public static event Action Changed;

        public static ItmsOutbox Outbox => new ItmsOutbox(PlatformRecordService.Root);

        private static void Notify() { try { Changed?.Invoke(); } catch (Exception ex) { AppLog.Warn("ITMS status not shown: " + ex.Message); } }

        private static void Set(ItmsAuthorization next)
        {
            bool changed;
            lock (Gate)
            {
                next = next.KeepingCredentialOf(_auth);
                changed = next.Allowed != _auth.Allowed || next.Reason != _auth.Reason || next.HasCredential != _auth.HasCredential;
                _auth = next;
            }
            if (changed) AppLog.Info("Sending to ITMS: " + (next.Allowed ? "allowed by the Inspection Hub" : "not allowed" + (next.Reason.Length > 0 ? " (" + next.Reason + ")" : "")) + ".");
            Notify();
        }

        private static ItmsAuthorization Denied(string reason, string message) =>
            ItmsAuthorization.FromHub(new Dictionary<string, object>(StringComparer.Ordinal) { ["allowed"] = false, ["reason"] = reason, ["message"] = message }, DateTime.UtcNow);

        /// <summary>Called after every sync pass: takes the Hub's answer, fetches the connection details when they are missing, then sends what is waiting.</summary>
        public static async Task ApplySyncAsync(PlatformSyncClient client, SyncPassResult result, CancellationToken ct = default(CancellationToken))
        {
            try
            {
                if (result == null) return;
                if (result.UsbBlocked) Set(Denied("USB_NOT_ACTIVE", "This USB is not active."));
                else if (result.Heartbeat != null)
                {
                    if (result.Heartbeat.Itms == null)
                        Set(Denied("HUB_TOO_OLD", "The Inspection Hub must be updated to version 2.4.0 before a USB can send to ITMS."));
                    else
                    {
                        Set(result.Heartbeat.Itms);
                        lock (Gate) _hubAnsweredUtc = DateTime.UtcNow;
                        await EnsureCredentialAsync(client, ct).ConfigureAwait(false);
                    }
                }
                else return;   // the Hub was not reached: keep what is known; its age is checked at each sending
                // Waiting laptops go out in the background: a slow or unreachable ITMS must never hold up the start of the program or a sync.
                _ = Task.Run(async () =>
                {
                    try { await ProcessQueueAsync(client, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) { AppLog.Warn("Laptops waiting for ITMS were not sent this time: " + ex.GetType().Name + ": " + ex.Message); }
                });
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException || ex is SyncRefusedException)
            {
                AppLog.Warn("ITMS permission could not be refreshed: " + ex.Message);
            }
        }

        /// <summary>The Hub's answer about ITMS from a heartbeat, taken at once (no request is made here).</summary>
        public static void ApplyPermission(SyncPassResult result)
        {
            if (result == null) return;
            if (result.UsbBlocked) Set(Denied("USB_NOT_ACTIVE", "This USB is not active."));
            else if (result.Heartbeat?.Itms != null) { Set(result.Heartbeat.Itms); lock (Gate) _hubAnsweredUtc = DateTime.UtcNow; }
        }

        private static async Task EnsureCredentialAsync(PlatformSyncClient client, CancellationToken ct)
        {
            var a = Authorization;
            if (!a.Allowed || a.HasCredential) return;
            var with = await client.ItmsCredentialAsync(a, ct).ConfigureAwait(false);
            if (with != null && with.HasCredential)
            {
                lock (Gate) _auth = with;
                AppLog.Info("ITMS connection details received from the Inspection Hub (kept in memory only).");
                Notify();
            }
        }

        /// <summary>
        /// Asks the Hub again, right before a sending. When the Hub cannot be reached, the last answer still counts
        /// until it is older than the Hub allows.
        /// </summary>
        /// <param name="freshForSeconds">An answer the Hub gave this many seconds ago or less is used as it is, without
        /// asking again (the window asks when it opens; pressing Send a moment later need not ask a second time).</param>
        public static async Task<ItmsAuthorization> ConfirmAsync(CancellationToken ct = default(CancellationToken), int freshForSeconds = 0)
        {
            var client = PlatformRecordService.CreateClient();
            if (!client.IsConfigured) return Authorization;
            try
            {
                DateTime answered; lock (Gate) answered = _hubAnsweredUtc;
                var known = Authorization;
                bool recent = freshForSeconds > 0 && (DateTime.UtcNow - answered).TotalSeconds <= freshForSeconds && (DateTime.UtcNow - answered).TotalSeconds >= 0;
                if (recent && (!known.Allowed || known.HasCredential)) return known;
                if (recent) { await EnsureCredentialAsync(client, ct).ConfigureAwait(false); return Authorization; }
                var fresh = await client.ItmsPermissionAsync(ct).ConfigureAwait(false);
                if (fresh != null) { Set(fresh); lock (Gate) _hubAnsweredUtc = DateTime.UtcNow; await EnsureCredentialAsync(client, ct).ConfigureAwait(false); }
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException)
            {
                AppLog.Info("The Inspection Hub could not be reached to confirm the ITMS permission; the last confirmation is used while it is valid.");
            }
            return Authorization;
        }

        /// <summary>One value per physical laptop, from its serial number, system UUID and motherboard serial. Empty when it has none.</summary>
        public static string LaptopKey(DetectionResult d)
        {
            var id = IdentityFactory.From(d);
            return id.HasStrongIdentifier ? id.Fingerprint : "";
        }

        /// <summary>What this USB already knows about sending this laptop: a waiting request, a proof of receipt, or null.</summary>
        public static ItmsOutboxEntry Existing(DetectionResult d) => Outbox.FindForLaptop(LaptopKey(d));

        /// <summary>
        /// Saves the laptop on the USB as one request (or returns the request it already has). The request id is the one
        /// the QR Code uses for this laptop, so scanning and sending can never make two entries in ITMS.
        /// </summary>
        public static ItmsOutboxEntry Prepare(DetectionResult d, bool asNewRequest = false, string updatesRequestId = null)
        {
            if (d == null) throw new ArgumentNullException(nameof(d));
            // 2.14: an update is a request of its own (ITMS never changes a request it has stored) that names the one it replaces.
            if (!string.IsNullOrWhiteSpace(updatesRequestId)) asNewRequest = true;
            string key = LaptopKey(d);
            var box = Outbox;
            if (!asNewRequest)
            {
                var waiting = box.FindForLaptop(key);
                if (waiting != null && waiting.IsPending)
                {
                    // A request made for another ITMS website stays with that website. For the one this USB sends to
                    // now, the laptop gets a request of its own (the user asked for this sending; nothing moves by itself).
                    ItmsAuthorization now; lock (Gate) now = _auth;
                    bool elsewhere = now != null && now.Allowed && (now.Profile.Length > 0 || now.Environment.Length > 0) && waiting.HasDestination && !waiting.IsFor(now);
                    if (!elsewhere) return waiting;
                    asNewRequest = true;
                }
            }
            string requestId = RequestIdFor(d, asNewRequest);
            if (box.Find(requestId) != null) { requestId = Guid.NewGuid().ToString("D"); }
            d.SubmissionId = requestId;
            string payload = ItmsPayload.BuildInspectionPayload(d, requestId, salesChannel: SalesChannelFor(d), updatesRequestId: updatesRequestId);
            var e = box.Enqueue(requestId, key, ItmsDevicePayload.From(d).SerialNumber, ((d.Brand ?? "") + " " + (d.Model ?? "")).Trim(), payload, AppPaths.Version, Authorization);
            Notify();
            return e;
        }

        /// <summary>
        /// 2.13: the sales channel QC chose for this laptop (FC or SHP), read from the laptop's own records; null when QC
        /// has not chosen one or the records cannot be read. Sending never waits for it and never fails because of it.
        /// </summary>
        public static string SalesChannelFor(DetectionResult d)
        {
            try
            {
                var identity = IdentityFactory.From(d);
                if (!identity.HasStrongIdentifier) return null;
                var repo = QcStoreService.Current;
                if (repo == null) { if (!QcStoreService.Open(identity).Ok) return null; repo = QcStoreService.Current; }
                var match = repo?.FindDevice(identity);
                if (match?.Device == null || match.Status == BBTech.Core.Identity.MatchStatus.Conflict) return null;
                return BBTech.Core.Testing.SalesChannels.ForLaptop(repo.GetDeviceHistory(match.Device.DeviceId));
            }
            catch (Exception ex) { AppLog.Warn("The sales channel could not be read for the ITMS request: " + ex.Message); return null; }
        }

        private static string RequestIdFor(DetectionResult d, bool asNew)
        {
            if (asNew) return Guid.NewGuid().ToString("D");
            try
            {
                var saved = PlatformRecordService.LatestFor(d);
                if (saved != null)
                {
                    string id = RecordHandover.QrPayload(saved.Record).RequestId;
                    if (Guid.TryParse(id, out Guid g)) return g.ToString("D");
                }
            }
            catch (Exception ex) { AppLog.Warn("The saved inspection's request id could not be read; the detection's id is used: " + ex.Message); }
            return Guid.TryParse(d.SubmissionId, out Guid own) ? own.ToString("D") : Guid.NewGuid().ToString("D");
        }

        /// <summary>One attempt for one laptop, after asking the Hub. The outcome is saved on the USB and told to the Hub.</summary>
        /// <param name="step">Told where the sending really is: <see cref="SendStep"/>. Never ahead of what has happened.</param>
        public static async Task<ItmsOutboxEntry> SendAsync(ItmsOutboxEntry entry, CancellationToken ct = default(CancellationToken), IProgress<SendStep> step = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            step?.Report(SendStep.AskingHub);
            var auth = await ConfirmAsync(ct, freshForSeconds: 15).ConfigureAwait(false);
            long hubMs = sw.ElapsedMilliseconds;
            if (auth.Check(DateTime.UtcNow) == ItmsGate.Ready) step?.Report(SendStep.SendingToItms);
            var sent = await new DirectItmsSender(Outbox, null, line => AppLog.Info(line)).SendAsync(entry, auth).ConfigureAwait(false);
            AppLog.Info("[Timing] Send to ITMS: permission " + hubMs + " ms, ITMS " + (sw.ElapsedMilliseconds - hubMs) + " ms, result " + sent.State + (sent.LastCategory.Length > 0 ? " (" + sent.LastCategory + ")" : "") + ".");
            if (sent.LastCategory == "UNAUTHORIZED")
            {
                // ITMS refused the key: forget it, so the next contact with the Hub fetches the current one.
                lock (Gate) _auth = ItmsAuthorization.FromHub(new Dictionary<string, object>(StringComparer.Ordinal)
                    { ["allowed"] = auth.Allowed, ["sha256"] = "", ["valid_hours"] = (long)auth.ValidHours }, auth.ConfirmedAtUtc ?? DateTime.UtcNow);
            }
            // The result is shown as soon as ITMS has answered. Telling the Hub how it ended is a record for the
            // administrator; it follows in the background and, if it fails, at the next sync.
            _ = Task.Run(async () =>
            {
                try { await ReportAsync(sent, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception ex) { AppLog.Warn("The Inspection Hub was not told about the sending this time: " + ex.GetType().Name + ": " + ex.Message); }
                Notify();
            });
            Notify();
            return sent;
        }

        /// <summary>
        /// 2.15: ITMS refused the key in a Final Testing request. The address and key are forgotten, exactly as after a
        /// refused Send to ITMS, so the next contact with the Hub fetches the current ones.
        /// </summary>
        public static void ForgetCredential()
        {
            lock (Gate)
            {
                var auth = _auth;
                _auth = ItmsAuthorization.FromHub(new Dictionary<string, object>(StringComparer.Ordinal)
                    { ["allowed"] = auth.Allowed, ["sha256"] = "", ["valid_hours"] = (long)auth.ValidHours }, auth.ConfirmedAtUtc ?? DateTime.UtcNow);
            }
            Notify();
        }

        /// <summary>Where a sending is.</summary>
        public enum SendStep { AskingHub, SendingToItms }

        private static async Task ReportAsync(ItmsOutboxEntry e, CancellationToken ct)
        {
            if (e.Reported) return;
            try
            {
                var client = PlatformRecordService.CreateClient();
                if (!client.IsConfigured) return;
                if (await client.ReportItmsSubmissionAsync(e.RequestId, ItmsOutbox.HubOutcome(e), e.LastCategory, e.LastHttpStatus, e.SerialNumber, ct, e.Profile, e.Environment).ConfigureAwait(false))
                    Outbox.MarkReported(e);
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException || ex is TaskCanceledException) { /* told at the next sync */ }
        }

        /// <summary>Sends every waiting laptop whose retry time has come, and tells the Hub any outcome it has not heard.</summary>
        public static async Task ProcessQueueAsync(PlatformSyncClient client, CancellationToken ct = default(CancellationToken))
        {
            if (Interlocked.Exchange(ref _queueRunning, 1) == 1) return;
            try
            {
                var box = Outbox;
                var all = box.All();
                var auth = Authorization;
                if (auth.Check(DateTime.UtcNow) == ItmsGate.Ready)
                {
                    var sender = new DirectItmsSender(box, null, line => AppLog.Info(line));
                    foreach (var e in all.Where(x => x.Due(DateTime.UtcNow)))
                    {
                        var after = await sender.SendAsync(e, auth).ConfigureAwait(false);
                        AppLog.Info("Waiting laptop " + after.RequestId + " sent to ITMS: " + after.State + (after.LastCategory.Length > 0 ? " (" + after.LastCategory + ")" : "") + ".");
                        if (after.LastCategory == "UNAUTHORIZED") break;   // the key is wrong for all of them
                        if (after.IsPending && (after.LastCategory == "TIMEOUT" || after.LastCategory == "NETWORK_ERROR")) break;   // ITMS is not reachable now: the rest wait for the next pass
                    }
                }
                foreach (var e in box.All().Where(x => !x.Reported && (x.Attempts > 0 || !x.IsPending))) await ReportAsync(e, ct).ConfigureAwait(false);
                box.Cleanup();
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException) { AppLog.Warn("The list of laptops waiting for ITMS could not be read: " + ex.Message); }
            finally { Interlocked.Exchange(ref _queueRunning, 0); Notify(); }
        }

        public static int PendingCount { get { try { return Outbox.PendingCount; } catch { return 0; } } }

        /// <summary>A short status for the header: never a code, an address or a key.</summary>
        /// <summary>
        /// Asked for by the user ("Refresh permission"): a full sync with the Hub (configuration, name, permission), then
        /// the permission and connection details again. Never sends anything to ITMS by itself.
        /// </summary>
        public static async Task<ItmsAuthorization> RefreshAsync(CancellationToken ct = default(CancellationToken))
        {
            AppLog.Info("ITMS: permission refresh asked for.");
            try { await PlatformRecordService.SyncNowAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Sync before the permission refresh failed: " + ex.Message); }
            return await ConfirmAsync(ct).ConfigureAwait(false);
        }

        /// <summary>The ITMS website of this USB and the sending status in one line, then the reason. Never an address or a key.</summary>
        public static string Explain(ItmsAuthorization a, DateTime nowUtc)
        {
            if (!a.Known) return a.Describe(nowUtc);
            var sb = new System.Text.StringBuilder();
            sb.Append("ITMS website: ").Append(a.DestinationText).Append(". Sending: ").Append(a.Check(nowUtc) == ItmsGate.Ready ? "Ready to send" : StatusText()).Append(".\n").Append(a.Describe(nowUtc));
            if (a.Status == ItmsStatus.ConnectionNotConfigured)
            {
                string host = null;
                try { host = SettingsService.Store.LegacyItmsHost(); } catch (Exception) { }
                if (host != null) sb.Append("\nOlder versions of this program sent to ITMS at ").Append(host).Append(" with the key saved on this USB. Since 2.4.0 that address and key are entered once in the Inspection Hub instead (System Settings, API Connections).");
            }
            return sb.ToString();
        }

        public static string StatusText()
        {
            switch (Authorization.Check(DateTime.UtcNow))
            {
                case ItmsGate.Ready: return "Ready to send";
                case ItmsGate.NotPermitted: return Authorization.StatusText;
                case ItmsGate.Expired: case ItmsGate.ClockChanged: return "Needs confirmation";
                case ItmsGate.NoCredential: return "Allowed, connecting";
                default: return "Not confirmed";
            }
        }
    }
}
