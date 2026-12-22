using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BBTech.Core.Integration;
using BBTech.Core.Localization;
using BBTech.Core.Records;
using BBTech.Core.Settings;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    internal static class Ui
    {
        public static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        public static Style St(string k) => (Style)Application.Current.FindResource(k);

        /// <summary>
        /// 2.13: the one small icon per state, from the app's icon font (Segoe MDL2 Assets), used wherever a state is
        /// written: check mark, cross, warning, clock, ring. Text characters such as a typed check mark are not used.
        /// </summary>
        public static string StateGlyph(string tone, bool started = false)
        {
            switch (tone)
            {
                case "Pass": return "\uE73E";
                case "Fail": return "\uE711";
                case "Warn": return "\uE7BA";
                default: return started ? "\uE823" : "\uEA3A";
            }
        }

        /// <summary>A state as a small icon and its word, in one colour.</summary>
        public static StackPanel State(string glyph, string text, Brush brush, double size = 12, bool bold = true)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = size - 2, Foreground = brush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 5, 0) });
            sp.Children.Add(new TextBlock { Text = text, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = brush, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            return sp;
        }

        public static TextBlock Text(string t, double size = 14, bool bold = false, string brush = "TextPrimary") => new TextBlock
        {
            Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
            Foreground = Res(brush), Margin = new Thickness(0, 0, 0, 8),
        };

        public static Border Card(UIElement content, double maxWidth = 560) => new Border
        {
            Style = St("Card"), Padding = new Thickness(24), Child = content, MaxWidth = maxWidth,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24),
        };
    }

    /// <summary>
    /// Shown until this USB may be used on this computer: activation by an administrator (one-time code from the
    /// Hub), a computer waiting for approval, a revoked computer, a held or blocked USB, an expired offline period
    /// or a required update. Employees are never asked to register here.
    /// </summary>
    public sealed class ActivationView : UserControl
    {
        private readonly MainWindow _shell;
        private readonly StackPanel _body = new StackPanel();

        public ActivationView(MainWindow shell, ActivationDecision decision)
        {
            _shell = shell;
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Ui.Card(_body) };
            Render(decision);
        }

        private void Render(ActivationDecision d)
        {
            _body.Children.Clear();
            string reference = d?.ComputerReference ?? MachineIdentity.Computer.Reference;
            switch (d?.State ?? ActivationState.NotEnrolled)
            {
                case ActivationState.NotEnrolled: RenderEnroll(reference); return;
                case ActivationState.ComputerPending:
                    Head("Waiting for administrator approval", "This USB is activated, but not yet for this computer. An administrator approves it in the bbtech Inspection Hub → Activations.");
                    Reference(reference);
                    break;
                case ActivationState.ComputerRevoked:
                    Head("This computer was revoked", "An administrator stopped this USB from being used on this computer. Ask an administrator.");
                    Reference(reference);
                    break;
                case ActivationState.UsbHeld:
                    Head("This USB is held", d.Message);
                    break;
                case ActivationState.UsbBlocked:
                    Head("This USB cannot be used", (d.Message ?? "") + " An administrator can re-activate it with a new code.");
                    RenderEnroll(reference, compact: true);
                    return;
                case ActivationState.UpdateRequired:
                    Head("Update required", d.Message);
                    var upd = new Button { Content = "Open USB & Sync → Updates", Style = Ui.St("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) };
                    upd.Click += (s, e) => UsbSyncWindow.ShowFor(Window.GetWindow(this));
                    _body.Children.Add(upd);
                    break;
                default:
                    Head("Connect to the internet", d.Message);
                    break;
            }
            var retry = new Button { Content = "Check again", Style = Ui.St("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0), MinWidth = 140 };
            retry.Click += async (s, e) => await Recheck(retry);
            _body.Children.Add(retry);
        }

        private void Head(string title, string message)
        {
            _body.Children.Add(Ui.Text(title, 20, true));
            _body.Children.Add(Ui.Text(message ?? "", 14, false, "TextMuted"));
        }

        private void Reference(string reference)
        {
            var label = Ui.Text("Computer reference (tell this to the administrator)", 12, false, "TextMuted");
            label.Margin = new Thickness(0, 8, 0, 2);
            _body.Children.Add(label);
            _body.Children.Add(new TextBlock { Text = reference, FontSize = 24, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Consolas"), Foreground = Ui.Res("TextPrimary") });
        }

        private void RenderEnroll(string reference, bool compact = false)
        {
            if (!compact) Head("Activate this USB", "An administrator activates each BBTECH USB once, from the bbtech Inspection Hub (USB devices → Register a USB → enrollment code). Employees do not register here and never enter keys or addresses.");
            string current = SettingsService.Store.EffectiveBbtechApiUrl;
            var url = new TextBox { Text = string.IsNullOrEmpty(current) ? SettingsStore.InspectionHubSuggestedUrl : current, FontSize = 13, Padding = new Thickness(8, 5, 8, 5) };
            var advanced = new Expander { Header = "Advanced: Hub address (only for a test Hub)", Content = url, Margin = new Thickness(0, 0, 0, 10), Foreground = Ui.Res("TextMuted") };
            _body.Children.Add(Ui.Text("One-time code from the administrator", 12, true, "TextMuted"));
            var code = new TextBox { FontSize = 20, Padding = new Thickness(8, 6, 8, 6), CharacterCasing = CharacterCasing.Upper, MaxLength = 20, FontFamily = new FontFamily("Consolas") };
            _body.Children.Add(code);
            var status = Ui.Text("", 13, false, "FailBrush");
            status.Margin = new Thickness(0, 8, 0, 0);
            _body.Children.Add(status);
            var go = new Button { Content = "Activate", Style = Ui.St("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140, Margin = new Thickness(0, 6, 0, 0), IsDefault = true };
            _body.Children.Add(go);
            _body.Children.Add(new Border { Height = 10 });
            _body.Children.Add(advanced);
            _body.Children.Add(Ui.Text("This computer: " + reference + ". After activation the USB works on any compatible computer (unless the administrator binds USBs to approved computers); every computer it is used on is recorded in the Hub.", 12, false, "TextMuted"));
            go.Click += async (s, e) =>
            {
                if (!TechnicianGate.AllowHubAddress(Window.GetWindow(this), url.Text)) return;
                go.IsEnabled = false; status.Text = "Contacting the bbtech Inspection Hub…"; status.Foreground = Ui.Res("TextMuted");
                try
                {
                    // Read the boxes here, on the UI thread: a WPF control cannot be touched from the worker thread.
                    string hub = url.Text.Trim(), oneTimeCode = code.Text.Trim();
                    string message = await Task.Run(() => PlatformRecordService.EnrollAsync(hub, oneTimeCode));
                    AppLog.Info("Activation completed on computer " + reference);
                    Dialogs.Info(Window.GetWindow(this), "Activated", message);
                    await Recheck(go);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Activation failed: " + ex.GetType().Name + ": " + ex.Message);
                    status.Foreground = Ui.Res("FailBrush");
                    status.Text = ex is SyncRefusedException || ex is ArgumentException ? ex.Message : "The bbtech Inspection Hub could not be reached: " + ex.Message;
                    go.IsEnabled = true;
                }
            };
        }

        private async Task Recheck(Button b)
        {
            b.IsEnabled = false;
            var d = await Task.Run(() => PlatformRecordService.CheckActivationAsync(useSaved: false));   // asked for by the user: always the Hub's own answer
            if (d.MayWork) _shell.ShowDepartmentSelect();
            else { Render(d); }
        }
    }

    /// <summary>The pages of the start area.</summary>
    public enum StartPage
    {
        /// <summary>Home: DETECT and TEST, nothing else.</summary>
        Home,
        /// <summary>TEST: General Testing or Departmental Testing.</summary>
        Test,
        /// <summary>General Testing: which checks to open.</summary>
        General,
        /// <summary>Departmental Testing: which department the work is for.</summary>
        Departments,
    }

    /// <summary>
    /// Home and the choices under TEST. Home shows exactly two modules, DETECT and TEST, and a compact status line
    /// (version, activation, connection, last sync, permission to send to ITMS, session). There are no settings and
    /// no API fields here: everything central is managed in the Inspection Hub.
    /// </summary>
    public sealed class StartView : UserControl
    {
        private readonly MainWindow _shell;
        private readonly StartPage _page;
        private readonly TextBlock _footer = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 28, 0, 0) };

        public StartPage Page => _page;

        public StartView(MainWindow shell, StartPage page = StartPage.Home)
        {
            _shell = shell;
            _page = page;
            _footer.Foreground = Ui.Res("TextMuted");
            var sp = new StackPanel { Margin = new Thickness(24, 32, 24, 32), MaxWidth = 980, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var act = PlatformRecordService.Activation;

            switch (page)
            {
                case StartPage.Test: BuildTest(sp); break;
                case StartPage.General: BuildGeneral(sp); break;
                case StartPage.Departments: BuildDepartments(sp); break;
                default: BuildHome(sp); break;
            }
            if (act?.State == ActivationState.OfflineAllowed)
            {
                var offline = Ui.Text(act.Message, 12, false, "WarnBrush");
                offline.TextAlignment = TextAlignment.Center; offline.Margin = new Thickness(0, 20, 0, 0);
                sp.Children.Add(offline);
            }
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };

            if (page == StartPage.Home)
            {
                // Static events: attached only while this screen is shown.
                Action<PlatformStatus> onStatus = st => Dispatcher.BeginInvoke(new Action(RenderFooter));
                Action onItms = () => Dispatcher.BeginInvoke(new Action(RenderFooter));
                Loaded += (s, e) => { PlatformRecordService.StatusChanged += onStatus; ItmsService.Changed += onItms; RenderFooter(); };
                Unloaded += (s, e) => { PlatformRecordService.StatusChanged -= onStatus; ItmsService.Changed -= onItms; };
            }
        }

        // ---- Home ---------------------------------------------------------------------------------------------

        private void BuildHome(StackPanel sp)
        {
            sp.Children.Add(new Image
            {
                Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/Branding/logo-tile-256.png")),
                Width = 96, Height = 96, HorizontalAlignment = HorizontalAlignment.Center,
            });
            RenderOptions.SetBitmapScalingMode(sp.Children[0], BitmapScalingMode.HighQuality);
            sp.Children.Add(Heading(L.T("BBTech Laptop Tool"), L.T("Choose what you want to do"), 30));
            var cards = Row();
            cards.Children.Add(Module("", L.T("DETECT"), L.T("Read this laptop"),
                L.T("Brand, model, processor, memory, storage, SSD and battery health. Copy, export, QR Code or send to ITMS."),
                () => { AppLog.Info("Home: DETECT"); _shell.ShowDetect(); }, 420, true));
            cards.Children.Add(Module("", L.T("TEST"), L.T("Check this laptop"),
                L.T("General Testing for a quick check, or Departmental Testing for Hardware, Software and QC work."),
                () => { AppLog.Info("Home: TEST"); _shell.ShowStart(StartPage.Test); }, 420, true));
            sp.Children.Add(cards);
            // 2.15: a workflow of its own, for a laptop that ITMS already has. One quiet row, so Home keeps its two modules.
            sp.Children.Add(FinalTestingRow(() => { AppLog.Info("Home: Final Testing before delivery"); _shell.ShowFinalTesting(); }));
            RenderFooter();
            sp.Children.Add(_footer);
        }

        /// <summary>One quiet line under the modules. Every value is from the last real check; the full status is in the top bar.</summary>
        private void RenderFooter()
        {
            var st = PlatformRecordService.Status;
            var act = PlatformRecordService.Activation;
            var parts = new List<string>();
            if (st.UsbRecognized) parts.Add("USB " + st.RegistrationId + (string.IsNullOrEmpty(st.UsbLabel) ? "" : " (" + st.UsbLabel + ")"));
            parts.Add(L.T("Version {0}", AppPaths.Version));
            parts.Add(act == null ? L.T("Checking activation…") : st.UsbProblem ? L.T("USB problem") : st.Confirming ? L.T("Activated before, being confirmed") : st.Activated ? L.T("Activated") : L.T("Not activated"));
            parts.Add(st.HubConnected ? L.T("Online") : st.Confirming ? L.T("Connecting to the Inspection Hub…") : L.T("Offline: results are saved on the USB"));
            parts.Add(ItmsService.Authorization.SubmissionNotEnabled ? L.T(BBTech.Core.Integration.ItmsStatus.NotEnabledSentence) : L.T("Send to ITMS: {0}", L.T(ItmsService.StatusText())));
            int waitingItms = ItmsService.PendingCount;
            if (waitingItms > 0) parts.Add(L.T("{0} waiting for ITMS", waitingItms));
            if (st.BackupPending > 0) parts.Add(L.T("{0} waiting for the Hub", st.BackupPending));
            _footer.Text = string.Join("   ·   ", parts);
            _footer.ToolTip = ItmsService.Explain(ItmsService.Authorization, DateTime.UtcNow);
        }

        // ---- TEST ---------------------------------------------------------------------------------------------

        private void BuildTest(StackPanel sp)
        {
            sp.Children.Add(Heading(L.T("TEST"), L.T("Choose the kind of testing")));
            var cards = Row();
            cards.Children.Add(Module("", L.T("General Testing"), L.T("A quick check of any laptop"),
                L.T("Open to everyone, with its own history. It never counts as Hardware, Software or QC work."),
                () => _shell.ShowStart(StartPage.General), 420, false));
            cards.Children.Add(Module("", L.T("Departmental Testing"), L.T("Hardware, Software and QC"),
                L.T("The official work of a department, recorded for the department and the employee who did it."),
                () => _shell.ShowStart(StartPage.Departments), 420, false));
            sp.Children.Add(cards);
            sp.Children.Add(FinalTestingRow(() => { AppLog.Info("TEST: Final Testing before delivery"); _shell.ShowFinalTesting(); }));
        }

        /// <summary>The way into "Final Testing before delivery": one wide button under the modules.</summary>
        private static UIElement FinalTestingRow(Action click)
        {
            var icons = (FontFamily)Application.Current.FindResource("IconFont");
            var row = new DockPanel { LastChildFill = true };
            var disc = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(22), Background = Ui.Res("BrandSoft"), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = "\uE7BF", FontFamily = icons, FontSize = 18, Foreground = Ui.Res("AccentText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            DockPanel.SetDock(disc, Dock.Left);
            row.Children.Add(disc);
            var go = new TextBlock { Text = "\uE76C", FontFamily = icons, FontSize = 14, Foreground = Ui.Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            DockPanel.SetDock(go, Dock.Right);
            row.Children.Add(go);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = L.T("Final Testing before delivery"), FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = L.T("For a laptop that is already in ITMS: Final Testing, Approval, Ready for Shipment, Shipped. Updates the existing laptop; it does not make a new request."), FontSize = 13, Foreground = Ui.Res("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            row.Children.Add(text);
            var b = new Button { Content = row, Style = Ui.St("TileButton"), MaxWidth = 864, Margin = new Thickness(12, 4, 12, 0), Padding = new Thickness(22, 14, 22, 14), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(b, L.T("Final Testing before delivery"));
            b.Click += (s, e) => click();
            return b;
        }

        private void BuildGeneral(StackPanel sp)
        {
            sp.Children.Add(Heading(L.T("General Testing"), L.T("Choose what to check. The result is saved as General Testing only.")));
            var cards = Row();
            cards.Children.Add(Module("", L.T("Hardware checks"), null, L.T("Keyboard, touchpad, display, colours, battery, SSD and more."), () =>
            {
                SettingsService.Store.StartGeneralSession();
                AppLog.Info("General Testing: hardware checks");
                _shell.ShowHardwareDashboard();
            }, 420, false));
            cards.Children.Add(Module("", L.T("Software checks"), null, L.T("Windows, drivers, activation and the other software checks."), () =>
            {
                SettingsService.Store.StartGeneralSession();
                AppLog.Info("General Testing: software checks");
                _shell.ShowQcDashboard();
            }, 420, false));
            sp.Children.Add(cards);
        }

        private void BuildDepartments(StackPanel sp)
        {
            var dir = PlatformRecordService.Staff;
            sp.Children.Add(Heading(L.T("Departmental Testing"), PlatformRecordService.HasHubDirectory
                ? L.T("Choose the department this work is for. Any order is allowed.")
                : L.T("The standard departments are shown until the first sync with the Inspection Hub.")));
            var cards = Row();
            foreach (var d in dir.Departments)
            {
                var dept = d;
                cards.Children.Add(Module(Icon(d.Workflow), d.Name, null, About(d.Workflow), () => Choose(dept), 300, false));
            }
            if (dir.Departments.Count == 0)
            {
                var none = Ui.Text(L.T("No active department is set up. An administrator adds departments in the Inspection Hub."), 14, false, "FailBrush");
                none.TextAlignment = TextAlignment.Center;
                sp.Children.Add(none);
            }
            else sp.Children.Add(cards);
        }

        private static string About(string workflow)
        {
            switch (workflow)
            {
                case DepartmentWorkflow.Hardware: return L.T("Keyboard, touchpad, display, battery, SSD and the other hardware tests.");
                case DepartmentWorkflow.Software: return L.T("Windows, drivers, Office and activation.");
                case DepartmentWorkflow.Qc: return L.T("The QC checklist and the QC decision.");
                case DepartmentWorkflow.Ecommerce: return L.T("The final check before delivery.");
                default: return L.T("This department's checklist.");
            }
        }

        private static string Icon(string workflow)
        {
            switch (workflow)
            {
                case DepartmentWorkflow.Software: return "";
                case DepartmentWorkflow.Qc: return "";
                case DepartmentWorkflow.Ecommerce: return "";
                case DepartmentWorkflow.Checklist: return "";
                default: return "";   // Hardware: a component
            }
        }

        private static WrapPanel Row() => new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 28, 0, 0) };

        private static UIElement Heading(string title, string text, double size = 26)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            sp.Children.Add(new TextBlock { Text = title, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), TextAlignment = TextAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 15, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextMuted"), TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
            return sp;
        }

        /// <summary>One large choice. The whole card is one button, so it works with Tab, Enter and Space.</summary>
        private static Button Module(string glyph, string title, string lead, string text, Action click, double width, bool large)
        {
            var icons = (FontFamily)Application.Current.FindResource("IconFont");
            var body = new StackPanel();
            double disc = large ? 60 : 48;
            body.Children.Add(new Border
            {
                Width = disc, Height = disc, CornerRadius = new CornerRadius(disc / 2), Background = Ui.Res("BrandSoft"), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = glyph, FontFamily = icons, FontSize = large ? 26 : 20, Foreground = Ui.Res("AccentText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            body.Children.Add(new TextBlock { Text = title, FontSize = large ? 30 : 20, FontWeight = large ? FontWeights.Bold : FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), Margin = new Thickness(0, large ? 22 : 16, 0, 0), TextWrapping = TextWrapping.Wrap });
            if (!string.IsNullOrEmpty(lead)) body.Children.Add(new TextBlock { Text = lead, FontSize = 15, Foreground = Ui.Res("AccentText"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 8, 0, 0), LineHeight = 19 });
            var b = new Button { Content = body, Style = Ui.St("TileButton"), Width = width, MinHeight = large ? 250 : 170, Margin = new Thickness(12), Padding = new Thickness(large ? 30 : 24) };
            System.Windows.Automation.AutomationProperties.SetName(b, title);
            System.Windows.Automation.AutomationProperties.SetHelpText(b, text);
            b.Click += (s, e) => click();
            return b;
        }

        private void Choose(DirectoryDepartment d)
        {
            var store = SettingsService.Store;
            store.StartDepartmentSession(d.Code, d.Name, d.Workflow);
            AppLog.Info("Departmental Testing: " + d.Name + " (" + d.Workflow + ")");
            _shell.OpenSessionWork();
        }
    }

    /// <summary>
    /// Finish Inspection: "Who performed this inspection?" from the Hub's employee list. A department mismatch asks
    /// Go Back / Proceed Anyway; proceeding is recorded as an acknowledged override.
    /// </summary>
    public static class FinishInspection
    {
        /// <summary>The attribution, or null when the employee went back (nothing is saved then).</summary>
        /// <param name="qcPass">True when the work being finished is a Departmental QC PASS: only a QC approver may be chosen, with no override.</param>
        /// <param name="heading">Asked instead of "Who performed this inspection?" (handover, issue report).</param>
        /// <param name="action">The confirm button's text instead of "Finish inspection".</param>
        public static FinishAttribution Ask(Window owner, bool qcPass = false, string heading = null, string action = null)
        {
            var store = SettingsService.Store;
            if (PlatformRecordService.SessionDepartmentWithdrawn)
            {
                Dialogs.Info(owner, "Finish inspection", "The department \"" + (store.SessionDepartmentName ?? store.SessionDepartmentCode) +
                    "\" is no longer active in the bbtech Inspection Hub, so work cannot be saved under it. Press Start and choose an active department or General Testing.");
                return null;
            }
            var dir = PlatformRecordService.Staff;
            var dept = store.InGeneralTesting ? WorkCategory.GeneralContext() : dir.Department(store.SessionDepartmentCode)
                       ?? new DirectoryDepartment { Code = store.SessionDepartmentCode ?? store.CurrentDepartment ?? "Hardware", Name = store.SessionDepartmentName ?? store.CurrentDepartment ?? "Hardware" };
            if (dir.Employees.Count == 0)
            {
                Dialogs.Info(owner, "Finish inspection", "No employees have been received from the bbtech Inspection Hub yet, so this inspection cannot be attributed. " +
                    "Connect to the internet and wait for the sync, or ask an administrator to register employees in the Hub.");
                return null;
            }
            // 2.14: the employee who is testing now (Add Tester) is offered first, so the two names agree unless someone else finishes.
            return FinishFlow.Decide(dir, dept, PlatformRecordService.QcApprovers, qcPass, () => Pick(owner, dir, dept, heading, action, TesterSession.Current),
                (title, message) => Dialogs.Info(owner, title, message),
                (title, message) => Dialogs.Choice(owner, title, title, message, "Go back", "Proceed anyway") == 1,
                (warning, text) => { if (warning) AppLog.Warn(text); else AppLog.Info(text); });
        }

        /// <summary>
        /// 2.14 "Add Tester": the employee who tests from now on, from the same list of the Hub. Null when nobody was
        /// chosen. Nothing is saved by it and no department is checked here: that question belongs to saving the inspection.
        /// </summary>
        public static DirectoryEmployee AskTester(Window owner)
        {
            var store = SettingsService.Store;
            var dir = PlatformRecordService.Staff;
            if (dir.Employees.Count == 0)
            {
                Dialogs.Info(owner, "Add Tester", "No employees have been received from the bbtech Inspection Hub yet, so no tester can be chosen. " +
                    "Connect to the internet and wait for the sync, or ask an administrator to register employees in the Hub.");
                return null;
            }
            var dept = store.InGeneralTesting ? WorkCategory.GeneralContext() : dir.Department(store.SessionDepartmentCode)
                       ?? new DirectoryDepartment { Code = store.SessionDepartmentCode ?? store.CurrentDepartment ?? "Hardware", Name = store.SessionDepartmentName ?? store.CurrentDepartment ?? "Hardware" };
            return Pick(owner, dir, dept, "Who is testing now?", "Set as tester", TesterSession.Current);
        }

        /// <summary>What the Finish dialog says when no name is listed.</summary>
        public static string FinishEmptyText(int employeesInDirectory, string search) =>
            employeesInDirectory == 0
                ? "No employees have been received from the bbtech Inspection Hub yet. An administrator registers employees on the Hub's Employees page; they appear here after the next automatic sync."
                : "Nobody matches \"" + search + "\". Check the spelling, or clear the search to see all " + employeesInDirectory + " employee(s). Employees are registered in the bbtech Inspection Hub, not here.";

        /// <summary>
        /// 2.16: the same list and the same window for Final Testing (the tester, the person who ships, the person who
        /// asks for Mark as Sold). The department is the E-Commerce team; nothing is saved by choosing.
        /// </summary>
        internal static DirectoryEmployee PickEmployee(Window owner, StaffDirectory dir, DirectoryDepartment dept, string heading, string action, DirectoryEmployee preselect = null) =>
            Pick(owner, dir, dept, heading, action, preselect);

        private static DirectoryEmployee Pick(Window owner, StaffDirectory dir, DirectoryDepartment dept, string heading = null, string action = null, DirectoryEmployee preselect = null)
        {
            var w = new Window
            {
                Title = heading == null ? "Finish inspection" : "Choose your name", Width = Math.Min(520, SystemParameters.WorkArea.Width * 0.95), Height = Math.Min(620, SystemParameters.WorkArea.Height * 0.9),
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"), Background = Ui.Res("AppBackground"), Foreground = Ui.Res("TextPrimary"), Owner = owner, ResizeMode = ResizeMode.NoResize,
            };
            DirectoryEmployee result = null;
            var root = new DockPanel { Margin = new Thickness(22) };
            var top = new StackPanel();
            top.Children.Add(Ui.Text(heading ?? "Who performed this inspection?", 20, true));
            top.Children.Add(Ui.Text((WorkCategory.IsGeneral(dept.Code) ? "General Testing" : "Department: " + dept.Name) + ". Choose your name.", 13, false, "TextMuted"));
            var search = new TextBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 8), ToolTip = "Type to search" };
            top.Children.Add(search);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = action ?? "Finish inspection", Style = Ui.St("PrimaryButton"), MinWidth = 150, MinHeight = 36, IsEnabled = false, IsDefault = true };
            var back = new Button { Content = "Go back", Style = Ui.St("BaseButton"), MinWidth = 100, MinHeight = 36, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
            buttons.Children.Add(ok); buttons.Children.Add(back);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            var list = new ListBox { FontSize = 15 };
            // Shown instead of an empty list: says why nobody is listed and what to do.
            var empty = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14), FontSize = 14, Foreground = Ui.Res("TextMuted"), Visibility = Visibility.Collapsed };
            var listArea = new Grid();
            listArea.Children.Add(list);
            listArea.Children.Add(empty);
            root.Children.Add(listArea);
            var everyone = dir.ForFinish(dept.Code).ToList();
            void Fill()
            {
                list.Items.Clear();
                string q = search.Text.Trim();
                var shown = everyone.Where(e => q.Length == 0 || e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || e.EmployeeId.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
                empty.Text = FinishEmptyText(everyone.Count, q);
                empty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                foreach (var e in shown)
                {
                    var row = new StackPanel { Margin = new Thickness(4, 6, 4, 6) };
                    row.Children.Add(new TextBlock { Text = e.Name, FontWeight = FontWeights.SemiBold });
                    row.Children.Add(new TextBlock { Text = e.EmployeeId + " · " + (e.Departments.Count == 0 ? "no department" : dir.RegisteredDepartmentsText(e)) + (WorkCategory.IsGeneral(dept.Code) || e.BelongsTo(dept.Code) ? "" : "  (other department)"), FontSize = 12 });
                    var item = new ListBoxItem { Content = row, Tag = e };
                    System.Windows.Automation.AutomationProperties.SetName(item, e.Name + ", " + e.EmployeeId);   // read aloud by screen readers
                    list.Items.Add(item);
                }
            }
            Fill();
            if (preselect != null)
                foreach (ListBoxItem item in list.Items)
                    if (item.Tag is DirectoryEmployee e && e.EmployeeId == preselect.EmployeeId) { list.SelectedItem = item; ok.IsEnabled = true; list.ScrollIntoView(item); break; }
            // When the search leaves one name, it is selected: type a name and press Enter.
            search.TextChanged += (s, e) => { Fill(); if (search.Text.Trim().Length > 0 && list.Items.Count == 1) list.SelectedIndex = 0; };
            search.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Down && list.Items.Count > 0) { list.SelectedIndex = Math.Max(0, list.SelectedIndex); (list.SelectedItem as ListBoxItem)?.Focus(); e.Handled = true; } };
            list.SelectionChanged += (s, e) => ok.IsEnabled = list.SelectedItem != null;
            ok.Click += (s, e) => { result = (list.SelectedItem as ListBoxItem)?.Tag as DirectoryEmployee; w.Close(); };
            list.MouseDoubleClick += (s, e) => { if (list.SelectedItem != null) { result = (list.SelectedItem as ListBoxItem)?.Tag as DirectoryEmployee; w.Close(); } };
            back.Click += (s, e) => w.Close();
            w.Content = root;
            w.Loaded += (s, e) => search.Focus();
            w.ShowDialog();
            return result;
        }
    }
}
