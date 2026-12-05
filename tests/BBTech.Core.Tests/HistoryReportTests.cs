using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Export;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>Turning stored inspections into report rows.</summary>
    public class HistoryReportTests
    {
        private static TestResultRecord Res(string test, string status, string comment = "") =>
            new TestResultRecord { TestId = test, TestName = test, Status = status, Required = true, Comment = comment };

        [Fact]
        public void Items_tolerates_missing_results_and_repeated_selection_entries()
        {
            Assert.Empty(HistoryReport.Items((IEnumerable<TestResultRecord>)null));
            var view = new InspectionView
            {
                Inspection = new InspectionRecord { SelectedTests = new List<string> { "Display", "Display", "Keyboard" } },
                Results = new List<TestResultRecord> { Res("Display", "PASS"), null },
            };
            var items = HistoryReport.Items(view);
            Assert.Equal(new[] { HardwareTest.Keyboard, HardwareTest.Display }, items.Select(i => i.Kind)); // catalogue order
            Assert.Equal(TestState.NotTested, items[0].State);
        }

        [Fact]
        public void Stored_results_are_sorted_by_catalog_order_and_unknown_ids_skipped()
        {
            var items = HistoryReport.Items(new[] { Res("Storage", "PASS"), Res("Hologram", "PASS"), Res("Display", "FAIL", "dead pixel") });
            Assert.Equal(new[] { HardwareTest.Display, HardwareTest.Storage }, items.Select(i => i.Kind));
            Assert.Equal("dead pixel", items[0].Notes);
        }

        [Fact]
        public void Inspections_without_a_stored_selection_show_their_results()
        {
            var view = new InspectionView { Inspection = new InspectionRecord(), Results = new List<TestResultRecord> { Res("Keyboard", "PASS") } };
            Assert.Equal(HardwareTest.Keyboard, HistoryReport.Items(view).Single().Kind);
        }

        [Fact]
        public void Unknown_or_missing_test_modes_have_an_empty_label()
        {
            Assert.Equal("", HistoryReport.ModeLabel(null));
            Assert.Equal("", HistoryReport.ModeLabel(new InspectionRecord { TestMode = "Custom" }));
            Assert.Equal("REQUIRED", HistoryReport.ModeLabel(new InspectionRecord { TestMode = "Required" }));
        }
    }
}
