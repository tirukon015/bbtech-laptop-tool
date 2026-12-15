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
            var d = await Task.Run(() => PlatformRecordService.CheckActivationAsync());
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
        private readonly WrapPanel _statusRow = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };

        public StartPage Page => _page;

        public StartView(MainWindow shell, StartPage page = StartPage.Home)
        {
            _shell = shell;
            _page = page;
            var sp = new StackPanel { Margin = new Thickness(24, 16, 24, 28), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
            var act = PlatformRecordService.Activation;
            if (act?.State == ActivationState.OfflineAllowed) sp.Children.Add(Ui.Text(act.Message, 12, false, "WarnBrush"));

            switch (page)
            {
                case StartPage.Test: BuildTest(sp); break;
                case StartPage.General: BuildGeneral(sp); break;
                case StartPage.Departments: BuildDepartments(sp); break;
                default: BuildHome(sp); break;
            }
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };

            if (page == StartPage.Home)
            {
                // Static events: attached only while this screen is shown.
                Action<PlatformStatus> onStatus = st => Dispatcher.BeginInvoke(new Action(RenderStatusRow));
                Action onItms = () => Dispatcher.BeginInvoke(new Action(RenderStatusRow));
                Loaded += (s, e) => { PlatformRecordService.StatusChanged += onStatus; ItmsService.Changed += onItms; RenderStatusRow(); };
                Unloaded += (s, e) => { PlatformRecordService.StatusChanged -= onStatus; ItmsService.Changed -= onItms; };
            }
        }

        // ---- Home ---------------------------------------------------------------------------------------------

        private void BuildHome(StackPanel sp)
        {
            RenderStatusRow();
            sp.Children.Add(_statusRow);
            sp.Children.Add(Section(L.T("What do you want to do?"), L.T("Choose a module. Both work on the laptop this USB is plugged into.")));
            var cards = new WrapPanel { Margin = new Thickness(-8, 4, -8, 0) };
            cards.Children.Add(Module("", L.T("DETECT"),
                L.T("Read this laptop's specifications, SSD health and battery health. Copy or export them, show the QR Code, or send the laptop to ITMS."),
                L.T("Open DETECT"), () => { AppLog.Info("Home: DETECT"); _shell.ShowDetect(); }, true));
            cards.Children.Add(Module("", L.T("TEST"),
                L.T("General Testing for a quick check of any laptop, or Departmental Testing for Hardware, Software and QC work."),
                L.T("Open TEST"), () => { AppLog.Info("Home: TEST"); _shell.ShowStart(StartPage.Test); }, false));
            sp.Children.Add(cards);
        }

        /// <summary>The compact status line. Every value is from the last real check; nothing is assumed.</summary>
        private void RenderStatusRow()
        {
            _statusRow.Children.Clear();
            var st = PlatformRecordService.Status;
            var act = PlatformRecordService.Activation;
            var store = SettingsService.Store;
            Chip(L.T("Version"), AppPaths.Version, "Neutral");
            Chip(L.T("Activation"), act == null ? L.T("Checking…") : st.UsbProblem ? L.T("USB problem") : st.Activated ? L.T("Activated") : L.T("Not activated"),
                act == null ? "Neutral" : st.Activated && !st.UsbProblem ? "Pass" : "Fail");
            Chip(L.T("Connection"), st.HubConnected ? L.T("Online") : st.Internet ? L.T("Hub not reached") : L.T("Offline"), st.HubConnected ? "Pass" : "Warn");
            Chip(L.T("Last sync"), st.LastSyncUtc.HasValue ? L.DateTimeText(st.LastSyncUtc.Value) : L.T("Not yet"), st.LastSyncUtc.HasValue ? "Neutral" : "Warn");
            var gate = ItmsService.Authorization.Check(DateTime.UtcNow);
            Chip(L.T("Send to ITMS"), L.T(ItmsService.StatusText()), gate == ItmsGate.Ready ? "Pass" : gate == ItmsGate.NotPermitted ? "Fail" : "Warn",
                ItmsService.Authorization.Describe(DateTime.UtcNow));
            int waitingItms = ItmsService.PendingCount;
            if (waitingItms > 0) Chip(L.T("Waiting for ITMS"), waitingItms.ToString(System.Globalization.CultureInfo.InvariantCulture), "Warn",
                L.T("Laptops saved on this USB that ITMS has not confirmed yet. They are sent automatically."));
            if (st.BackupPending > 0) Chip(L.T("Waiting for the Hub"), st.BackupPending.ToString(System.Globalization.CultureInfo.InvariantCulture), "Warn",
                L.T("Inspections saved on this USB that the Inspection Hub has not confirmed yet."));
            Chip(L.T("Employee"), store.InDepartmentSession ? store.SessionDepartmentName ?? "" : L.T("Chosen when work is finished"), "Neutral",
                L.T("Nobody signs in on the USB. The employee who did the work is chosen from the Inspection Hub's list when the work is finished."));
        }

        private void Chip(string label, string value, string tone, string tip = null)
        {
            var icons = (FontFamily)Application.Current.FindResource("IconFont");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            // Not colour alone: every state has its own mark and its own words.
            string glyph = tone == "Pass" ? "" : tone == "Fail" ? "" : tone == "Warn" ? "" : null;
            if (glyph != null) row.Children.Add(new TextBlock { Text = glyph, FontFamily = icons, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
                Foreground = Ui.Res(tone == "Pass" ? "PassBrush" : tone == "Fail" ? "FailBrush" : "WarnBrush") });
            row.Children.Add(new TextBlock { Text = label + ": ", FontSize = 12, Foreground = Ui.Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = value, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), VerticalAlignment = VerticalAlignment.Center });
            var chip = new Border
            {
                Child = row, CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 8),
                Background = Ui.Res(tone == "Pass" ? "PassSoft" : tone == "Fail" ? "FailSoft" : tone == "Warn" ? "WarnSoft" : "NeutralSoft"), ToolTip = tip,
            };
            System.Windows.Automation.AutomationProperties.SetName(chip, label + ": " + value);
            _statusRow.Children.Add(chip);
        }

        /// <summary>One large module card. The whole card is one button, so it works with Tab, Enter and Space.</summary>
        private static Button Module(string glyph, string title, string text, string action, Action click, bool primary)
        {
            var icons = (FontFamily)Application.Current.FindResource("IconFont");
            var body = new StackPanel { Margin = new Thickness(14, 16, 14, 16) };
            body.Children.Add(new Border
            {
                Width = 52, Height = 52, CornerRadius = new CornerRadius(12), Background = Ui.Res("BrandSoft"), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = glyph, FontFamily = icons, FontSize = 24, Foreground = Ui.Res("AccentText"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            body.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary"), Margin = new Thickness(0, 14, 0, 0) });
            body.Children.Add(new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextSecondary"), Margin = new Thickness(0, 6, 0, 0), MinHeight = 56 });
            var go = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            go.Children.Add(new TextBlock { Text = action, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("AccentText") });
            go.Children.Add(new TextBlock { Text = "", FontFamily = icons, FontSize = 12, Foreground = Ui.Res("AccentText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 1, 0, 0) });
            body.Children.Add(go);
            var b = new Button
            {
                Content = body, Style = Ui.St("BaseButton"), Width = 400, Margin = new Thickness(8), Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top, IsDefault = primary,
            };
            System.Windows.Automation.AutomationProperties.SetName(b, title);
            System.Windows.Automation.AutomationProperties.SetHelpText(b, text);
            b.Click += (s, e) => click();
            return b;
        }

        // ---- TEST ---------------------------------------------------------------------------------------------

        private void BuildTest(StackPanel sp)
        {
            sp.Children.Add(BackLink(L.T("Home"), () => _shell.ShowStart(StartPage.Home)));
            sp.Children.Add(Section(L.T("TEST"), L.T("Choose the kind of testing. The two are separate: a General Testing result never counts as a department's work.")));
            var cards = new WrapPanel { Margin = new Thickness(-8, 4, -8, 0) };
            cards.Children.Add(Module("", L.T("General Testing"),
                L.T("A quick check of any laptop, at any time. It has its own history and makes no Hardware, Software or QC decision."),
                L.T("Open General Testing"), () => _shell.ShowStart(StartPage.General), false));
            cards.Children.Add(Module("", L.T("Departmental Testing"),
                L.T("The official work of Hardware, Software and QC. It is recorded for the department and for the employee who did it."),
                L.T("Open Departmental Testing"), () => _shell.ShowStart(StartPage.Departments), false));
            sp.Children.Add(cards);
        }

        private void BuildGeneral(StackPanel sp)
        {
            sp.Children.Add(BackLink(L.T("TEST"), () => _shell.ShowStart(StartPage.Test)));
            sp.Children.Add(Section(L.T("General Testing"), L.T("Open to everyone. The result is saved as General Testing with its own history; it never completes a department's work.")));
            var general = new List<Button>();
            general.Add(Item("", L.T("Hardware checks"), L.T("Keyboard, touchpad, display, colours, battery, SSD and advanced tests"), () =>
            {
                SettingsService.Store.StartGeneralSession();
                AppLog.Info("General Testing: hardware checks");
                _shell.ShowHardwareDashboard();
            }));
            general.Add(Item("", L.T("Software checks"), L.T("Windows, drivers, activation and the other software checks"), () =>
            {
                SettingsService.Store.StartGeneralSession();
                AppLog.Info("General Testing: software checks");
                _shell.ShowQcDashboard();
            }));
            sp.Children.Add(ListOf(general));
        }

        private void BuildDepartments(StackPanel sp)
        {
            sp.Children.Add(BackLink(L.T("TEST"), () => _shell.ShowStart(StartPage.Test)));
            var dir = PlatformRecordService.Staff;
            sp.Children.Add(Section(L.T("Departmental Testing"), PlatformRecordService.HasHubDirectory
                ? L.T("Choose the department this work is for. The departments may be done in any order. The employee who did the work is chosen when it is finished.")
                : L.T("Departments from the Inspection Hub appear after the first sync; until then the standard departments are shown.")));
            var depts = new List<Button>();
            foreach (var d in dir.Departments)
            {
                var dept = d;
                depts.Add(Item(Icon(d.Workflow), d.Name, L.T("{0} work", DepartmentWorkflow.ViewName(d.Workflow)), () => Choose(dept)));
            }
            if (dir.Departments.Count == 0) sp.Children.Add(Ui.Text(L.T("No active department is set up. An administrator adds departments in the Inspection Hub."), 14, false, "FailBrush"));
            if (depts.Count > 0) sp.Children.Add(ListOf(depts));
        }

        private static Button BackLink(string to, Action click)
        {
            var b = new Button { Content = "← " + L.T("Back to {0}", to), Style = Ui.St("LinkButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 2), IsCancel = true };
            b.Click += (s, e) => click();
            return b;
        }

        private static string Icon(string workflow)
        {
            switch (workflow)
            {
                case DepartmentWorkflow.Software: return "";
                case DepartmentWorkflow.Qc: return "";
                case DepartmentWorkflow.Ecommerce: return "";
                case DepartmentWorkflow.Checklist: return "";
                default: return "";
            }
        }

        private static UIElement Section(string title, string text)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 12, 0, 8) };
            sp.Children.Add(new TextBlock { Text = title, Style = Ui.St("H2"), Margin = new Thickness(0) });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 2, 0, 0) });
            return sp;
        }

        /// <summary>One panel with a row per choice, separated by lines.</summary>
        private static Border ListOf(List<Button> items)
        {
            var sp = new StackPanel();
            for (int i = 0; i < items.Count; i++)
                sp.Children.Add(new Border { Child = items[i], BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, i == 0 ? 0 : 1, 0, 0) });
            return new Border { Style = Ui.St("Card"), Padding = new Thickness(0), Child = sp };
        }

        private static Button Item(string glyph, string title, string sub, Action click)
        {
            var icons = (FontFamily)Application.Current.FindResource("IconFont");
            var body = new DockPanel { Margin = new Thickness(4, 6, 4, 6) };
            void Dock(UIElement e, System.Windows.Controls.Dock side) { DockPanel.SetDock(e, side); body.Children.Add(e); }
            Dock(new TextBlock { Text = glyph, FontFamily = icons, FontSize = 20, Width = 36, Foreground = Ui.Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center }, System.Windows.Controls.Dock.Left);
            Dock(new TextBlock { Text = "", FontFamily = icons, FontSize = 12, Foreground = Ui.Res("TextMuted"), VerticalAlignment = VerticalAlignment.Center }, System.Windows.Controls.Dock.Right);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary") });
            text.Children.Add(new TextBlock { Text = sub, FontSize = 12, FontWeight = FontWeights.Normal, Foreground = Ui.Res("TextMuted") });
            body.Children.Add(text);
            var b = new Button { Content = body, Style = Ui.St("BaseButton"), BorderThickness = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Stretch };
            System.Windows.Automation.AutomationProperties.SetName(b, title);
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
        public static FinishAttribution Ask(Window owner, bool qcPass = false)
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
            while (true)
            {
                var chosen = Pick(owner, dir, dept);
                if (chosen == null) return null;
                if (qcPass && !WorkCategory.IsGeneral(dept.Code))
                {
                    var approvers = PlatformRecordService.QcApprovers;
                    if (!approvers.MayPass(dir, chosen))
                    {
                        var names = approvers.Names(dir);
                        AppLog.Warn("QC PASS refused: " + chosen.EmployeeId + " is not a QC approver.");
                        Dialogs.Info(owner, "QC PASS", chosen.Name + " is not authorised to record QC PASS, so nothing was saved.\n\n" +
                            (names.Count == 0 ? "No QC approver is set up. An administrator marks QC approvers in the Inspection Hub (QC approvals)."
                                              : "QC PASS may be recorded by: " + string.Join(", ", names) + ".") +
                            "\n\nQC FAIL may be recorded by anyone.");
                        continue;
                    }
                }
                bool mismatch = !WorkCategory.IsGeneral(dept.Code) && !chosen.BelongsTo(dept.Code);
                if (!mismatch) return FinishAttribution.Create(dir, dept, chosen, false, DateTime.UtcNow);
                string registered = dir.RegisteredDepartmentsText(chosen);
                int answer = Dialogs.Choice(owner, "Department mismatch", "Department mismatch",
                    "The selected employee belongs to a different department from the department selected for this inspection. Do you want to continue?\n\n" +
                    chosen.Name + ": " + (registered.Length == 0 ? "no department" : registered) + "\nThis inspection: " + dept.Name + "\n\n" +
                    "Proceeding records both departments and your acknowledgement on the inspection and in the bbtech Inspection Hub.",
                    "Go back", "Proceed anyway");
                if (answer == 1)
                {
                    AppLog.Info("Finish inspection: department mismatch acknowledged (" + chosen.EmployeeId + " registered in " + registered + ", inspection department " + dept.Code + ")");
                    return FinishAttribution.Create(dir, dept, chosen, true, DateTime.UtcNow);
                }
            }
        }

        /// <summary>What the Finish dialog says when no name is listed.</summary>
        public static string FinishEmptyText(int employeesInDirectory, string search) =>
            employeesInDirectory == 0
                ? "No employees have been received from the bbtech Inspection Hub yet. An administrator registers employees on the Hub's Employees page; they appear here after the next automatic sync."
                : "Nobody matches \"" + search + "\". Check the spelling, or clear the search to see all " + employeesInDirectory + " employee(s). Employees are registered in the bbtech Inspection Hub, not here.";

        private static DirectoryEmployee Pick(Window owner, StaffDirectory dir, DirectoryDepartment dept)
        {
            var w = new Window
            {
                Title = "Finish inspection", Width = Math.Min(520, SystemParameters.WorkArea.Width * 0.95), Height = Math.Min(620, SystemParameters.WorkArea.Height * 0.9),
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"), Background = Ui.Res("AppBackground"), Foreground = Ui.Res("TextPrimary"), Owner = owner, ResizeMode = ResizeMode.NoResize,
            };
            DirectoryEmployee result = null;
            var root = new DockPanel { Margin = new Thickness(22) };
            var top = new StackPanel();
            top.Children.Add(Ui.Text("Who performed this inspection?", 20, true));
            top.Children.Add(Ui.Text((WorkCategory.IsGeneral(dept.Code) ? "General Testing" : "Department: " + dept.Name) + ". Choose your name.", 13, false, "TextMuted"));
            var search = new TextBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 8), ToolTip = "Type to search" };
            top.Children.Add(search);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "Finish inspection", Style = Ui.St("PrimaryButton"), MinWidth = 150, MinHeight = 36, IsEnabled = false, IsDefault = true };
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
