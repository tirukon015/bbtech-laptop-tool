using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace BBTech.LaptopTool.UI.Tests
{
    public sealed class DisplayTestPanel : TestPanelBase
    {
        private readonly TextBlock _status;
        private int _patternsViewed;
        private int _patternCount = DisplayPatternWindow.DefectPatterns().Length;

        public override string Instructions =>
            "Start the full-screen test and look for dead or stuck pixels, lines, discolouration, uneven backlight and flicker. " +
            "Click or press Space / → for the next pattern, ← for the previous one, Esc to stop.";

        public DisplayTestPanel()
        {
            var screen = SystemParameters.PrimaryScreenWidth + " × " + SystemParameters.PrimaryScreenHeight;
            _status = T("Not started yet.", 14, false, "TextMuted");
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new StackPanel
                {
                    Children =
                    {
                        Card("Full-screen pattern test",
                            T("Patterns: white, black, grey and grid. Colours are checked in the Screen Colour test.", 14),
                            new Border { Height = 12 },
                            Row(B("Start display test", (s, e) => StartPatterns(), "PrimaryButton")),
                            _status),
                        Card("Screen", KeyValue(new[] { KV("Resolution (scaled)", screen), KV("Monitors", Forms.MonitorCount().ToString()) })),
                        Card("Confirm what you saw",
                            Check("No dead or stuck pixels"),
                            Check("No lines, bands or cracks"),
                            Check("Backlight even, no flicker or bleeding")),
                    }
                }
            };
        }

        private void StartPatterns()
        {
            var w = new DisplayPatternWindow(DisplayPatternWindow.DefectPatterns()) { Owner = Window.GetWindow(this) };
            w.ShowDialog();
            _patternsViewed = Math.Max(_patternsViewed, w.ViewedCount);
            _patternCount = w.PatternCount;
            _status.Text = "Viewed " + _patternsViewed + " of " + _patternCount + " patterns.";
            Host?.SetSuggestion(_patternsViewed >= _patternCount ? "All patterns shown. Confirm the checklist, then choose PASS or FAIL."
                                                                 : "Stopped early: " + _patternsViewed + " of " + _patternCount + " patterns shown. Start again to see the rest.", SuggestionKind.Info);
        }

        public override string ConfirmReason(Core.Testing.TestState state) => state != Core.Testing.TestState.Pass || _patternsViewed >= _patternCount ? null
            : "Only " + _patternsViewed + " of " + _patternCount + " patterns were shown, so some defects may not have been visible. Press Start display test to see all of them.";

        public override string Notes => Join("Patterns viewed " + _patternsViewed + "/" + _patternCount, ChecklistNotes());

        internal static class Forms
        {
            public static int MonitorCount()
            {
                try { return GetSystemMetrics(80); } catch { return 1; } // SM_CMONITORS
            }
            [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
        }
    }

    /// <summary>Screen Colour: full-screen solid colours, colour bars and a gradient to check colour reproduction and banding.</summary>
    public sealed class ScreenColourTestPanel : TestPanelBase
    {
        private readonly TextBlock _status;
        private int _viewed;
        private int _count = DisplayPatternWindow.ColourPatterns().Length;

        public override string Instructions =>
            "Start the full-screen colour test. Each colour must look pure and even across the whole screen, with no tint, " +
            "patches or banding in the gradient. Click or press Space / → for the next colour, ← for the previous one, Esc to stop.";

        public ScreenColourTestPanel()
        {
            _status = T("Not started yet.", 14, false, "TextMuted");
            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new StackPanel
                {
                    Children =
                    {
                        Card("Full-screen colour test",
                            T("Colours: red, green, blue, cyan, magenta, yellow, colour bars and a black-to-white gradient.", 14),
                            new Border { Height = 12 },
                            Row(B("Start colour test", (s, e) => Start(), "PrimaryButton")),
                            _status),
                        Card("Confirm what you saw",
                            Check("Red, green and blue look pure, with no tint"),
                            Check("Each colour is even across the screen (no patches or yellowing)"),
                            Check("The gradient is smooth, without visible bands"),
                            Check("No colour shift at the edges or corners")),
                    }
                }
            };
        }

        private void Start()
        {
            var w = new DisplayPatternWindow(DisplayPatternWindow.ColourPatterns()) { Owner = Window.GetWindow(this) };
            w.ShowDialog();
            _viewed = Math.Max(_viewed, w.ViewedCount);
            _count = w.PatternCount;
            _status.Text = "Viewed " + _viewed + " of " + _count + " colours.";
            Host?.SetSuggestion(_viewed >= _count ? "All colours shown. Confirm the checklist, then choose PASS or FAIL."
                                                  : "Stopped early: " + _viewed + " of " + _count + " colours shown. Start again to see the rest.", SuggestionKind.Info);
        }

        public override string ConfirmReason(Core.Testing.TestState state) => state != Core.Testing.TestState.Pass || _viewed >= _count ? null
            : "Only " + _viewed + " of " + _count + " colours were shown. Press Start colour test to see all of them.";

        public override string Notes => Join("Colours viewed " + _viewed + "/" + _count, ChecklistNotes());
    }

    /// <summary>Borderless full-screen window that cycles through test patterns.</summary>
    public sealed class DisplayPatternWindow : Window
    {
        private readonly Tuple<string, Brush>[] _patterns;
        private readonly Border _surface = new Border();
        private readonly TextBlock _hint = new TextBlock();
        private int _index;

        public int ViewedCount { get; private set; }
        public int PatternCount => _patterns.Length;

        /// <summary>Patterns for physical defects: dead or stuck pixels, lines, backlight.</summary>
        public static Tuple<string, Brush>[] DefectPatterns() => new[]
        {
            Tuple.Create("White", (Brush)Brushes.White),
            Tuple.Create("Black", (Brush)Brushes.Black),
            Tuple.Create("Grey 50%", (Brush)new SolidColorBrush(Color.FromRgb(128, 128, 128))),
            Tuple.Create("Grid", GridBrush()),
        };

        /// <summary>Patterns for colour reproduction and banding.</summary>
        public static Tuple<string, Brush>[] ColourPatterns() => new[]
        {
            Tuple.Create("Red", (Brush)Brushes.Red),
            Tuple.Create("Green", (Brush)new SolidColorBrush(Color.FromRgb(0, 255, 0))),
            Tuple.Create("Blue", (Brush)Brushes.Blue),
            Tuple.Create("Cyan", (Brush)Brushes.Cyan),
            Tuple.Create("Magenta", (Brush)Brushes.Magenta),
            Tuple.Create("Yellow", (Brush)Brushes.Yellow),
            Tuple.Create("Colour bars", ColourBars()),
            Tuple.Create("Gradient", (Brush)new LinearGradientBrush(Colors.Black, Colors.White, 0)),
        };

        public DisplayPatternWindow(Tuple<string, Brush>[] patterns)
        {
            if (patterns == null || patterns.Length == 0) throw new ArgumentException("At least one pattern is needed.", nameof(patterns));
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            Topmost = true;
            ShowInTaskbar = false;
            Background = Brushes.Black;
            Cursor = Cursors.None;

            _patterns = patterns;

            _hint.Foreground = Brushes.White;
            _hint.Background = new SolidColorBrush(Color.FromArgb(170, 0, 0, 0));
            _hint.Padding = new Thickness(16, 10, 16, 10);
            _hint.FontSize = 18;
            _hint.HorizontalAlignment = HorizontalAlignment.Center;
            _hint.VerticalAlignment = VerticalAlignment.Bottom;
            _hint.Margin = new Thickness(0, 0, 0, 40);
            _hint.IsHitTestVisible = false;

            var grid = new Grid();
            grid.Children.Add(_surface);
            grid.Children.Add(_hint);
            Content = grid;

            Show(0);
            KeyDown += OnKey;
            MouseLeftButtonUp += (s, e) => Next();
            MouseRightButtonUp += (s, e) => Show(Math.Max(0, _index - 1));
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: Close(); break;
                case Key.Left: case Key.Back: Show(Math.Max(0, _index - 1)); break;
                default: Next(); break;
            }
            e.Handled = true;
        }

        private void Next()
        {
            if (_index + 1 >= _patterns.Length) { Close(); return; }
            Show(_index + 1);
        }

        private void Show(int i)
        {
            _index = i;
            ViewedCount = Math.Max(ViewedCount, i + 1);
            _surface.Background = _patterns[i].Item2;
            _hint.Text = (i + 1) + "/" + _patterns.Length + "  " + _patterns[i].Item1 + "   ·   click / Space = next   ·   ← = back   ·   Esc = stop";
            _hint.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromSeconds(1)) { BeginTime = TimeSpan.FromSeconds(2) });
        }

        private static Brush ColourBars()
        {
            var colors = new[] { Colors.White, Colors.Yellow, Colors.Cyan, Color.FromRgb(0, 255, 0), Colors.Magenta, Colors.Red, Colors.Blue, Colors.Black };
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i < colors.Length; i++)
            {
                g.GradientStops.Add(new GradientStop(colors[i], i / (double)colors.Length));
                g.GradientStops.Add(new GradientStop(colors[i], (i + 1) / (double)colors.Length));
            }
            return g;
        }

        private static Brush GridBrush()
        {
            var geo = new GeometryGroup();
            geo.Children.Add(new RectangleGeometry(new Rect(0, 0, 40, 1)));
            geo.Children.Add(new RectangleGeometry(new Rect(0, 0, 1, 40)));
            return new DrawingBrush(new GeometryDrawing(Brushes.White, null, geo))
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 40, 40),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, 40, 40),
                ViewboxUnits = BrushMappingMode.Absolute,
            };
        }
    }
}
