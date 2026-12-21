using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BBTech.Core.Records
{
    /// <summary>The outcome of one sync pass. Every count is of things the server confirmed.</summary>
    public sealed class SyncPassResult
    {
        public bool Reachable { get; set; }
        public int Uploaded { get; set; }
        public int AlreadyOnServer { get; set; }
        public int Failed { get; set; }
        /// <summary>Records not sent in this pass because their retry backoff has not elapsed.</summary>
        public int Deferred { get; set; }
        public int EventsReported { get; set; }
        public int ItmsUpdates { get; set; }
        public CleanupReport Cleanup { get; set; }
        public List<string> Errors { get; } = new List<string>();
        /// <summary>The server refused this USB (suspended, lost, retired, or the key is no longer valid).</summary>
        public bool UsbBlocked { get; set; }
        public HeartbeatInfo Heartbeat { get; set; }
        /// <summary>A new configuration was received and saved on the USB in this pass.</summary>
        public EffectiveConfig ConfigApplied { get; set; }
        /// <summary>A new list of departments and employees was received and saved in this pass.</summary>
        public StaffDirectory DirectoryApplied { get; set; }
        /// <summary>New test definitions (General Testing and Departmental Work checklists) received and saved in this pass.</summary>
        public TestDefinitionSet TestDefinitionsApplied { get; set; }
        /// <summary>New BBTECH Wi-Fi networks from the Hub (the caller keeps them in the encrypted settings).</summary>
        public WorkplaceWifi WifiReceived { get; set; }
        /// <summary>The Hub refused this computer (not activated yet, or revoked) or this stick (identity changed).</summary>
        public string RefusalCode { get; set; }
        public bool ComputerNotActivated => RefusalCode == "COMPUTER_NOT_ACTIVATED" || RefusalCode == "COMPUTER_REVOKED" || RefusalCode == "COMPUTER_ID_REQUIRED";
        public bool Success => Reachable && Failed == 0 && !UsbBlocked && Errors.Count == 0;
        /// <summary>The update metadata was checked in this pass (only when the pass reached the Hub and the caller asked).</summary>
        public bool UpdateChecked { get; set; }
        /// <summary>The newer approved version the Hub offers (or a rollback), or null. Never installed by the sync pass.</summary>
        public ReleaseInfo UpdateOffered { get; set; }

        /// <summary>Hardware snapshots the Hub confirmed in this pass.</summary>
        public int SnapshotsUploaded { get; set; }
        /// <summary>Hardware snapshots still waiting on the USB after this pass.</summary>
        public int SnapshotsPending { get; set; }
        /// <summary>Snapshots the Hub refused for good in this pass (kept on the USB, not retried).</summary>
        public int SnapshotsRefused { get; set; }
        /// <summary>The Hub is older than 2.3 and has no hardware snapshots: they stay queued, which is not an error.</summary>
        public bool SnapshotsUnsupported { get; set; }
        /// <summary>Why snapshots could not be sent. Information only: it never makes the inspection sync fail.</summary>
        public string SnapshotMessage { get; set; }
        /// <summary>2.15: test records (every attempt) the Hub confirmed in this pass (accepted or already there).</summary>
        public int TestEventsSent { get; set; }
        /// <summary>Test records still waiting on the USB.</summary>
        public int TestEventsPending { get; set; }
        /// <summary>Test records the Hub refused (kept on the USB with the reason, not sent again by themselves).</summary>
        public int TestEventsRejected { get; set; }
        /// <summary>The Hub is older and does not take test records yet: they wait, and this is not an error.</summary>
        public bool TestEventsUnsupported { get; set; }
        /// <summary>What to tell the user about the test records, when there is something to tell. Never part of <see cref="Errors"/>.</summary>
        public string TestEventMessage { get; set; }
        /// <summary>A hardware scan the Hub asked this laptop for (the app decides what to do with it).</summary>
        public ScanRequest ScanRequested { get; set; }
    }

    public sealed class EnrollmentResult
    {
        public UsbRegistrationId RegistrationId { get; set; }
        public int Generation { get; set; }
        /// <summary>The USB's own credential. Store it encrypted; never log or display it.</summary>
        public string ApiKey { get; set; }
        public string Label { get; set; }
        public string Department { get; set; }
    }

    public sealed class HeartbeatInfo
    {
        public string RegistrationId { get; set; }
        /// <summary>The USB's name in the Hub (administrators can rename it; the id never changes). Null from a Hub that does not send it.</summary>
        public string Label { get; set; }
        public int Generation { get; set; }
        public string Status { get; set; }
        public string ServerTime { get; set; }
        public int TestDefinitionsVersion { get; set; }
        public string TestDefinitionsSha256 { get; set; }
        public RetentionPolicy Retention { get; set; }
        public bool ItmsRelayEnabled { get; set; }
        /// <summary>The configuration the Hub wants this USB to run with (0 = defaults).</summary>
        public long ConfigVersion { get; set; }
        public string ConfigSha256 { get; set; }
        /// <summary>The SHA-256 of the Hub's current departments and employees.</summary>
        public string DirectorySha256 { get; set; }
        /// <summary>Days the app may keep working without reaching the Hub (0 = must check every start).</summary>
        public int OfflineDays { get; set; } = 7;
        /// <summary>The lowest app version the administrator allows ("" = no minimum).</summary>
        public string MinimumVersion { get; set; } = "";
        /// <summary>The administrator binds USBs to approved computers (otherwise a USB works on any computer).</summary>
        public bool ComputerApprovalRequired { get; set; }
        /// <summary>The SHA-256 of the Hub's BBTECH Wi-Fi network list ("" = none).</summary>
        public string WifiSha256 { get; set; }
        /// <summary>Whether this USB may send to ITMS (separate from activation). Null from a Hub older than 2.4.0. Never carries the key.</summary>
        public BBTech.Core.Integration.ItmsAuthorization Itms { get; set; }
        /// <summary>The permanent references of the employees who may record a Departmental QC PASS. Null from a Hub older than 2.4.0.</summary>
        public List<string> QcApprovers { get; set; }
    }

    /// <summary>
    /// Talks to the BBTech server's v2 API for one registered USB. The credential is this USB's own key,
    /// never an ITMS key. A permitted USB is handed the ITMS address and key in memory only (<see cref="ItmsCredentialAsync"/>)
    /// and then sends specifications to ITMS itself; the Hub never carries them.
    /// </summary>
    public sealed class PlatformSyncClient
    {
        public const string ApiKeyHeader = "X-BBTech-Api-Key";
        public const string ComputerHeader = "X-BBTech-Computer";
        public const string ComputerNameHeader = "X-BBTech-Computer-Name";
        public const string ComputerModelHeader = "X-BBTech-Computer-Model";

        /// <summary>The computer this app runs on; set once at start-up by the app (tests set a labelled test identity).</summary>
        public static ComputerIdentity DefaultComputer { get; set; }
        /// <summary>The computer sent with every request (defaults to <see cref="DefaultComputer"/>).</summary>
        public ComputerIdentity Computer { get; set; }
        /// <summary>USB hardware evidence sent with the heartbeat (keys: manufacturer, product, hardware_serial, volume_serial, ...).</summary>
        public Dictionary<string, object> UsbIdentity { get; set; }
        /// <summary>The laptop the app runs on. When set, a sync pass also asks the Hub whether a hardware scan was requested for it.</summary>
        public SnapshotLaptop Laptop { get; set; }
        private readonly HttpClient _http;
        private readonly string _baseUrl;
        private readonly string _apiKey;
        private readonly Func<DateTime> _clock;

        public PlatformSyncClient(string baseUrl, string apiKey, HttpClient http = null, Func<DateTime> clock = null)
        {
            _baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
            _apiKey = apiKey ?? "";
            _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            _clock = clock ?? (() => DateTime.UtcNow);
            Computer = DefaultComputer;
        }

        private static void AddComputer(HttpRequestMessage req, ComputerIdentity c)
        {
            if (c == null) return;
            req.Headers.Add(ComputerHeader, c.Id);
            // Header values must be ASCII; names with other characters are sent without them.
            string Ascii(string v) => new string((v ?? "").Where(ch => ch >= 32 && ch < 127).ToArray());
            if (c.Name.Length > 0) req.Headers.TryAddWithoutValidation(ComputerNameHeader, Ascii(c.Name));
            if (c.Model.Length > 0) req.Headers.TryAddWithoutValidation(ComputerModelHeader, Ascii(c.Model));
        }

        /// <summary>HTTPS, or plain HTTP to this machine only (development).</summary>
        public bool IsConfigured =>
            !string.IsNullOrEmpty(_apiKey) && Uri.TryCreate(_baseUrl, UriKind.Absolute, out var u) &&
            (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback));

        private sealed class Reply
        {
            public HttpStatusCode Status;
            public string Text;
            public Dictionary<string, object> Body;
            /// <summary>The Hub's clock when it answered (HTTP Date header).</summary>
            public DateTimeOffset? Date;
            public bool Ok => (int)Status >= 200 && (int)Status <= 299;
            public string Error => Body != null && Body.TryGetValue("message", out object m) && m is string s ? s : "HTTP " + (int)Status;
        }

        private async Task<Reply> SendAsync(HttpMethod method, string path, string json, CancellationToken ct)
        {
            using (var req = new HttpRequestMessage(method, _baseUrl + path))
            {
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Headers.Add(ApiKeyHeader, _apiKey);
                AddComputer(req, Computer);
                if (json != null) req.Content = new StringContent(json, new UTF8Encoding(false), "application/json");
                using (var resp = await _http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    var r = new Reply { Status = resp.StatusCode, Text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false), Date = resp.Headers.Date };
                    try { r.Body = string.IsNullOrWhiteSpace(r.Text) ? null : LenientJson.ParseObject(r.Text); } catch (FormatException) { r.Body = null; }
                    return r;
                }
            }
        }

        /// <summary>
        /// Redeems a one-time enrollment code (from an administrator) for this USB's own credential. The server
        /// address must be HTTPS (or this machine). Throws <see cref="SyncRefusedException"/> with the server's
        /// message when the code is refused; the key is returned to the caller only, never logged.
        /// </summary>
        public static async Task<EnrollmentResult> EnrollAsync(string baseUrl, string code, string appVersion, HttpClient http = null, CancellationToken ct = default(CancellationToken))
        {
            baseUrl = (baseUrl ?? "").Trim().TrimEnd('/');
            if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) || !(u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)))
                throw new ArgumentException("The bbtech Inspection Hub address must start with https://");
            var client = new PlatformSyncClient(baseUrl, "", http);
            var fields = new Dictionary<string, object>(StringComparer.Ordinal) { ["code"] = code ?? "", ["app_version"] = appVersion ?? "" };
            var computer = DefaultComputer;
            if (computer != null) { fields["computer_id"] = computer.Id; fields["computer_name"] = computer.Name; fields["computer_model"] = computer.Model; }
            var body = CanonicalJson.Write(fields);
            using (var req = new HttpRequestMessage(HttpMethod.Post, baseUrl + "/v2/usb/enroll"))
            {
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                req.Content = new StringContent(body, new UTF8Encoding(false), "application/json");
                using (var resp = await client._http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Dictionary<string, object> b = null;
                    try { b = string.IsNullOrWhiteSpace(text) ? null : LenientJson.ParseObject(text); } catch (FormatException) { }
                    if (!resp.IsSuccessStatusCode || b == null)
                        throw new SyncRefusedException((int)resp.StatusCode, b != null && b.TryGetValue("message", out object m) && m is string ms ? ms : "HTTP " + (int)resp.StatusCode);
                    if (!UsbRegistrationId.TryParse(b.TryGetValue("registration_id", out object id) ? id as string : null, out var regId)
                        || !(b.TryGetValue("api_key", out object k) && k is string key && key.Length >= 20)
                        || !(b.TryGetValue("generation", out object g) && g is long gen && gen >= 1 && gen <= int.MaxValue))
                        throw new SyncRefusedException((int)resp.StatusCode, "The server's reply was not a valid enrollment.");
                    return new EnrollmentResult
                    {
                        RegistrationId = regId, Generation = (int)gen, ApiKey = key,
                        Label = b.TryGetValue("label", out object l) ? l as string ?? "" : "",
                        Department = b.TryGetValue("department", out object d) ? d as string ?? "" : "",
                    };
                }
            }
        }

        public async Task<HeartbeatInfo> HeartbeatAsync(UsbRecordStore store, string appVersion, CancellationToken ct = default(CancellationToken))
        {
            var space = store.DriveSpace();
            var all = store.All(out _);
            var body = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["app_version"] = appVersion ?? "",
                ["local_records"] = (long)all.Count(s => !s.Status.LocalCopyCleaned),
                ["pending_records"] = (long)all.Count(s => s.Status.Backup != BackupState.Verified),
            };
            var cfg = store.ReadConfig();
            if (cfg != null) body["config_version"] = cfg.Version;
            if (space.HasValue) { body["storage_total_bytes"] = space.Value.Total; body["storage_free_bytes"] = space.Value.Free; }
            if (UsbIdentity != null && UsbIdentity.Count > 0) body["usb_identity"] = UsbIdentity;
            var r = await SendAsync(HttpMethod.Post, "/v2/usb/heartbeat", CanonicalJson.Write(body), ct).ConfigureAwait(false);
            if (!r.Ok || r.Body == null) throw new SyncRefusedException((int)r.Status, r.Error, r.Body != null && r.Body.TryGetValue("error", out object ec) ? ec as string : null);
            var b = r.Body;
            return new HeartbeatInfo
            {
                RegistrationId = b.TryGetValue("registration_id", out object id) ? id as string : null,
                Label = b.TryGetValue("label", out object lb) ? lb as string : null,
                Generation = b.TryGetValue("generation", out object g) && g is long gl ? (int)gl : 0,
                Status = b.TryGetValue("status", out object st) ? st as string : null,
                ServerTime = b.TryGetValue("server_time", out object t) ? t as string : null,
                TestDefinitionsVersion = b.TryGetValue("test_definitions_version", out object v) && v is long vl ? (int)vl : 0,
                TestDefinitionsSha256 = b.TryGetValue("test_definitions_sha256", out object sh) ? sh as string : null,
                Retention = new RetentionPolicy
                {
                    KeepDays = b.TryGetValue("retention_days", out object d) && d is long dl ? (int)Math.Max(1, Math.Min(3650, dl)) : 30,
                    RequireItmsAccepted = b.TryGetValue("retention_require_itms", out object ri) && ri is bool rb && rb,
                },
                ItmsRelayEnabled = b.TryGetValue("itms_relay_enabled", out object ie) && ie is bool ib && ib,
                ConfigVersion = b.TryGetValue("config_version", out object cv) && cv is long cvl ? cvl : 0,
                ConfigSha256 = b.TryGetValue("config_sha256", out object cs) ? cs as string : null,
                DirectorySha256 = b.TryGetValue("directory_sha256", out object ds) ? ds as string : null,
                OfflineDays = b.TryGetValue("offline_days", out object od) && od is long odl ? (int)Math.Max(0, Math.Min(365, odl)) : 7,
                MinimumVersion = b.TryGetValue("minimum_version", out object mv) ? mv as string ?? "" : "",
                ComputerApprovalRequired = b.TryGetValue("computer_approval_required", out object car) && car is bool cab && cab,
                WifiSha256 = b.TryGetValue("wifi_sha256", out object ws) ? ws as string : null,
                Itms = b.TryGetValue("itms", out object im) && im is Dictionary<string, object> imd ? BBTech.Core.Integration.ItmsAuthorization.FromHub(imd, _clock()) : null,
                QcApprovers = b.TryGetValue("qc_approvers", out object qa) && qa is List<object> qal ? qal.OfType<string>().ToList() : null,
            };
        }

        /// <summary>Uploads one record and records the receipt in its ledger. Returns true when the backup is verified.</summary>
        public async Task<bool> UploadAsync(UsbRecordStore store, StoredInspection s, CancellationToken ct = default(CancellationToken))
        {
            Reply r;
            try { r = await SendAsync(HttpMethod.Post, "/v2/inspections", s.Record.ToEnvelopeJson(), ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                s.Ledger.RecordBackupFailed(_clock(), "Server not reachable: " + ex.Message);
                store.SaveLedger(s);
                return false;
            }
            if (!r.Ok || r.Body == null)
            {
                string code = r.Body != null && r.Body.TryGetValue("error", out object c) ? c as string : null;
                s.Ledger.RecordBackupFailed(_clock(), "HTTP " + (int)r.Status + (code == null ? "" : " " + code) + ": " + r.Error);
                store.SaveLedger(s);
                // Refusals about this one record (made on another USB, unknown USB id) reject only the record;
                // only a refusal of the credential itself stops the sync pass and blocks the USB.
                bool recordOnly = code == "USB_MISMATCH" || code == "NOT_YOUR_RECORD" || code == "USB_UNKNOWN";
                if (!recordOnly && (r.Status == HttpStatusCode.Unauthorized || (int)r.Status == 403 || (int)r.Status == 428 || code == "USB_NOT_ACTIVE"))
                    throw new SyncRefusedException((int)r.Status, r.Error, code);
                return false;
            }
            var b = r.Body;
            var receipt = new BackupReceipt
            {
                ReceiptId = b.TryGetValue("receipt_id", out object rid) ? rid as string : null,
                InspectionId = b.TryGetValue("inspection_id", out object iid) ? iid as string : null,
                Revision = b.TryGetValue("revision", out object rev) && rev is long rl ? (int)rl : 0,
                Sha256 = b.TryGetValue("sha256", out object sha) ? sha as string : null,
                StoredAt = b.TryGetValue("stored_at", out object at) ? at as string : null,
            };
            bool ok = s.Ledger.RecordBackupReceipt(receipt, _clock());
            store.SaveLedger(s);
            return ok;
        }

        // ------------------------------------------------------------------ hardware snapshots

        private static string Text(Dictionary<string, object> b, string key) =>
            b != null && b.TryGetValue(key, out object v) && v != null ? Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) : null;

        /// <summary>
        /// Sends the hardware snapshots that are due, oldest first. A snapshot counts as sent only when the receipt names
        /// the same id and the same SHA-256. Problems are written to <see cref="SyncPassResult.SnapshotMessage"/> and the
        /// snapshot's own state, never to the pass's errors, so they cannot fail the inspection sync.
        /// </summary>
        public async Task UploadSnapshotsAsync(HardwareSnapshotStore snapshots, SyncPassResult result, CancellationToken ct = default(CancellationToken))
        {
            foreach (var s in snapshots.All().Where(x => x.Due(_clock())))
            {
                Reply r;
                try { r = await SendAsync(HttpMethod.Post, "/v2/hardware/snapshots", s.Snapshot.ToJson(), ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
                {
                    snapshots.MarkFailed(s, "Server not reachable: " + ex.Message, permanent: false);
                    result.SnapshotMessage = "Server not reachable: " + ex.Message;
                    break;   // the next ones would fail the same way
                }
                int status = (int)r.Status;
                if (status == 404) { result.SnapshotsUnsupported = true; break; }                        // an older Hub: not an attempt, not an error
                if (status == 401 || status == 403 || status == 428) { result.SnapshotMessage = "HTTP " + status + ": " + r.Error; break; } // about this USB, not about the snapshot
                if (status == 200 || status == 201)
                {
                    bool matches = Guid.TryParse(Text(r.Body, "snapshot_id"), out var id) && id == s.Snapshot.SnapshotId &&
                                   string.Equals(Text(r.Body, "sha256"), s.Snapshot.Sha256, StringComparison.Ordinal);
                    if (matches) { snapshots.MarkSent(s, Text(r.Body, "laptop_id"), Text(r.Body, "received_at")); result.SnapshotsUploaded++; continue; }
                    snapshots.MarkFailed(s, "The Hub's receipt does not match the snapshot.", permanent: false);
                    result.SnapshotMessage = "The Hub's receipt does not match the snapshot; it stays queued.";
                    continue;
                }
                bool permanent = status == 400 || status == 409 || status == 413 || status == 422;
                string error = "HTTP " + status + ": " + r.Error;
                snapshots.MarkFailed(s, error, permanent);
                result.SnapshotMessage = error;
                if (permanent) { result.SnapshotsRefused++; continue; }
                break;       // 5xx, 429 or something unexpected: give the Hub time
            }
            result.SnapshotsPending = snapshots.All().Count(x => x.State == SnapshotState.Queued);
        }

        /// <summary>
        /// 2.15: sends the test records (one per attempt) that wait on the USB, oldest first, at most 200 per request,
        /// until none is left or the Hub stops answering. A record leaves the queue only when the Hub's answer covers it
        /// as accepted or already present; one the Hub refuses is kept with the reason and not sent again. A Hub without
        /// this route (404/405) is remembered and asked again an hour later. Problems are written to
        /// <see cref="SyncPassResult.TestEventMessage"/>, never to the pass's errors: this upload cannot fail the sync.
        /// </summary>
        public async Task UploadTestEventsAsync(TestEventOutbox box, SyncPassResult result, CancellationToken ct = default(CancellationToken), int maxRequests = 30)
        {
            if (box == null || result == null) return;
            try
            {
                if (box.PendingCount == 0) return;
                var hold = box.ReadHold();
                if (hold.Active(_clock())) { result.TestEventsUnsupported = hold.Code == TestEventHold.Unsupported; if (!result.TestEventsUnsupported) result.TestEventMessage = hold.Message; return; }
                int size = TestEventBuilder.MaxPerRequest;
                for (int request = 0; request < maxRequests; request++)
                {
                    var batch = box.Pending(size);
                    if (batch.Count == 0) break;
                    Reply r;
                    try { r = await SendAsync(HttpMethod.Post, "/v2/laptops/test-events", TestEventBuilder.RequestJson(batch.Select(b => b.Event)), ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException) { result.TestEventMessage = "Test records were not sent: the Hub could not be reached. They stay on the USB."; break; }
                    int status = (int)r.Status;
                    if (status == 404 || status == 405)
                    {
                        // An older Hub. Not an error and nothing to show: the records wait and the question is asked again later.
                        box.Hold(TestEventHold.Unsupported, "The Inspection Hub does not take test records yet.", TimeSpan.FromHours(1));
                        result.TestEventsUnsupported = true;
                        break;
                    }
                    if (status == 401 || status == 403 || status == 428) { result.TestEventMessage = "Test records were not sent (HTTP " + status + ": " + r.Error + "). They stay on the USB."; break; }   // about this USB, not about the records
                    if (status == 400 || status == 413 || status == 422)
                    {
                        // The whole request was refused. With several records in it, try smaller requests to find the one at fault.
                        if (batch.Count > 1) { size = Math.Max(1, batch.Count / 2); continue; }
                        box.MarkRejected(batch[0], "INVALID", "HTTP " + status + ": " + r.Error);
                        continue;
                    }
                    if (!(status == 200 || status == 201) || r.Body == null)
                    {
                        string why = "Test records were not sent (HTTP " + status + "). They stay on the USB and are sent again later.";
                        box.Hold(TestEventHold.Busy, why, TimeSpan.FromMinutes(10));
                        result.TestEventMessage = why;
                        break;
                    }

                    var refused = new Dictionary<string, (string Code, string Reason)>(StringComparer.OrdinalIgnoreCase);
                    if (r.Body.TryGetValue("rejected", out object rej) && rej is List<object> list)
                        foreach (var item in list.OfType<Dictionary<string, object>>())
                        {
                            string id = Text(item, "event_id");
                            if (!string.IsNullOrEmpty(id)) refused[id] = (Text(item, "code") ?? "", Text(item, "reason") ?? "");
                        }
                    long Count(string key) => long.TryParse(Text(r.Body, key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out long n) ? n : -1;
                    long accepted = Count("accepted"), present = Count("already_present");
                    var ok = batch.Where(b => !refused.ContainsKey(b.Event.EventId)).ToList();
                    // The answer must account for every record of the request; otherwise nothing is taken as sent.
                    if (accepted < 0 || present < 0 || accepted + present != ok.Count)
                    {
                        string why = "The Hub's answer about the test records did not match what was sent. They stay on the USB and are sent again later.";
                        box.Hold(TestEventHold.Mismatch, why, TimeSpan.FromMinutes(10));
                        result.TestEventMessage = why;
                        break;
                    }
                    foreach (var b in batch.Where(b => refused.ContainsKey(b.Event.EventId)))
                        box.MarkRejected(b, refused[b.Event.EventId].Code, refused[b.Event.EventId].Reason);
                    box.MarkSent(ok);
                    result.TestEventsSent += ok.Count;
                    box.ClearHold();
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is FormatException)
            {
                result.TestEventMessage = "Test records could not be read from the USB this time: " + ex.Message;
            }
            finally
            {
                try
                {
                    result.TestEventsPending = box.PendingCount;
                    result.TestEventsRejected = box.RejectedCount;
                    if (result.TestEventsRejected > 0 && result.TestEventMessage == null)
                    {
                        var first = box.Rejected().FirstOrDefault();
                        result.TestEventMessage = "Test records the Hub refused: " + result.TestEventsRejected + ". They are kept on the USB and not sent again" +
                                                  (first == null ? "." : " (first: " + first.Code + (first.Reason.Length > 0 ? ", " + first.Reason : "") + ").");
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }

        /// <summary>
        /// Asks whether an administrator requested a hardware scan of this laptop. Null when there is none, when the
        /// laptop cannot be identified, or when the Hub is older and does not know the question.
        /// </summary>
        public async Task<ScanRequest> ClaimScanRequestAsync(SnapshotLaptop laptop, CancellationToken ct = default(CancellationToken))
        {
            if (laptop == null || !laptop.IsIdentified) return null;
            var r = await SendAsync(HttpMethod.Post, "/v2/hardware/scan-requests/claim", CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal) { ["laptop"] = laptop.ToMap() }), ct).ConfigureAwait(false);
            if (!r.Ok || r.Body == null || !(r.Body.TryGetValue("request", out object q) && q is Dictionary<string, object> m)) return null;
            try { return ScanRequest.FromMap(m, r.Date.HasValue ? _clock() - r.Date.Value.UtcDateTime : TimeSpan.Zero); }
            catch (FormatException) { return null; }
        }

        /// <summary>Tells the Hub that a requested scan is RUNNING or FAILED. (It is complete when its snapshot arrives.)</summary>
        public async Task<bool> ReportScanStatusAsync(ScanRequest request, string status, string error = null, CancellationToken ct = default(CancellationToken))
        {
            if (status != "RUNNING" && status != "FAILED") throw new ArgumentException("Only RUNNING or FAILED can be reported.", nameof(status));
            var body = new Dictionary<string, object>(StringComparer.Ordinal) { ["status"] = status };
            if (!string.IsNullOrEmpty(error)) body["error"] = error.Length > 200 ? error.Substring(0, 200) : error;
            var r = await SendAsync(HttpMethod.Post, "/v2/hardware/scan-requests/" + request.RequestId + "/status", CanonicalJson.Write(body), ct).ConfigureAwait(false);
            return r.Ok;
        }

        /// <summary>Snapshots and scan requests: the last, optional part of a pass. Nothing here can fail the pass.</summary>
        private async Task SyncHardwareAsync(UsbRecordStore store, SyncPassResult result, bool runCleanup, CancellationToken ct)
        {
            try
            {
                var snapshots = new HardwareSnapshotStore(store.Root, _clock);
                await UploadSnapshotsAsync(snapshots, result, ct).ConfigureAwait(false);
                if (runCleanup) snapshots.Cleanup(result.Heartbeat.Retention);
                if (Laptop != null) result.ScanRequested = await ClaimScanRequestAsync(Laptop, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is FormatException || ex is InvalidOperationException)
            {
                result.SnapshotMessage = "Hardware snapshots: " + ex.Message;
            }
        }

        /// <summary>Sends this record's new local events (saved, QR, JSON export, cleanup) to the server.</summary>
        public async Task<int> ReportEventsAsync(UsbRecordStore store, StoredInspection s, CancellationToken ct = default(CancellationToken))
        {
            var pending = s.Ledger.UnreportedClientEvents();
            if (pending.Count == 0) { s.Ledger.ReportedEventCount = s.Ledger.Events.Count; return 0; }
            string json = CanonicalJson.Write(new Dictionary<string, object> { ["events"] = pending.Select(e => (object)e.ToMap()).ToList() });
            var r = await SendAsync(HttpMethod.Post, "/v2/inspections/" + s.InspectionId + "/revisions/" + s.Revision + "/events", json, ct).ConfigureAwait(false);
            if (!r.Ok) return -1;
            s.Ledger.ReportedEventCount = s.Ledger.Events.Count;
            store.SaveLedger(s);
            return pending.Count;
        }

        /// <summary>Fetches ITMS progress for backed-up records whose ITMS review is still open, and adds it to their ledgers.</summary>
        public async Task<int> RefreshItmsAsync(UsbRecordStore store, IList<StoredInspection> records, CancellationToken ct = default(CancellationToken))
        {
            var open = records.Where(s => s.Status.Backup == BackupState.Verified && !s.Status.ItmsReviewerDecided).ToList();
            int updates = 0;
            for (int i = 0; i < open.Count; i += 200)
            {
                var chunk = open.Skip(i).Take(200).ToList();
                var ids = chunk.Select(s => (object)s.Record.InspectionId.ToString()).Distinct().ToList();
                var r = await SendAsync(HttpMethod.Post, "/v2/inspections/status", CanonicalJson.Write(new Dictionary<string, object> { ["inspection_ids"] = ids }), ct).ConfigureAwait(false);
                if (!r.Ok || r.Body == null || !(r.Body.TryGetValue("inspections", out object list) && list is List<object> items)) continue;
                foreach (var item in items.OfType<Dictionary<string, object>>())
                {
                    string id = item.TryGetValue("inspection_id", out object x) ? x as string : null;
                    if (!(item.TryGetValue("revisions", out object revs) && revs is List<object> revList)) continue;
                    foreach (var rev in revList.OfType<Dictionary<string, object>>())
                    {
                        int number = rev.TryGetValue("revision", out object n) && n is long nl ? (int)nl : 0;
                        string sha = rev.TryGetValue("sha256", out object hs) ? hs as string : null;
                        var local = chunk.FirstOrDefault(s => s.Record.InspectionId.ToString() == id && s.Record.Revision == number);
                        if (local == null || sha != local.Record.Sha256) continue; // never take ITMS state for a different record
                        var events = (rev.TryGetValue("events", out object ev) && ev is List<object> evList ? evList : new List<object>())
                            .OfType<Dictionary<string, object>>().Select(DeliveryEvent.FromMap).ToList();
                        int added = local.Ledger.MergeServerItmsEvents(events);
                        if (added > 0)
                        {
                            store.SaveLedger(local);
                            updates += added;
                        }
                    }
                }
            }
            return updates;
        }

        /// <summary>
        /// Downloads the test definitions in force. Returned only when the content's hash equals
        /// <paramref name="expectedSha256"/> (from the heartbeat), so a damaged or substituted reply is never used.
        /// </summary>
        public async Task<TestDefinitionSet> FetchTestDefinitionsAsync(string expectedSha256, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/test-definitions", null, ct).ConfigureAwait(false);
            if (!r.Ok) return null;
            try
            {
                var set = TestDefinitionSet.FromJson(r.Text);
                return set.Sha256 == expectedSha256 ? set : null;
            }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException) { return null; }
        }

        /// <summary>
        /// Downloads this USB's configuration. Used only when its settings hash to <paramref name="expectedSha256"/>
        /// (from the heartbeat) and every value passes the same checks the Hub applies.
        /// </summary>
        public async Task<EffectiveConfig> FetchConfigAsync(string expectedSha256, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/config", null, ct).ConfigureAwait(false);
            if (!r.Ok) return null;
            var cfg = EffectiveConfig.FromJson(r.Text);
            return cfg != null && string.Equals(cfg.Sha256, expectedSha256, StringComparison.Ordinal) ? cfg : null;
        }

        /// <summary>The Hub's departments and employees, accepted only if they match the hash the heartbeat announced.</summary>
        public async Task<StaffDirectory> FetchDirectoryAsync(string expectedSha256, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/directory", null, ct).ConfigureAwait(false);
            if (!r.Ok) return null;
            try { return StaffDirectory.FromJson(r.Text, expectedSha256); }
            catch (FormatException) { return null; }
        }

        /// <summary>
        /// Checks a technician authorization code an administrator created for this USB in the Hub (formatting
        /// preparation, recovery, update install/undo, the local audit log). True when the Hub accepts it (the code
        /// is then used up). There is no PIN on the USB: the Hub authorizes every protected local operation.
        /// </summary>
        public async Task<bool> RedeemAdminAuthorizationAsync(string code, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Post, "/v2/usb/admin-authorization", CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal) { ["code"] = code ?? "" }), ct).ConfigureAwait(false);
            if (r.Ok) return true;
            if ((int)r.Status == 400) return false;
            throw new SyncRefusedException((int)r.Status, r.Error, r.Body != null && r.Body.TryGetValue("error", out object ec) ? ec as string : null);
        }

        /// <summary>The Hub's BBTECH Wi-Fi networks, accepted only if they match the hash the heartbeat announced.</summary>
        public async Task<WorkplaceWifi> FetchWifiAsync(string expectedSha256, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/wifi-networks", null, ct).ConfigureAwait(false);
            if (!r.Ok) return null;
            try { return WorkplaceWifi.FromJson(r.Text, expectedSha256); }
            catch (FormatException) { return null; }
        }

        /// <summary>
        /// Asks the Hub whether this USB may send to ITMS now. Null when the Hub is older than 2.4.0 (it has no such
        /// route) or did not answer; the caller then keeps what it knew, within its time limit.
        /// </summary>
        public async Task<BBTech.Core.Integration.ItmsAuthorization> ItmsPermissionAsync(CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/itms/permission", null, ct).ConfigureAwait(false);
            if (r.Ok && r.Body != null) return BBTech.Core.Integration.ItmsAuthorization.FromHub(r.Body, _clock());
            // Refused outright (suspended, lost, held, wrong computer): that is an answer, and it is "no".
            if ((int)r.Status == 401 || (int)r.Status == 403 || (int)r.Status == 428)
                return BBTech.Core.Integration.ItmsAuthorization.FromHub(new Dictionary<string, object>(StringComparer.Ordinal) { ["allowed"] = false, ["reason"] = "USB_NOT_ACTIVE", ["message"] = r.Error }, _clock());
            return null;
        }

        /// <summary>
        /// The ITMS address and key for a permitted USB. They are returned to the caller only, kept in memory, and never
        /// logged or written to the USB. Returns <paramref name="permission"/> unchanged when the Hub refuses.
        /// </summary>
        public async Task<BBTech.Core.Integration.ItmsAuthorization> ItmsCredentialAsync(BBTech.Core.Integration.ItmsAuthorization permission, CancellationToken ct = default(CancellationToken))
        {
            if (permission == null || !permission.Allowed) return permission;
            var r = await SendAsync(HttpMethod.Get, "/v2/itms/credential", null, ct).ConfigureAwait(false);
            return r.Ok && r.Body != null ? permission.WithCredential(r.Body) : permission;
        }

        /// <summary>Tells the Hub how this USB's own direct sending ended. Only the outcome: never the specifications.</summary>
        public async Task<bool> ReportItmsSubmissionAsync(string requestId, string outcome, string errorCategory, int? httpStatus, string serialNumber, CancellationToken ct = default(CancellationToken), string profile = null, string environment = null)
        {
            var body = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["request_id"] = requestId ?? "", ["outcome"] = outcome ?? "", ["error_category"] = errorCategory ?? "", ["serial_number"] = serialNumber ?? "",
            };
            if (httpStatus != null) body["http_status"] = (long)httpStatus.Value;
            // Where it was sent (Hub 2.5 and newer keep it; an older Hub ignores it).
            if (!string.IsNullOrEmpty(profile)) body["profile"] = profile;
            if (!string.IsNullOrEmpty(environment)) body["environment"] = environment;
            var r = await SendAsync(HttpMethod.Post, "/v2/itms/submissions", CanonicalJson.Write(body), ct).ConfigureAwait(false);
            return r.Ok;
        }

        /// <summary>
        /// Tells the Hub about a new inspection or a saved Software inspection. True when the Hub has it (also when it had it
        /// already); false when it could not be delivered now. <paramref name="unsupported"/> is true when the Hub is older
        /// than 2.4.2 and does not know the route: the event then simply waits.
        /// </summary>
        public async Task<bool> SendWorkEventAsync(WorkEvent e, Action<bool> unsupported = null, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Post, "/v2/laptops/work-events", CanonicalJson.Write(e.ToMap()), ct).ConfigureAwait(false);
            unsupported?.Invoke((int)r.Status == 404 || (int)r.Status == 405);
            return r.Ok;
        }

        /// <summary>What the Hub knows about this laptop (department states, Final QC entered in the Hub); null when unknown there, unreachable, or the Hub is older than 2.4.2.</summary>
        public async Task<HubLaptopStatus> GetLaptopWorkStatusAsync(string identityKey, CancellationToken ct = default(CancellationToken))
        {
            if (string.IsNullOrEmpty(identityKey)) return null;
            var r = await SendAsync(HttpMethod.Get, "/v2/laptops/work-status?identity_key=" + Uri.EscapeDataString(identityKey), null, ct).ConfigureAwait(false);
            return r.Ok ? HubLaptopStatus.FromReply(identityKey, r.Body, DateTime.UtcNow) : null;
        }

        /// <summary>The hash of the Wi-Fi list the caller already has (set before a sync pass; null = none).</summary>
        public string KnownWifiSha256 { get; set; }

        /// <summary>Checks a PIN reset code an administrator created for this USB. True when the Hub allows the reset (the code is then used up).</summary>
        public async Task<bool> RedeemPinResetAsync(string code, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Post, "/v2/usb/pin-reset", CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal) { ["code"] = code ?? "" }), ct).ConfigureAwait(false);
            if (r.Ok) return true;
            if ((int)r.Status == 400) return false;
            throw new SyncRefusedException((int)r.Status, r.Error, r.Body != null && r.Body.TryGetValue("error", out object ec) ? ec as string : null);
        }

        /// <summary>Tells the Hub about something that happened to this USB (formatting, recovery, update...).</summary>
        public async Task<bool> ReportUsbEventAsync(string type, string detail, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Post, "/v2/usb/events", CanonicalJson.Write(new Dictionary<string, object>(StringComparer.Ordinal) { ["type"] = type ?? "", ["detail"] = detail ?? "" }), ct).ConfigureAwait(false);
            return r.Ok;
        }

        /// <summary>The release the Hub offers this USB, or null when nothing is offered (or the Hub has no releases).</summary>
        public async Task<ReleaseInfo> CheckForUpdateAsync(string currentVersion, string channel = "stable", CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/updates/latest?channel=" + Uri.EscapeDataString(channel ?? "stable") + "&current=" + Uri.EscapeDataString(currentVersion ?? ""), null, ct).ConfigureAwait(false);
            if (!r.Ok || r.Body == null) throw new SyncRefusedException((int)r.Status, r.Error);
            string action = r.Body.TryGetValue("action", out object a) ? a as string : "NONE";
            if (action != "UPDATE" && action != "ROLLBACK" || !(r.Body.TryGetValue("release", out object rel) && rel is Dictionary<string, object> m)) return null;
            return new ReleaseInfo
            {
                Version = CanonicalJson.Str(m, "version"), Channel = channel, Sha256 = CanonicalJson.Str(m, "sha256"),
                SizeBytes = CanonicalJson.Int(m, "size_bytes") ?? 0, Notes = CanonicalJson.Str(m, "notes"), PublishedAt = CanonicalJson.Str(m, "published_at"),
                CurrentWithdrawn = action == "ROLLBACK",
            };
        }

        /// <summary>Downloads a release into the updater's staging folder; the updater verifies it.</summary>
        public async Task<string> DownloadUpdateAsync(ReleaseInfo release, AppUpdater updater, CancellationToken ct = default(CancellationToken))
        {
            using (var req = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/v2/updates/" + Uri.EscapeDataString(release.Version) + "/file"))
            {
                req.Headers.Add(ApiKeyHeader, _apiKey);
                AddComputer(req, Computer);
                using (var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode) throw new SyncRefusedException((int)resp.StatusCode, "The update could not be downloaded (HTTP " + (int)resp.StatusCode + ").");
                    using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        return updater.Stage(stream, release);
                }
            }
        }

        /// <summary>Asks the server to send one inspection to ITMS through its relay. Nothing is sent from this laptop.</summary>
        public async Task<(bool Queued, bool RelayEnabled, string Message)> RequestItmsAsync(InspectionId id, string requestedBy, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Post, "/v2/inspections/" + id + "/itms", CanonicalJson.Write(new Dictionary<string, object> { ["requested_by"] = requestedBy ?? "" }), ct).ConfigureAwait(false);
            if (!r.Ok || r.Body == null) return (false, false, r.Error);
            bool queued = r.Body.TryGetValue("queued", out object q) && q is bool qb && qb;
            bool relay = r.Body.TryGetValue("relay_enabled", out object re) && re is bool rb && rb;
            string prev = r.Body.TryGetValue("previous_state", out object p) ? p as string : "";
            string msg = queued
                ? (relay ? "Queued for ITMS on the bbtech Inspection Hub. Awaiting ITMS confirmation." : "Queued on the bbtech Inspection Hub. The ITMS relay is switched off, so nothing has been sent yet.")
                : "Already with ITMS (" + prev + ").";
            return (queued, relay, msg);
        }

        /// <summary>Downloads a stored record from the server (recovery after formatting).</summary>
        public async Task<SealedInspection> DownloadAsync(InspectionId id, int revision, CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/inspections/" + id + "/revisions/" + revision + "/record", null, ct).ConfigureAwait(false);
            if (!r.Ok) throw new SyncRefusedException((int)r.Status, r.Error);
            var s = SealedInspection.Open(r.Text);
            if (s.InspectionId != id || s.Revision != revision) throw new FormatException("The server returned a different record.");
            return s;
        }

        /// <summary>What the server holds for this USB: (inspection id, revision, sha256) of each record.</summary>
        public async Task<List<(InspectionId Id, int Revision, string Sha256)>> ManifestAsync(CancellationToken ct = default(CancellationToken))
        {
            var r = await SendAsync(HttpMethod.Get, "/v2/usb/inspections", null, ct).ConfigureAwait(false);
            if (!r.Ok || r.Body == null) throw new SyncRefusedException((int)r.Status, r.Error);
            var list = new List<(InspectionId, int, string)>();
            foreach (var o in (r.Body.TryGetValue("records", out object rec) && rec is List<object> l ? l : new List<object>()).OfType<Dictionary<string, object>>())
                if (InspectionId.TryParse(o.TryGetValue("inspection_id", out object i) ? i as string : null, out var id) && o.TryGetValue("revision", out object rv) && rv is long rvl)
                    list.Add((id, (int)rvl, o.TryGetValue("sha256", out object sh) ? sh as string : null));
            return list;
        }

        /// <summary>
        /// One complete pass: heartbeat, upload everything not yet backed up (oldest first, revisions in order),
        /// report local events, refresh ITMS progress, then apply the retention policy the server sent.
        /// Safe to repeat at any time; an interrupted pass loses nothing.
        /// </summary>
        /// <summary>
        /// One complete synchronisation pass, in order: authorization (heartbeat), configuration, employees and departments,
        /// General Testing and checklists (test definitions), Wi-Fi, upload of every record due (each confirmed only by a
        /// matching receipt), events, ITMS status, retention cleanup and, when <paramref name="checkUpdates"/> is set, the
        /// update metadata. Offline, it stops at the first step: cached data and queued records stay as they are.
        /// </summary>
        /// <summary>
        /// Only the question "may this USB work on this computer now?": one request (the heartbeat), nothing uploaded
        /// and nothing fetched. The answer also carries the name, the configuration hashes and the ITMS permission.
        /// </summary>
        public async Task<SyncPassResult> CheckAsync(UsbRecordStore store, string appVersion, CancellationToken ct = default(CancellationToken))
        {
            var result = new SyncPassResult();
            if (!IsConfigured) { result.Errors.Add("The bbtech Inspection Hub is not configured on this USB."); return result; }
            try
            {
                result.Heartbeat = await HeartbeatAsync(store, appVersion, ct).ConfigureAwait(false);
                result.Reachable = true;
                if (result.Heartbeat.Status != "ACTIVE") { result.UsbBlocked = true; result.Errors.Add("This USB is " + result.Heartbeat.Status + " on the server."); }
            }
            catch (SyncRefusedException ex) { Refused(result, ex); }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                result.Errors.Add("Server not reachable: " + ex.Message);
            }
            return result;
        }

        private static void Refused(SyncPassResult result, SyncRefusedException ex)
        {
            result.Reachable = ex.StatusCode != 0;
            result.UsbBlocked = ex.StatusCode == 401 || ex.StatusCode == 403 || ex.StatusCode == 428;
            result.RefusalCode = ex.ErrorCode;
            result.Errors.Add(ex.Message);
        }

        /// <param name="afterHeartbeat">Called once, as soon as the Hub has answered that this USB is active: the caller can
        /// act on the authorization at once, while records are still being uploaded.</param>
        public async Task<SyncPassResult> SyncAsync(UsbRecordStore store, string appVersion, bool runCleanup = true, CancellationToken ct = default(CancellationToken), bool checkUpdates = false,
                                                    Action<SyncPassResult> afterHeartbeat = null)
        {
            var result = new SyncPassResult();
            if (!IsConfigured) { result.Errors.Add("The bbtech Inspection Hub is not configured on this USB."); return result; }
            try
            {
                result.Heartbeat = await HeartbeatAsync(store, appVersion, ct).ConfigureAwait(false);
                result.Reachable = true;
                if (result.Heartbeat.Status != "ACTIVE") { result.UsbBlocked = true; result.Errors.Add("This USB is " + result.Heartbeat.Status + " on the server."); return result; }
                try { afterHeartbeat?.Invoke(result); } catch (Exception) { /* the caller's display; never stops the pass */ }

                if (!string.IsNullOrEmpty(result.Heartbeat.ConfigSha256) && result.Heartbeat.ConfigSha256 != store.ReadConfig()?.Sha256)
                {
                    var cfg = await FetchConfigAsync(result.Heartbeat.ConfigSha256, ct).ConfigureAwait(false);
                    if (cfg != null)
                    {
                        store.WriteConfig(cfg);
                        result.ConfigApplied = cfg;
                        await ReportUsbEventAsync("CONFIG_APPLIED", "configuration version " + cfg.Version, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        result.Errors.Add("The configuration from the bbtech Inspection Hub could not be verified; the previous one stays in use.");
                        await ReportUsbEventAsync("CONFIG_REJECTED", "expected " + result.Heartbeat.ConfigSha256, ct).ConfigureAwait(false);
                    }
                }

                if (!string.IsNullOrEmpty(result.Heartbeat.DirectorySha256) && result.Heartbeat.DirectorySha256 != store.ReadDirectory()?.Sha256)
                {
                    var dir = await FetchDirectoryAsync(result.Heartbeat.DirectorySha256, ct).ConfigureAwait(false);
                    if (dir != null)
                    {
                        store.WriteDirectory(dir);
                        result.DirectoryApplied = dir;
                        await ReportUsbEventAsync("DIRECTORY_APPLIED", dir.Departments.Count + " departments, " + dir.Employees.Count + " employees", ct).ConfigureAwait(false);
                    }
                    else
                    {
                        result.Errors.Add("The employee list from the bbtech Inspection Hub could not be verified; the previous one stays in use.");
                        await ReportUsbEventAsync("DIRECTORY_REJECTED", "expected " + result.Heartbeat.DirectorySha256, ct).ConfigureAwait(false);
                    }
                }

                if (!string.IsNullOrEmpty(result.Heartbeat.TestDefinitionsSha256) && result.Heartbeat.TestDefinitionsSha256 != store.ReadTestDefinitions()?.Sha256)
                {
                    var set = await FetchTestDefinitionsAsync(result.Heartbeat.TestDefinitionsSha256, ct).ConfigureAwait(false);
                    if (set != null)
                    {
                        store.WriteTestDefinitions(set);
                        result.TestDefinitionsApplied = set;
                        await ReportUsbEventAsync("TEST_DEFINITIONS_APPLIED", "version " + set.Version, ct).ConfigureAwait(false);
                    }
                    else
                    {
                        result.Errors.Add("The test configuration from the bbtech Inspection Hub could not be verified; the previous one stays in use.");
                        await ReportUsbEventAsync("TEST_DEFINITIONS_REJECTED", "expected " + result.Heartbeat.TestDefinitionsSha256, ct).ConfigureAwait(false);
                    }
                }

                if (result.Heartbeat.WifiSha256 != null && result.Heartbeat.WifiSha256 != (KnownWifiSha256 ?? WorkplaceWifi.Empty.Sha256))
                {
                    var wifi = await FetchWifiAsync(result.Heartbeat.WifiSha256, ct).ConfigureAwait(false);
                    if (wifi != null) result.WifiReceived = wifi;
                    else result.Errors.Add("The Wi-Fi networks from the bbtech Inspection Hub could not be verified; the previous ones stay in use.");
                }

                var all = store.All(out var damaged);
                foreach (var d in damaged) result.Errors.Add("Damaged file moved to quarantine: " + d.Path + " (" + d.Problem + ")");
                foreach (var s in all.Where(x => x.Status.Backup != BackupState.Verified).OrderBy(x => x.Record.Revision))
                {
                    if (!s.Ledger.UploadDue(_clock())) { result.Deferred++; continue; }   // retry backoff
                    if (await UploadAsync(store, s, ct).ConfigureAwait(false)) result.Uploaded++;
                    else result.Failed++;
                }
                foreach (var s in all.Where(x => x.Status.Backup == BackupState.Verified))
                {
                    int n = await ReportEventsAsync(store, s, ct).ConfigureAwait(false);
                    if (n > 0) result.EventsReported += n;
                }
                result.ItmsUpdates = await RefreshItmsAsync(store, all, ct).ConfigureAwait(false);
                if (runCleanup) result.Cleanup = store.Cleanup(result.Heartbeat.Retention, dryRun: false);
                // Records cleaned now or earlier: their ledgers still have to tell the server.
                foreach (var cleaned in store.CleanedLedgers().Where(c => c.Ledger.UnreportedClientEvents().Count > 0))
                {
                    int n = await ReportEventsAsync(store, cleaned, ct).ConfigureAwait(false);
                    if (n > 0) result.EventsReported += n;
                }
                await SyncHardwareAsync(store, result, runCleanup, ct).ConfigureAwait(false);
                if (checkUpdates)
                {
                    // Not fatal: a failed check leaves everything else in this pass valid.
                    try { result.UpdateOffered = await CheckForUpdateAsync(appVersion, "stable", ct).ConfigureAwait(false); result.UpdateChecked = true; }
                    catch (Exception ex) when (ex is SyncRefusedException || ex is HttpRequestException || ex is TaskCanceledException) { }
                }
            }
            catch (SyncRefusedException ex) { Refused(result, ex); }
            catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
            {
                result.Errors.Add("Server not reachable: " + ex.Message);
            }
            return result;
        }
    }

    public sealed class SyncRefusedException : Exception
    {
        public int StatusCode { get; }
        /// <summary>The server's error code, e.g. COMPUTER_NOT_ACTIVATED, COMPUTER_REVOKED, USB_NOT_ACTIVE (null if none).</summary>
        public string ErrorCode { get; }
        public SyncRefusedException(int statusCode, string message, string errorCode = null) : base(message) { StatusCode = statusCode; ErrorCode = errorCode; }
        public bool ComputerNotActivated => ErrorCode == "COMPUTER_NOT_ACTIVATED" || ErrorCode == "COMPUTER_REVOKED" || ErrorCode == "COMPUTER_ID_REQUIRED";
    }
}
