using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BBTech.Core.Records
{
    /// <summary>
    /// Builds the ITMS intake body (POST /api/devices/requests, schema_version "1.0") from a sealed inspection.
    ///
    /// Shaped to what ITMS reads today (verified in the ITMS source, see docs/platform):
    /// - request_id = the revision's ITMS request id (the inspection id for revision 1);
    /// - device.* scalars are strings; unknown values are omitted, never filled with a guess;
    /// - storage_devices[0] is the system drive when that is known, and every drive carries an explicit
    ///   health_assessment so ITMS's "GOOD" default never applies;
    /// - tests[] uses the keys ITMS displays: test_id, name, status, notes;
    /// - the whole sealed record travels as bbtech_record, with its SHA-256, inside ITMS's immutable raw_payload.
    /// </summary>
    public static class ItmsPayloadBuilder
    {
        public const string SchemaVersion = "1.0";
        public const string Source = "bbtech-laptop-tool";
        /// <summary>ITMS rejects bodies longer than this many characters.</summary>
        public const int ItmsMaxChars = 1048576;

        public static Dictionary<string, object> Build(SealedInspection sealedRecord, bool includeRecord = true)
        {
            if (sealedRecord == null) throw new ArgumentNullException(nameof(sealedRecord));
            var doc = sealedRecord.Document;
            var laptop = doc.Laptop ?? new LaptopInfo();

            var device = new Dictionary<string, object>(StringComparer.Ordinal);
            void Put(string key, string value) { if (!string.IsNullOrWhiteSpace(value)) device[key] = value.Trim(); }
            Put("serial_number", laptop.SerialNumber);
            Put("system_uuid", laptop.SystemUuid);
            Put("board_serial", laptop.BoardSerial);
            Put("brand", laptop.Manufacturer);
            Put("model", laptop.Model);
            Put("model_number", laptop.ModelNumber);
            Put("cpu", CpuText(doc));
            Put("ram", RamText(doc));
            Put("storage", StorageText(doc));
            Put("battery_health", BatteryText(doc));
            Put("ssd_health", SsdText(doc));
            device["diagnostic_source"] = Source;

            var payload = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["schema_version"] = SchemaVersion,
                ["request_id"] = doc.ItmsRequestId,
                ["source"] = Source,
                ["diagnostic_source"] = Source,
                ["tested_by"] = doc.Operator?.Name ?? "",
                ["overall_result"] = OverallText(doc.Outcome),
                ["inspection_id"] = doc.InspectionId.ToString(),
                ["inspection_revision"] = (long)doc.Revision,
                ["inspection_mode"] = doc.Mode,
                ["department"] = doc.Operator?.Department ?? "",
                ["tool_version"] = doc.ToolVersion ?? "",
                ["completed_at"] = doc.CompletedAt,
                ["usb_registration_id"] = doc.Usb?.RegistrationId.ToString(),
                ["device"] = device,
                ["tests"] = doc.Tests.Select(t => (object)new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["test_id"] = t.TestId, ["name"] = t.Name, ["status"] = ItmsTestStatus(t.Status),
                    ["notes"] = t.Comment ?? "", ["mandatory"] = t.Mandatory,
                }).ToList(),
                ["storage_devices"] = StorageDevices(doc),
                ["record_sha256"] = sealedRecord.Sha256,
            };
            // 2.13: memory as the record holds it (total, slots, every module). Left out when the record has none.
            var memory = MemoryDetails(doc);
            if (memory != null) payload["memory_details"] = memory;
            payload["storage_device_count"] = (long)OrderedDrives(doc).Count(d => d.Get("bus_type") != "USB");
            var battery = doc.Components.FirstOrDefault(c => c.Category == "battery");
            if (battery != null && IntValue(battery, "health_percent") is long bh) payload["battery_details"] = new Dictionary<string, object> { ["health_percent"] = bh };
            if (includeRecord) payload["bbtech_record"] = CanonicalJson.Parse(sealedRecord.RecordJson);
            return payload;
        }

        /// <summary>The body as JSON, dropping the embedded record if the result would exceed ITMS's size limit.</summary>
        public static string ToJson(SealedInspection sealedRecord)
        {
            string full = CanonicalJson.Write(Build(sealedRecord, true));
            return full.Length <= ItmsMaxChars ? full : CanonicalJson.Write(Build(sealedRecord, false));
        }

        /// <summary>ITMS counts only "PASS" and "FAIL"; everything else is shown verbatim, so use readable words.</summary>
        public static string ItmsTestStatus(string status)
        {
            switch (status)
            {
                case TestStatus.Pass: return "PASS";
                case TestStatus.Fail: return "FAIL";
                case TestStatus.Warning: return "WARNING";
                case TestStatus.Skipped: return "SKIPPED";
                case TestStatus.CouldNotCheck: return "COULD NOT CHECK";
                default: return "NOT TESTED";
            }
        }

        public static string OverallText(string outcome)
        {
            switch (outcome)
            {
                case InspectionOutcome.Passed: return "PASS";
                case InspectionOutcome.Failed: return "FAIL";
                case InspectionOutcome.Incomplete: return "INCOMPLETE";
                default: return "UNKNOWN";
            }
        }

        // ------------------------------------------------------------------ summaries (never guessed)

        private static long? IntValue(RecordComponent c, string field)
        {
            string v = c.Get(field);
            if (v == null) return null;
            if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d)) return (long)Math.Round(d, MidpointRounding.AwayFromZero);
            return null;
        }

        private static string CpuText(InspectionDocument doc)
        {
            var cpu = doc.Components.FirstOrDefault(c => c.Category == "cpu");
            return cpu?.Name;
        }

        private static string RamText(InspectionDocument doc)
        {
            var summary = doc.Components.FirstOrDefault(c => c.Category == "memory");
            long? bytes = summary == null ? null : IntValue(summary, "installed_bytes");
            if (bytes == null)
            {
                var modules = doc.Components.Where(c => c.Category == "ram_module").Select(m => IntValue(m, "capacity_bytes")).ToList();
                if (modules.Count > 0 && modules.All(x => x.HasValue)) bytes = modules.Sum(x => x.Value);
            }
            if (bytes == null || bytes <= 0) return null;
            long gb = (long)Math.Round(bytes.Value / 1073741824.0);
            string type = doc.Components.Where(c => c.Category == "ram_module").Select(m => m.Get("memory_type")).FirstOrDefault(t => t != null);
            return gb + "GB" + (type == null ? "" : " " + type);
        }

        private static List<RecordComponent> OrderedDrives(InspectionDocument doc) =>
            doc.Components.Where(c => c.Category == "storage")
               .Select((c, i) => new { c, i, sys = c.Get("system_disk") })
               .OrderBy(x => x.sys == "true" ? 0 : x.sys == null ? 1 : 2).ThenBy(x => x.i)
               .Select(x => x.c).ToList();

        private static string StorageText(InspectionDocument doc)
        {
            var labels = OrderedDrives(doc).Select(d => d.Get("capacity_label") is string l ? l + (d.Get("media_type") is string m ? " " + m : "") : null).Where(x => x != null).ToList();
            return labels.Count == 0 ? null : string.Join(" + ", labels);
        }

        private static string BatteryText(InspectionDocument doc)
        {
            var b = doc.Components.FirstOrDefault(c => c.Category == "battery");
            long? h = b == null ? null : IntValue(b, "health_percent");
            return h == null ? null : Math.Max(0, Math.Min(100, h.Value)) + "%";
        }

        /// <summary>Health of the first (system) drive as "NN% (STATUS)", or just the status when no percentage was measured.</summary>
        private static string SsdText(InspectionDocument doc)
        {
            var d = OrderedDrives(doc).FirstOrDefault();
            if (d == null) return null;
            string status = DriveStatus(d);
            long? used = IntValue(d, "percentage_used");
            long? remaining = used.HasValue ? 100 - used.Value : IntValue(d, "engine_health_percent");
            return remaining.HasValue ? Math.Max(0, Math.Min(100, remaining.Value)) + "% (" + status + ")" : status;
        }

        public static string DriveStatus(RecordComponent drive)
        {
            var v = drive.Find("health_status");
            if (v == null) return "UNKNOWN";
            if (v.Value != null) return v.Value.ToUpperInvariant();
            switch (v.Status)
            {
                case ValueStatus.NotSupported: return "NOT SUPPORTED";
                case ValueStatus.ReadError: return "READ ERROR";
                default: return "UNKNOWN";
            }
        }

        /// <summary>
        /// 2.13: "memory_details" from the record's memory summary and its modules, in the same shape the direct request
        /// uses. A value the record does not hold is left out. Null when the record has no memory information at all.
        /// </summary>
        private static Dictionary<string, object> MemoryDetails(InspectionDocument doc)
        {
            var summary = doc.Components.FirstOrDefault(c => c.Category == "memory");
            var modules = doc.Components.Where(c => c.Category == "ram_module").ToList();
            if (summary == null && modules.Count == 0) return null;
            var m = new Dictionary<string, object>(StringComparer.Ordinal);
            long? total = summary == null ? null : IntValue(summary, "installed_bytes");
            if (total == null && modules.Count > 0 && modules.All(x => IntValue(x, "capacity_bytes").HasValue)) total = modules.Sum(x => IntValue(x, "capacity_bytes").Value);
            if (total.HasValue) m["total_bytes"] = total.Value;
            m["from_modules"] = modules.Count > 0;
            long populated = modules.Count(x => (IntValue(x, "capacity_bytes") ?? 0) > 0);
            if (populated > 0) m["populated_slots"] = populated;
            long? slots = summary == null ? null : IntValue(summary, "total_slots");
            if (slots.HasValue && slots.Value >= populated && populated > 0) { m["total_slots"] = slots.Value; m["empty_slots"] = slots.Value - populated; }
            var types = modules.Select(x => x.Get("memory_type")).Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (types.Count > 0) m["type"] = types.Count == 1 ? types[0] : "Mixed";
            long Speed(RecordComponent x) => IntValue(x, "configured_speed_mts") ?? IntValue(x, "rated_speed_mts") ?? 0;
            var speeds = modules.Select(Speed).Where(v => v > 0).Distinct().ToList();
            if (speeds.Count == 1) m["speed_mhz"] = speeds[0];
            m["modules"] = modules.Where(x => (IntValue(x, "capacity_bytes") ?? 0) > 0).Select(x =>
            {
                var o = new Dictionary<string, object>(StringComparer.Ordinal) { ["capacity_bytes"] = IntValue(x, "capacity_bytes").Value, ["speed_mhz"] = Speed(x) };
                if (IntValue(x, "rated_speed_mts") is long rated) o["rated_speed_mhz"] = rated;
                if (IntValue(x, "configured_speed_mts") is long configured) o["configured_speed_mhz"] = configured;
                if (x.Get("memory_type") is string t) o["type"] = t;
                if (x.Get("slot") is string slot) o["slot"] = slot;
                if (x.Get("manufacturer") is string mf) o["manufacturer"] = mf;
                if (x.Get("part_number") is string pn) o["part_number"] = pn;
                return (object)o;
            }).ToList();
            return m;
        }

        private static List<object> StorageDevices(InspectionDocument doc)
        {
            var list = new List<object>();
            foreach (var d in OrderedDrives(doc))
            {
                var m = new Dictionary<string, object>(StringComparer.Ordinal)
                {
                    ["model"] = d.Name ?? "",
                    ["health_assessment"] = DriveStatus(d),
                    ["is_system_drive"] = d.Get("system_disk") == "true" ? (object)true : d.Get("system_disk") == "false" ? (object)false : null,
                };
                foreach (var f in new[] { "serial_number", "media_type", "bus_type", "capacity_label", "firmware_version" })
                    if (d.Get(f) is string s) m[f] = s;
                // 2.13: the interface in one word (an NVMe drive behind a RAID controller is NVMe), the kind of drive and
                // its maker. Each only when the record supports it.
                string iface = Parsing.HardwareFacts.StorageInterface(d.Get("bus_type"), null, d.Get("interface"), d.Name);
                if (iface.Length > 0) m["interface"] = iface;
                string kind = Parsing.HardwareFacts.StorageKind(d.Get("media_type"), iface, d.Get("bus_type") == "USB");
                if (kind.Length > 0) m["storage_type"] = kind;
                string maker = Parsing.HardwareFacts.StorageManufacturer(d.Get("manufacturer"), d.Name);
                if (maker.Length > 0) m["manufacturer"] = maker;
                if (IntValue(d, "capacity_bytes") is long cap) m["capacity_bytes"] = cap;
                if (IntValue(d, "percentage_used") is long used) { m["wear_percent"] = used; m["health_percent"] = Math.Max(0, 100 - used); }
                if (IntValue(d, "power_on_hours") is long poh) m["power_on_hours"] = poh;
                if (IntValue(d, "temperature_c") is long t) m["temperature_c"] = t;
                list.Add(m);
            }
            return list;
        }
    }
}
