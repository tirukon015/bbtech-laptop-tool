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
            if (!compact) Head("Activate this USB", "An administrator activates each BBTECH USB from the bbtech Inspection Hub (USB devices → the USB → Create enrollment code). Employees do not register here.");
            _body.Children.Add(Ui.Text("bbtech Inspection Hub address", 12, true, "TextMuted"));
            string current = SettingsService.Store.EffectiveBbtechApiUrl;
            var url = new TextBox { Text = string.IsNullOrEmpty(current) ? SettingsStore.InspectionHubSuggestedUrl : current, FontSize = 14, Padding = new Thickness(8, 6, 8, 6) };
            _body.Children.Add(url);
            _body.Children.Add(new Border { Height = 10 });
            _body.Children.Add(Ui.Text("One-time code from the administrator", 12, true, "TextMuted"));
            var code = new TextBox { FontSize = 20, Padding = new Thickness(8, 6, 8, 6), CharacterCasing = CharacterCasing.Upper, MaxLength = 20, FontFamily = new FontFamily("Consolas") };
            _body.Children.Add(code);
            var status = Ui.Text("", 13, false, "FailBrush");
            status.Margin = new Thickness(0, 8, 0, 0);
            _body.Children.Add(status);
            var go = new Button { Content = "Activate", Style = Ui.St("PrimaryButton"), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140, Margin = new Thickness(0, 6, 0, 0), IsDefault = true };
            _body.Children.Add(go);
            _body.Children.Add(Ui.Text("This computer: " + reference + ". The computer used for activation is approved by the code; using the USB on another computer needs the administrator's approval.", 12, false, "TextMuted"));
            go.Click += async (s, e) =>
            {
                go.IsEnabled = false; status.Text = "Contacting the bbtech Inspection Hub…"; status.Foreground = Ui.Res("TextMuted");
                try
                {
                    string message = await Task.Run(() => PlatformRecordService.EnrollAsync(url.Text.Trim(), code.Text.Trim()));
                    AppLog.Info("Activation completed on computer " + reference);
                    var owner = Window.GetWindow(this);
                    if (!SettingsService.Store.HasPin) AdminGate.CreateInitialPin(owner);
                    Dialogs.Info(owner, "Activated", message);
                    await Recheck(go);
                }
                catch (Exception ex)
                {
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

    /// <summary>The start screen after activation: "Choose your department". Nobody is asked who they are here.</summary>
    public sealed class DepartmentSelectView : UserControl
    {
        private readonly MainWindow _shell;

        public DepartmentSelectView(MainWindow shell)
        {
            _shell = shell;
            var sp = new StackPanel();
            sp.Children.Add(Ui.Text("Choose your department", 24, true));
            var dir = PlatformRecordService.Staff;
            sp.Children.Add(Ui.Text(PlatformRecordService.HasHubDirectory
                ? "Departments are set by the administrator in the bbtech Inspection Hub."
                : "Departments from the bbtech Inspection Hub appear after the first sync; until then the standard departments are shown.", 13, false, "TextMuted"));
            var act = PlatformRecordService.Activation;
            if (act?.State == ActivationState.OfflineAllowed) sp.Children.Add(Ui.Text(act.Message, 12, false, "WarnBrush"));
            var grid = new UniformGrid { Columns = dir.Departments.Count > 4 ? 3 : 2, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var d in dir.Departments)
            {
                var label = new StackPanel();
                label.Children.Add(new TextBlock { Text = d.Name, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                label.Children.Add(new TextBlock { Text = DepartmentWorkflow.ViewName(d.Workflow) + " workflow", FontSize = 12, Opacity = 0.75 });
                var b = new Button { Content = label, Style = Ui.St("BaseButton"), MinHeight = 84, Margin = new Thickness(6), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 10, 16, 10) };
                var dept = d;
                b.Click += (s, e) => Choose(dept);
                grid.Children.Add(b);
            }
            if (dir.Departments.Count == 0) sp.Children.Add(Ui.Text("No active department is set up. Ask an administrator to add departments in the bbtech Inspection Hub.", 14, false, "FailBrush"));
            sp.Children.Add(grid);
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = Ui.Card(sp, 760) };
        }

        private void Choose(DirectoryDepartment d)
        {
            var store = SettingsService.Store;
            store.StartDepartmentSession(d.Code, d.Name, d.Workflow);
            AppLog.Info("Department chosen: " + d.Name + " (" + d.Workflow + ")");
            _shell.ApplyDepartment(DepartmentWorkflow.ViewName(d.Workflow));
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
            var dir = PlatformRecordService.Staff;
            var dept = dir.Department(store.SessionDepartmentCode)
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
                bool mismatch = !chosen.BelongsTo(dept.Code);
                if (!mismatch) return FinishAttribution.Create(dir, dept, chosen, false, DateTime.UtcNow);
                string registered = dir.RegisteredDepartmentsText(chosen);
                int answer = Dialogs.Choice(owner, "Department mismatch", "Department mismatch",
                    chosen.Name + " is registered in " + (registered.Length == 0 ? "no department" : registered) + ", but this inspection was performed under " + dept.Name + ".\n\n" +
                    "Go Back to choose another name, or Proceed Anyway to record cross-department work. Proceeding is recorded on the inspection and in the bbtech Inspection Hub.",
                    "Go Back", "Proceed Anyway");
                if (answer == 1)
                {
                    AppLog.Info("Finish inspection: department mismatch acknowledged (" + chosen.EmployeeId + " registered in " + registered + ", inspection department " + dept.Code + ")");
                    return FinishAttribution.Create(dir, dept, chosen, true, DateTime.UtcNow);
                }
            }
        }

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
            top.Children.Add(Ui.Text("Department: " + dept.Name + ". Choose your name.", 13, false, "TextMuted"));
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
            root.Children.Add(list);
            void Fill()
            {
                list.Items.Clear();
                string q = search.Text.Trim();
                foreach (var e in dir.ForFinish(dept.Code).Where(e => q.Length == 0 || e.Name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 || e.EmployeeId.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    var row = new StackPanel { Margin = new Thickness(4, 6, 4, 6) };
                    row.Children.Add(new TextBlock { Text = e.Name, FontWeight = FontWeights.SemiBold });
                    row.Children.Add(new TextBlock { Text = e.EmployeeId + " · " + (e.Departments.Count == 0 ? "no department" : dir.RegisteredDepartmentsText(e)) + (e.BelongsTo(dept.Code) ? "" : "  (other department)"), FontSize = 12, Opacity = 0.75 });
                    list.Items.Add(new ListBoxItem { Content = row, Tag = e });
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
