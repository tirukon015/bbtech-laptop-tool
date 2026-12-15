using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using BBTech.Core.Records;
using BBTech.Core.Storage;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// Departmental Work for a department whose workflow is CHECKLIST: the tasks the administrator published for it
    /// in the bbtech Inspection Hub, in order, each with instructions and the expected result. The employee marks each
    /// Pass, Fail or Not applicable (where allowed), adds comments where required, and finishes; the record is
    /// sealed on the USB (mode CHECKLIST) and backed up automatically.
    /// </summary>
    public sealed class ChecklistView : UserControl
    {
        private readonly MainWindow _shell;
        private readonly InspectionManager _mgr = new InspectionManager();
        private readonly List<ChecklistItem> _items;
        private readonly Dictionary<string, ChecklistAnswer> _answers = new Dictionary<string, ChecklistAnswer>(StringComparer.Ordinal);
        private readonly TextBlock _laptop = Ui.Text("Identifying this laptop…", 13, false, "TextMuted");
        private readonly TextBlock _problems = Ui.Text("", 13, false, "FailBrush");
        private readonly Button _finish = new Button { Content = "Finish inspection", MinWidth = 170, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
        private readonly DateTime _started = DateTime.UtcNow;
        private readonly Dictionary<string, ChecklistAnswer> _previous;
        private readonly string _deptName, _deptCode;
        private readonly TestDefinitionSet _defs;   // the configuration the employee saw is the one recorded

        /// <summary>True when the employee has answered or written something that is not saved yet.</summary>
        public bool HasAnswers => _answers.Values.Any(a => a.Status != TestStatus.NotTested || !string.IsNullOrWhiteSpace(a.Comment));
        public string DepartmentCode => _deptCode;

        /// <param name="previous">The same checklist from before a theme change: its answers are taken over.</param>
        public ChecklistView(MainWindow shell, ChecklistView previous = null)
        {
            _shell = shell;
            if (previous != null && previous._deptCode == (SettingsService.Store.SessionDepartmentCode ?? "")) { _previous = previous._answers; _started = previous._started; }
            var store = SettingsService.Store;
            _deptName = store.SessionDepartmentName ?? store.SessionDepartmentCode ?? "";
            _deptCode = store.SessionDepartmentCode ?? "";
            var defs = _defs = MasterDataService.TestDefinitions;
            _items = DepartmentChecklist.For(defs, store.SessionDepartmentCode);
            _finish.Style = Ui.St("PrimaryButton");
            _finish.Click += (s, e) => Finish();

            var sp = new StackPanel { Margin = new Thickness(24, 20, 24, 28), MaxWidth = 900, HorizontalAlignment = HorizontalAlignment.Left };
            sp.Children.Add(Ui.Text(string.IsNullOrWhiteSpace(_deptName) ? "Checklist" : _deptName + " checklist", 20, true));
            sp.Children.Add(Ui.Text("Checklist published in the bbtech Inspection Hub (test configuration version " + defs.Version + "). " +
                                    "Mandatory tasks must be answered before Finish; you choose who performed the work at Finish.", 13, false, "TextMuted"));
            sp.Children.Add(_laptop);
            if (_items.Count == 0)
                sp.Children.Add(Ui.Text("This department has no checklist yet. An administrator publishes it in the bbtech Inspection Hub (Departments → Checklist); it arrives at the next sync.", 14, false, "WarnBrush"));
            int n = 0;
            foreach (var item in _items) sp.Children.Add(Row(++n, item));
            sp.Children.Add(_problems);
            sp.Children.Add(_finish);
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
            Loaded += async (s, e) => await Identify();
            Refresh();
        }

        private async Task Identify()
        {
            try
            {
                var readiness = await _mgr.InitializeAsync();
                var d = _mgr.Detection;
                _laptop.Text = d == null ? "This laptop could not be identified: " + readiness
                    : "Laptop: " + string.Join(" ", new[] { d.Brand, d.Model }.Where(x => !string.IsNullOrWhiteSpace(x))) + " · serial " + (string.IsNullOrWhiteSpace(d.System?.SerialNumber) ? "not reported" : d.System.SerialNumber);
                _laptop.Foreground = Ui.Res(d == null ? "WarnBrush" : "TextMuted");
            }
            catch (Exception ex)
            {
                AppLog.Warn("Checklist: laptop identification failed", ex);
                _laptop.Text = "This laptop could not be identified: " + ex.Message;
                _laptop.Foreground = Ui.Res("WarnBrush");
            }
            Refresh();
        }

        private UIElement Row(int number, ChecklistItem item)
        {
            ChecklistAnswer before = null;
            _previous?.TryGetValue(item.Id, out before);
            var answer = before ?? new ChecklistAnswer { TestId = item.Id };
            _answers[item.Id] = answer;
            var sp = new StackPanel();
            var head = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Res("TextPrimary") };
            head.Text = number + ". " + item.Definition.Name + (item.Mandatory ? "" : "  (optional)");
            sp.Children.Add(head);
            if (!string.IsNullOrWhiteSpace(item.Definition.Instructions)) sp.Children.Add(Ui.Text(item.Definition.Instructions, 13, false, "TextSecondary"));
            if (!string.IsNullOrWhiteSpace(item.Definition.ExpectedResult)) sp.Children.Add(Ui.Text("Expected: " + item.Definition.ExpectedResult, 13, false, "TextMuted"));
            var choices = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 6) };
            var comment = new TextBox { FontSize = 13, Padding = new Thickness(6, 4, 6, 4), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 30, MaxLength = 1000,
                                        ToolTip = CommentLabel(item.Definition.EvidenceRequirement) };
            System.Windows.Automation.AutomationProperties.SetName(comment, item.Definition.Name + ": " + CommentLabel(item.Definition.EvidenceRequirement));
            var options = new List<(string Label, string Status)> { ("Pass", TestStatus.Pass), ("Fail", TestStatus.Fail) };
            if (item.SkipAllowed) options.Add(("Not applicable", TestStatus.Skipped));
            foreach (var o in options)
            {
                var rb = new RadioButton { Content = o.Label, GroupName = "c_" + item.Id, Margin = new Thickness(0, 0, 18, 0), Foreground = Ui.Res("TextPrimary"), FontSize = 14 };
                string status = o.Status;
                rb.IsChecked = answer.Status == status;   // before the handler: restoring is not a new answer
                rb.Checked += (s, e) => { answer.Status = status; answer.AnsweredAtUtc = DateTime.UtcNow; Refresh(); };
                choices.Children.Add(rb);
            }
            comment.Text = answer.Comment ?? "";
            comment.TextChanged += (s, e) => { answer.Comment = comment.Text; Refresh(); };
            sp.Children.Add(choices);
            sp.Children.Add(Ui.Text(CommentLabel(item.Definition.EvidenceRequirement), 12, false, "TextMuted"));
            sp.Children.Add(comment);
            return new Border { BorderBrush = Ui.Res("CardBorder"), BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 14, 0, 14), Child = sp };
        }

        private void Refresh()
        {
            var problems = DepartmentChecklist.Problems(_items, _answers.Values);
            if (_mgr.Detection == null) problems.Insert(0, "Waiting for the laptop to be identified.");
            // With no checklist the notice above already says so; it is not repeated in red.
            _problems.Text = _items.Count == 0 ? "" : string.Join("\n", problems);
            _finish.IsEnabled = problems.Count == 0;
        }

        private void Finish()
        {
            var owner = Window.GetWindow(this);
            var problems = DepartmentChecklist.Problems(_items, _answers.Values);
            if (problems.Count > 0) { Refresh(); return; }
            var performedBy = FinishInspection.Ask(owner);
            if (performedBy == null) return;   // Go back: nothing is saved
            var (inspection, results) = DepartmentChecklist.BuildRecords(_items, _answers.Values, _deptCode, _mgr.Device?.DeviceId ?? "", _started, DateTime.UtcNow, AppPaths.Version);
            var stored = PlatformRecordService.SealAndSave(inspection, results, _mgr.Detection, _mgr.LatestInventory(), SettingsService.Store.CurrentOperator,
                                                           InspectionMode.Checklist, _deptName, null, performedBy, _defs);
            if (stored == null)
            {
                Dialogs.Info(owner, "Not saved", "The inspection could not be saved on the USB. See the log; nothing was sent.");
                return;
            }
            AppLog.Info("Departmental checklist saved for " + _deptName + " (" + results.Count + " answers)");
            Dialogs.Info(owner, "Saved", "The inspection is saved on this USB and will be backed up to the bbtech Inspection Hub automatically.");
            _shell.InspectionFinished();
        }
    
        private static string CommentLabel(string evidence) =>
            evidence == EvidenceRequirement.CommentAlways ? "Comment (required)"
            : evidence == EvidenceRequirement.CommentOnFail ? "Comment (required when it fails)"
            : "Comment (optional)";
    }
}
