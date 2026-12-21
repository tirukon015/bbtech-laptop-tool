using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using BBTech.Core.Qr;

namespace BBTech.Core.Records
{
    /// <summary>The QR content for one sealed inspection, with what it had to leave out to fit.</summary>
    public sealed class QrHandoverPayload
    {
        public string Json { get; set; }
        public int Bytes { get; set; }
        /// <summary>full, no-drive-detail, no-test-notes, minimal.</summary>
        public string DetailLevel { get; set; }
        public List<string> Omitted { get; } = new List<string>();
        public string RequestId { get; set; }
    }

    /// <summary>
    /// QR and JSON handover built from the sealed record. The QR uses the same request id as the server relay,
    /// so whichever reaches ITMS first creates the item and the other is recognised as already received.
    /// </summary>
    public static class RecordHandover
    {
        /// <summary>Bytes kept well under the QR maximum (2953 at version 40-L) so ordinary scanners read it in one go.</summary>
        public const int QrTargetBytes = 1800;

        public static QrHandoverPayload QrPayload(SealedInspection s, int targetBytes = QrTargetBytes)
        {
            var levels = new[] { "full", "no-drive-detail", "no-test-notes", "minimal" };
            QrHandoverPayload last = null;
            foreach (string level in levels)
            {
                var p = ItmsPayloadBuilder.Build(s, includeRecord: false);
                var omitted = new List<string> { "complete sealed record (available from the bbtech Inspection Hub and the JSON export)" };
                p.Remove("bbtech_record");
                if (level != "full")
                {
                    // Keep the system drive's model, status and percentages; drop the rest of the drive detail.
                    // 2.13: every drive stays, with what it is (size, SSD or HDD, NVMe or SATA); the first also keeps its
                    // model and health. Before, only the first drive stayed and its type and interface were dropped.
                    p["storage_devices"] = ((List<object>)p["storage_devices"]).Cast<Dictionary<string, object>>()
                        .Select((d, i) => (object)d.Where(kv => kv.Key == "capacity_label" || kv.Key == "media_type" || kv.Key == "interface" || kv.Key == "storage_type" || kv.Key == "is_system_drive" ||
                                                               i == 0 && (kv.Key == "model" || kv.Key == "health_assessment" || kv.Key == "health_percent" || kv.Key == "wear_percent"))
                                              .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)).ToList();
                    omitted.Add("drive serials, and the model and health of additional drives");
                    // Memory keeps its summary (total, generation, speed, slots) and each module's size, generation and speed.
                    if (p.TryGetValue("memory_details", out object mem) && mem is Dictionary<string, object> md && md.TryGetValue("modules", out object mods) && mods is List<object> list)
                    {
                        md["modules"] = list.Cast<Dictionary<string, object>>().Select(x => (object)x.Where(kv => kv.Key == "capacity_bytes" || kv.Key == "speed_mhz" || kv.Key == "type" || kv.Key == "slot")
                            .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)).ToList();
                        omitted.Add("memory module makers and part numbers");
                    }
                }
                if (level == "no-test-notes" || level == "minimal")
                {
                    foreach (var t in ((List<object>)p["tests"]).Cast<Dictionary<string, object>>()) t["notes"] = "";
                    omitted.Add("test notes");
                }
                if (level == "minimal")
                {
                    p["tests"] = ((List<object>)p["tests"]).Cast<Dictionary<string, object>>()
                        .Select(t => (object)new Dictionary<string, object>(StringComparer.Ordinal) { ["test_id"] = t["test_id"], ["status"] = t["status"] }).ToList();
                    // The smallest code still says what each drive is, and the memory summary without the module list.
                    p["storage_devices"] = ((List<object>)p["storage_devices"]).Cast<Dictionary<string, object>>()
                        .Select(d => (object)d.Where(kv => kv.Key == "capacity_label" || kv.Key == "storage_type" || kv.Key == "interface").ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)).ToList();
                    if (p.TryGetValue("memory_details", out object mem2) && mem2 is Dictionary<string, object> md2) md2.Remove("modules");
                    omitted.Add("test names, drive models and health, and the memory module list");
                }
                string json = CanonicalJson.Write(p);
                last = new QrHandoverPayload { Json = json, Bytes = Encoding.UTF8.GetByteCount(json), DetailLevel = level, RequestId = (string)p["request_id"] };
                last.Omitted.AddRange(omitted);
                if (last.Bytes <= targetBytes) return last;
            }
            return last; // larger than the target: the encoder decides whether it still fits; the caller reports it
        }

        /// <summary>Encodes the payload and reports the real symbol size, never an estimate.</summary>
        public static QrCodeEncoder Encode(QrHandoverPayload payload) => QrCodeEncoder.EncodeText(payload.Json, EccLevel.L);

        public const string ExportFormat = "bbtech-inspection-export/1";

        /// <summary>
        /// The complete JSON export of one inspection revision: the sealed record exactly as stored (its hash can
        /// be checked), the delivery status at export time, and the ITMS intake body built from it. Whether ITMS can
        /// import this file directly has not been verified; the "itms_payload" part follows the intake format.
        /// </summary>
        public static string ExportJson(StoredInspection stored, DateTime exportedAtUtc, string exportedBy)
        {
            var st = stored.Status;
            var map = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["format"] = ExportFormat,
                ["exported_at"] = RecordTime.Utc(exportedAtUtc),
                ["exported_by"] = exportedBy ?? "",
                ["inspection_id"] = stored.Record.InspectionId.ToString(),
                ["revision"] = (long)stored.Record.Revision,
                ["sha256"] = stored.Record.Sha256,
                ["record"] = CanonicalJson.Parse(stored.Record.RecordJson),
                ["delivery_at_export"] = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["saved_on_usb"] = st.SavedOnUsb, ["server_backup"] = st.Backup, ["server_receipt"] = st.BackupReceiptId,
                    ["itms"] = st.Itms, ["itms_request_no"] = st.ItmsRequestNo, ["qr_generated"] = (long)st.QrGeneratedCount,
                },
                ["itms_payload"] = ItmsPayloadBuilder.Build(stored.Record, includeRecord: false),
                ["itms_import_verified"] = false,
            };
            return CanonicalJson.Write(map);
        }
    }
}
