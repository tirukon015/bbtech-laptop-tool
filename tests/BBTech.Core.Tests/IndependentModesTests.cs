using System;
using System.IO;
using System.Linq;
using BBTech.Core.Storage;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// Default rule: Hardware and Software/QC are independent modes. Neither waits for a handover from the other;
    /// QC PASS is refused by a required Hardware test that FAILED, never by one that was not run.
    /// </summary>
    public sealed class IndependentModesTests : IDisposable
    {
        private const string H = Departments.Hardware, S = Departments.Software, Q = Departments.Qc;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-modes-" + Guid.NewGuid().ToString("N"));
        private readonly QcRepository _repo;
        private readonly DeviceRecord _device;
        private readonly QcRequirements _req = QcRequirements.Default();
        private DateTime _now = new DateTime(2026, 12, 5, 9, 0, 0);

        public IndependentModesTests()
        {
            Directory.CreateDirectory(_dir);
            var open = QcRepository.Open(_dir, new FakeMachine(3), QcStoreTests.LaptopA, () => _now);
            Assert.True(open.Ok, open.Message);
            _repo = open.Repository;
            _device = _repo.RegisterDevice(QcStoreTests.LaptopA, new DeviceSpecs());
        }

        public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

        private LifecycleState State() => LaptopLifecycle.Evaluate(_repo.GetDeviceHistory(_device.DeviceId), _req);

        private string Try(string dept, string testId, string status, string by = "Shadir")
        {
            string why = LaptopLifecycle.CheckEvent(State(), dept, testId, status, _req);
            if (why != null) return why;
            _now = _now.AddMinutes(1);
            _repo.RecordTest(_device.DeviceId, testId, QcGate.Label(testId), status, by, dept, null, dept == Q && testId == LifecycleEvents.QcReturn ? S : null, operatorId: by.ToLowerInvariant());
            return null;
        }

        private void PassAll(string dept) { foreach (var t in _req.Required(dept)) Assert.Null(Try(dept, t, "PASS")); }

        [Fact]
        public void TheDefault_AndAConfigurationWithoutTheSetting_AreIndependentModes()
        {
            Assert.False(QcRequirements.Default().RequireHandoverOrder);
            Assert.True(State().IndependentModes);
        }

        [Fact]
        public void SoftwareAndQcWork_StartWithoutAnyHardwareHandover()
        {
            Assert.Null(Try(S, _req.Required(S).First(), "PASS"));
            Assert.Null(Try(Q, _req.Required(Q).First(), "PASS"));
            Assert.Equal(LifecycleStatus.QcInProgress, State().Status);
        }

        [Fact]
        public void QcPass_DoesNotNeedHardwareTestsThatWereNeverRun()
        {
            PassAll(S); PassAll(Q);
            Assert.True(State().Gate.CanPass, string.Join("; ", State().Gate.BlockingReasons));
            Assert.Null(Try(Q, LifecycleEvents.QcDecision, "PASS"));
            Assert.Equal(LifecycleStatus.ReadyForEcommerce, State().Status);
        }

        [Fact]
        public void QcPass_IsStillRefused_WhenARequiredHardwareTestFailed()
        {
            PassAll(S); PassAll(Q);
            Assert.Null(Try(H, "Display", "FAIL", "Kamal"));
            var why = Try(Q, LifecycleEvents.QcDecision, "PASS");
            Assert.NotNull(why);
            Assert.Contains("Hardware", why);
            Assert.Null(Try(Q, LifecycleEvents.QcDecision, "FAIL"));          // a FAIL can always be recorded
        }

        [Fact]
        public void QcPass_StillNeedsSoftwareAndTheQcChecklist()
        {
            PassAll(Q);
            Assert.NotNull(Try(Q, LifecycleEvents.QcDecision, "PASS"));
        }

        [Fact]
        public void HardwareWork_IsNeverBlockedBySoftwareOrQc()
        {
            Assert.Null(Try(Q, LifecycleEvents.QcDecision, "FAIL"));
            Assert.Null(Try(H, "Battery", "PASS", "Kamal"));
            Assert.Null(Try(Q, LifecycleEvents.QcReturn, "FAIL"));            // QC can return a laptop without any handover
        }
    }
}
