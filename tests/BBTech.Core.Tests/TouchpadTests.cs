using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Testing;
using BBTech.Core.Touchpad;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>Simulated input only: these tests prove the rules, not that a particular touchpad works with them.</summary>
    public class TouchpadTests
    {
        private const string Mouse = "#{378de44c-56ef-11d1-bc8c-00a0cc4c}";
        private static PointerDeviceInfo Dev(string path, long handle = 0, string name = "HID-compliant mouse", string service = "", int page = 0, int usage = 0, params string[] ids) =>
            new PointerDeviceInfo { Path = path, Handle = handle, Name = name, Service = service, UsagePage = page, Usage = usage, HardwareIds = ids.ToList() };

        // ------------------------------------------------------------------ classification

        [Theory]
        [InlineData(@"\\?\HID#ELAN0501&Col01#5&2b8e0b0&0&0000" + Mouse, "", true, PointerKind.VendorTouchpad, "ELAN", "I2C")]
        [InlineData(@"\\?\HID#SYNA2393&Col01#5&1f2a&0&0000" + Mouse, "", true, PointerKind.VendorTouchpad, "Synaptics", "I2C")]
        [InlineData(@"\\?\ACPI#SYN300D#4&2f7a5f1d&0" + Mouse, "SynTP", true, PointerKind.VendorTouchpad, "Synaptics", "PS/2")]
        [InlineData(@"\\?\ACPI#ETD050A#4&11b7b0a6&0" + Mouse, "ETD", true, PointerKind.VendorTouchpad, "ELAN", "PS/2")]
        [InlineData(@"\\?\ACPI#ALP000F#4&11b7b0a6&0" + Mouse, "i8042prt", true, PointerKind.VendorTouchpad, "ALPS", "PS/2")]
        [InlineData(@"\\?\ACPI#PNP0F13#4&2f7a5f1d&0" + Mouse, "i8042prt", true, PointerKind.Ps2Compatible, "", "PS/2")]
        [InlineData(@"\\?\ACPI#PNP0F03#4&2f7a5f1d&0" + Mouse, "i8042prt", false, PointerKind.ExternalMouse, "", "PS/2")]
        [InlineData(@"\\?\HID#VID_046D&PID_C52B&MI_01&Col01#8&2d8a&0&0000" + Mouse, "mouhid", true, PointerKind.ExternalMouse, "Logitech", "USB")]
        [InlineData(@"\\?\HID#VID_17EF&PID_608D#7&1a2b&0&0000" + Mouse, "mouhid", true, PointerKind.ExternalMouse, "", "USB")]
        [InlineData(@"\\?\HID#{00001812-0000-1000-8000-00805f9b34fb}_Dev_VID&02046d_PID&b35b&Col01#a&1&0&0000" + Mouse, "mouhid", true, PointerKind.ExternalMouse, "Logitech", "Bluetooth")]
        [InlineData(@"\\?\ROOT#RDP_MOU#0000" + Mouse, "", true, PointerKind.Virtual, "", "")]
        public void RealWorldIds_AreClassifiedByEvidence(string path, string service, bool laptop, PointerKind kind, string vendor, string connection)
        {
            var v = PointerClassifier.Classify(Dev(path, 1, service: service), laptop);
            Assert.Equal(kind, v.Kind);
            Assert.Equal(vendor, v.Vendor);
            Assert.Equal(connection, v.Connection);
            Assert.NotEqual("", v.Evidence);
        }

        [Fact]
        public void APrecisionTouchpad_IsKnownByItsHidCollection_WhateverItsVendor()
        {
            var pad = Dev(@"\\?\HID#MSFT0001&Col02#5&2b8e0b0&0&0001#{4d1e55b2}", 11, page: 0x0D, usage: 0x05);
            Assert.Equal(PointerKind.PrecisionTouchpad, PointerClassifier.Classify(pad, true).Kind);
            var magic = Dev(@"\\?\HID#{00001124-0000-1000-8000-00805f9b34fb}_VID&0001004c_PID&0265&Col02#9&1&0&0001#{x}", 12, page: 0x0D, usage: 0x05);
            Assert.Equal(PointerKind.ExternalTouchpad, PointerClassifier.Classify(magic, true).Kind);
            var touchscreen = Dev(@"\\?\HID#WACF2200&Col01#5&3&0&0000#{x}", 13, name: "HID-compliant touch screen", page: 0x0D, usage: 0x04);
            Assert.False(PointerClassifier.Classify(touchscreen, true).IsTouchpad);
        }

        [Fact]
        public void BothHalvesOfOnePad_BelongTogether_AndAMouseDoesNot()
        {
            var all = PointerClassifier.ClassifyAll(new[]
            {
                Dev(@"\\?\HID#GXTP7863&Col01#5&2b8e0b0&0&0000" + Mouse, 1),
                Dev(@"\\?\HID#GXTP7863&Col02#5&2b8e0b0&0&0001#{4d1e55b2}", 2, page: 0x0D, usage: 0x05),
                Dev(@"\\?\HID#VID_046D&PID_C077#7&1a2b&0&0000" + Mouse, 3),
            }, true);
            Assert.Equal(new[] { PointerKind.PrecisionTouchpad, PointerKind.PrecisionTouchpad, PointerKind.ExternalMouse }, all.Select(v => v.Kind));
            Assert.Equal(2, PointerClassifier.Primary(all).Device.Handle);
        }

        // ------------------------------------------------------------------ HID frames

        private static TouchContact C(int id, double x, double y, bool tip = true, bool confident = true) => new TouchContact { Id = id, X = x, Y = y, Tip = tip, Confident = confident };
        private static TouchReport Report(int count, double ms, params TouchContact[] c) { var r = new TouchReport { ContactCount = count, TimeMs = ms }; r.Contacts.AddRange(c); return r; }
        private static TouchFrame Frame(double ms, params TouchContact[] c) => new TouchFrame { TimeMs = ms, Contacts = c.ToList() };

        [Fact]
        public void ParallelMode_UsesOnlyTheAnnouncedContacts()
        {
            var f = new TouchFrameAssembler().Add(Report(2, 1, C(0, .1, .1), C(1, .5, .5), C(2, 0, 0), C(3, 0, 0)));
            Assert.Equal(2, f.Contacts.Count);
        }

        [Fact]
        public void HybridMode_JoinsFollowUpReports_AndDropsAnUnfinishedFrame()
        {
            var a = new TouchFrameAssembler();
            Assert.Null(a.Add(Report(3, 1, C(0, .1, .1), C(1, .2, .2))));
            Assert.Equal(3, a.Add(Report(0, 1, C(2, .3, .3))).Contacts.Count);
            Assert.Null(a.Add(Report(3, 9, C(0, .1, .1), C(1, .2, .2))));
            Assert.Single(a.Add(Report(1, 17, C(0, .4, .4))).Contacts);          // the incomplete frame of 9 ms is gone
        }

        [Fact]
        public void AValueOutsideTheDeclaredRange_IsIgnored()
        {
            var x = new AxisRange(0, 1200);
            Assert.Equal(0.5, x.Scale(600));
            Assert.Null(x.Scale(1201));
            Assert.Null(x.Scale(-1));
            Assert.Null(new AxisRange(0, 0).Scale(0));
        }

        // ------------------------------------------------------------------ gestures

        private static TouchGesture Run(Func<double, TouchContact[]> at, int steps = 20)
        {
            var g = new GestureRecognizer(1.6);
            var found = Enumerable.Range(0, steps + 1).Select(i => g.Add(Frame(i * 8, at(i / (double)steps)))).Where(x => x != TouchGesture.None).ToList();
            Assert.True(found.Count <= 1, "a touch must report one gesture at most");
            return found.FirstOrDefault();
        }

        [Fact]
        public void TwoFingersDownOrUp_IsAScroll()
        {
            Assert.Equal(TouchGesture.ScrollDown, Run(t => new[] { C(0, .4, .2 + .4 * t), C(1, .55, .22 + .4 * t) }));
            Assert.Equal(TouchGesture.ScrollUp, Run(t => new[] { C(0, .4, .8 - .4 * t), C(1, .55, .8 - .36 * t) }));
            Assert.Equal(TouchGesture.ScrollSideways, Run(t => new[] { C(0, .2 + .4 * t, .4), C(1, .2 + .4 * t, .6) }));
        }

        [Fact]
        public void PinchSpreadAndSwipes()
        {
            Assert.Equal(TouchGesture.Spread, Run(t => new[] { C(0, .5 - .2 * t, .5 - .1 * t), C(1, .5 + .2 * t, .5 + .1 * t) }));
            Assert.Equal(TouchGesture.Pinch, Run(t => new[] { C(0, .2 + .25 * t, .5), C(1, .8 - .25 * t, .5) }));
            Assert.Equal(TouchGesture.ThreeFingerSwipe, Run(t => new[] { C(0, .3, .7 - .4 * t), C(1, .5, .7 - .4 * t), C(2, .7, .7 - .4 * t) }));
            Assert.Equal(TouchGesture.FourFingerSwipe, Run(t => new[] { C(0, .1 + .3 * t, .5), C(1, .3 + .3 * t, .5), C(2, .4 + .3 * t, .5), C(3, .5 + .3 * t, .5) }));
        }

        [Fact]
        public void ThingsThatAreNotGestures()
        {
            Assert.Equal(TouchGesture.None, Run(t => new[] { C(0, .4, .2 + .6 * t) }));                                         // one finger moving
            Assert.Equal(TouchGesture.None, Run(t => new[] { C(0, .4, .9), C(1, .5, .2 + .5 * t) }));                            // a resting thumb and one moving finger
            Assert.Equal(TouchGesture.None, Run(t => new[] { C(0, .4, .5 + .03 * Math.Sin(t * 20)), C(1, .6, .5 - .03 * Math.Sin(t * 20)) })); // two fingers resting, wobbling
            Assert.Equal(TouchGesture.None, Run(t => new[] { C(0, .4, .2 + .5 * t), C(1, .8, .2 + .5 * t, confident: false) })); // a palm beside one finger
        }

        [Fact]
        public void AFingerAddedDuringAMovement_StartsTheMeasurementAgain()
        {
            var g = new GestureRecognizer();
            for (int i = 0; i <= 10; i++) g.Add(Frame(i, C(0, .5, .1 + .05 * i)));
            Assert.Equal(TouchGesture.None, g.Add(Frame(11, C(0, .5, .62), C(1, .6, .6))));
            Assert.Equal(TouchGesture.None, g.Add(Frame(12, C(0, .5, .65), C(1, .6, .63))));
        }

        // ------------------------------------------------------------------ surface

        [Fact]
        public void Surface_DoesNotFillGaps_AndDoesNotRequireTheEdge()
        {
            var m = new SurfaceMap();
            m.Add(Frame(0, C(0, .15, .5))); m.Add(Frame(8, C(0, .85, .5)));
            Assert.Equal(2, m.InnerHit);
            for (int x = 1; x < SurfaceMap.Columns - 1; x++) for (int y = 1; y < SurfaceMap.Rows - 1; y++) m.Add(Frame(0, C(0, (x + .5) / SurfaceMap.Columns, (y + .5) / SurfaceMap.Rows)));
            Assert.True(m.IsComplete);
            Assert.Equal(0, m.EdgeHit);
            m.Add(Frame(0, C(0, 1, 1)));        // the exact corner stays inside the map
            Assert.True(m[SurfaceMap.Columns - 1, SurfaceMap.Rows - 1]);
        }

        // ------------------------------------------------------------------ movement and timing

        private static readonly PathPoint[] Line = { new PathPoint(0, 0), new PathPoint(400, 0), new PathPoint(400, 300) };

        [Fact]
        public void FollowingTheLine_IsClean_AndAShortcutDoesNotFinishIt()
        {
            var t = new PathTracker(Line);
            for (int i = 0; i <= 80; i++) t.Add(i * 5, 6, i * 8);
            for (int i = 0; i <= 60; i++) t.Add(404, i * 5, 700 + i * 8);
            Assert.True(t.Complete);
            Assert.True(t.Clean, t.Describe());
            Assert.InRange(t.AverageDeviation, 3, 7);

            var shortcut = new PathTracker(Line);
            for (int i = 0; i <= 60; i++) shortcut.Add(i * 400 / 60.0, i * 5, i * 8);    // straight from start to end
            Assert.False(shortcut.Complete);
        }

        [Fact]
        public void AJump_IsMeasured_AndPreventsACleanResult()
        {
            var t = new PathTracker(Line);
            for (int i = 0; i <= 20; i++) t.Add(i * 5, 0, i * 8);
            t.Add(380, 0, 168);                                         // 280 px in 8 ms
            for (int i = 0; i <= 80; i++) t.Add(390, i * 4, 200 + i * 8);
            Assert.Equal(1, t.Jumps);
            Assert.True(t.Complete);
            Assert.False(t.Clean);
        }

        [Fact]
        public void Timing_IgnoresPauses_AndNeedsEnoughReports()
        {
            var r = new ReportTiming();
            for (int i = 0; i < 60; i++) r.Add(i * 8);
            r.Add(5000);                                                // the finger was lifted
            Assert.False(r.Ready);
            for (int i = 1; i <= 60; i++) r.Add(5000 + i * 8);
            Assert.True(r.Ready);
            Assert.Equal(8, r.TypicalMs, 3);
            Assert.Equal(8, r.SlowestMs, 3);
        }

        [Fact]
        public void DoubleClick_NeedsTimeAndPlace()
        {
            var d = new DoubleClickDetector(500, 8);
            Assert.False(d.Add(10, 10, 0));
            Assert.True(d.Add(12, 11, 300));
            Assert.False(d.Add(12, 11, 400));       // a third click is a new first click
            Assert.False(d.Add(12, 11, 1000));      // too late
            Assert.False(d.Add(80, 11, 1200));      // elsewhere
        }

        // ------------------------------------------------------------------ session

        private static TouchpadSession Session(bool precision = true, bool mouse = true)
        {
            var list = new List<PointerDeviceInfo>();
            if (precision) { list.Add(Dev(@"\\?\HID#ELAN0501&Col01#5&2b&0&0000" + Mouse, 1)); list.Add(Dev(@"\\?\HID#ELAN0501&Col02#5&2b&0&0001#{x}", 2, page: 0x0D, usage: 0x05)); }
            else list.Add(Dev(@"\\?\ACPI#SYN300D#4&2f&0" + Mouse, 1, service: "SynTP"));
            if (mouse) list.Add(Dev(@"\\?\HID#VID_046D&PID_C077#7&1a&0&0000" + Mouse, 3));
            var s = new TouchpadSession(() => new DateTime(2026, 12, 13));
            s.SetDevices(PointerClassifier.ClassifyAll(list, true));
            return s;
        }

        [Fact]
        public void AnExternalMouse_NeverCounts_AndIsNoticed()
        {
            var s = Session();
            Assert.Equal(InputSource.OtherDevice, s.OnMouse(new RawPointerInput { Handle = 3, TimeMs = 10, Moved = true, LeftDown = true }));
            Assert.False(s.MoveIsFromTouchpad(11));
            Assert.False(s.LeftIsFromTouchpad(11));
            Assert.Equal(1, s.OtherDeviceInputs);
            Assert.True(s.HasExternalMouse);
        }

        [Fact]
        public void AMessageWithoutADevice_CountsOnlyRightAfterAFinger()
        {
            var s = Session();
            var move = new RawPointerInput { Handle = 0, TimeMs = 1000, Moved = true };
            Assert.Equal(InputSource.Unattributed, s.OnMouse(move));                     // e.g. remote control software
            s.OnFrame(Frame(1990, C(0, .5, .5)));
            move.TimeMs = 2000;
            Assert.Equal(InputSource.TouchpadDriver, s.OnMouse(move));
            Assert.True(s.MoveIsFromTouchpad(2005));
            Assert.False(s.MoveIsFromTouchpad(2500));
            Assert.Equal(InputSource.TouchpadDriver, s.OnMouse(new RawPointerInput { TimeMs = 2900, Wheel = -120 }));   // inertia after lifting
            Assert.Equal(InputSource.Unattributed, s.OnMouse(new RawPointerInput { TimeMs = 4000, Wheel = -120 }));
        }

        [Fact]
        public void AClassicDriversWheel_CountsWithoutADevice_ButAMousesWheelDoesNot()
        {
            var s = Session(precision: false);
            Assert.Equal(InputSource.Touchpad, s.OnMouse(new RawPointerInput { Handle = 1, TimeMs = 1, Moved = true }));
            Assert.Equal(InputSource.TouchpadDriver, s.OnMouse(new RawPointerInput { TimeMs = 5, Wheel = 120 }));
            Assert.Equal(InputSource.OtherDevice, s.OnMouse(new RawPointerInput { Handle = 3, TimeMs = 9, Wheel = 120 }));
            Assert.Equal(InputSource.Unattributed, s.OnMouse(new RawPointerInput { TimeMs = 12, LeftDown = true }));
        }

        [Fact]
        public void WhatIsRequired_DependsOnTheTouchpad()
        {
            Assert.Equal(CheckSupport.Required, Session().Support(TouchpadCheck.Surface));
            var old = Session(precision: false);
            Assert.Equal(CheckSupport.NotSupported, old.Support(TouchpadCheck.MultiTouch));
            Assert.NotEqual("", old.SupportReason(TouchpadCheck.MultiTouch));
            Assert.Equal(CheckSupport.Optional, old.Support(TouchpadCheck.Scroll));
            old.Complete(TouchpadCheck.MultiTouch, "");                                  // an unsupported check cannot be "passed"
            Assert.Equal(CheckState.NotDone, old.State(TouchpadCheck.MultiTouch));
        }

        [Fact]
        public void Pass_NeedsEveryRequiredCheck_AndAReportedProblemBlocksIt()
        {
            var s = Session();
            Assert.Contains("Not finished yet", s.Blocked(TestState.Pass));
            foreach (var c in s.RequiredChecks.ToList()) s.Complete(c, "");
            Assert.Null(s.Blocked(TestState.Pass));
            Assert.Equal(CheckState.NotDone, s.State(TouchpadCheck.Gestures));            // optional: not needed
            s.ReportProblem(TouchpadCheck.RightClick, "no reaction");
            Assert.Contains("right click", s.Blocked(TestState.Pass));
            Assert.Null(s.Blocked(TestState.Fail));
            s.Repeat(TouchpadCheck.RightClick); s.Complete(TouchpadCheck.RightClick, "");
            Assert.True(s.ReadyToPass);
            Assert.Equal(3, s.Attempts.Count(a => a.Check == TouchpadCheck.RightClick));
            Assert.Contains("right click x3", s.Notes());
        }

        [Fact]
        public void NoTouchpad_IsNeverAutomaticallyAFailure()
        {
            var s = new TouchpadSession();
            s.SetDevices(PointerClassifier.ClassifyAll(new[] { Dev(@"\\?\HID#VID_046D&PID_C077#7&1a&0&0000" + Mouse, 3) }, false));
            Assert.Null(s.Touchpad);
            Assert.NotNull(s.Blocked(TestState.Pass));
            Assert.NotNull(s.Blocked(TestState.Fail));
            Assert.NotNull(s.Blocked(TestState.Warning));
            Assert.Null(s.Blocked(TestState.CouldNotCheck));
            Assert.Null(s.Blocked(TestState.Skipped));
            s.TechnicianSeesTouchpad = true;                                             // a person states that the pad is there but dead
            Assert.Null(s.Blocked(TestState.Fail));
            Assert.NotNull(s.Blocked(TestState.Pass));
        }

        [Fact]
        public void PluggingInAMouse_KeepsTheFinishedChecks()
        {
            var s = Session(mouse: false);
            s.Complete(TouchpadCheck.Movement, "");
            s.SetDevices(s.Devices.Concat(PointerClassifier.ClassifyAll(new[] { Dev(@"\\?\HID#VID_046D&PID_C077#7&1a&0&0000" + Mouse, 3) }, true)));
            Assert.Equal(CheckState.Passed, s.State(TouchpadCheck.Movement));
        }

        [Fact]
        public void An_attempt_that_is_not_clean_is_kept_but_does_not_count()
        {
            var s = new TouchpadSession();
            s.SetDevices(PointerClassifier.ClassifyAll(new[] { new PointerDeviceInfo { Handle = 7, Path = @"\\?\HID#ELAN1200&Col02#5&1&0&0001#{x}", UsagePage = 0x0D, Usage = 0x05 } }, true));
            s.NotClean(TouchpadCheck.Tracking, "60% inside the lane");
            Assert.Equal(CheckState.NotDone, s.State(TouchpadCheck.Tracking));
            Assert.Contains(TouchpadCheck.Tracking, s.Open);
            Assert.Single(s.Attempts);
            s.Complete(TouchpadCheck.Tracking, "95% inside the lane");
            Assert.Equal(CheckState.Passed, s.State(TouchpadCheck.Tracking));
            Assert.Contains("follow the line x2", s.Notes());
        }
    }
}
