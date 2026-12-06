using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Qr;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    public class RecordHandoverTests
    {
        [Fact]
        public void QrPayload_UsesTheSameRequestIdAsTheServerRelay_AndFitsOneCode()
        {
            var s = SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument());
            var qr = RecordHandover.QrPayload(s);
            var parsed = LenientJson.ParseObject(qr.Json);
            Assert.Equal(s.InspectionId.ToString(), parsed["request_id"]);
            Assert.Equal(ItmsPayloadBuilder.Build(s)["request_id"], parsed["request_id"]);
            Assert.False(parsed.ContainsKey("bbtech_record"));
            Assert.True(qr.Bytes <= RecordHandover.QrTargetBytes);
            Assert.Equal("full", qr.DetailLevel);
            var code = RecordHandover.Encode(qr);
            Assert.True(code.Version >= 1 && code.Version <= 40);
            Assert.Equal(qr.Bytes, code.DataBytes);
        }

        [Fact]
        public void LargeRecords_DropDetailInSteps_AndSayWhatWasLeftOut()
        {
            var doc = InspectionDocumentTests.NewHardwareDocument();
            foreach (var t in doc.Tests) t.Comment = new string('x', 300);
            var inv = new TechnicalInventory { CapturedAt = InspectionDocumentTests.T0 };
            for (int i = 0; i < 6; i++) inv.Add("storage", "Drive " + i, "WMI", identityKey: "SERIAL-" + i).Set("serial_number", "SERIAL-NUMBER-" + i).Set("capacity_label", "512 GB").Set("media_type", "SSD");
            doc.Components = InventoryMapper.FromTechnicalInventory(inv);
            var s = SealedInspection.Seal(doc);

            var qr = RecordHandover.QrPayload(s);
            Assert.NotEqual("full", qr.DetailLevel);
            Assert.Contains(qr.Omitted, o => o.Contains("test notes"));
            Assert.True(qr.Bytes <= RecordHandover.QrTargetBytes);
            var parsed = LenientJson.ParseObject(qr.Json);
            Assert.Equal(s.Document.Tests.Count, ((List<object>)parsed["tests"]).Count); // every test result is still there
        }

        [Fact]
        public void JsonExport_CarriesTheExactRecord_SoItsHashCanBeChecked()
        {
            var s = SealedInspection.Seal(InspectionDocumentTests.NewHardwareDocument());
            var stored = new StoredInspection();
            typeof(StoredInspection).GetProperty("Record").SetValue(stored, s);
            typeof(StoredInspection).GetProperty("Ledger").SetValue(stored, new DeliveryLedger(s));
            var export = LenientJson.ParseObject(RecordHandover.ExportJson(stored, new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Utc), "Employee A"));
            Assert.Equal(RecordHandover.ExportFormat, export["format"]);
            Assert.Equal(s.Sha256, CanonicalJson.Sha256Hex(export["record"]));
            Assert.Equal(s.Sha256, export["sha256"]);
            Assert.Equal(false, export["itms_import_verified"]);
            Assert.Equal(BackupState.NotBackedUp, ((Dictionary<string, object>)export["delivery_at_export"])["server_backup"]);
            // The exported record reopens as a valid sealed record.
            var reopened = SealedInspection.FromRecord((Dictionary<string, object>)export["record"], (string)export["sha256"]);
            Assert.Equal(s.InspectionId, reopened.InspectionId);
        }
    }
}
