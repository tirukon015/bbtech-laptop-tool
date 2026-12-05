using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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
            Style = St("Card"), Padding = new Thickness(30, 26, 30, 26), Child = content, MaxWidth = maxWidth,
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
            _body.Children.Add(Ui.Text(title, 22, true));
            _body.Children.Add(Ui.Text(message ?? "", 14, false, "TextMuted"));
        }

        private void Reference(string reference)
        {
            var b = new Border { Background = Ui.Res("NeutralSoft"), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 8, 0, 0) };
            var sp = new StackPanel();
            sp.Children.Add(Ui.Text("Computer reference", 12, true, "TextMuted"));
            sp.Children.Add(new TextBlock { Text = reference, FontSize = 26, FontWeight = FontWeights.Bold, FontFamily = new FontFamily("Consolas"), Foreground = Ui.Res("TextPrimary") });
            b.Child = sp;
            _body.Children.Add(b);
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

    /// <summary>
    /// The start screen after activation: two categories, General Testing and Departmental Work. Nobody is asked who
    /// they are here; the department is the work's context, not a permission. The person is chosen at Finish.
    /// </summary>
    public sealed class StartView : UserControl
    {
        private readonly MainWindow _shell;

        public StartView(MainWindow shell)
        {
            _shell = shell;
            var sp = new StackPanel { Margin = new Thickness(28, 22, 28, 28), MaxWidth = 1100 };
            var act = PlatformRecordService.Activation;
            if (act?.State == ActivationState.OfflineAllowed) sp.Children.Add(Ui.Text(act.Message, 12, false, "WarnBrush"));

            sp.Children.Add(Section("General Testing", "Open to everyone. Hardware checks and Software/QC checks for any laptop."));
            var general = Grid4();
            general.Children.Add(Tile("\uE7F4", "Hardware Inspection", "Keyboard, touchpad, display, colours, battery, SSD and Advanced tests", () =>
            {
                SettingsService.Store.StartGeneralSession();
                AppLog.Info("General Testing: Hardware Inspection");
                _shell.ShowHardwareDashboard();
            }));
            general.Children.Add(Tile("\uE9D9", "Software/QC Inspection", "Software checks and the QC decision", () =>
            {
                SettingsService.Store.StartGeneralSession();
                AppLog.Info("General Testing: Software/QC Inspection");
                _shell.ShowQcDashboard();
            }));
            sp.Children.Add(general);

            var dir = PlatformRecordService.Staff;
            sp.Children.Add(Section("Departmental Work", PlatformRecordService.HasHubDirectory
                ? "Each department's work as the administrator set it up in the bbtech Inspection Hub. Anyone may work for any department."
                : "Departments from the bbtech Inspection Hub appear after the first sync; until then the standard departments are shown."));
            var depts = Grid4();
            foreach (var d in dir.Departments)
            {
                var dept = d;
                depts.Children.Add(Tile(Icon(d.Workflow), d.Name, DepartmentWorkflow.ViewName(d.Workflow) + " work", () => Choose(dept)));
            }
            if (dir.Departments.Count == 0) sp.Children.Add(Ui.Text("No active department is set up. An administrator adds departments in the bbtech Inspection Hub.", 14, false, "FailBrush"));
            sp.Children.Add(depts);
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
        }

        private static string Icon(string workflow)
        {
            switch (workflow)
            {
                case DepartmentWorkflow.Software: return "\uE756";
                case DepartmentWorkflow.Qc: return "\uE9D9";
                case DepartmentWorkflow.Ecommerce: return "\uE719";
                case DepartmentWorkflow.Checklist: return "\uE762";
                default: return "\uE7F4";
            }
        }

        private static UIElement Section(string title, string text)
        {
            var sp = new StackPanel { Margin = new Thickness(6, 14, 6, 6) };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Ui.Res("TextPrimary") });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextMuted"), Margin = new Thickness(0, 2, 0, 0) });
            return sp;
        }

        private static UniformGrid Grid4() => new UniformGrid { Columns = 4, Margin = new Thickness(0, 4, 0, 8) };

        /// <summary>A rounded card with an icon tile; a blue outline shows the hovered or focused (selected) card.</summary>
        private static Button Tile(string glyph, string title, string sub, Action click)
        {
            var icon = new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(12), Background = Ui.Res("BrandSoft"), HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.FindResource("IconFont"), FontSize = 20, Foreground = Ui.Res("Brand"),
                                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var body = new StackPanel();
            body.Children.Add(icon);
            body.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 2), Foreground = Ui.Res("TextPrimary") });
            body.Children.Add(new TextBlock { Text = sub, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextMuted") });
            var card = new Border { CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(2), BorderBrush = Ui.Res("CardBorder"), Background = Ui.Res("CardBackground"),
                                    Padding = new Thickness(16), Child = body, MinHeight = 150 };
            var b = new Button { Content = card, Margin = new Thickness(6), Cursor = Cursors.Hand, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                                 HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch, FocusVisualStyle = null,
                                 Template = BareTemplate() };
            System.Windows.Automation.AutomationProperties.SetName(b, title);
            void Mark(bool on) => card.BorderBrush = Ui.Res(on ? "Brand" : "CardBorder");
            b.MouseEnter += (s, e) => Mark(true);
            b.MouseLeave += (s, e) => Mark(b.IsKeyboardFocused);
            b.GotKeyboardFocus += (s, e) => Mark(true);
            b.LostKeyboardFocus += (s, e) => Mark(b.IsMouseOver);
            b.Click += (s, e) => { Mark(true); click(); };
            return b;
        }

        private static ControlTemplate BareTemplate()
        {
            var t = new ControlTemplate(typeof(Button));
            t.VisualTree = new FrameworkElementFactory(typeof(ContentPresenter));
            return t;
        }

        private void Choose(DirectoryDepartment d)
        {
            var store = SettingsService.Store;
            store.StartDepartmentSession(d.Code, d.Name, d.Workflow);
            AppLog.Info("Departmental Work: " + d.Name + " (" + d.Workflow + ")");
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
        public static FinishAttribution Ask(Window owner)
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
                bool mismatch = !WorkCategory.IsGeneral(dept.Code) && !chosen.BelongsTo(dept.Code);
                if (!mismatch) return FinishAttribution.Create(dir, dept, chosen, false, DateTime.UtcNow);
                string registered = dir.RegisteredDepartmentsText(chosen);
                int answer = Dialogs.Choice(owner, "Department mismatch", "Department mismatch",
                    "The selected employee belongs to a different department from the department selected for this inspection. Do you want to continue?\n\n" +
                    chosen.Name + ": " + (registered.Length == 0 ? "no department" : registered) + "\nThis inspection: " + dept.Name + "\n\n" +
                    "Proceed Anyway records both departments and your acknowledgement on the inspection and in the bbtech Inspection Hub.",
                    "Go Back", "Proceed Anyway");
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
            var ok = new Button { Content = "Finish inspection", Style = Ui.St("PrimaryButton"), MinWidth = 150, IsEnabled = false };
            var back = new Button { Content = "Go back", Style = Ui.St("BaseButton"), MinWidth = 100, Margin = new Thickness(8, 0, 0, 0) };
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
                    row.Children.Add(new TextBlock { Text = e.EmployeeId + " · " + (e.Departments.Count == 0 ? "no department" : dir.RegisteredDepartmentsText(e)) + (WorkCategory.IsGeneral(dept.Code) || e.BelongsTo(dept.Code) ? "" : "  (other department)"), FontSize = 12, Opacity = 0.75 });
                    var item = new ListBoxItem { Content = row, Tag = e };
                    System.Windows.Automation.AutomationProperties.SetName(item, e.Name + ", " + e.EmployeeId);   // read aloud by screen readers
                    list.Items.Add(item);
                }
            }
            Fill();
            search.TextChanged += (s, e) => Fill();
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
