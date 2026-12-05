using BBTech.Core.Models;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    public sealed class MeasuredResultRulesTests
    {
        private static PhysicalSsdHealthResult D(SsdHealthStatus s, bool? system = null, bool external = false) =>
            new PhysicalSsdHealthResult { Status = s, StatusLabel = s.ToString(), IsSystemDisk = system, IsExternal = external };

        [Fact]
        public void AnUnmeasuredSystemDrive_CannotPass_AndIsCouldNotCheck()
        {
            var disks = new[] { D(SsdHealthStatus.NotSupported, system: true), D(SsdHealthStatus.Healthy, system: false) };
            Assert.NotNull(MeasuredResultRules.SsdBlocked(disks, TestState.Pass));
            Assert.Null(MeasuredResultRules.SsdBlocked(disks, TestState.CouldNotCheck));
            Assert.Null(MeasuredResultRules.SsdBlocked(disks, TestState.Fail));
            Assert.Equal(TestState.CouldNotCheck, MeasuredResultRules.SsdSuggested(disks));
        }

        [Fact]
        public void AnExternalDrive_NeverDecidesTheResult()
        {
            var disks = new[] { D(SsdHealthStatus.Healthy, system: true), D(SsdHealthStatus.Critical, external: true) };
            Assert.Null(MeasuredResultRules.SsdBlocked(disks, TestState.Pass));
            Assert.Equal(TestState.Pass, MeasuredResultRules.SsdSuggested(disks));
            Assert.Equal(TestState.CouldNotCheck, MeasuredResultRules.SsdSuggested(new[] { D(SsdHealthStatus.Healthy, external: true) }));
        }

        [Fact]
        public void MeasuredWarningAndCritical_DecideWhatMayBeRecorded()
        {
            var warn = new[] { D(SsdHealthStatus.Warning, system: true) };
            Assert.NotNull(MeasuredResultRules.SsdBlocked(warn, TestState.Pass));
            Assert.Null(MeasuredResultRules.SsdBlocked(warn, TestState.Warning));
            Assert.NotNull(MeasuredResultRules.SsdBlocked(warn, TestState.CouldNotCheck));
            var crit = new[] { D(SsdHealthStatus.Critical, system: true) };
            Assert.NotNull(MeasuredResultRules.SsdBlocked(crit, TestState.Warning));
            Assert.Equal(TestState.Fail, MeasuredResultRules.SsdSuggested(crit));
        }

        [Fact]
        public void Battery_PassNeedsAMeasuredHealth()
        {
            Assert.NotNull(MeasuredResultRules.BatteryBlocked(null, TestState.Pass));
            Assert.NotNull(MeasuredResultRules.BatteryBlocked(new BatteryDetails { Present = true }, TestState.Warning));
            Assert.Null(MeasuredResultRules.BatteryBlocked(new BatteryDetails { Present = true }, TestState.CouldNotCheck));
            var measured = new BatteryDetails { Present = true, HealthPercent = 91 };
            Assert.Null(MeasuredResultRules.BatteryBlocked(measured, TestState.Pass));
            Assert.NotNull(MeasuredResultRules.BatteryBlocked(measured, TestState.CouldNotCheck));
        }

        [Fact]
        public void WarningCountsAsWorking_CouldNotCheckKeepsTheInspectionIncomplete()
        {
            var a = new TestItem(HardwareTest.Battery, "", true) { State = TestState.Warning };
            var b = new TestItem(HardwareTest.Storage, "", true) { State = TestState.Pass };
            Assert.Equal(OverallResult.Pass, OverallResultCalculator.Calculate(new[] { a, b }));
            b.State = TestState.CouldNotCheck;
            Assert.Equal(OverallResult.Incomplete, OverallResultCalculator.Calculate(new[] { a, b }));
            Assert.Equal("COULD NOT CHECK", TestText.Label(TestState.CouldNotCheck));
            Assert.Equal(BBTech.Core.Records.TestStatus.CouldNotCheck, BBTech.Core.Records.TestStatus.FromLegacy(TestText.Label(TestState.CouldNotCheck)));
        }
    }
}
