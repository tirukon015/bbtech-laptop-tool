using System;
using System.Collections.Generic;
using System.Linq;

namespace BBTech.Core.Records
{
    /// <summary>Things that can happen to a sealed inspection after it is saved. Persisted as text.</summary>
    public static class DeliveryEventType
    {
        /// <summary>The sealed file was written to the USB, read back and its hash checked.</summary>
        public const string SavedOnUsb = "SAVED_ON_USB";
        /// <summary>The BBTech server returned a receipt whose inspection id, revision and hash match.</summary>
        public const string BackupVerified = "BACKUP_VERIFIED";
        /// <summary>The server answered, but the receipt did not match this record. Counts as not backed up.</summary>
        public const string BackupReceiptRejected = "BACKUP_RECEIPT_REJECTED";
        public const string BackupFailed = "BACKUP_FAILED";
        /// <summary>A request reached ITMS and got a 2xx reply that could not be validated. Proves nothing.</summary>
        public const string ItmsSubmittedUnconfirmed = "ITMS_SUBMITTED_UNCONFIRMED";
        /// <summary>ITMS returned a validated reply naming this request id with its own request number and item id.</summary>
        public const string ItmsSystemAccepted = "ITMS_SYSTEM_ACCEPTED";
        public const string ItmsSubmitFailed = "ITMS_SUBMIT_FAILED";
        /// <summary>A person in ITMS approved the item (ITMS item status added or linked).</summary>
        public const string ItmsReviewerApproved = "ITMS_REVIEWER_APPROVED";
        public const string ItmsReviewerRejected = "ITMS_REVIEWER_REJECTED";
        public const string QrGenerated = "QR_GENERATED";
        public const string JsonExported = "JSON_EXPORTED";
        /// <summary>The local copy was removed by storage cleanup; the server copy is unaffected.</summary>
        public const string LocalCopyCleaned = "LOCAL_COPY_CLEANED";

        public static readonly string[] All =
        {
            SavedOnUsb, BackupVerified, BackupReceiptRejected, BackupFailed, ItmsSubmittedUnconfirmed, ItmsSystemAccepted,
            ItmsSubmitFailed, ItmsReviewerApproved, ItmsReviewerRejected, QrGenerated, JsonExported, LocalCopyCleaned,
        };
    }

    /// <summary>How a submission travelled to ITMS.</summary>
    public static class ItmsPath
    {
        /// <summary>Sent by the BBTech server from its queue.</summary>
        public const string Relay = "RELAY";
        /// <summary>Requested by the operator with "Send to ITMS"; still carried by the BBTech server.</summary>
        public const string RelayOnRequest = "RELAY_ON_REQUEST";
        /// <summary>ITMS already held the record when the relay sent it, typically because the QR was scanned first.</summary>
        public const string AlreadyPresent = "ALREADY_PRESENT";
        public static bool IsKnown(string p) => p == Relay || p == RelayOnRequest || p == AlreadyPresent;
    }

    public static class BackupState
    {
        public const string NotBackedUp = "NOT_BACKED_UP";
        public const string Failed = "FAILED";
        public const string Verified = "VERIFIED";
    }

    public static class ItmsState
    {
        public const string NotSubmitted = "NOT_SUBMITTED";
        public const string Failed = "FAILED";
        /// <summary>Shown to people as "Awaiting ITMS confirmation".</summary>
        public const string Unconfirmed = "UNCONFIRMED";
        /// <summary>ITMS has stored the request. A person has not reviewed it yet.</summary>
        public const string SystemAccepted = "SYSTEM_ACCEPTED";
        public const string ReviewerApproved = "REVIEWER_APPROVED";
        public const string ReviewerRejected = "REVIEWER_REJECTED";
    }

    /// <summary>One entry in a <see cref="DeliveryLedger"/>. Entries are appended and never changed.</summary>
    public sealed class DeliveryEvent
    {
        public string Type { get; set; }
        /// <summary>UTC, <see cref="RecordTime"/> format.</summary>
        public string At { get; set; }
        /// <summary>Operator name, or "server" / "system".</summary>
        public string Actor { get; set; } = "";
        /// <summary>Receipt id (backup), ITMS request number (ITMS), file name (export).</summary>
        public string Reference { get; set; }
        /// <summary>ITMS item id, when ITMS returned one.</summary>
        public string ItemId { get; set; }
        /// <summary>One of <see cref="ItmsPath"/> for ITMS events.</summary>
        public string Path { get; set; }
        /// <summary>Failure reason or other detail. Never a credential.</summary>
        public string Detail { get; set; }

        public Dictionary<string, object> ToMap()
        {
            var m = new Dictionary<string, object>(StringComparer.Ordinal) { ["type"] = Type, ["at"] = At, ["actor"] = Actor ?? "" };
            if (Reference != null) m["reference"] = Reference;
            if (ItemId != null) m["item_id"] = ItemId;
            if (Path != null) m["path"] = Path;
            if (Detail != null) m["detail"] = Detail;
            return m;
        }

        public static DeliveryEvent FromMap(Dictionary<string, object> m) => new DeliveryEvent
        {
            Type = CanonicalJson.Str(m, "type"), At = CanonicalJson.Str(m, "at"), Actor = CanonicalJson.Str(m, "actor") ?? "",
            Reference = CanonicalJson.Str(m, "reference"), ItemId = CanonicalJson.Str(m, "item_id"),
            Path = CanonicalJson.Str(m, "path"), Detail = CanonicalJson.Str(m, "detail"),
        };
    }

    /// <summary>What the bbtech Inspection Hub returns after it has durably stored a record.</summary>
    public sealed class BackupReceipt
    {
        public string ReceiptId { get; set; }
        public string InspectionId { get; set; }
        public int Revision { get; set; }
        /// <summary>The SHA-256 the server computed over what it stored.</summary>
        public string Sha256 { get; set; }
        /// <summary>Server time, UTC.</summary>
        public string StoredAt { get; set; }
    }

    /// <summary>What ITMS returns for an accepted or already-held request, after parsing as JSON.</summary>
    public sealed class ItmsReply
    {
        public bool Success { get; set; }
        /// <summary>"queued" or "already_received".</summary>
        public string Status { get; set; }
        public string RequestId { get; set; }
        public string RequestNo { get; set; }
        public string ItemId { get; set; }
        public string ItemStatus { get; set; }

        /// <summary>
        /// Reads an ITMS reply body. Returns null unless the body is a JSON object; a reply that is not
        /// JSON (for example an HTML error page behind a 200) is therefore never taken as acceptance.
        /// </summary>
        public static ItmsReply TryParse(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return null;
            Dictionary<string, object> m;
            try { m = LenientJson.ParseObject(body); } catch (FormatException) { return null; }
            if (m == null) return null;
            return new ItmsReply
            {
                Success = m.TryGetValue("success", out object s) && s is bool b && b,
                Status = m.TryGetValue("status", out object st) ? st as string : null,
                RequestId = m.TryGetValue("request_id", out object r) ? r as string : null,
                RequestNo = m.TryGetValue("request_no", out object n) ? Convert.ToString(n, System.Globalization.CultureInfo.InvariantCulture) : null,
                ItemId = m.TryGetValue("item_id", out object i) ? Convert.ToString(i, System.Globalization.CultureInfo.InvariantCulture) : null,
                ItemStatus = m.TryGetValue("item_status", out object its) ? its as string : null,
            };
        }
    }

    /// <summary>The current standing of one inspection, derived from its ledger.</summary>
    /// <summary>The six backup states staff see for one inspection.</summary>
    public static class UploadState
    {
        public const string Pending = "Pending";
        public const string Uploading = "Uploading";
        public const string BackupConfirmed = "Backup confirmed";
        public const string RetryRequired = "Retry required";
        public const string IntegrityFailure = "Integrity failure";
        public const string ServerRejected = "Server rejected";
        public static readonly string[] All = { Pending, Uploading, BackupConfirmed, RetryRequired, IntegrityFailure, ServerRejected };
    }

    public sealed class DeliveryStatus
    {
        public bool SavedOnUsb { get; set; }
        /// <summary>One of <see cref="BackupState"/>.</summary>
        public string Backup { get; set; } = BackupState.NotBackedUp;
        public string BackupReceiptId { get; set; }
        /// <summary>One of <see cref="ItmsState"/>.</summary>
        public string Itms { get; set; } = ItmsState.NotSubmitted;
        public string ItmsRequestNo { get; set; }
        public string ItmsItemId { get; set; }
        public string ItmsPathUsed { get; set; }
        public int QrGeneratedCount { get; set; }
        public int JsonExportedCount { get; set; }
        public bool LocalCopyCleaned { get; set; }
        public string LastError { get; set; }
        /// <summary>The last failure's kind (null when none): RETRY, INTEGRITY or REJECTED.</summary>
        public string LastFailureKind { get; set; }

        /// <summary>
        /// Where the backup stands, in the words shown to staff. Uploading is known only to the running sync pass,
        /// so the caller passes it. Nothing here claims a backup without a verified receipt.
        /// </summary>
        public string UploadState(bool uploadingNow = false)
        {
            if (Backup == BackupState.Verified) return Records.UploadState.BackupConfirmed;
            if (uploadingNow) return Records.UploadState.Uploading;
            switch (LastFailureKind)
            {
                case "INTEGRITY": return Records.UploadState.IntegrityFailure;
                case "REJECTED": return Records.UploadState.ServerRejected;
                case "RETRY": return Records.UploadState.RetryRequired;
                default: return Records.UploadState.Pending;
            }
        }

        /// <summary>The ITMS state in the words shown to staff.</summary>
        public string ItmsLabel()
        {
            switch (Itms)
            {
                case ItmsState.NotSubmitted: return "Not submitted";
                case ItmsState.Failed: return "Rejected / failed";
                case ItmsState.Unconfirmed: return "Submitted (not yet confirmed)";
                case ItmsState.SystemAccepted: return "Accepted by ITMS system · human review pending";
                case ItmsState.ReviewerApproved: return "Human review accepted";
                case ItmsState.ReviewerRejected: return "Human review rejected";
                default: return Itms;
            }
        }

        /// <summary>The system-level and reviewer-level states of ITMS are different facts.</summary>
        public bool ItmsSystemAccepted => Itms == ItmsState.SystemAccepted || Itms == ItmsState.ReviewerApproved || Itms == ItmsState.ReviewerRejected;
        public bool ItmsReviewerDecided => Itms == ItmsState.ReviewerApproved || Itms == ItmsState.ReviewerRejected;
    }

    /// <summary>
    /// Append-only history of what happened to one sealed inspection revision after it was saved.
    /// Each state is proved by its own event and no event implies another:
    /// a server backup says nothing about ITMS; a QR code or a JSON file says nothing about delivery;
    /// a bare 2xx from ITMS is "unconfirmed", never "accepted".
    /// </summary>
    public sealed class DeliveryLedger
    {
        public const string Schema = "bbtech-delivery-ledger/1";

        public InspectionId InspectionId { get; }
        public int Revision { get; }
        public string RecordSha256 { get; }
        /// <summary>The request id this revision uses at ITMS.</summary>
        public string ItmsRequestId { get; }

        private readonly List<DeliveryEvent> _events = new List<DeliveryEvent>();
        public IReadOnlyList<DeliveryEvent> Events => _events.AsReadOnly();

        /// <summary>How many of <see cref="Events"/> (from the start) have already been reported to the server.</summary>
        public int ReportedEventCount { get; set; }

        /// <summary>Events that happened on the USB and have not been reported to the server yet.</summary>
        public List<DeliveryEvent> UnreportedClientEvents() =>
            _events.Skip(Math.Min(ReportedEventCount, _events.Count)).Where(e => ClientReportable.Contains(e.Type)).ToList();

        /// <summary>The event types a USB may report. Backup and ITMS facts come only from the server.</summary>
        public static readonly string[] ClientReportable =
            { DeliveryEventType.SavedOnUsb, DeliveryEventType.QrGenerated, DeliveryEventType.JsonExported, DeliveryEventType.LocalCopyCleaned };

        /// <summary>
        /// Adds ITMS events that the server recorded (from its relay) and this USB has not seen yet.
        /// Only ITMS event types are taken; everything else the server says about the record is already
        /// proved locally or is not the USB's business. Returns how many were added.
        /// </summary>
        public int MergeServerItmsEvents(IEnumerable<DeliveryEvent> serverEvents)
        {
            int added = 0;
            foreach (var e in serverEvents ?? Enumerable.Empty<DeliveryEvent>())
            {
                if (e == null || !(e.Type ?? "").StartsWith("ITMS_", StringComparison.Ordinal) || !DeliveryEventType.All.Contains(e.Type) || !RecordTime.IsValid(e.At)) continue;
                if (_events.Any(x => x.Type == e.Type && x.At == e.At && x.Reference == e.Reference && x.ItemId == e.ItemId)) continue;
                _events.Add(new DeliveryEvent { Type = e.Type, At = e.At, Actor = e.Actor ?? "server", Reference = e.Reference, ItemId = e.ItemId, Path = e.Path, Detail = e.Detail });
                added++;
            }
            return added;
        }

        public DeliveryLedger(SealedInspection sealedInspection)
            : this((sealedInspection ?? throw new ArgumentNullException(nameof(sealedInspection))).InspectionId, sealedInspection.Revision,
                   sealedInspection.Sha256, sealedInspection.Document.ItmsRequestId) { }

        private DeliveryLedger(InspectionId id, int revision, string sha256, string itmsRequestId)
        {
            InspectionId = id; Revision = revision; RecordSha256 = sha256; ItmsRequestId = itmsRequestId;
        }

        private DeliveryEvent Append(string type, DateTime atUtc, string actor, string reference = null, string itemId = null, string path = null, string detail = null)
        {
            var e = new DeliveryEvent { Type = type, At = RecordTime.Utc(atUtc), Actor = actor ?? "", Reference = reference, ItemId = itemId, Path = path, Detail = detail };
            _events.Add(e);
            return e;
        }

        public void RecordSavedOnUsb(DateTime atUtc, string actor) => Append(DeliveryEventType.SavedOnUsb, atUtc, actor);

        /// <summary>
        /// Records a server receipt. It is accepted only when it names this inspection, this revision and
        /// exactly this content hash; anything else is recorded as rejected and the record stays "not backed up".
        /// </summary>
        public bool RecordBackupReceipt(BackupReceipt receipt, DateTime atUtc)
        {
            string problem = null;
            if (receipt == null) problem = "No receipt was returned.";
            else if (string.IsNullOrWhiteSpace(receipt.ReceiptId)) problem = "The receipt has no id.";
            else if (!Records.InspectionId.TryParse(receipt.InspectionId, out InspectionId rid) || rid != InspectionId) problem = "The receipt names a different inspection.";
            else if (receipt.Revision != Revision) problem = "The receipt names a different revision.";
            else if (!string.Equals(receipt.Sha256, RecordSha256, StringComparison.Ordinal)) problem = "The receipt's hash does not match the record.";

            if (problem != null)
            {
                Append(DeliveryEventType.BackupReceiptRejected, atUtc, "server", receipt?.ReceiptId, detail: problem);
                return false;
            }
            Append(DeliveryEventType.BackupVerified, atUtc, "server", receipt.ReceiptId, detail: receipt.StoredAt);
            return true;
        }

        public void RecordBackupFailed(DateTime atUtc, string reason) => Append(DeliveryEventType.BackupFailed, atUtc, "system", detail: reason);

        /// <summary>
        /// Records the result of one ITMS submission. The reply counts as accepted by the ITMS system only
        /// when the HTTP status is 2xx AND the parsed body says success, echoes this revision's request id
        /// and carries ITMS's own request number and item id. A 2xx without that is "unconfirmed".
        /// Returns the event type that was recorded.
        /// </summary>
        public string RecordItmsResponse(int httpStatus, ItmsReply reply, string path, DateTime atUtc, string failureDetail = null)
        {
            if (!ItmsPath.IsKnown(path)) throw new ArgumentException("Unknown ITMS path \"" + path + "\".", nameof(path));
            bool http2xx = httpStatus >= 200 && httpStatus <= 299;
            if (!http2xx)
            {
                Append(DeliveryEventType.ItmsSubmitFailed, atUtc, "server", path: path, detail: "HTTP " + httpStatus + (string.IsNullOrWhiteSpace(failureDetail) ? "" : ": " + failureDetail));
                return DeliveryEventType.ItmsSubmitFailed;
            }
            bool validated = reply != null && reply.Success &&
                             string.Equals(reply.RequestId, ItmsRequestId, StringComparison.OrdinalIgnoreCase) &&
                             !string.IsNullOrWhiteSpace(reply.RequestNo) && !string.IsNullOrWhiteSpace(reply.ItemId);
            if (!validated)
            {
                Append(DeliveryEventType.ItmsSubmittedUnconfirmed, atUtc, "server", path: path,
                       detail: "HTTP " + httpStatus + " without a valid ITMS acknowledgement" + (string.IsNullOrWhiteSpace(failureDetail) ? "" : ": " + failureDetail));
                return DeliveryEventType.ItmsSubmittedUnconfirmed;
            }
            string usedPath = string.Equals(reply.Status, "already_received", StringComparison.OrdinalIgnoreCase) && path == ItmsPath.Relay ? ItmsPath.AlreadyPresent : path;
            Append(DeliveryEventType.ItmsSystemAccepted, atUtc, "server", reply.RequestNo, reply.ItemId, usedPath, reply.ItemStatus);
            RecordItmsItemStatus(reply.ItemStatus, atUtc);
            return DeliveryEventType.ItmsSystemAccepted;
        }

        /// <summary>
        /// Records what ITMS reports about the human review. Only "added" and "linked" mean approved and
        /// only "rejected" means rejected; every other status leaves the review open.
        /// </summary>
        public void RecordItmsItemStatus(string itemStatus, DateTime atUtc)
        {
            string s = (itemStatus ?? "").Trim().ToLowerInvariant();
            var current = Status();
            if (!current.ItmsSystemAccepted) return; // a review cannot exist before ITMS holds the record
            if ((s == "added" || s == "linked") && current.Itms != ItmsState.ReviewerApproved)
                Append(DeliveryEventType.ItmsReviewerApproved, atUtc, "itms", detail: s);
            else if (s == "rejected" && current.Itms != ItmsState.ReviewerRejected)
                Append(DeliveryEventType.ItmsReviewerRejected, atUtc, "itms", detail: s);
        }

        public void RecordQrGenerated(DateTime atUtc, string actor) => Append(DeliveryEventType.QrGenerated, atUtc, actor);
        public void RecordJsonExported(DateTime atUtc, string actor, string fileName) => Append(DeliveryEventType.JsonExported, atUtc, actor, fileName);

        /// <summary>
        /// Records that the local copy was removed. Refused unless a verified backup exists: a record that
        /// is only on the USB is never cleaned up, whatever the storage policy says.
        /// </summary>
        public void RecordLocalCopyCleaned(DateTime atUtc, string reason, string retentionPolicy)
        {
            var st = Status();
            if (st.Backup != BackupState.Verified)
                throw new InvalidOperationException("Inspection " + InspectionId + " has no verified server backup and must not be removed from the USB.");
            Append(DeliveryEventType.LocalCopyCleaned, atUtc, "system", st.BackupReceiptId, detail: (reason ?? "") + " | policy: " + (retentionPolicy ?? ""));
        }

        /// <summary>True when storage cleanup may remove the local copy.</summary>
        public bool EligibleForCleanup(bool requireItmsSystemAccepted)
        {
            var st = Status();
            return st.Backup == BackupState.Verified && (!requireItmsSystemAccepted || st.ItmsSystemAccepted);
        }

        /// <summary>
        /// Sorts a failed backup: a receipt that did not match, or a server answer about the record's hash, is an
        /// integrity failure; any other refusal from the server is a rejection; no answer is a retry.
        /// </summary>
        private static string FailureKind(DeliveryEvent e)
        {
            if (e.Type == DeliveryEventType.BackupReceiptRejected) return "INTEGRITY";
            string d = e.Detail ?? "";
            if (!d.StartsWith("HTTP ", StringComparison.Ordinal)) return "RETRY";
            if (d.IndexOf("HASH", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("INTEGRITY", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("SHA", StringComparison.Ordinal) >= 0)
                return "INTEGRITY";
            int code = 0;
            int.TryParse(new string(d.Substring(5).TakeWhile(char.IsDigit).ToArray()), out code);
            return code >= 500 || code == 408 || code == 429 ? "RETRY" : "REJECTED";
        }

        /// <summary>
        /// Retry backoff for uploads. After failures in a row a record waits before the next attempt: transient failures
        /// (no answer, 5xx, 408, 429) 1, 2, 4 … minutes up to 30; a refusal or an integrity failure 24 hours (it needs an
        /// administrator, and is retried daily in case that has happened). Null = may be sent now.
        /// </summary>
        public DateTime? NextUploadAttemptUtc()
        {
            int failures = 0; DeliveryEvent last = null;
            foreach (var e in _events)
            {
                if (e.Type == DeliveryEventType.BackupVerified) return null;
                if (e.Type == DeliveryEventType.BackupFailed || e.Type == DeliveryEventType.BackupReceiptRejected) { failures++; last = e; }
            }
            if (last == null || !RecordTime.TryParse(last.At, out var at)) return null;
            if (FailureKind(last) != "RETRY") return at.AddHours(24);
            return at.AddMinutes(Math.Min(30, Math.Pow(2, Math.Min(failures, 6) - 1)));
        }

        /// <summary>True when the upload backoff allows another attempt at <paramref name="nowUtc"/>.</summary>
        public bool UploadDue(DateTime nowUtc) => !(NextUploadAttemptUtc() is DateTime next) || nowUtc >= next;

        /// <summary>Derives the current standing by replaying the events in order.</summary>
        public DeliveryStatus Status()
        {
            var st = new DeliveryStatus();
            foreach (var e in _events)
            {
                switch (e.Type)
                {
                    case DeliveryEventType.SavedOnUsb: st.SavedOnUsb = true; break;
                    case DeliveryEventType.BackupVerified: st.Backup = BackupState.Verified; st.BackupReceiptId = e.Reference; break;
                    case DeliveryEventType.BackupFailed:
                    case DeliveryEventType.BackupReceiptRejected:
                        if (st.Backup != BackupState.Verified) { st.Backup = BackupState.Failed; st.LastError = e.Detail; st.LastFailureKind = FailureKind(e); }
                        break;
                    case DeliveryEventType.ItmsSubmitFailed:
                        if (!st.ItmsSystemAccepted && st.Itms != ItmsState.Unconfirmed) st.Itms = ItmsState.Failed;
                        if (!st.ItmsSystemAccepted) st.LastError = e.Detail;
                        break;
                    case DeliveryEventType.ItmsSubmittedUnconfirmed:
                        if (!st.ItmsSystemAccepted) { st.Itms = ItmsState.Unconfirmed; st.LastError = e.Detail; }
                        break;
                    case DeliveryEventType.ItmsSystemAccepted:
                        if (!st.ItmsReviewerDecided) st.Itms = ItmsState.SystemAccepted;
                        st.ItmsRequestNo = e.Reference; st.ItmsItemId = e.ItemId; st.ItmsPathUsed = st.ItmsPathUsed ?? e.Path;
                        break;
                    case DeliveryEventType.ItmsReviewerApproved: if (st.ItmsSystemAccepted) st.Itms = ItmsState.ReviewerApproved; break;
                    case DeliveryEventType.ItmsReviewerRejected: if (st.ItmsSystemAccepted) st.Itms = ItmsState.ReviewerRejected; break;
                    case DeliveryEventType.QrGenerated: st.QrGeneratedCount++; break;
                    case DeliveryEventType.JsonExported: st.JsonExportedCount++; break;
                    case DeliveryEventType.LocalCopyCleaned: st.LocalCopyCleaned = true; break;
                }
            }
            return st;
        }

        public Dictionary<string, object> ToMap() => new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["schema"] = Schema, ["inspection_id"] = InspectionId.ToString(), ["revision"] = (long)Revision,
            ["record_sha256"] = RecordSha256, ["itms_request_id"] = ItmsRequestId,
            ["events"] = _events.Select(e => (object)e.ToMap()).ToList(),
            ["reported_event_count"] = (long)ReportedEventCount,
        };

        public string ToJson() => CanonicalJson.Write(ToMap());

        public static DeliveryLedger FromJson(string json)
        {
            var m = CanonicalJson.Parse(json) as Dictionary<string, object> ?? throw new FormatException("Delivery ledger: the document must be an object.");
            if (CanonicalJson.Str(m, "schema") != Schema) throw new FormatException("Delivery ledger: unsupported schema.");
            string sha = CanonicalJson.Str(m, "record_sha256");
            if (!InspectionDocument.IsSha256(sha)) throw new FormatException("Delivery ledger: the record hash is missing.");
            var ledger = new DeliveryLedger(Records.InspectionId.Parse(CanonicalJson.Str(m, "inspection_id")), (int)(CanonicalJson.Int(m, "revision") ?? 0), sha, CanonicalJson.Str(m, "itms_request_id"));
            ledger.ReportedEventCount = (int)Math.Max(0, Math.Min(int.MaxValue, CanonicalJson.Int(m, "reported_event_count") ?? 0));
            foreach (var o in CanonicalJson.Arr(m, "events") ?? new List<object>())
            {
                var e = DeliveryEvent.FromMap(o as Dictionary<string, object> ?? throw new FormatException("Delivery ledger: an event must be an object."));
                if (!DeliveryEventType.All.Contains(e.Type)) throw new FormatException("Delivery ledger: unknown event \"" + e.Type + "\".");
                if (!RecordTime.IsValid(e.At)) throw new FormatException("Delivery ledger: an event has no valid time.");
                ledger._events.Add(e);
            }
            return ledger;
        }
    }
}
