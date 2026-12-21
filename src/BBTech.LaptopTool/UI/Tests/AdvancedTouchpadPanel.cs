using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using BBTech.Core.Testing;
using BBTech.Core.Touchpad;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.Touchpad;

namespace BBTech.LaptopTool.UI.Tests
{
    /// <summary>
    /// Advanced Mouse Testing (2.13: optional, opened from the touchpad test, never required). This class only draws and
    /// passes input on: which device sent an input and which checks this touchpad supports is decided by
    /// <see cref="TouchpadSession"/> (BBTech.Core, unit tested). It records no result of its own: what was done here is
    /// added as a note to the touchpad result the technician records, and a check that was not done is never a failure.
    /// </summary>
    public sealed class AdvancedTouchpadPanel : TestPanelBase
    {
        private const double Target = 72, Inset = 48;

        private readonly TouchpadSession _session = new TouchpadSession();
        private readonly TextBlock _device = T("Looking for the touchpad…", 14, true);
        private readonly TextBlock _deviceDetail = T("", 12, false, "TextMuted");
        private readonly CheckBox _hasPad = new CheckBox { Content = "This laptop has a touchpad (it is not working)", FontSize = 13, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        private readonly StackPanel _checks = new StackPanel();
        private readonly TextBlock _history = T("", 12, false, "TextMuted");
        private readonly TextBlock _title = T("", 15, true), _how = T("", 13, false, "TextSecondary"), _live = T("", 12, false, "TextMuted");
        private readonly TextBlock _hint = T("", 13, true, "WarnBrush");
        private readonly Canvas _stage = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        private readonly Button _again, _broken;
        private readonly DispatcherTimer _hintTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        private readonly DispatcherTimer _draw = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };

        private RawPointerSource _input;
        private TouchpadCheck? _current;
        private TouchFrame _frame;
        private double _aspect = 1.6;
        private bool _closed, _reading, _readAgain;

        // Progress of the check being done; started again by Start().
        private readonly HashSet<int> _corners = new HashSet<int>();
        private PathTracker _tracker;
        private DoubleClickDetector _double;
        private GestureRecognizer _gestures = new GestureRecognizer();
        private SurfaceMap _surface = new SurfaceMap();
        private readonly HashSet<TouchGesture> _seen = new HashSet<TouchGesture>();
        private bool _wheelUp, _wheelDown;
        private double? _twoSince;
        private Polyline _trail;

        public override string Instructions => "Optional. Use only the touchpad. Do the checks you need on the left; the next one starts by itself. Input from a mouse is not counted. Go back whenever you like: nothing here is required.";
        public override bool AllowComment => false;

        /// <summary>True when at least one check was finished or reported here (otherwise there is nothing to note).</summary>
        public bool AnythingDone => _session.Attempts.Count > 0;
        public override bool PreferMaximized => true;
        public override string Notes => _session.Notes();
        public override string BlockedReason(TestState state) => _session.Blocked(state);

        public AdvancedTouchpadPanel()
        {
            _again = B("Start this check again", (s, e) => { if (_current.HasValue) { _session.Repeat(_current.Value); Start(_current.Value); } });
            _broken = B("Does not work", (s, e) => ReportProblem());
            _broken.Foreground = Res("FailBrush");
            _broken.ToolTip = "Records that this function failed. You can still repeat the check.";

            var left = new DockPanel { Margin = new Thickness(0, 0, 24, 0) };
            var about = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            about.Children.Add(_device);
            about.Children.Add(_deviceDetail);
            about.Children.Add(_hasPad);
            var recheck = B("Look for the touchpad again", async (s, e) => await ReadDevicesAsync());
            recheck.Margin = new Thickness(0, 8, 0, 0);
            recheck.HorizontalAlignment = HorizontalAlignment.Left;
            about.Children.Add(recheck);
            DockPanel.SetDock(about, Dock.Top);
            left.Children.Add(about);
            _history.Margin = new Thickness(0, 12, 0, 0);
            left.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new StackPanel { Children = { _checks, _history } } });

            var right = new DockPanel();
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
            _how.Margin = new Thickness(0, 2, 0, 0);
            _hint.MinHeight = 18; _hint.Margin = new Thickness(0, 4, 0, 0);
            AutomationProperties.SetLiveSetting(_hint, AutomationLiveSetting.Polite);
            head.Children.Add(_title); head.Children.Add(_how); head.Children.Add(_hint);
            DockPanel.SetDock(head, Dock.Top);
            var foot = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            foot.Children.Add(_live);
            var buttons = Row(_again, _broken); buttons.Margin = new Thickness(0, 8, 0, -8);
            foot.Children.Add(buttons);
            DockPanel.SetDock(foot, Dock.Bottom);
            right.Children.Add(head); right.Children.Add(foot);
            right.Children.Add(new Border { BorderBrush = Res("LineStrong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Background = Res("NeutralSoft"), Child = _stage });

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(right, 1);
            grid.Children.Add(left); grid.Children.Add(right);
            Content = new Border { Style = (Style)Application.Current.FindResource("Card"), Padding = new Thickness(16), Child = grid };

            _hasPad.Checked += (s, e) => { _session.TechnicianSeesTouchpad = true; Suggest(); };
            _hasPad.Unchecked += (s, e) => { _session.TechnicianSeesTouchpad = false; Suggest(); };
            _stage.MouseMove += (s, e) => Moved(e.GetPosition(_stage));
            _stage.MouseDown += (s, e) => Clicked(e.ChangedButton, e.GetPosition(_stage));
            _stage.SizeChanged += (s, e) => { if (_current.HasValue && _session.State(_current.Value) == CheckState.NotDone) Start(_current.Value); else Redraw(); };
            _hintTimer.Tick += (s, e) => { _hintTimer.Stop(); _hint.Text = ""; };
            _draw.Tick += (s, e) => { _draw.Stop(); if (ShowsPad) Redraw(); ShowLive(); };
            ShowChecks();
        }

        public override async void Attach(TestHostWindow host)
        {
            base.Attach(host);
            host.PreviewKeyDown += HostKey;
            try
            {
                _input = new RawPointerSource(HwndSource.FromHwnd(new WindowInteropHelper(host).Handle));
                _input.Mouse += OnMouse;
                _input.Touch += OnTouch;
                _input.DevicesChanged += OnDevicesChanged;
            }
            catch (Exception ex)
            {
                // Without it nobody can say which device was used, so nothing may be counted.
                AppLog.Error("Raw input is not available for the touchpad test", ex);
                _device.Text = "The touchpad cannot be checked here";
                _deviceDetail.Text = "Windows did not allow reading which device is used. Record COULD NOT CHECK.";
                host.SetSuggestion("Windows does not let the app see which device is used, so these checks cannot run here. Go back: the touchpad test itself is not affected.", SuggestionKind.Info);
                return;
            }
            await ReadDevicesAsync();
        }

        public override void Detach()
        {
            _closed = true;
            _hintTimer.Stop(); _draw.Stop();
            ReleasePointer();
            if (Host != null) Host.PreviewKeyDown -= HostKey;
            _input?.Dispose();
            _input = null;
        }

        private async void OnDevicesChanged() => await ReadDevicesAsync();

        private async Task ReadDevicesAsync()
        {
            if (_closed || _input == null) return;
            if (_reading) { _readAgain = true; return; }   // a device changed while reading: its handle is new
            _reading = true;
            try
            {
                await Task.Delay(300);   // Windows announces each half of a device separately
                bool? laptop = DetectionSession.Current?.System?.IsPortable;
                var devices = await Task.Run(() => PointerDeviceReader.Read(laptop));
                if (_closed) return;
                _session.SetDevices(devices);
                ShowDevice();
                if (!_current.HasValue || _session.Support(_current.Value) == CheckSupport.NotSupported) Next(); else ShowChecks();
            }
            catch (Exception ex)
            {
                AppLog.Error("Pointing devices could not be read", ex);
                _device.Text = "The pointing devices could not be read";
                _deviceDetail.Text = "Press \"Look for the touchpad again\", or record COULD NOT CHECK.";
            }
            finally { _reading = false; }
            if (_readAgain) { _readAgain = false; await ReadDevicesAsync(); }
        }

        private void ShowDevice()
        {
            var pad = _session.Touchpad;
            _hasPad.Visibility = pad == null ? Visibility.Visible : Visibility.Collapsed;
            _device.Text = pad == null ? "No touchpad reported by Windows" : pad.Describe();
            if (pad == null)
                _deviceDetail.Text = "Normal for a desktop PC. On a laptop, the touchpad may be switched off in the BIOS, by a function key or in Windows settings, or its driver may be missing.";
            else
                _deviceDetail.Text = string.Join("\n", new[]
                {
                    string.IsNullOrEmpty(pad.Device.Name) ? "" : pad.Device.Name,
                    pad.Evidence.Length == 0 ? "" : char.ToUpperInvariant(pad.Evidence[0]) + pad.Evidence.Substring(1) + ".",
                    pad.Device.ProblemCode != 0 ? "Windows reports driver problem " + pad.Device.ProblemCode + " for it. Repair the driver before judging the touchpad." : "",
                    _session.IsPrecision ? "" : "Windows sees only movement and clicks from this touchpad. The other checks are not possible with this driver; that is not a fault.",
                    _session.HasExternalMouse ? "A mouse is also connected. It is not counted." : "",
                }.Where(x => x.Length > 0));
            Suggest();
        }

        // ------------------------------------------------------------------ list of checks

        private void ShowChecks()
        {
            _checks.Children.Clear();
            foreach (var c in TouchpadSession.AllChecks)
            {
                var support = _session.Support(c);
                var state = _session.State(c);
                bool possible = support != CheckSupport.NotSupported;
                string mark = state == CheckState.Passed ? "✓" : state == CheckState.Problem ? "✕" : possible ? "○" : "-";
                string word = state == CheckState.Passed ? "Works" : state == CheckState.Problem ? "Does not work" : !possible ? "Not supported" : support == CheckSupport.Optional ? "Optional" : "To do";
                string brush = state == CheckState.Passed ? "PassBrush" : state == CheckState.Problem ? "FailBrush" : "TextMuted";

                var row = new DockPanel();
                var m = T(mark, 14, true, brush); m.Width = 22;
                var w = T(word, 12, false, brush); w.VerticalAlignment = VerticalAlignment.Center; w.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(m, Dock.Left); DockPanel.SetDock(w, Dock.Right);
                row.Children.Add(m); row.Children.Add(w);
                row.Children.Add(T(TouchpadSession.Name(c), 13, c == _current, possible ? "TextPrimary" : "TextMuted"));
                var b = new Button
                {
                    Content = row, Style = (Style)Application.Current.FindResource("BaseButton"), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    BorderThickness = new Thickness(0), Background = c == _current ? Res("BrandSoft") : Brushes.Transparent, IsEnabled = possible, Margin = new Thickness(0, 0, 0, 2),
                };
                string why = _session.SupportReason(c);
                if (why.Length > 0) b.ToolTip = why;
                ToolTipService.SetShowOnDisabled(b, true);
                AutomationProperties.SetName(b, TouchpadSession.Name(c) + ", " + word.ToLowerInvariant());
                var check = c;
                b.Click += (s, e) => { if (_session.State(check) != CheckState.NotDone) _session.Repeat(check); Start(check); };
                _checks.Children.Add(b);
            }
            var last = _session.Attempts.Skip(Math.Max(0, _session.Attempts.Count - 12)).Reverse().ToList();
            _history.Text = last.Count == 0 ? "" : "Attempts\n" + string.Join("\n", last.Select(a => a.At.ToString("HH:mm:ss") + "  " + TouchpadSession.Name(a.Check) + ": " +
                (a.Result == CheckState.Passed ? "works" : a.Result == CheckState.Problem ? "does not work" : "try again") + (a.Detail.Length > 0 ? " (" + a.Detail + ")" : "")));
        }

        private void Suggest()
        {
            if (Host == null) return;
            if (_session.Touchpad == null)
                Host.SetSuggestion(_session.TechnicianSeesTouchpad ? "The laptop has a touchpad that Windows does not see. Check BIOS, function key and driver. Go back to record the result in the touchpad test."
                    : "No touchpad was found for these checks. Go back: the result is recorded in the touchpad test.", SuggestionKind.Info);
            else if (_session.Problems.Count > 0) Host.SetSuggestion("You reported: " + string.Join(", ", _session.Problems.Select(TouchpadSession.Name)) + " does not work. Repeat it here, or go back and record FAIL or WARNING in the touchpad test.", SuggestionKind.Bad);
            else if (_session.ReadyToPass) Host.SetSuggestion("All checks this touchpad supports are done. Go back to record the result in the touchpad test.", SuggestionKind.Good);
            else Host.SetSuggestion(_session.Open.Count + " check(s) not done. They are optional: go back whenever you like.", SuggestionKind.Info);
        }

        // ------------------------------------------------------------------ one check

        private void Next()
        {
            ReleasePointer();
            var open = _session.Open;
            if (open.Count > 0) { Start(open[0]); return; }
            _current = null;
            _title.Text = _session.Touchpad == null ? "Nothing to test" : "Required checks finished";
            _how.Text = _session.Touchpad == null ? "Connect or switch on the touchpad, then look for it again."
                : "Click any check on the left to repeat it or to try an optional one. Then choose the result below.";
            _again.Visibility = _broken.Visibility = Visibility.Collapsed;
            ShowChecks(); Suggest(); Redraw(); ShowLive();
        }

        private void Start(TouchpadCheck c)
        {
            if (_session.Support(c) == CheckSupport.NotSupported) { Next(); return; }
            ReleasePointer();
            _current = c;
            _corners.Clear(); _seen.Clear();
            _wheelUp = _wheelDown = false; _twoSince = null; _trail = null; _tracker = null;
            _double = new DoubleClickDetector(RawInputNative.GetDoubleClickTime());
            _gestures = new GestureRecognizer(_aspect);
            _surface = new SurfaceMap();
            _again.Visibility = _broken.Visibility = Visibility.Visible;
            _title.Text = TouchpadSession.Name(c);
            _how.Text = How(c);
            if (c == TouchpadCheck.Tracking && _stage.ActualWidth > 4 * Inset && _stage.ActualHeight > 4 * Inset)
            {
                double w = _stage.ActualWidth, h = _stage.ActualHeight;
                _tracker = new PathTracker(new[] { new PathPoint(Inset, Inset), new PathPoint(w - Inset, Inset), new PathPoint(Inset, h - Inset), new PathPoint(w - Inset, h - Inset) });
            }
            // Wiping the surface moves the pointer everywhere and may click: hold it so that no button is pressed by accident.
            if (c == TouchpadCheck.Surface) Mouse.Capture(_stage);
            ShowChecks(); Suggest(); Redraw(); ShowLive();
        }

        private static string How(TouchpadCheck c)
        {
            switch (c)
            {
                case TouchpadCheck.Movement: return "Move the pointer into all four corner marks.";
                case TouchpadCheck.Tracking: return "Move to the start (1), then follow the line through 2 and 3 to 4. Take your time and stay inside the lane.";
                case TouchpadCheck.LeftClick: return "Point at the box and left-click: press the pad, or tap once.";
                case TouchpadCheck.RightClick: return "Point at the box and right-click: press the right corner, or tap with two fingers.";
                case TouchpadCheck.DoubleClick: return "Point at the box and double-click.";
                case TouchpadCheck.Scroll: return "Point at the area and slide two fingers up, then down.";
                case TouchpadCheck.MultiTouch: return "Put two fingers on the pad and hold them still for a moment. The picture shows every finger.";
                case TouchpadCheck.Surface: return "Wipe one finger over the whole pad until every inner field is filled. The outer ring is shown but not required. The pointer is held meanwhile; press Esc to release it.";
                default: return "Pinch with two fingers, or swipe with three. One recognised movement is enough.";
            }
        }

        private void Done(string detail)
        {
            var c = _current;
            if (c == null || _session.State(c.Value) != CheckState.NotDone) return;
            _session.Complete(c.Value, detail);
            Hint("");
            ShowChecks(); Suggest(); Redraw();
            // A short pause shows the finished picture before the next check replaces it.
            var pause = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            pause.Tick += (s, e) => { pause.Stop(); if (!_closed && _current == c && _session.State(c.Value) == CheckState.Passed) Next(); };
            pause.Start();
        }

        private void ReportProblem()
        {
            if (!_current.HasValue) return;
            _session.ReportProblem(_current.Value, "reported by the technician");
            Next();
        }

        private void HostKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || !ReferenceEquals(Mouse.Captured, _stage)) return;
            ReleasePointer();
            Hint("The pointer is free again. Wiping still counts.");
            e.Handled = true;
        }

        private void ReleasePointer() { if (ReferenceEquals(Mouse.Captured, _stage)) Mouse.Capture(null); }

        private void Hint(string text) { _hint.Text = text; _hintTimer.Stop(); if (text.Length > 0) _hintTimer.Start(); }

        private bool Working(TouchpadCheck c) => _current == c && _session.State(c) == CheckState.NotDone;

        // ------------------------------------------------------------------ input

        private void OnMouse(RawPointerInput i)
        {
            var source = _session.OnMouse(i);
            bool fromPad = source == InputSource.Touchpad || source == InputSource.TouchpadDriver;
            if (source == InputSource.OtherDevice && (i.LeftDown || i.RightDown)) ReleasePointer();   // the mouse is always free to use the buttons
            if (fromPad && i.Moved && !_draw.IsEnabled) _draw.Start();
            if (!fromPad && _current.HasValue && _stage.IsMouseOver && (i.Moved || i.Wheel != 0 || i.LeftDown || i.RightDown))
                Hint(source == InputSource.OtherDevice ? "This came from another device (mouse). Use the touchpad." : "Windows did not say which device was used, so it is not counted.");
            if (!fromPad || i.Wheel == 0 || !Working(TouchpadCheck.Scroll)) return;
            if (i.Wheel > 0) _wheelUp = true; else _wheelDown = true;
            CheckScroll();
        }

        private void OnTouch(TouchFrame f, double widthToHeight)
        {
            _session.OnFrame(f);
            _frame = f;
            if (widthToHeight > 0.2 && widthToHeight < 10 && Math.Abs(widthToHeight - _aspect) > 0.01) { _aspect = widthToHeight; _gestures = new GestureRecognizer(_aspect); }
            if (!_draw.IsEnabled) _draw.Start();

            if (Working(TouchpadCheck.MultiTouch))
            {
                if (f.Fingers.Count < 2) _twoSince = null;
                else if (_twoSince == null) _twoSince = f.TimeMs;
                else if (f.TimeMs - _twoSince.Value >= 300) Done(f.Fingers.Count + " fingers seen together");
            }
            else if (Working(TouchpadCheck.Surface))
            {
                if (_surface.Add(f) && _surface.IsComplete) { ReleasePointer(); Done(_surface.Describe()); }
            }
            else if (Working(TouchpadCheck.Scroll) || Working(TouchpadCheck.Gestures))
            {
                var g = _gestures.Add(f);
                if (g == TouchGesture.None) return;
                _seen.Add(g);
                if (_current == TouchpadCheck.Scroll) CheckScroll();
                else if (g == TouchGesture.Pinch || g == TouchGesture.Spread) Done("pinch recognised");
                else if (g == TouchGesture.ThreeFingerSwipe || g == TouchGesture.FourFingerSwipe) Done((g == TouchGesture.ThreeFingerSwipe ? "three" : "four") + "-finger swipe recognised");
            }
        }

        private void CheckScroll()
        {
            if (_wheelUp && _wheelDown) Done("Windows scrolled in both directions");
            else if (_seen.Contains(TouchGesture.ScrollUp) && _seen.Contains(TouchGesture.ScrollDown))
                Done("both directions recognised from the fingers; Windows scrolled " + (_wheelUp || _wheelDown ? "in one direction" : "not at all (it may be switched off in Windows)"));
            else Redraw();
        }

        private void Moved(Point p)
        {
            if (_input == null || !_session.MoveIsFromTouchpad(_input.Now)) return;
            if (Working(TouchpadCheck.Movement))
            {
                var marks = Corners();
                for (int i = 0; i < marks.Length; i++)
                    if (Math.Abs(p.X - marks[i].X) <= Inset / 2 && Math.Abs(p.Y - marks[i].Y) <= Inset / 2 && _corners.Add(i)) Redraw();
                if (_corners.Count == marks.Length) Done("all four corners reached");
            }
            else if (Working(TouchpadCheck.Tracking) && _tracker != null)
            {
                int reached = _tracker.Reached;
                _tracker.Add(p.X, p.Y, _input.Now);
                if (_tracker.Started && _trail != null) _trail.Points.Add(p);
                if (_tracker.Reached != reached) Redraw();
                if (!_tracker.Complete) return;
                if (_tracker.Clean) { Done(_tracker.Describe()); return; }
                _session.NotClean(TouchpadCheck.Tracking, _tracker.Describe());
                Start(TouchpadCheck.Tracking);
                Hint("Not close enough to the line. Try again slowly; if the pointer jumps by itself, press \"Does not work\".");
            }
        }

        private void Clicked(MouseButton button, Point p)
        {
            // The raw message of the same click may still be waiting: look at the source after the waiting input is read.
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_closed || _input == null || !_current.HasValue) return;
                double now = _input.Now;
                bool left = button == MouseButton.Left && _session.LeftIsFromTouchpad(now), right = button == MouseButton.Right && _session.RightIsFromTouchpad(now);
                if (!left && !right) return;
                var box = TargetBox();
                if ((Working(TouchpadCheck.LeftClick) || Working(TouchpadCheck.RightClick) || Working(TouchpadCheck.DoubleClick)) && !box.Contains(p)) { Hint("Point at the box first."); return; }
                if (Working(TouchpadCheck.LeftClick)) { if (left) Done("left click received"); else Hint("That was a right click. Use a left click here."); }
                else if (Working(TouchpadCheck.RightClick)) { if (right) Done("right click received"); else Hint("That was a left click. Press the right corner, or tap with two fingers."); }
                else if (Working(TouchpadCheck.DoubleClick) && left) { if (_double.Add(p.X, p.Y, now)) Done("double click received"); }
            }));
        }

        // ------------------------------------------------------------------ drawing

        private bool ShowsPad => _session.IsPrecision && (_current == null || _current == TouchpadCheck.MultiTouch || _current == TouchpadCheck.Surface || _current == TouchpadCheck.Gestures || _current == TouchpadCheck.Scroll);
        private Point[] Corners()
        {
            double w = _stage.ActualWidth, h = _stage.ActualHeight;
            return new[] { new Point(Inset, Inset), new Point(w - Inset, Inset), new Point(Inset, h - Inset), new Point(w - Inset, h - Inset) };
        }
        private Rect TargetBox() => new Rect(_stage.ActualWidth / 2 - Target * 1.5, _stage.ActualHeight / 2 - Target / 2, Target * 3, Target);

        private void Put(UIElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); e.IsHitTestVisible = false; _stage.Children.Add(e); }

        private void Label(string text, Rect area, string brush)
        {
            var t = T(text, 13, true, brush);
            t.TextAlignment = TextAlignment.Center;
            t.Width = area.Width;
            t.Measure(new Size(area.Width, double.PositiveInfinity));
            Put(t, area.X, area.Y + (area.Height - t.DesiredSize.Height) / 2);
        }

        private void Redraw()
        {
            _stage.Children.Clear();
            double w = _stage.ActualWidth, h = _stage.ActualHeight;
            if (w < 80 || h < 80) return;
            if (ShowsPad) DrawPad(w, h);
            if (!_current.HasValue) return;
            bool done = _session.State(_current.Value) == CheckState.Passed;
            switch (_current.Value)
            {
                case TouchpadCheck.Movement:
                    var marks = Corners();
                    for (int i = 0; i < marks.Length; i++) Mark(new PathPoint(marks[i].X, marks[i].Y), _corners.Contains(i) ? "✓" : (i + 1).ToString(), _corners.Contains(i));
                    break;
                case TouchpadCheck.Tracking:
                    if (_tracker == null) { Label("Make the window larger for this check.", new Rect(0, 0, w, h), "TextMuted"); break; }
                    var points = new PointCollection(_tracker.Path.Select(p => new Point(p.X, p.Y)));
                    Put(new Polyline { Points = points, Stroke = Res("CardBackground"), StrokeThickness = PathTracker.LaneHalfWidth * 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round }, 0, 0);
                    Put(new Polyline { Points = points, Stroke = Res("LineStrong"), StrokeThickness = 2 }, 0, 0);
                    _trail = new Polyline { Points = _trail?.Points ?? new PointCollection(), Stroke = Res("AccentText"), StrokeThickness = 2 };
                    Put(_trail, 0, 0);
                    for (int i = 0; i < _tracker.Path.Count; i++) Mark(_tracker.Path[i], i < _tracker.Reached ? "✓" : (i + 1).ToString(), i < _tracker.Reached);
                    break;
                case TouchpadCheck.LeftClick: case TouchpadCheck.RightClick: case TouchpadCheck.DoubleClick:
                    var box = TargetBox();
                    Put(new Border { Width = box.Width, Height = box.Height, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(2), BorderBrush = Res(done ? "PassBrush" : "AccentText"), Background = Res("CardBackground") }, box.X, box.Y);
                    Label(done ? "✓ Received" : _current == TouchpadCheck.LeftClick ? "Left-click here" : _current == TouchpadCheck.RightClick ? "Right-click here" : "Double-click here", box, done ? "PassBrush" : "TextPrimary");
                    break;
                case TouchpadCheck.Scroll:
                    bool up = _wheelUp || _seen.Contains(TouchGesture.ScrollUp), down = _wheelDown || _seen.Contains(TouchGesture.ScrollDown);
                    Label((up ? "✓" : "○") + " Up     " + (down ? "✓" : "○") + " Down", new Rect(0, 8, w, 24), done ? "PassBrush" : "TextPrimary");
                    break;
            }
        }

        private void Mark(PathPoint at, string text, bool done)
        {
            const double size = 32;
            Put(new Ellipse { Width = size, Height = size, Stroke = Res(done ? "PassBrush" : "AccentText"), StrokeThickness = 2, Fill = Res("CardBackground") }, at.X - size / 2, at.Y - size / 2);
            Label(text, new Rect(at.X - size / 2, at.Y - size / 2, size, size), done ? "PassBrush" : "TextPrimary");
        }

        /// <summary>The pad in its real proportions with the fingers where the device reports them.</summary>
        private void DrawPad(double w, double h)
        {
            double top = 40, pw = Math.Min(w - 48, (h - top - 16) * _aspect), ph = pw / _aspect, x0 = (w - pw) / 2, y0 = top + (h - top - 16 - ph) / 2;
            if (pw < 40) return;
            Put(new Rectangle { Width = pw, Height = ph, RadiusX = 4, RadiusY = 4, Stroke = Res("LineStrong"), StrokeThickness = 1, Fill = Res("CardBackground") }, x0, y0);
            if (_current == TouchpadCheck.Surface)
            {
                double cw = pw / SurfaceMap.Columns, ch = ph / SurfaceMap.Rows;
                for (int x = 0; x < SurfaceMap.Columns; x++)
                    for (int y = 0; y < SurfaceMap.Rows; y++)
                        if (_surface[x, y]) Put(new Rectangle { Width = cw - 2, Height = ch - 2, Fill = Res("PassSoft"), Stroke = Res("PassBrush"), StrokeThickness = 1 }, x0 + x * cw + 1, y0 + y * ch + 1);
                        else if (!SurfaceMap.IsEdge(x, y)) Put(new Rectangle { Width = cw - 2, Height = ch - 2, Stroke = Res("CardBorder"), StrokeThickness = 1 }, x0 + x * cw + 1, y0 + y * ch + 1);
                Label(_surface.Describe(), new Rect(0, 8, w, 24), "TextPrimary");
            }
            if (_frame == null) return;
            int n = 0;
            foreach (var f in _frame.Fingers)
            {
                const double size = 28;
                double fx = x0 + f.X * pw, fy = y0 + f.Y * ph;
                Put(new Ellipse { Width = size, Height = size, Fill = Res("Brand") }, fx - size / 2, fy - size / 2);
                var t = new TextBlock { Text = (++n).ToString(), FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, Width = size, TextAlignment = TextAlignment.Center };
                Put(t, fx - size / 2, fy - 9);
            }
        }

        private void ShowLive()
        {
            if (_session.Touchpad == null) { _live.Text = ""; return; }
            var parts = new List<string>();
            if (_session.IsPrecision) parts.Add("Fingers now: " + (_frame?.Fingers.Count ?? 0) + ", most at once: " + _session.MostFingers);
            if (_session.Timing.Ready) parts.Add("Touchpad reports: " + _session.Timing.Describe());
            _live.Text = string.Join("   ·   ", parts);
        }
    }
}
