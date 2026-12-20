using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Tests
{
    /// <summary>
    /// Keyboard test. The keyboard drawn is the one of this laptop's model family when the catalogue has it
    /// (<see cref="KeyboardLayoutCatalog"/>); otherwise a generic layout that is clearly marked as not verified and
    /// expects only the keys every laptop has. Only the keys of the chosen layout count.
    ///
    /// Raw key messages are read from the window procedure so left/right Shift/Ctrl/Alt, Enter vs keypad Enter,
    /// Windows and Print Screen keys are told apart, and keys cannot trigger window shortcuts while testing.
    /// Which keys exist (the layout) and whether they work (the presses) are two separate things.
    /// </summary>
    public sealed class KeyboardTestPanel : TestPanelBase
    {
        private const double Unit = 54;
        private readonly Dictionary<string, Border> _keys = new Dictionary<string, Border>();
        private readonly HashSet<string> _down = new HashSet<string>();
        private readonly HashSet<string> _everPressed = new HashSet<string>();
        private readonly TextBlock _counter = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _lastKey = new TextBlock { FontSize = 13 };
        private readonly TextBlock _layoutNote = new TextBlock { FontSize = 13, TextWrapping = TextWrapping.Wrap };
        private readonly Border _layoutBox = new Border { CornerRadius = new CornerRadius(4), Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 0, 10) };
        private readonly StackPanel _board = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        private readonly StackPanel _extraRow = new StackPanel { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
        private readonly ComboBox _layoutPick = new ComboBox { MinWidth = 300, FontSize = 13, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly CheckBox _numpadCheck = new CheckBox { Content = "This laptop has a numeric keypad", Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        private readonly KeyboardLayoutChoice _detected;
        private KeyboardLayout _layout;
        private KeyboardRun _run;
        private bool _chosenByTester;

        public override string Instructions =>
            "Press every key once. Tested keys turn green; a key held down is blue. Click a key that does not work to mark it red; right-click a drawn key that is not on this keyboard. " +
            "Fn and brightness keys are handled by the laptop itself and cannot be tested.";
        public override bool PreferMaximized => true;
        public override bool CapturesKeys => true;

        public KeyboardTestPanel()
        {
            // The laptop was identified when the work screen opened (manufacturer, model, model number, family, SKU from the firmware).
            var d = DetectionSession.Current;
            _detected = KeyboardLayoutCatalog.Select(d?.Brand, d?.Model, d?.ModelNumber, d?.System?.SystemFamily, d?.System?.SystemSku);

            AddLayoutChoice(_detected.Layout, (_detected.ModelMatched ? "This model: " : "") + _detected.Layout.Name + ", " + _detected.Layout.Region);
            var iso = KeyboardLayoutCatalog.ById(_detected.Layout.Id + "-iso");
            if (iso != null) AddLayoutChoice(iso, (_detected.ModelMatched ? "This model: " : "") + iso.Name + ", " + iso.Region);
            if (_detected.ModelMatched)
            {
                AddLayoutChoice(KeyboardLayoutCatalog.Generic(), "Generic (not verified), US (ANSI)");
                AddLayoutChoice(KeyboardLayoutCatalog.Generic(true), "Generic (not verified), ISO (UK / EU)");
            }
            foreach (var other in KeyboardLayoutCatalog.All.Where(l => l.Id != _detected.Layout.Id))
                AddLayoutChoice(other, "Other model: " + other.Name + ", " + other.Region);
            _layoutPick.ToolTip = "The physical keyboard drawn below. Change it only if this laptop's keyboard is different (for example a UK or EU keyboard with a tall Enter key).";
            System.Windows.Automation.AutomationProperties.SetName(_layoutPick, "Keyboard layout");
            _layoutPick.SelectedIndex = 0;
            _layoutPick.SelectionChanged += (s, e) =>
            {
                if (!((_layoutPick.SelectedItem as ComboBoxItem)?.Tag is KeyboardLayout chosen)) return;
                _chosenByTester = chosen.Id != _detected.Layout.Id;
                Use(chosen);
            };
            _numpadCheck.Checked += (s, e) => Use(_layout);
            _numpadCheck.Unchecked += (s, e) => Use(_layout);

            var toolbar = new DockPanel { Margin = new Thickness(0, 0, 0, 10), LastChildFill = false };
            toolbar.Children.Add(_counter);
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(_numpadCheck);
            right.Children.Add(_layoutPick);
            var reset = B("Reset keys", (s, e) => ResetKeys());
            reset.Margin = new Thickness(0);
            right.Children.Add(reset);
            DockPanel.SetDock(right, Dock.Right);
            toolbar.Children.Add(right);

            _layoutBox.Child = _layoutNote;
            var top = new StackPanel();
            top.Children.Add(toolbar);
            top.Children.Add(_layoutBox);

            // Empty lines take no space (more room for the keyboard on small screens).
            _lastKey.Visibility = Visibility.Collapsed;
            var info = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            info.Children.Add(_lastKey);

            // The keyboard scales to fit the available width AND height, so the whole layout is
            // always visible without scrolling (small screens, 125-175% scaling, large monitors).
            var layout = new DockPanel();
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(info, Dock.Bottom);
            layout.Children.Add(top);
            layout.Children.Add(info);
            // Grayscale text keeps scaled key labels crisp (no ClearType colour fringes).
            TextOptions.SetTextRenderingMode(layout, TextRenderingMode.Grayscale);
            layout.Children.Add(new Border
            {
                Style = (Style)Application.Current.FindResource("Card"),
                Padding = new Thickness(10),
                Child = new Viewbox { Stretch = Stretch.Uniform, MaxWidth = 1500, Child = new StackPanel { Children = { _board, _extraRow } } },
            });
            Content = layout;
            Use(_detected.Layout);
        }

        private void AddLayoutChoice(KeyboardLayout layout, string text) => _layoutPick.Items.Add(new ComboBoxItem { Content = text, Tag = layout });

        /// <summary>Draws a layout and starts counting against it. Keys already pressed stay pressed.</summary>
        private void Use(KeyboardLayout layout)
        {
            _layout = layout;
            _run = new KeyboardRun(layout);
            // A model whose layout has no keypad block: the tester can still add the standard one (and take it away again).
            _numpadCheck.Visibility = layout.HasNumpad ? Visibility.Collapsed : Visibility.Visible;
            var numpadRows = layout.HasNumpad ? layout.Numpad : _numpadCheck.IsChecked == true ? KeyboardLayoutCatalog.StandardNumpad.Select(KeyboardKeys.Row).ToList() : new List<List<KeySlot>>();
            if (!layout.HasNumpad) _run.Expect(numpadRows.SelectMany(r => r).Where(s => s.Key != null).Select(s => s.Key.Id));
            foreach (string id in _everPressed) _run.Press(id);

            _keys.Clear();
            _board.Children.Clear();
            var main = new StackPanel();
            foreach (var row in layout.Rows) main.Children.Add(BuildRow(row));
            _board.Children.Add(main);
            if (numpadRows.Count > 0)
            {
                var pad = new StackPanel { Margin = new Thickness(Unit * 0.5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
                foreach (var row in numpadRows) pad.Children.Add(BuildRow(row));
                _board.Children.Add(pad);
            }

            bool verified = layout.IsVerifiedForModel && !_chosenByTester && _detected.ModelMatched;
            _layoutNote.Text = _chosenByTester
                ? "Layout chosen by you: " + layout.Name + ", " + layout.Region + ". " + (string.IsNullOrEmpty(_detected.DetectedAs) ? "" : "This laptop was read as " + _detected.DetectedAs + ". ") + "Only the keys drawn here count."
                : _detected.Explanation;
            _layoutNote.Foreground = Res(verified ? "TextSecondary" : "WarnBrush");
            _layoutBox.Background = Res(verified ? "NeutralSoft" : "WarnSoft");
            RenderExtra();
            UpdateCounter();
        }

        private FrameworkElement BuildKey(KeyboardKey key, double width, double height)
        {
            var b = new Border
            {
                Width = width * Unit - 6, Height = height, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Child = new TextBlock { Text = key.Label, FontSize = height < 30 ? 10 : key.Label.Length > 3 ? 12 : 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.NoWrap,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                Tag = key,
            };
            if (key.Testable)
            {
                // Marks are made with the touchpad or a mouse, so they never interfere with the key presses being tested.
                b.Cursor = Cursors.Hand;
                b.MouseLeftButtonUp += (s, e) => { _run.SetFailed(key.Id, !_run.IsFailed(key.Id)); Paint(key.Id); UpdateCounter(); };
                b.MouseRightButtonUp += (s, e) => { _run.SetAbsent(key.Id, !_run.IsAbsent(key.Id)); Paint(key.Id); UpdateCounter(); e.Handled = true; };
                _keys[key.Id] = b;
            }
            else
            {
                b.Background = Res("NeutralSoft"); b.BorderBrush = Res("CardBorder");
                ((TextBlock)b.Child).Foreground = Res("TextMuted");
                b.ToolTip = key.Id == KeyboardKeys.Fn ? "Fn is handled by the laptop itself and sends nothing to Windows, so it cannot be tested here."
                    : key.Label + ": this key is on the keyboard, but what it sends to Windows is not documented, so it is not counted. If Windows receives it, it appears under \"Other keys pressed\".";
            }
            if (key.Testable) Paint(key.Id);
            return b;
        }

        private StackPanel BuildRow(IEnumerable<KeySlot> slots)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3) };
            foreach (var s in slots)
            {
                FrameworkElement cell;
                if (s.IsGap) cell = new Border { Width = s.Width * Unit - 6, Height = Unit - 6 };
                else if (s.Lower != null)
                {
                    double half = (Unit - 6 - 2) / 2;
                    var stack = new StackPanel();
                    var upper = BuildKey(s.Key, s.Width, half); upper.Margin = new Thickness(0, 0, 0, 2);
                    stack.Children.Add(upper);
                    stack.Children.Add(BuildKey(s.Lower, s.Width, half));
                    cell = stack;
                }
                else cell = BuildKey(s.Key, s.Width, Unit - 6);
                cell.Margin = new Thickness(3, 0, 3, 0);
                row.Children.Add(cell);
            }
            return row;
        }

        /// <summary>Keys that were pressed although the layout does not draw them: they exist, they are shown, they are not counted.</summary>
        private void RenderExtra()
        {
            _extraRow.Children.Clear();
            var extra = _run.Extra;
            _extraRow.Visibility = extra.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (extra.Count == 0) return;
            _extraRow.Children.Add(T("Other keys pressed (they work; not part of this layout, not counted)", 12, false, "TextMuted"));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 3), HorizontalAlignment = HorizontalAlignment.Center };
            foreach (string id in extra)
            {
                string name = KeyboardKeys.Name(id);
                row.Children.Add(new Border
                {
                    MinWidth = Unit - 6, Height = Unit - 6, Padding = new Thickness(8, 0, 8, 0), Margin = new Thickness(3, 0, 3, 0), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                    Background = _down.Contains(id) ? Res("Brand") : Res("PassSoft"), BorderBrush = Res("PassBrush"),
                    Child = new TextBlock { Text = name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = _down.Contains(id) ? Brushes.White : Res("PassBrush"),
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                });
            }
            _extraRow.Children.Add(row);
        }

        public override void Attach(TestHostWindow host)
        {
            base.Attach(host);
            // When Windows takes over (Start menu, screenshot tool) the key-up never arrives: the key is not stuck.
            host.Deactivated += HostDeactivated;
            host.SetSuggestion("Waiting for key presses…", SuggestionKind.Info);
        }

        public override void Detach() { if (Host != null) Host.Deactivated -= HostDeactivated; }

        private void HostDeactivated(object sender, EventArgs e)
        {
            var held = _down.ToList();
            _down.Clear();
            foreach (var id in held) Paint(id);
        }

        private const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;

        public override void OnKeyMessage(int msg, IntPtr wParam, IntPtr lParam)
        {
            int vk = wParam.ToInt32();
            long lp = lParam.ToInt64();
            int scan = (int)((lp >> 16) & 0xFF);
            bool extended = ((lp >> 24) & 1) != 0;
            bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
            string id = KeyboardKeys.IdFor(vk, scan, extended);

            if (down)
            {
                if (_down.Add(id)) OnPressed(id);
            }
            else
            {
                _down.Remove(id);
                if (vk == 0x2C) OnPressed(id); // Print Screen only reports key-up
                Paint(id);
                if (!_keys.ContainsKey(id)) RenderExtra();
            }
        }

        private void OnPressed(string id)
        {
            _everPressed.Add(id);
            bool expected = _run.Press(id);
            Paint(id);
            if (!expected) RenderExtra();
            _lastKey.Text = "Last key: " + _layout.Label(id);
            _lastKey.Visibility = Visibility.Visible;
            UpdateCounter();
        }

        private void Paint(string id)
        {
            if (!_keys.TryGetValue(id, out var b)) return;
            var tb = (TextBlock)b.Child;
            tb.TextDecorations = null;
            string name = _layout.Label(id);
            if (_down.Contains(id)) { b.Background = Res("Brand"); b.BorderBrush = Res("Brand"); tb.Foreground = Brushes.White; b.ToolTip = name + ": held down"; }
            else if (_run.IsFailed(id)) { b.Background = Res("FailFill"); b.BorderBrush = Res("FailFill"); tb.Foreground = Brushes.White; b.ToolTip = name + ": marked as NOT WORKING. Click to take the mark back."; }
            else if (_run.IsAbsent(id)) { b.Background = Brushes.Transparent; b.BorderBrush = Res("CardBorder"); tb.Foreground = Res("TextMuted"); tb.TextDecorations = TextDecorations.Strikethrough; b.ToolTip = name + ": not on this keyboard (not counted). Right-click to take the mark back."; }
            else if (_run.IsPressed(id)) { b.Background = Res("PassFill"); b.BorderBrush = Res("PassFill"); tb.Foreground = Brushes.White; b.ToolTip = name + ": pressed. Click if it does not work properly."; }
            else { b.Background = Res("CardBackground"); b.BorderBrush = Res("LineStrong"); tb.Foreground = Res("TextPrimary"); b.ToolTip = name + ": not pressed yet. Click = does not work, right-click = not on this keyboard."; }
            System.Windows.Automation.AutomationProperties.SetName(b, (string)b.ToolTip);
        }

        private void UpdateCounter()
        {
            int failed = _run.Failed.Count, untested = _run.Untested.Count;
            _counter.Text = "Tested " + _run.Done + " / " + _run.Total + " keys" + (failed > 0 ? "  ·  " + failed + " not working" : "");
            if (Host == null) return;
            if (failed > 0) Host.SetSuggestion(failed + " key(s) marked as not working: " + string.Join(", ", _run.Failed.Select(_layout.Label)) + ".", SuggestionKind.Bad);
            else if (_run.Complete) Host.SetSuggestion("All " + _run.Total + " keys of this layout registered. Choose PASS if every key also felt normal.", SuggestionKind.Good);
            else if (_run.Done > 0) Host.SetSuggestion(untested + " key(s) not pressed yet.", SuggestionKind.Info);
        }

        private void ResetKeys()
        {
            _everPressed.Clear();
            _down.Clear();
            _run.Reset();
            _lastKey.Text = "";
            _lastKey.Visibility = Visibility.Collapsed;
            foreach (var id in _keys.Keys.ToList()) Paint(id);
            RenderExtra();
            UpdateCounter();
        }

        private List<string> Names(IEnumerable<string> ids) => ids.Select(_layout.Label).ToList();

        // The tester decides; the panel only says what it saw. A key the layout draws may be missing on this unit
        // (the tester marks it), so an unpressed key is confirmed instead of forbidden.
        public override string ConfirmReason(TestState state)
        {
            if (state != TestState.Pass) return null;
            var missing = Names(_run.Untested);
            var failed = Names(_run.Failed);
            var held = Names(_down);
            if (missing.Count == 0 && held.Count == 0 && failed.Count == 0) return null;
            return (failed.Count == 0 ? "" : failed.Count + " key(s) are marked as NOT WORKING: " + string.Join(", ", failed) + ".\n") +
                   (missing.Count == 0 ? "" : missing.Count + " key(s) were not pressed: " + string.Join(", ", missing.Take(20)) + (missing.Count > 20 ? " …" : "") + ".\n") +
                   (held.Count == 0 ? "" : "Still held down, possibly stuck: " + string.Join(", ", held) + ".\n") +
                   "Choose PASS only if every key of this keyboard works. A drawn key that this keyboard does not have: go back and right-click it.";
        }

        public override string Notes =>
            _run.Summary() + (_chosenByTester ? " (layout chosen by the tester)" : "") +
            (_down.Count > 0 ? "; still held down at the end: " + string.Join(" ", Names(_down)) : "");

        public override string Evidence => _run.Evidence(_detected.DetectedAs) + (_chosenByTester ? "\nlayout_chosen_by=tester" : "\nlayout_chosen_by=model detection");
    }
}
