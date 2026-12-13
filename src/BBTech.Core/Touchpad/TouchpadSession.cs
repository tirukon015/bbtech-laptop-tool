using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Testing;

namespace BBTech.Core.Touchpad
{
    /// <summary>One mouse message from Windows' raw input, with the device that sent it.</summary>
    public sealed class RawPointerInput
    {
        /// <summary>0 when Windows gives no device: the message was made by a driver or a program.</summary>
        public long Handle { get; set; }
        public double TimeMs { get; set; }
        public bool Moved { get; set; }
        public bool LeftDown { get; set; }
        public bool RightDown { get; set; }
        public int Wheel { get; set; }
    }

    public enum InputSource
    {
        Touchpad,
        /// <summary>Made by the touchpad's driver from finger movements (no device handle, but the pad was just in use).</summary>
        TouchpadDriver,
        OtherDevice,
        /// <summary>No device handle and no sign that the touchpad caused it: never counted.</summary>
        Unattributed,
    }

    public enum TouchpadCheck { Movement, Tracking, LeftClick, RightClick, DoubleClick, Scroll, MultiTouch, Surface, Gestures }

    public enum CheckSupport
    {
        /// <summary>This touchpad can be checked for it, and PASS needs it.</summary>
        Required,
        /// <summary>Can be checked; the result is recorded but PASS does not need it.</summary>
        Optional,
        NotSupported,
    }

    public enum CheckState { NotDone, Passed, Problem }

    public sealed class CheckAttempt
    {
        public TouchpadCheck Check { get; set; }
        public DateTime At { get; set; }
        public CheckState Result { get; set; }
        public string Detail { get; set; } = "";
    }

    /// <summary>
    /// The state and rules of one touchpad test, without any user interface: which checks this touchpad supports, which
    /// input really came from it, what was done (every attempt is kept) and which results may be recorded.
    /// </summary>
    public sealed class TouchpadSession
    {
        /// <summary>Messages made from finger movements follow the finger at once; inertia scrolling may continue for about a second.</summary>
        public const double DriverMoveMs = 150, DriverClickMs = 400, DriverWheelMs = 1200;
        /// <summary>WPF delivers its mouse event right after the raw message of the same movement.</summary>
        public const double SameEventMs = 250;

        private readonly Func<DateTime> _clock;
        private readonly Dictionary<TouchpadCheck, CheckState> _state = new Dictionary<TouchpadCheck, CheckState>();
        private readonly HashSet<long> _padHandles = new HashSet<long>();
        private double _lastTouchMs = double.MinValue;
        private readonly Dictionary<string, KeyValuePair<double, bool>> _last = new Dictionary<string, KeyValuePair<double, bool>>();

        public static readonly TouchpadCheck[] AllChecks = (TouchpadCheck[])Enum.GetValues(typeof(TouchpadCheck));

        public PointerVerdict Touchpad { get; private set; }
        public IReadOnlyList<PointerVerdict> Devices { get; private set; } = new List<PointerVerdict>();
        public List<CheckAttempt> Attempts { get; } = new List<CheckAttempt>();
        public ReportTiming Timing { get; } = new ReportTiming();
        /// <summary>Inputs that came from another device while the test was open.</summary>
        public int OtherDeviceInputs { get; private set; }
        public int MostFingers { get; private set; }
        /// <summary>
        /// The technician states that this laptop has a touchpad although Windows reports none. Only then may the missing
        /// touchpad be recorded as a failure: "not reported" alone never is one.
        /// </summary>
        public bool TechnicianSeesTouchpad { get; set; }

        public TouchpadSession(Func<DateTime> clock = null) { _clock = clock ?? (() => DateTime.Now); }

        /// <summary>Sets the devices found (again after a device was plugged in). Finished checks stay as they are.</summary>
        public void SetDevices(IEnumerable<PointerVerdict> devices)
        {
            Devices = (devices ?? Enumerable.Empty<PointerVerdict>()).ToList();
            var pad = PointerClassifier.Primary(Devices);
            if (pad != null && Touchpad != null && PointerClassifier.PhysicalKey(pad.Device.Path) != PointerClassifier.PhysicalKey(Touchpad.Device.Path)) _state.Clear();
            Touchpad = pad;
            _padHandles.Clear();
            if (pad == null) return;
            string key = PointerClassifier.PhysicalKey(pad.Device.Path);
            foreach (var d in Devices.Where(d => d.Device.Handle != 0 && PointerClassifier.PhysicalKey(d.Device.Path) == key)) _padHandles.Add(d.Device.Handle);
        }

        public bool IsPrecision => Touchpad != null && Touchpad.Device.HasTouchpadCollection;
        public bool HasExternalMouse => Devices.Any(d => d.Kind == PointerKind.ExternalMouse);

        // ------------------------------------------------------------------ support

        public CheckSupport Support(TouchpadCheck check)
        {
            if (Touchpad == null) return CheckSupport.NotSupported;
            switch (check)
            {
                case TouchpadCheck.Movement: case TouchpadCheck.Tracking: case TouchpadCheck.LeftClick: case TouchpadCheck.RightClick: case TouchpadCheck.DoubleClick:
                    return CheckSupport.Required;
                case TouchpadCheck.Scroll:
                    return IsPrecision ? CheckSupport.Required : CheckSupport.Optional;
                case TouchpadCheck.MultiTouch: case TouchpadCheck.Surface:
                    return IsPrecision ? CheckSupport.Required : CheckSupport.NotSupported;
                default:
                    return IsPrecision ? CheckSupport.Optional : CheckSupport.NotSupported;
            }
        }

        /// <summary>Why a check is missing or optional on this touchpad; empty for a required one.</summary>
        public string SupportReason(TouchpadCheck check)
        {
            if (Touchpad == null) return "Windows reports no touchpad.";
            switch (Support(check))
            {
                case CheckSupport.Required: return "";
                case CheckSupport.Optional:
                    return check == TouchpadCheck.Scroll
                        ? "Scrolling depends on the installed driver, so a missing scroll here does not prove a hardware fault."
                        : "Not needed for PASS: pinch and swipe can be switched off in Windows or by the driver.";
                default: return "This touchpad reports only pointer movement and clicks to Windows, so single fingers cannot be seen.";
            }
        }

        public IEnumerable<TouchpadCheck> RequiredChecks => AllChecks.Where(c => Support(c) == CheckSupport.Required);

        // ------------------------------------------------------------------ attribution

        /// <summary>Records that the pad reported fingers (precision touchpads).</summary>
        public void OnFrame(TouchFrame f)
        {
            int fingers = f.Fingers.Count;
            if (fingers > 0 || f.Button) _lastTouchMs = f.TimeMs;
            if (fingers > MostFingers) MostFingers = fingers;
            if (fingers > 0) Timing.Add(f.TimeMs); else Timing.Pause();
        }

        /// <summary>Decides which device caused a mouse message. An external mouse can therefore never complete a check.</summary>
        public InputSource OnMouse(RawPointerInput i)
        {
            InputSource source;
            if (i.Handle != 0) source = _padHandles.Contains(i.Handle) ? InputSource.Touchpad : InputSource.OtherDevice;
            else
            {
                double window = i.Wheel != 0 ? DriverWheelMs : i.LeftDown || i.RightDown ? DriverClickMs : DriverMoveMs;
                bool afterTouch = IsPrecision && i.TimeMs >= _lastTouchMs && i.TimeMs - _lastTouchMs <= window;
                // Classic Synaptics/ELAN/ALPS drivers make the wheel messages themselves; a real mouse wheel always names its device.
                bool driverWheel = Touchpad != null && Touchpad.Kind == PointerKind.VendorTouchpad && !IsPrecision && i.Wheel != 0;
                source = afterTouch || driverWheel ? InputSource.TouchpadDriver : InputSource.Unattributed;
            }
            if (source == InputSource.OtherDevice) OtherDeviceInputs++;
            bool fromPad = source == InputSource.Touchpad || source == InputSource.TouchpadDriver;
            if (i.Moved) { _last["move"] = new KeyValuePair<double, bool>(i.TimeMs, fromPad); if (fromPad && !IsPrecision) Timing.Add(i.TimeMs); }
            if (i.LeftDown) _last["left"] = new KeyValuePair<double, bool>(i.TimeMs, fromPad);
            if (i.RightDown) _last["right"] = new KeyValuePair<double, bool>(i.TimeMs, fromPad);
            if (i.Wheel != 0) _last["wheel"] = new KeyValuePair<double, bool>(i.TimeMs, fromPad);
            return source;
        }

        private bool Recent(string what, double ms) => _last.TryGetValue(what, out var v) && v.Value && ms >= v.Key && ms - v.Key <= SameEventMs;
        public bool MoveIsFromTouchpad(double ms) => Recent("move", ms);
        public bool LeftIsFromTouchpad(double ms) => Recent("left", ms);
        public bool RightIsFromTouchpad(double ms) => Recent("right", ms);
        public bool WheelIsFromTouchpad(double ms) => Recent("wheel", ms);

        // ------------------------------------------------------------------ results

        public CheckState State(TouchpadCheck c) => _state.TryGetValue(c, out var s) ? s : CheckState.NotDone;

        public void Complete(TouchpadCheck c, string detail) => Record(c, CheckState.Passed, detail);

        /// <summary>The technician reports that something does not work. Only a person can say this; it is never set automatically.</summary>
        public void ReportProblem(TouchpadCheck c, string detail) => Record(c, CheckState.Problem, detail);

        /// <summary>An attempt that was finished but not good enough to count. The check stays open and can be tried again.</summary>
        public void NotClean(TouchpadCheck c, string detail) => Record(c, CheckState.NotDone, detail);

        private void Record(TouchpadCheck c, CheckState s, string detail)
        {
            if (Support(c) == CheckSupport.NotSupported) return;
            if (s == CheckState.NotDone) _state.Remove(c); else _state[c] = s;
            Attempts.Add(new CheckAttempt { Check = c, At = _clock(), Result = s, Detail = detail ?? "" });
        }

        /// <summary>Starts one check again; earlier attempts stay in the history.</summary>
        public void Repeat(TouchpadCheck c) => _state.Remove(c);

        public List<TouchpadCheck> Open => RequiredChecks.Where(c => State(c) == CheckState.NotDone).ToList();
        public List<TouchpadCheck> Problems => AllChecks.Where(c => State(c) == CheckState.Problem).ToList();
        public bool ReadyToPass => Touchpad != null && Open.Count == 0 && Problems.Count == 0;

        public static string Name(TouchpadCheck c)
        {
            switch (c)
            {
                case TouchpadCheck.Movement: return "Pointer movement";
                case TouchpadCheck.Tracking: return "Follow the line";
                case TouchpadCheck.LeftClick: return "Left click";
                case TouchpadCheck.RightClick: return "Right click";
                case TouchpadCheck.DoubleClick: return "Double click";
                case TouchpadCheck.Scroll: return "Two-finger scroll";
                case TouchpadCheck.MultiTouch: return "Two fingers at once";
                case TouchpadCheck.Surface: return "Whole surface";
                default: return "Pinch and swipe";
            }
        }

        private static string Names(IEnumerable<TouchpadCheck> checks) => string.Join(", ", checks.Select(c => Name(c).ToLowerInvariant()));

        /// <summary>Null when the result may be recorded, otherwise the reason and what to do instead.</summary>
        public string Blocked(TestState result)
        {
            if (result == TestState.Skipped || result == TestState.CouldNotCheck) return null;
            if (Touchpad == null)
                return result == TestState.Fail && TechnicianSeesTouchpad ? null
                    : "Windows reports no touchpad on this device, so there is nothing to judge. Record COULD NOT CHECK or SKIP. " +
                      "If the laptop does have a touchpad, tick \"This laptop has a touchpad\" to record FAIL.";
            if (result == TestState.Pass)
            {
                if (Problems.Count > 0) return "You reported a problem with: " + Names(Problems) + ". Repeat that check, or record FAIL or WARNING.";
                if (Open.Count > 0) return "Not finished yet: " + Names(Open) + ". Finish them, press \"Does not work\" where one fails, or record COULD NOT CHECK.";
            }
            if (result == TestState.Warning && State(TouchpadCheck.Movement) == CheckState.NotDone && Problems.Count == 0)
                return "Nothing was checked yet. A warning needs at least one finished check; otherwise record COULD NOT CHECK.";
            return null;
        }

        /// <summary>The evidence stored with the result.</summary>
        public string Notes()
        {
            if (Touchpad == null) return "No touchpad reported by Windows" + (TechnicianSeesTouchpad ? "; the technician confirms that the laptop has one" : "");
            var parts = new List<string> { Touchpad.Describe() };
            void Add(string label, IEnumerable<TouchpadCheck> checks) { var l = checks.ToList(); if (l.Count > 0) parts.Add(label + ": " + Names(l)); }
            Add("OK", AllChecks.Where(c => State(c) == CheckState.Passed));
            Add("does not work", Problems);
            Add("not done", AllChecks.Where(c => Support(c) == CheckSupport.Required && State(c) == CheckState.NotDone));
            Add("not supported here", AllChecks.Where(c => Support(c) == CheckSupport.NotSupported));
            var track = Attempts.LastOrDefault(a => a.Check == TouchpadCheck.Tracking);
            if (track != null && track.Detail.Length > 0) parts.Add("line: " + track.Detail);
            if (Timing.Ready) parts.Add("reports: " + Timing.Describe());
            var repeated = Attempts.GroupBy(a => a.Check).Where(g => g.Count() > 1).Select(g => Name(g.Key).ToLowerInvariant() + " x" + g.Count()).ToList();
            if (repeated.Count > 0) parts.Add("repeated: " + string.Join(", ", repeated));
            return string.Join("; ", parts);
        }
    }
}
