using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.13: the sales channel QC chooses (FC or SHP). It is never chosen by the program, it is one record per change,
    /// it never counts as a test, and it reaches ITMS as "fc_shp" only when QC chose it.
    /// </summary>
    public sealed class SalesChannelTests
    {
        private readonly List<TestResultRecord> _history = new List<TestResultRecord>();
        private DateTime _now = new DateTime(2026, 12, 21, 9, 0, 0);

        private TestResultRecord Rec(string dept, string testId, string status, string comment = null, string details = null)
        {
            _now = _now.AddMinutes(1);
            var r = new TestResultRecord
            {
                TestResultId = Guid.NewGuid().ToString("N"), TestId = testId, TestName = QcGate.Label(testId), Status = status, Department = dept,
                Comment = comment, Details = details, CompletedAt = _now, OperatorName = "Sample Employee", OperatorId = "s1",
            };
            _history.Add(r);
            return r;
        }

        private void Choose(string code) => Rec(Departments.Qc, LifecycleEvents.SalesChannel, "PASS", code);

        [Theory]
        [InlineData("FC", "FC")]
        [InlineData(" fc ", "FC")]
        [InlineData("shp", "SHP")]
        [InlineData("SHP", "SHP")]
        [InlineData("Shopee", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        [InlineData("FC/SHP", null)]
        public void Normalize_AcceptsOnlyTheTwoCodes(string value, string expected) => Assert.Equal(expected, SalesChannels.Normalize(value));

        [Fact]
        public void Labels_AreTheAgreedWording_WithoutLongDashes()
        {
            Assert.Equal("FC: Facebook & Carousel", SalesChannels.Label("FC"));
            Assert.Equal("SHP: Shopee", SalesChannels.Label("SHP"));
            Assert.Equal("Sales channel: not selected", SalesChannels.Label(null));
            foreach (string label in new[] { SalesChannels.Label("FC"), SalesChannels.Label("SHP"), SalesChannels.Label(null), SalesChannels.Meaning("FC"), SalesChannels.Meaning("SHP") })
            {
                Assert.DoesNotContain("\u2014", label);
                Assert.DoesNotContain("\u2013", label);
            }
        }

        [Fact]
        public void NoChannelIsEverAssumed()
        {
            Rec(Departments.Hardware, "Keyboard", "PASS");
            Rec(Departments.Qc, "QcOverall", "PASS");
            Rec(Departments.Qc, LifecycleEvents.QcDecision, "PASS");
            Assert.Null(SalesChannels.ForLaptop(_history));
            Assert.Null(SalesChannels.Current(null));
        }

        [Fact]
        public void TheLatestChoiceWins_AndEarlierChoicesStayInTheHistory()
        {
            Choose("FC");
            Assert.Equal("FC", SalesChannels.ForLaptop(_history));
            Choose("SHP");
            Assert.Equal("SHP", SalesChannels.ForLaptop(_history));
            Assert.Equal(2, _history.Count(r => r.TestId == LifecycleEvents.SalesChannel));
            Assert.Equal("SHP", SalesChannels.CurrentRecord(_history).Comment);
        }

        [Fact]
        public void ARecordWithAnUnknownValueIsIgnored_NotGuessed()
        {
            Choose("FC");
            Choose("LAZADA");
            Assert.Equal("FC", SalesChannels.ForLaptop(_history));
        }

        [Fact]
        public void ANewInspectionStartsWithoutAChannel_TheOldOneStaysWithItsInspection()
        {
            Choose("FC");
            Rec(Departments.Qc, InspectionSessions.NewInspection, "PASS", "Returned by customer");
            Assert.Null(SalesChannels.ForLaptop(_history));
            Choose("SHP");
            Assert.Equal("SHP", SalesChannels.ForLaptop(_history));
            Assert.Equal(2, _history.Count(r => r.TestId == LifecycleEvents.SalesChannel));
        }

        [Fact]
        public void TheChoiceIsNeverATestResult()
        {
            Assert.True(LifecycleEvents.IsEvidence(LifecycleEvents.SalesChannel));
            Assert.False(LifecycleEvents.IsPlainTest(LifecycleEvents.SalesChannel));
            Assert.False(LifecycleEvents.IsStageEvent(LifecycleEvents.SalesChannel));
        }

        [Fact]
        public void TheQcGateIsTheSameWithAndWithoutAChannel()
        {
            var req = QcRequirements.Default();
            foreach (var id in req.Required(Departments.Hardware)) Rec(Departments.Hardware, id, "PASS");
            foreach (var id in req.Required(Departments.Software)) Rec(Departments.Software, id, "PASS");
            var qc = req.Required(Departments.Qc).ToList();
            foreach (var id in qc.Skip(1)) Rec(Departments.Qc, id, "PASS");   // one required QC item is still open

            QcGateReport Gate() => QcGate.Evaluate(
                _history.Where(r => r.Department == Departments.Hardware), _history.Where(r => r.Department == Departments.Software),
                _history.Where(r => r.Department == Departments.Qc && LifecycleEvents.IsPlainTest(r.TestId)), req);

            var before = Gate();
            Assert.False(before.CanPass);            // an incomplete required check still blocks QC PASS
            Choose("FC");
            var after = Gate();
            Assert.False(after.CanPass);             // choosing a channel completes nothing
            Assert.Equal(before.BlockingReasons, after.BlockingReasons);

            Rec(Departments.Qc, qc[0], "PASS");
            Assert.True(Gate().CanPass);
        }

        [Fact]
        public void TheLifecycleIsTheSameWithAndWithoutAChannel()
        {
            var req = QcRequirements.Default();
            foreach (var id in req.Required(Departments.Hardware)) Rec(Departments.Hardware, id, "PASS");
            var before = LaptopLifecycle.Evaluate(_history, req);
            Choose("SHP");
            var after = LaptopLifecycle.Evaluate(_history, req);
            Assert.Equal(before.Status, after.Status);
            Assert.Equal(before.Label, after.Label);
        }

        [Fact]
        public void TheHistoryShowsTheChoice()
        {
            Choose("FC");
            var entry = LaptopLifecycle.Timeline(_history).Single(e => e.Kind == "SALES_CHANNEL");
            Assert.Equal("Sales channel chosen: FC: Facebook & Carousel", entry.Title);
            Assert.Equal("FC", entry.Result);
        }

        // ------------------------------------------------------------------ ITMS request

        private static DetectionResult Laptop() => new DetectionResult { Brand = "Lenovo", Model = "ThinkPad T14" };

        [Theory]
        [InlineData("FC")]
        [InlineData("SHP")]
        public void TheRequestCarriesTheChosenChannel_UnderTheItmsFieldName(string code)
        {
            string json = ItmsPayload.BuildInspectionPayload(Laptop(), "c1b560d6-329b-4546-acd6-f6a1d3ba1756", salesChannel: code);
            Assert.Matches("\"fc_shp\"\\s*:\\s*\"" + code + "\"", json);
            Assert.Single(Regex.Matches(json, "\"fc_shp\"").Cast<Match>());
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("OTHER")]
        public void WithoutAChoiceTheRequestIsExactlyAsBefore(string code)
        {
            string id = "c1b560d6-329b-4546-acd6-f6a1d3ba1756";
            string without = ItmsPayload.BuildInspectionPayload(Laptop(), id);
            string with = ItmsPayload.BuildInspectionPayload(Laptop(), id, salesChannel: code);
            Assert.DoesNotContain("fc_shp", with);
            // The date and time are written per call; everything else must be the same text.
            string Strip(string s) => Regex.Replace(s, "\"inspection_(date|time)\"\\s*:\\s*\"[^\"]*\"", "");
            Assert.Equal(Strip(without), Strip(with));
        }

        [Fact]
        public void TheChannelChangesNothingElseInTheRequest()
        {
            string id = "c1b560d6-329b-4546-acd6-f6a1d3ba1756";
            string Strip(string s) => Regex.Replace(Regex.Replace(s, "\"inspection_(date|time)\"\\s*:\\s*\"[^\"]*\"", ""), "\\s*\"fc_shp\"\\s*:\\s*\"[A-Z]+\",?", "");
            string without = ItmsPayload.BuildInspectionPayload(Laptop(), id);
            string with = ItmsPayload.BuildInspectionPayload(Laptop(), id, salesChannel: "FC");
            Assert.Matches("\"request_id\"\\s*:\\s*\"" + id + "\"", with);
            Assert.Equal(Regex.Replace(Strip(without), "\\s+", ""), Regex.Replace(Strip(with), "\\s+", ""));
        }

        [Fact]
        public void TheTraceabilityRecordNamesTheChannel_OnlyWhenChosen()
        {
            var device = new DeviceRecord { DeviceId = "d1", SerialNumber = "SAMPLE0001" };
            Rec(Departments.Qc, "QcOverall", "PASS");
            Assert.DoesNotContain("sales_channel", BBTech.Core.Export.JsonWriter.Serialize(ItmsTraceability.Build(device, _history)));
            Choose("SHP");
            Assert.Matches("\"sales_channel\"\\s*:\\s*\"SHP\"", BBTech.Core.Export.JsonWriter.Serialize(ItmsTraceability.Build(device, _history)));
        }
    }
}
