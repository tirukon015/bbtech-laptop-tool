using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Models;
using BBTech.Core.Storage;

namespace BBTech.Core.Testing
{
    /// <summary>
    /// Which results an operator may record for tests backed by a measurement. A pass or warning needs a
    /// measurement; a measurement that could not be taken is "Could not check", never a pass and never a
    /// failure. The drive judged is the Windows system drive (by evidence); an external drive never decides it.
    /// </summary>
    public static class MeasuredResultRules
    {
        private static bool Unmeasured(SsdHealthStatus s) =>
            s == SsdHealthStatus.Unknown || s == SsdHealthStatus.NotSupported || s == SsdHealthStatus.ReadError;

        /// <summary>The internal drives the SSD Health result is about: the system drive when known, otherwise every internal drive.</summary>
        public static List<PhysicalSsdHealthResult> JudgedDrives(IEnumerable<PhysicalSsdHealthResult> disks)
        {
            var internals = (disks ?? Enumerable.Empty<PhysicalSsdHealthResult>()).Where(d => d != null && !d.IsExternal).ToList();
            var system = internals.Where(d => d.IsSystemDisk == true).ToList();
            return system.Count > 0 ? system : internals;
        }

        /// <summary>Null when <paramref name="state"/> may be recorded for SSD Health; otherwise why not.</summary>
        public static string SsdBlocked(IEnumerable<PhysicalSsdHealthResult> disks, TestState state)
        {
            if (state == TestState.Fail || state == TestState.Skipped) return null;
            var judged = JudgedDrives(disks);
            if (judged.Count == 0)
                return state == TestState.CouldNotCheck ? null : "No internal drive has been measured yet. Wait for the scan to finish, or record COULD NOT CHECK.";
            bool critical = judged.Any(d => d.Status == SsdHealthStatus.Critical);
            bool warning = judged.Any(d => d.Status == SsdHealthStatus.Warning);
            bool unmeasured = judged.Any(d => Unmeasured(d.Status));
            switch (state)
            {
                case TestState.Pass:
                    if (critical) return "The measured drive health is Critical. Record FAIL (replace the drive and test again).";
                    if (warning) return "The measured drive health is Warning. Record WARNING.";
                    if (unmeasured) return "The system drive's health could not be measured (" + string.Join(", ", judged.Where(d => Unmeasured(d.Status)).Select(d => d.StatusLabel)) + "). Record COULD NOT CHECK; PASS needs a measurement.";
                    return null;
                case TestState.Warning:
                    if (critical) return "The measured drive health is Critical. Record FAIL.";
                    if (unmeasured && !warning) return "The system drive's health could not be measured. Record COULD NOT CHECK.";
                    return null;
                case TestState.CouldNotCheck:
                    return unmeasured ? null : "The system drive's health was measured (" + string.Join(", ", judged.Select(d => d.StatusLabel)) + "). Record the measured result.";
                default:
                    return null;
            }
        }

        /// <summary>The result the measurement points to, shown to the operator as a suggestion.</summary>
        public static TestState SsdSuggested(IEnumerable<PhysicalSsdHealthResult> disks)
        {
            var judged = JudgedDrives(disks);
            if (judged.Count == 0 || judged.Any(d => Unmeasured(d.Status)) && !judged.Any(d => d.Status == SsdHealthStatus.Critical)) return TestState.CouldNotCheck;
            if (judged.Any(d => d.Status == SsdHealthStatus.Critical)) return TestState.Fail;
            if (judged.Any(d => d.Status == SsdHealthStatus.Warning)) return TestState.Warning;
            return TestState.Pass;
        }

        /// <summary>Null when <paramref name="state"/> may be recorded for Battery Health; otherwise why not.</summary>
        public static string BatteryBlocked(BatteryDetails battery, TestState state)
        {
            bool measured = battery != null && battery.Present && battery.HealthPercent.HasValue;
            if ((state == TestState.Pass || state == TestState.Warning) && !measured)
                return battery == null || !battery.Present
                    ? "No battery was detected. Record COULD NOT CHECK (or FAIL if the battery is missing or dead)."
                    : "The battery's health could not be measured. Record COULD NOT CHECK; PASS needs a measurement.";
            if (state == TestState.CouldNotCheck && measured)
                return "The battery health was measured (" + battery.HealthPercent.Value.ToString("0") + "%). Record the measured result.";
            return null;
        }
    }
}
