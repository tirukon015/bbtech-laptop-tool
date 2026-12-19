using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using BBTech.Core.Records;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>What the USB tells the Hub about inspections (new inspection, Software saved, delivery check) waits on the USB until the Hub has it.</summary>
    public sealed class WorkEventsTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "bbtech-work-events-" + Guid.NewGuid().ToString("N"));
        public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

        private static WorkEvent Event(string type, string at, string session = "s-2") => new WorkEvent
        {
            EventId = Guid.NewGuid().ToString("D"), Type = type, IdentityKey = "SERIAL:LENOVO:PF0TEST01", IdentityMethod = LaptopIdentityMethod.Serial, Manufacturer = "LENOVO", Model = "T14",
            SerialNumber = "PF0TEST01", SessionId = session, PreviousSessionId = "s-1", SessionNumber = 2, OccurredAt = at, Result = type == WorkEvent.NewInspection ? "" : "PASS",
            EmployeeRef = "E7", EmployeeName = "Test Employee", Department = "Software", Note = "note",
        };

        [Fact]
        public void Events_wait_in_order_survive_a_restart_and_leave_only_when_removed()
        {
            var box = new WorkEventOutbox(_root);
            Assert.Empty(box.All());
            var later = Event(WorkEvent.SoftwareSaved, "2026-12-15T03:10:00Z");
            var first = Event(WorkEvent.NewInspection, "2026-12-15T03:00:00Z");
            box.Enqueue(later); box.Enqueue(first); box.Enqueue(first);            // queued twice: stored once

            var again = new WorkEventOutbox(_root).All();                          // after a restart
            Assert.Equal(new[] { first.EventId, later.EventId }, again.Select(e => e.EventId).ToArray());   // the new inspection goes first
            Assert.Equal("Test Employee", again[0].EmployeeName); Assert.Equal(2, again[0].SessionNumber); Assert.Equal("s-1", again[0].PreviousSessionId);
            Assert.Equal("PASS", again[1].Result);

            box.Remove(first.EventId);
            Assert.Equal(later.EventId, new WorkEventOutbox(_root).All().Single().EventId);
            Assert.Throws<ArgumentException>(() => box.Enqueue(new WorkEvent { Type = WorkEvent.SoftwareSaved }));
        }

        [Fact]
        public void A_damaged_file_is_set_aside_and_does_not_block_the_others()
        {
            var box = new WorkEventOutbox(_root);
            var good = Event(WorkEvent.DeliveryCheck, "2026-12-15T04:00:00Z");
            box.Enqueue(good);
            File.WriteAllText(Path.Combine(_root, WorkEventOutbox.Folder, "broken.json"), "{ not json");
            Assert.Equal(good.EventId, box.All().Single().EventId);
            Assert.Equal(1, box.Count);
        }

        [Fact]
        public void The_Hubs_answer_about_a_laptop_is_kept_per_laptop_for_offline_use()
        {
            Assert.Null(HubLaptopStatus.Load(_root, "SERIAL:LENOVO:A"));
            var a = HubLaptopStatus.FromReply("SERIAL:LENOVO:A", new System.Collections.Generic.Dictionary<string, object>
            {
                ["status"] = "READY_FOR_SALE", ["hardware_state"] = "COMPLETED", ["software_state"] = "COMPLETED", ["qc_state"] = "COMPLETED", ["ecommerce_state"] = "COMPLETED",
                ["overall_state"] = "COMPLETED", ["inspection_number"] = 2L, ["final_qc_outcome"] = "PASS", ["final_qc_at"] = "2026-12-15T05:00:00Z", ["final_qc_by"] = "Test Employee",
            }, new DateTime(2026, 12, 15, 5, 1, 0, DateTimeKind.Utc));
            a.Save(_root);
            HubLaptopStatus.FromReply("SERIAL:LENOVO:B", new System.Collections.Generic.Dictionary<string, object> { ["overall_state"] = "PENDING" }, DateTime.UtcNow).Save(_root);

            var back = HubLaptopStatus.Load(_root, "SERIAL:LENOVO:A");
            Assert.Equal("PASS", back.FinalQcOutcome); Assert.Equal("Test Employee", back.FinalQcBy); Assert.Equal(2, back.InspectionNumber);
            Assert.Equal(new DateTime(2026, 12, 15, 5, 0, 0, DateTimeKind.Utc), back.FinalQcAtLocal.Value.ToUniversalTime());
            Assert.Equal("2026-12-15T05:01:00Z", back.FetchedAt);
            Assert.Equal("PENDING", HubLaptopStatus.Load(_root, "SERIAL:LENOVO:B").Overall);
            Assert.Null(HubLaptopStatus.Load(_root, "SERIAL:LENOVO:B").FinalQcAtLocal);
        }
    }
}
