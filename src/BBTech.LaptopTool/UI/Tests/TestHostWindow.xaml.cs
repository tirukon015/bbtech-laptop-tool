using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BBTech.Core.Testing;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.UI.Tests
{
    public sealed class TestOutcome
    {
        public TestState State { get; set; }
        public string Notes { get; set; } = "";
        /// <summary>The panel's evidence lines (see <see cref="TestPanelBase.Evidence"/>); null when there are none.</summary>
        public string Details { get; set; }
    }

    public enum SuggestionKind { Info, Good, Bad }

    /// <summary>
    /// Common frame for every hardware test: title, instructions, the test panel, and the
    /// PASS / WARNING / FAIL / COULD NOT CHECK / SKIP decision. The operator always makes the final decision; panels can
    /// only show a suggestion based on what they measured.
    /// </summary>
    public partial class TestHostWindow : Window
    {
        private readonly TestPanelBase _panel;
        private bool _opened;
        private IntPtr _handle;

        public TestOutcome Outcome { get; private set; }

        public TestHostWindow(TestItem item, TestPanelBase panel) : this(item.Name + " test", panel, null) { }

        /// <summary>
        /// 2.13: with <paramref name="backLabel"/> the window is for trying something out (Advanced Mouse Testing): it has
        /// no result buttons and no note, only one button that goes back. It never produces an <see cref="Outcome"/>.
        /// </summary>
        public TestHostWindow(string title, TestPanelBase panel, string backLabel)
        {
            InitializeComponent();
            _panel = panel;
            Title = title + " - BBTech Laptop Tool";
            TitleText.Text = title;
            if (backLabel != null)
            {
                _practice = true;
                foreach (UIElement child in ResultButtons.Children) child.Visibility = Visibility.Collapsed;
                BackBtn.Content = backLabel;
                System.Windows.Automation.AutomationProperties.SetName(BackBtn, backLabel);
                BackBtn.Visibility = Visibility.Visible;
            }
            InstructionsText.Text = panel.Instructions;
            PanelHost.Content = panel;
            CommentRow.Visibility = panel.AllowComment && backLabel == null ? Visibility.Visible : Visibility.Collapsed;
            MainWindow.FitToScreen(this, 1120, 800);

            // Short windows (1280×720 / 1366×768 at 150%+): one-line instructions (full text in the
            // tooltip) so the test area keeps as much height as possible.
            InstructionsText.ToolTip = panel.Instructions;
            SizeChanged += (s, e) =>
            {
                bool shortWindow = e.NewSize.Height < 560;
                InstructionsText.TextWrapping = shortWindow ? TextWrapping.NoWrap : TextWrapping.Wrap;
                InstructionsText.TextTrimming = shortWindow ? TextTrimming.CharacterEllipsis : TextTrimming.None;
            };
            if (panel.PreferMaximized) WindowState = WindowState.Maximized;

            Loaded += (s, e) =>
            {
                _opened = true;
                if (_panel.CapturesKeys)
                {
                    _handle = new WindowInteropHelper(this).Handle;
                    ComponentDispatcher.ThreadFilterMessage += FilterKeys;
                    // Clicking the test area ends typing in the note, so the keys are tested again.
                    PanelHost.PreviewMouseDown += (x, y) => { if (CommentBox.IsKeyboardFocused) Keyboard.ClearFocus(); };
                }
                Services.RemoteScanService.TestOpened();   // a scan requested from the Hub waits until this test is closed
                try { _panel.Attach(this); }
                catch (Exception ex)
                {
                    AppLog.Error("Test panel failed to start", ex);
                    SetSuggestion("This test could not start on this laptop. Close it and try again, or record COULD NOT CHECK.", SuggestionKind.Info);
                }
            };
            Closed += (s, e) =>
            {
                ComponentDispatcher.ThreadFilterMessage -= FilterKeys;
                if (_opened) Services.RemoteScanService.TestClosed();
                try { _panel.Detach(); } catch (Exception ex) { AppLog.Warn("Test panel cleanup error", ex); }
            };
        }

        /// <summary>
        /// Keyboard tests receive every key before any button does: otherwise Space or Enter would press a focused
        /// PASS or FAIL button and Tab would move the focus. Keys typed into the note are left alone.
        /// </summary>
        private void FilterKeys(ref MSG msg, ref bool handled)
        {
            if (handled || msg.hwnd != _handle || msg.message < 0x100 || msg.message > 0x109 || CommentBox.IsKeyboardFocused) return;
            handled = true;
            if (msg.message == 0x100 || msg.message == 0x101 || msg.message == 0x104 || msg.message == 0x105)
                _panel.OnKeyMessage(msg.message, msg.wParam, msg.lParam);
        }

        /// <summary>Thread-safe: shows what the automatic checks found.</summary>
        public void SetSuggestion(string text, SuggestionKind kind)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(new Action(() => SetSuggestion(text, kind))); return; }
            if (string.IsNullOrEmpty(text)) { SuggestionBox.Visibility = Visibility.Collapsed; return; }
            string fg = kind == SuggestionKind.Good ? "PassBrush" : kind == SuggestionKind.Bad ? "FailBrush" : "AccentText";
            string bg = kind == SuggestionKind.Good ? "PassSoft" : kind == SuggestionKind.Bad ? "FailSoft" : "BrandSoft";
            SuggestionText.Text = text;
            SuggestionText.Foreground = (Brush)FindResource(fg);
            SuggestionBox.Background = (Brush)FindResource(bg);
            SuggestionBox.Visibility = Visibility.Visible;
        }

        /// <summary>True for a window that only tries something out: it can never produce a result.</summary>
        private readonly bool _practice;

        private void Finish(TestState state)
        {
            if (_practice) { Close(); return; }
            string blocked = _panel.BlockedReason(state);
            if (blocked != null) { Dialogs.Info(this, TestText.Label(state) + " not possible", blocked); return; }
            string doubt = _panel.ConfirmReason(state);
            if (doubt != null && Dialogs.Choice(this, TitleText.Text, "Record " + TestText.Label(state) + "?", doubt, "Go back", "Record " + TestText.Label(state)) != 1) return;
            string notes = _panel.Notes ?? "";
            string comment = CommentBox.Text.Trim();
            if (comment.Length > 0) notes = notes.Length > 0 ? notes + "; " + comment : comment;
            string evidence = null;
            try { evidence = _panel.Evidence; } catch (Exception ex) { BBTech.LaptopTool.Logging.AppLog.Warn("Test evidence not recorded: " + ex.Message); }
            Outcome = new TestOutcome { State = state, Notes = notes, Details = string.IsNullOrWhiteSpace(evidence) ? null : evidence };
            Close();
        }

        private void Pass_Click(object sender, RoutedEventArgs e) => Finish(TestState.Pass);
        private void Fail_Click(object sender, RoutedEventArgs e) => Finish(TestState.Fail);
        private void Skip_Click(object sender, RoutedEventArgs e) => Finish(TestState.Skipped);
        private void Warning_Click(object sender, RoutedEventArgs e) => Finish(TestState.Warning);
        private void CouldNotCheck_Click(object sender, RoutedEventArgs e) => Finish(TestState.CouldNotCheck);
        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
    }
}

