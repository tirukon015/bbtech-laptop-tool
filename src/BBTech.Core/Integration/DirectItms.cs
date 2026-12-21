using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BBTech.Core.Records;
using BBTech.Core.Security;

namespace BBTech.Core.Integration
{
    /// <summary>Why a laptop may, or may not, be sent to ITMS right now.</summary>
    public enum ItmsGate
    {
        /// <summary>The Hub allows this USB to send, the confirmation is recent, and the address and key are in memory.</summary>
        Ready,
        /// <summary>The Hub has not been asked yet in this session (offline, or the USB is not activated).</summary>
        NotConfirmed,
        /// <summary>The Hub answered: this USB may not send.</summary>
        NotPermitted,
        /// <summary>The last confirmation is older than the Hub allows. The Hub must be reached again.</summary>
        Expired,
        /// <summary>The computer's clock is earlier than the last confirmation, so its age cannot be trusted.</summary>
        ClockChanged,
        /// <summary>Allowed, but the address and key have not been received yet.</summary>
        NoCredential,
    }

    /// <summary>
    /// What the Inspection Hub last said about this USB sending to ITMS. The permission is separate from activation.
    /// The address and key live only in this object, in memory: they are never written to the USB, a log or an
    /// export, so a lost stick carries no ITMS key. A new one is fetched from the Hub whenever the program starts.
    /// </summary>
    public sealed class ItmsAuthorization
    {
        public const int ClockToleranceMinutes = 5;

        public bool Allowed { get; private set; }
        /// <summary>The Hub's machine reason when not allowed (NOT_PERMITTED, USB_NOT_ACTIVE, INTEGRATION_DISABLED ...).</summary>
        public string Reason { get; private set; } = "";
        /// <summary>The Hub's plain sentence for staff when not allowed.</summary>
        public string Message { get; private set; } = "";
        /// <summary>Fingerprint of the address and key now valid. A different value means the key was replaced.</summary>
        public string Sha256 { get; private set; } = "";
        public int ValidHours { get; private set; } = 24;
        /// <summary>This computer's clock when the Hub confirmed. Null until the Hub has answered.</summary>
        public DateTime? ConfirmedAtUtc { get; private set; }
        public string Environment { get; private set; } = "";
        /// <summary>The Hub's API profile this USB sends to (API &amp; Environments), and its name for the screen. Empty with a Hub older than 2.5.</summary>
        public string Profile { get; private set; } = "";
        public string ProfileName { get; private set; } = "";
        /// <summary>How ITMS checks the key: API_KEY (in <see cref="AuthHeader"/>), BEARER or BASIC (<see cref="AuthUser"/>).</summary>
        public string AuthType { get; private set; } = "API_KEY";
        public string AuthHeader { get; private set; } = "x-itms-api-key";
        public string AuthUser { get; private set; } = "";
        public int TimeoutSeconds { get; private set; } = 15;
        /// <summary>2.10.0: the administrator's decision about this USB (<see cref="ItmsStatus"/>.Authorised, NotAuthorised, Suspended).</summary>
        public string Permission { get; private set; } = "";
        /// <summary>2.10.0: whether it can send right now (<see cref="ItmsStatus"/>.Ready, ConnectionNotConfigured ...).</summary>
        public string Status { get; private set; } = "";
        /// <summary>True when the Hub has answered whether this USB may send (as opposed to nothing known yet).</summary>
        public bool Known => ConfirmedAtUtc != null;
        /// <summary>
        /// 2.12.1: the Hub answered, and a Super Admin has not allowed this USB to send to ITMS ("Allow ITMS submission"
        /// is off). The USB is still a full inspection USB. Different from a USB that is allowed but cannot send now.
        /// </summary>
        public bool SubmissionNotEnabled => Known && !Allowed && Permission == ItmsStatus.NotAuthorised;
        public string PermissionText => Known ? ItmsStatus.PermissionText(Permission) : "Not confirmed yet";
        /// <summary>2.12.0: the one ITMS website this USB sends to, with its environment, for the screen: "House Test (TEST)".</summary>
        public string DestinationText => !Known ? "Not confirmed yet"
            : ProfileName.Length > 0 ? ProfileName + (Environment.Length > 0 ? " (" + Environment.ToUpperInvariant() + ")" : "")
            : Permission == ItmsStatus.NotAuthorised ? "None" : ItmsStatus.PermissionText(Permission);
        public string StatusText => Known ? ItmsStatus.StatusText(Status) : "Not confirmed yet";
        public string BaseUrl { get; private set; } = "";
        public string ApiKey { get; private set; } = "";
        public bool HasCredential => BaseUrl.Length > 0 && ApiKey.Length > 0;

        /// <summary>Nothing known yet.</summary>
        public static ItmsAuthorization Unknown() => new ItmsAuthorization();

        /// <summary>From the "itms" object of a heartbeat, or the reply of GET /v2/itms/permission. Never carries a key.</summary>
        public static ItmsAuthorization FromHub(IDictionary<string, object> body, DateTime nowUtc)
        {
            var a = new ItmsAuthorization { ConfirmedAtUtc = nowUtc };
            if (body == null) return a;
            a.Allowed = CanonicalJson.Bool(body, "allowed") == true;
            a.Reason = CanonicalJson.Str(body, "reason") ?? "";
            a.Message = CanonicalJson.Str(body, "message") ?? "";
            a.Sha256 = CanonicalJson.Str(body, "sha256") ?? "";
            long hours = CanonicalJson.Int(body, "valid_hours") ?? 24;
            a.ValidHours = (int)Math.Max(1, Math.Min(720, hours));
            a.Environment = CanonicalJson.Str(body, "environment") ?? "";
            a.Profile = CanonicalJson.Str(body, "profile") ?? "";
            a.ProfileName = CanonicalJson.Str(body, "profile_name") ?? "";
            // A 2.10 Hub says both; with an older Hub they follow from its reason code (the same table the Hub uses).
            string reason = a.Allowed ? "" : a.Reason;
            a.Permission = CanonicalJson.Str(body, "permission") ?? ItmsStatus.PermissionOf(reason);
            a.Status = CanonicalJson.Str(body, "status") ?? ItmsStatus.StatusOf(reason);
            return a;
        }

        /// <summary>The same decision with the address and key from GET /v2/itms/credential.</summary>
        public ItmsAuthorization WithCredential(IDictionary<string, object> body)
        {
            var a = (ItmsAuthorization)MemberwiseClone();
            a.BaseUrl = (CanonicalJson.Str(body, "base_url") ?? "").Trim().TrimEnd('/');
            a.ApiKey = (CanonicalJson.Str(body, "api_key") ?? "").Trim();
            a.Environment = CanonicalJson.Str(body, "environment") ?? "";
            a.Profile = CanonicalJson.Str(body, "profile") ?? a.Profile;
            a.ProfileName = CanonicalJson.Str(body, "profile_name") ?? a.ProfileName;
            string type = (CanonicalJson.Str(body, "auth_type") ?? "").Trim().ToUpperInvariant();
            a.AuthType = type == "BEARER" || type == "BASIC" ? type : "API_KEY";
            string header = (CanonicalJson.Str(body, "auth_header") ?? "").Trim();
            a.AuthHeader = header.Length > 0 && header.Length <= 60 && header.All(ch => char.IsLetterOrDigit(ch) || ch == '-') ? header : "x-itms-api-key";
            a.AuthUser = (CanonicalJson.Str(body, "auth_user") ?? "").Trim();
            long seconds = CanonicalJson.Int(body, "timeout_seconds") ?? 15;
            a.TimeoutSeconds = (int)Math.Max(3, Math.Min(120, seconds));
            string sha = CanonicalJson.Str(body, "sha256");
            if (!string.IsNullOrEmpty(sha)) a.Sha256 = sha;
            return a;
        }

        /// <summary>Keeps the address and key of <paramref name="previous"/> when the Hub says they are still the current ones.</summary>
        public ItmsAuthorization KeepingCredentialOf(ItmsAuthorization previous)
        {
            if (!Allowed || previous == null || !previous.HasCredential || previous.Sha256 != Sha256 || Sha256.Length == 0) return this;
            var a = (ItmsAuthorization)MemberwiseClone();
            a.BaseUrl = previous.BaseUrl; a.ApiKey = previous.ApiKey; a.Environment = previous.Environment;
            a.Profile = previous.Profile; a.ProfileName = previous.ProfileName;
            a.AuthType = previous.AuthType; a.AuthHeader = previous.AuthHeader; a.AuthUser = previous.AuthUser; a.TimeoutSeconds = previous.TimeoutSeconds;
            return a;
        }

        public ItmsGate Check(DateTime nowUtc)
        {
            if (ConfirmedAtUtc == null) return ItmsGate.NotConfirmed;
            if (!Allowed) return ItmsGate.NotPermitted;
            if (nowUtc < ConfirmedAtUtc.Value.AddMinutes(-ClockToleranceMinutes)) return ItmsGate.ClockChanged;
            if (nowUtc > ConfirmedAtUtc.Value.AddHours(ValidHours)) return ItmsGate.Expired;
            return HasCredential ? ItmsGate.Ready : ItmsGate.NoCredential;
        }

        /// <summary>One plain sentence for the screen. Never an address, a key or a code.</summary>
        public string Describe(DateTime nowUtc)
        {
            switch (Check(nowUtc))
            {
                case ItmsGate.Ready: return ProfileName.Length > 0 ? "This USB sends to " + DestinationText + "." : "This USB is allowed to send to ITMS.";
                case ItmsGate.NotPermitted:
                    if (SubmissionNotEnabled) return ItmsStatus.NotEnabledSentence;
                    // A 2.10 Hub's sentence already says what is missing and where it is fixed; an older Hub's needs the hint.
                    if (Message.Length == 0) return "This USB cannot send to ITMS. Ask your administrator.";
                    return Message.Contains("Inspection Hub (") || Message.Contains("A Super Admin") ? Message : Message + " Ask your administrator.";
                case ItmsGate.Expired: return "This USB's ITMS website was last confirmed more than " + ValidHours.ToString(CultureInfo.InvariantCulture) + " hours ago. Connect to the internet so the Inspection Hub can confirm it.";
                case ItmsGate.ClockChanged: return "This computer's clock was changed. Connect to the internet so the Inspection Hub can confirm this USB's ITMS website.";
                case ItmsGate.NoCredential: return "The Inspection Hub allows this USB to send, but the ITMS connection details have not arrived yet. Connect to the internet and try again.";
                default: return "This USB's ITMS website has not been confirmed yet. Connect to the internet so the Inspection Hub can confirm it.";
            }
        }

        public override string ToString() => "ItmsAuthorization(" + (Allowed ? "allowed" : "not allowed") + ")";   // never the key
    }

    public static class ItmsOutboxState
    {
        /// <summary>Saved on the USB; not confirmed by ITMS yet.</summary>
        public const string Pending = "PENDING";
        /// <summary>ITMS confirmed it has the laptop (new or already there).</summary>
        public const string Received = "RECEIVED";
        /// <summary>ITMS refused the content. Sending the same text again cannot succeed.</summary>
        public const string Rejected = "REJECTED";
    }

    /// <summary>One laptop waiting to be sent to ITMS, or the proof that it was. One laptop is always one request.</summary>
    public sealed class ItmsOutboxEntry
    {
        public string RequestId { get; set; }
        /// <summary>Hardware identity (serial, system UUID, board serial), so a second Detect of the same laptop finds this entry.</summary>
        public string LaptopKey { get; set; } = "";
        public string SerialNumber { get; set; } = "";
        public string Label { get; set; } = "";
        /// <summary>The exact text sent to ITMS. It holds specifications only, never a key.</summary>
        public string PayloadJson { get; set; } = "";
        public string State { get; set; } = ItmsOutboxState.Pending;
        public int Attempts { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime? LastAttemptUtc { get; set; }
        public DateTime? NextAttemptUtc { get; set; }
        public DateTime? ReceivedUtc { get; set; }
        public string Receipt { get; set; } = "";
        public string LastCategory { get; set; } = "";
        public string LastMessage { get; set; } = "";
        public int? LastHttpStatus { get; set; }
        /// <summary>True once the outcome now in this entry was told to the Hub.</summary>
        public bool Reported { get; set; }
        public string ToolVersion { get; set; } = "";
        /// <summary>
        /// The ITMS website this request belongs to: the Hub's connection, its environment and its name. Set when the
        /// request is created (2.12.0; earlier versions set it at the first attempt), or at the first sending when the Hub
        /// had not been reached yet, and never changed afterwards: a request made for one ITMS website is never sent to
        /// another, whether or not it was tried.
        /// </summary>
        public string Profile { get; set; } = "";
        public string Environment { get; set; } = "";
        public string ProfileName { get; set; } = "";
        public bool HasDestination => Profile.Length > 0 || Environment.Length > 0;
        /// <summary>True when this request belongs to another ITMS website than the one the USB sends to now.</summary>
        public bool IsFor(ItmsAuthorization auth) => auth != null && Profile == auth.Profile && string.Equals(Environment, auth.Environment, StringComparison.OrdinalIgnoreCase);

        public bool IsPending => State == ItmsOutboxState.Pending;
        public bool Due(DateTime nowUtc) => IsPending && (NextAttemptUtc == null || NextAttemptUtc.Value <= nowUtc);
    }

    /// <summary>
    /// Laptops waiting to be sent to ITMS, kept on the USB (one small file per request) so nothing is lost when the
    /// stick moves to the next laptop or the program closes. Every file carries the SHA-256 of its payload; a file
    /// that does not match is set aside and never sent.
    /// </summary>
    public sealed class ItmsOutbox
    {
        public const string Folder = "itms-outbox";
        public const int KeepReceivedDays = 90;
        private readonly string _dir;
        private readonly Func<DateTime> _clock;
        private readonly object _lock = new object();

        public ItmsOutbox(string dataRoot, Func<DateTime> clock = null)
        {
            _dir = Path.Combine(dataRoot ?? "", Folder);
            _clock = clock ?? (() => DateTime.UtcNow);
        }

        public string Dir => _dir;
        private string PathOf(string requestId) => Path.Combine(_dir, Guid.Parse(requestId).ToString("D") + ".json");

        /// <summary>Retry delay after the given number of failed attempts: 1, 2, 4 ... minutes, at most 30.</summary>
        public static TimeSpan Backoff(int attempts) => TimeSpan.FromMinutes(Math.Min(30, Math.Pow(2, Math.Max(0, attempts - 1))));

        private static string T(DateTime? t) => t == null ? null : t.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        private static DateTime? D(IDictionary<string, object> m, string k) =>
            DateTime.TryParse(CanonicalJson.Str(m, k), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTime?)null;

        public void Save(ItmsOutboxEntry e)
        {
            if (e == null || !Guid.TryParse(e.RequestId, out _)) throw new ArgumentException("A request id must be a UUID.");
            var m = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["schema"] = "bbtech.itms-outbox/1",
                ["request_id"] = Guid.Parse(e.RequestId).ToString("D"),
                ["laptop_key"] = e.LaptopKey ?? "", ["serial_number"] = e.SerialNumber ?? "", ["label"] = e.Label ?? "",
                ["payload"] = e.PayloadJson ?? "",
                ["payload_sha256"] = CanonicalJson.Sha256Hex(new UTF8Encoding(false).GetBytes(e.PayloadJson ?? "")),
                ["state"] = e.State, ["attempts"] = (long)e.Attempts,
                ["created_at"] = T(e.CreatedUtc), ["last_attempt_at"] = T(e.LastAttemptUtc), ["next_attempt_at"] = T(e.NextAttemptUtc), ["received_at"] = T(e.ReceivedUtc),
                ["receipt"] = e.Receipt ?? "", ["last_category"] = e.LastCategory ?? "", ["last_message"] = e.LastMessage ?? "",
                ["last_http_status"] = e.LastHttpStatus == null ? null : (object)(long)e.LastHttpStatus.Value,
                ["reported"] = e.Reported, ["tool_version"] = e.ToolVersion ?? "",
                ["profile"] = e.Profile ?? "", ["environment"] = e.Environment ?? "", ["profile_name"] = e.ProfileName ?? "",
            };
            lock (_lock)
            {
                Directory.CreateDirectory(_dir);
                SafeFile.WriteAllBytesAtomic(PathOf(e.RequestId), CanonicalJson.WriteBytes(m));
            }
        }

        private ItmsOutboxEntry Read(string path)
        {
            try
            {
                var m = LenientJson.ParseObject(File.ReadAllText(path, Encoding.UTF8));
                if (m == null) return null;
                string payload = CanonicalJson.Str(m, "payload") ?? "";
                if (CanonicalJson.Sha256Hex(new UTF8Encoding(false).GetBytes(payload)) != CanonicalJson.Str(m, "payload_sha256")) return null;
                string id = CanonicalJson.Str(m, "request_id");
                if (!Guid.TryParse(id, out _)) return null;
                long? http = CanonicalJson.Int(m, "last_http_status");
                return new ItmsOutboxEntry
                {
                    RequestId = id, LaptopKey = CanonicalJson.Str(m, "laptop_key") ?? "", SerialNumber = CanonicalJson.Str(m, "serial_number") ?? "",
                    Label = CanonicalJson.Str(m, "label") ?? "", PayloadJson = payload, State = CanonicalJson.Str(m, "state") ?? ItmsOutboxState.Pending,
                    Attempts = (int)(CanonicalJson.Int(m, "attempts") ?? 0), CreatedUtc = D(m, "created_at") ?? _clock(),
                    LastAttemptUtc = D(m, "last_attempt_at"), NextAttemptUtc = D(m, "next_attempt_at"), ReceivedUtc = D(m, "received_at"),
                    Receipt = CanonicalJson.Str(m, "receipt") ?? "", LastCategory = CanonicalJson.Str(m, "last_category") ?? "",
                    LastMessage = CanonicalJson.Str(m, "last_message") ?? "", LastHttpStatus = http == null ? (int?)null : (int)http.Value,
                    Reported = CanonicalJson.Bool(m, "reported") == true, ToolVersion = CanonicalJson.Str(m, "tool_version") ?? "",
                    Profile = CanonicalJson.Str(m, "profile") ?? "", Environment = CanonicalJson.Str(m, "environment") ?? "", ProfileName = CanonicalJson.Str(m, "profile_name") ?? "",
                };
            }
            catch (Exception ex) when (ex is IOException || ex is FormatException || ex is UnauthorizedAccessException) { return null; }
        }

        /// <summary>Every readable entry, oldest first. A damaged file is renamed to ".damaged" and left for an administrator.</summary>
        public List<ItmsOutboxEntry> All()
        {
            var list = new List<ItmsOutboxEntry>();
            lock (_lock)
            {
                if (!Directory.Exists(_dir)) return list;
                foreach (string f in Directory.GetFiles(_dir, "*.json"))
                {
                    var e = Read(f);
                    if (e != null) { list.Add(e); continue; }
                    try { string bad = f + ".damaged"; if (File.Exists(bad)) File.Delete(bad); File.Move(f, bad); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
            return list.OrderBy(e => e.CreatedUtc).ToList();
        }

        public ItmsOutboxEntry Find(string requestId)
        {
            if (!Guid.TryParse(requestId, out _)) return null;
            lock (_lock) { string p = PathOf(requestId); return File.Exists(p) ? Read(p) : null; }
        }

        /// <summary>The newest entry for this laptop: a waiting one first, so a second Detect continues the same request.</summary>
        public ItmsOutboxEntry FindForLaptop(string laptopKey)
        {
            if (string.IsNullOrEmpty(laptopKey)) return null;
            var mine = All().Where(e => e.LaptopKey == laptopKey).ToList();
            return mine.LastOrDefault(e => e.IsPending) ?? mine.LastOrDefault(e => e.State == ItmsOutboxState.Received) ?? mine.LastOrDefault();
        }

        /// <summary>Adds a laptop, or returns the entry that already has this request id (its first payload is kept).</summary>
        public ItmsOutboxEntry Enqueue(string requestId, string laptopKey, string serial, string label, string payloadJson, string toolVersion, ItmsAuthorization destination = null)
        {
            var existing = Find(requestId);
            if (existing != null) return existing;
            var e = new ItmsOutboxEntry
            {
                RequestId = Guid.Parse(requestId).ToString("D"), LaptopKey = laptopKey ?? "", SerialNumber = serial ?? "", Label = label ?? "",
                PayloadJson = payloadJson ?? "", CreatedUtc = _clock(), ToolVersion = toolVersion ?? "",
            };
            // The request belongs to the ITMS website this USB sends to now. When the Hub has not said yet, the first sending decides.
            if (destination != null && destination.Allowed && destination.Profile.Length > 0)
            { e.Profile = destination.Profile; e.Environment = destination.Environment; e.ProfileName = destination.ProfileName; }
            Save(e);
            return e;
        }

        /// <summary>Writes what one attempt proved. Received only when ITMS confirmed it; anything else stays or becomes final as ITMS said.</summary>
        public ItmsOutboxEntry Record(ItmsOutboxEntry e, ItmsSendResult result)
        {
            var now = _clock();
            e.Attempts++; e.LastAttemptUtc = now; e.Reported = false;
            e.LastHttpStatus = result.HttpStatusCode;
            e.LastMessage = result.Message ?? "";
            if (result.Outcome == ItmsSendOutcome.Received)
            {
                e.State = ItmsOutboxState.Received; e.ReceivedUtc = now; e.Receipt = result.Receipt ?? ""; e.NextAttemptUtc = null; e.LastCategory = "";
            }
            else if (result.Outcome == ItmsSendOutcome.Rejected)
            {
                e.State = ItmsOutboxState.Rejected; e.NextAttemptUtc = null; e.LastCategory = string.IsNullOrEmpty(result.ServerCode) ? "REJECTED" : result.ServerCode;
            }
            else
            {
                e.State = ItmsOutboxState.Pending;
                e.LastCategory = string.IsNullOrEmpty(result.ServerCode) ? "FAILED" : result.ServerCode;
                // A refused key is not cured by trying faster: wait the longest step, or until the Hub supplies a new key.
                e.NextAttemptUtc = now + (result.IsRetryable ? Backoff(e.Attempts) : TimeSpan.FromMinutes(30));
            }
            Save(e);
            return e;
        }

        /// <summary>Keeps the entry waiting because sending is not allowed or not possible now. Nothing was sent.</summary>
        public ItmsOutboxEntry Hold(ItmsOutboxEntry e, string category, string message)
        {
            e.State = ItmsOutboxState.Pending; e.LastCategory = category ?? ""; e.LastMessage = message ?? ""; e.NextAttemptUtc = null;
            Save(e);
            return e;
        }

        public void MarkReported(ItmsOutboxEntry e) { e.Reported = true; Save(e); }

        /// <summary>Removes proofs of receipt older than <see cref="KeepReceivedDays"/> days. Waiting and refused entries are never removed here.</summary>
        public int Cleanup()
        {
            int n = 0;
            foreach (var e in All().Where(x => x.State == ItmsOutboxState.Received && x.Reported && x.ReceivedUtc != null && x.ReceivedUtc.Value < _clock().AddDays(-KeepReceivedDays)))
                lock (_lock) { try { File.Delete(PathOf(e.RequestId)); File.Delete(PathOf(e.RequestId) + ".bak"); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            return n;
        }

        public int PendingCount => All().Count(e => e.IsPending);

        /// <summary>The outcome word the Hub records for an entry.</summary>
        public static string HubOutcome(ItmsOutboxEntry e)
        {
            if (e.State == ItmsOutboxState.Received) return (e.LastMessage ?? "").StartsWith("Already received", StringComparison.Ordinal) ? "ALREADY_RECEIVED" : "RECEIVED";
            if (e.State == ItmsOutboxState.Rejected) return "REJECTED";
            if (e.LastCategory == "UNAUTHORIZED") return "UNAUTHORIZED";
            return e.Attempts == 0 ? "PENDING" : "FAILED";
        }
    }

    /// <summary>Sends one waiting laptop directly to ITMS, only while the Hub's permission holds.</summary>
    public sealed class DirectItmsSender
    {
        private readonly ItmsOutbox _outbox;
        private readonly System.Net.Http.HttpMessageHandler _handler;
        private readonly Action<string> _log;
        private readonly Func<DateTime> _clock;

        public DirectItmsSender(ItmsOutbox outbox, System.Net.Http.HttpMessageHandler handler = null, Action<string> diagnosticLogger = null, Func<DateTime> clock = null)
        {
            _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
            _handler = handler; _log = diagnosticLogger; _clock = clock ?? (() => DateTime.UtcNow);
        }

        /// <summary>
        /// One attempt. Returns the entry as it now stands: Received only when ITMS confirmed it. When the permission
        /// does not hold, nothing is sent and the entry stays waiting with the reason.
        /// </summary>
        public async Task<ItmsOutboxEntry> SendAsync(ItmsOutboxEntry entry, ItmsAuthorization authorization)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (!entry.IsPending) return entry;
            var auth = authorization ?? ItmsAuthorization.Unknown();
            var gate = auth.Check(_clock());
            if (gate != ItmsGate.Ready) return _outbox.Hold(entry, "NOT_AUTHORIZED_" + gate.ToString().ToUpperInvariant(), auth.Describe(_clock()));
            // One request, one ITMS website. A request that has none yet (the Hub was not reachable when it was made)
            // takes the USB's website now. A request made for another website is never sent to this one, tried or not:
            // it waits, and goes out only if the USB is given its website back.
            if (!entry.HasDestination)
            {
                entry.Profile = auth.Profile; entry.Environment = auth.Environment; entry.ProfileName = auth.ProfileName; _outbox.Save(entry);
            }
            else if (!entry.IsFor(auth))
                return _outbox.Hold(entry, "ENVIRONMENT_CHANGED",
                    "This laptop was saved for " + Named(entry) + ", and this USB now sends to " + (auth.ProfileName.Length > 0 ? auth.DestinationText : "the ITMS " + auth.Environment + " system") +
                    ". It is never moved to another ITMS website by itself. To send it there, press Send to ITMS for this laptop again.");
            var connector = new HttpItmsConnector(() => auth.BaseUrl, () => auth.ApiKey, _handler, _log)
                { AuthType = auth.AuthType, AuthHeader = auth.AuthHeader, AuthUser = auth.AuthUser, TimeoutSeconds = auth.TimeoutSeconds };
            var result = await connector.SendJsonAsync(entry.RequestId, entry.PayloadJson, entry.ToolVersion).ConfigureAwait(false);
            return _outbox.Record(entry, result);
        }

        private static string Named(ItmsOutboxEntry e) =>
            e.ProfileName.Length > 0 ? e.ProfileName + (e.Environment.Length > 0 ? " (" + e.Environment.ToUpperInvariant() + ")" : "")
            : "the ITMS " + (e.Environment.Length > 0 ? e.Environment : "earlier") + " system";
    }
}
