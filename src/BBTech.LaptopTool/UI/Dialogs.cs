using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BBTech.Core.Settings;

namespace BBTech.LaptopTool.UI
{
    /// <summary>Small, consistently styled dialogs (code-built; mouse/touch friendly).</summary>
    public static class Dialogs
    {
        private static Brush Res(string k) => (Brush)Application.Current.FindResource(k);
        private static Style St(string k) => (Style)Application.Current.FindResource(k);

        private static Window Frame(Window owner, string title, double width)
        {
            var w = new Window
            {
                Title = title,
                Width = Math.Min(width, SystemParameters.WorkArea.Width * 0.95),
                SizeToContent = SizeToContent.Height,
                MaxHeight = SystemParameters.WorkArea.Height * 0.95,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                FontFamily = new FontFamily("Segoe UI"),
                Background = Res("AppBackground"),
                Foreground = Res("TextPrimary"),
                Owner = owner,
            };
            w.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };   // same as closing: nothing is chosen
            return w;
        }

        private static TextBlock Text(string t, double size = 14, bool bold = false) =>
            new TextBlock { Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };

        /// <summary>Message with up to three buttons; returns the index of the clicked button, or -1 if closed.</summary>
        public static int Choice(Window owner, string title, string heading, string message, params string[] buttons)
        {
            var w = Frame(owner, title, 520);
            int result = -1;
            var sp = new StackPanel { Margin = new Thickness(22) };
            if (!string.IsNullOrEmpty(heading)) sp.Children.Add(Text(heading, 18, true));
            sp.Children.Add(Text(message));
            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            for (int i = 0; i < buttons.Length; i++)
            {
                int idx = i;
                // Enter confirms a plain message. With a real choice nothing is preselected, so Enter cannot decide by accident.
                var b = new Button { Content = buttons[i], Style = St(i == 0 ? "PrimaryButton" : "BaseButton"), Margin = new Thickness(8, 8, 0, 0), MinWidth = 100, MinHeight = 36, IsDefault = buttons.Length == 1 };
                b.Click += (s, e) => { result = idx; w.Close(); };
                row.Children.Add(b);
            }
            sp.Children.Add(row);
            w.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            w.ShowDialog();
            return result;
        }

        public static void Info(Window owner, string title, string message) => Choice(owner, title, null, message, "OK");

        /// <summary>Asks for a numeric PIN. Returns null if cancelled.</summary>
        public static string Pin(Window owner, string title, string prompt, string error = null)
        {
            var w = Frame(owner, title, 380);
            string result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text(prompt, 15, true));
            if (!string.IsNullOrEmpty(error)) { var e = Text(error, 13); e.Foreground = Res("FailBrush"); sp.Children.Add(e); }
            var box = new PasswordBox { FontSize = 20, Padding = new Thickness(8, 6, 8, 6), MaxLength = 12 };
            box.PreviewTextInput += (s, e) => e.Handled = !int.TryParse(e.Text, out _);
            sp.Children.Add(box);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var ok = new Button { Content = "OK", Style = St("PrimaryButton"), MinWidth = 90, IsDefault = true };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (s, e) => { result = box.Password; w.Close(); };
            cancel.Click += (s, e) => w.Close();
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { result = box.Password; w.Close(); } };
            row.Children.Add(ok);
            row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => box.Focus();
            w.ShowDialog();
            return result;
        }

        /// <summary>Asks for one line of text. Returns null if cancelled.</summary>
        public static string TextInput(Window owner, string title, string prompt)
        {
            var w = Frame(owner, title, 460);
            string result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text(prompt, 14, true));
            var box = new TextBox { FontSize = 18, Padding = new Thickness(8, 6, 8, 6), MaxLength = 40, CharacterCasing = CharacterCasing.Upper, FontFamily = new FontFamily("Consolas") };
            sp.Children.Add(box);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var ok = new Button { Content = "OK", Style = St("PrimaryButton"), MinWidth = 90, IsDefault = true };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (s, e) => { result = box.Text; w.Close(); };
            cancel.Click += (s, e) => w.Close();
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => box.Focus();
            w.ShowDialog();
            return result;
        }

        /// <summary>Add/edit operator. Returns (name, role) or null.</summary>
        public static Tuple<string, string> Operator(Window owner, string title, string name = "", string role = "QC")
        {
            var w = Frame(owner, title, 420);
            Tuple<string, string> result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text("Name", 13, true));
            var nameBox = new TextBox { Text = name, FontSize = 15, Padding = new Thickness(6, 4, 6, 4), MaxLength = 60 };
            sp.Children.Add(nameBox);
            sp.Children.Add(new Border { Height = 10 });
            sp.Children.Add(Text("Role", 13, true));
            var roleBox = new ComboBox { IsEditable = true, Text = role, FontSize = 15 };
            foreach (var r in new[] { "QC", "Senior QC", "E-commerce", "Technician" }) roleBox.Items.Add(r);
            sp.Children.Add(roleBox);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var ok = new Button { Content = "Save", Style = St("PrimaryButton"), MinWidth = 90 };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (s, e) => { result = Tuple.Create(nameBox.Text.Trim(), roleBox.Text.Trim()); w.Close(); };
            cancel.Click += (s, e) => w.Close();
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => nameBox.Focus();
            w.ShowDialog();
            return result;
        }

        public sealed class OperatorProfileResult
        {
            public string Name { get; set; }
            public string Role { get; set; }
            public System.Collections.Generic.List<string> Departments { get; set; } = new System.Collections.Generic.List<string>();
            public System.Collections.Generic.List<string> Permissions { get; set; } = new System.Collections.Generic.List<string>();
        }

        public static OperatorProfileResult OperatorProfile(Window owner, string title, Core.Settings.OperatorRecord existing = null)
        {
            var w = Frame(owner, title, 500);
            OperatorProfileResult result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };

            sp.Children.Add(Text("Technician Name", 13, true));
            var nameBox = new TextBox
            {
                Text = existing?.Name ?? "",
                FontSize = 15,
                Padding = new Thickness(6, 4, 6, 4),
                MaxLength = 60
            };
            sp.Children.Add(nameBox);
            sp.Children.Add(new Border { Height = 10 });

            sp.Children.Add(Text("Role", 13, true));
            var roleBox = new ComboBox { IsEditable = true, Text = existing?.Role ?? "Technician", FontSize = 14 };
            foreach (var r in new[] { "Technician", "QC Inspector", "E-Commerce Specialist", "Admin / Co-Founder", "Super Admin" })
                roleBox.Items.Add(r);
            sp.Children.Add(roleBox);
            sp.Children.Add(new Border { Height = 14 });

            sp.Children.Add(Text("Assigned Departments", 13, true));
            var deptPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 10) };
            var deptBoxes = new System.Collections.Generic.Dictionary<string, CheckBox>();
            foreach (var d in new[] { "Hardware", "QC", "Software", "E-Commerce" })
            {
                bool isChecked = existing != null && existing.Departments != null && existing.Departments.Contains(d);
                var cb = new CheckBox { Content = d, IsChecked = isChecked, Margin = new Thickness(0, 0, 14, 6), FontSize = 13 };
                deptBoxes[d] = cb;
                deptPanel.Children.Add(cb);
            }
            sp.Children.Add(deptPanel);

            sp.Children.Add(Text("Permissions", 13, true));
            var permPanel = new WrapPanel { Margin = new Thickness(0, 4, 0, 14) };
            var permBoxes = new System.Collections.Generic.Dictionary<string, CheckBox>();
            foreach (var p in new[] { "Hardware Testing", "QC Inspection", "Software Tools", "E-Commerce", "ALL" })
            {
                bool isChecked = existing != null && existing.Permissions != null && existing.Permissions.Contains(p);
                var cb = new CheckBox { Content = p, IsChecked = isChecked, Margin = new Thickness(0, 0, 14, 6), FontSize = 13 };
                permBoxes[p] = cb;
                permPanel.Children.Add(cb);
            }
            sp.Children.Add(permPanel);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var ok = new Button { Content = "Save Profile", Style = St("PrimaryButton"), MinWidth = 110 };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };

            ok.Click += (s, e) =>
            {
                string name = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    Info(w, "Validation", "Please enter a profile name.");
                    return;
                }

                var depts = deptBoxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
                var perms = permBoxes.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();

                result = new OperatorProfileResult
                {
                    Name = name,
                    Role = roleBox.Text.Trim(),
                    Departments = depts,
                    Permissions = perms
                };
                w.Close();
            };

            cancel.Click += (s, e) => w.Close();
            row.Children.Add(ok);
            row.Children.Add(cancel);
            sp.Children.Add(row);

            w.Content = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            w.Loaded += (s, e) => nameBox.Focus();
            w.ShowDialog();
            return result;
        }

        /// <summary>
        /// "Add More Tests" for the built-in tests: choose additional tests (required tests are always included and not listed).
        /// choices: (test, name, description, currently selected). Returns the chosen tests, or null if cancelled.
        /// </summary>
        public static System.Collections.Generic.HashSet<Core.Testing.HardwareTest> SelectTests(Window owner,
            System.Collections.Generic.IList<Tuple<Core.Testing.HardwareTest, string, string, bool>> choices)
        {
            var chosen = SelectTestIds(owner, choices.Select(c => Tuple.Create(c.Item1.ToString(), c.Item2, c.Item3, c.Item4)).ToList());
            if (chosen == null) return null;
            return new System.Collections.Generic.HashSet<Core.Testing.HardwareTest>(choices.Where(c => chosen.Contains(c.Item1.ToString())).Select(c => c.Item1));
        }

        /// <summary>
        /// "Add More Tests": tick the tests to add to this inspection. choices: (test id, name, description, currently
        /// ticked). Returns the ticked ids, or null if cancelled. It only chooses what is shown; it records nothing.
        /// </summary>
        public static System.Collections.Generic.HashSet<string> SelectTestIds(Window owner,
            System.Collections.Generic.IList<Tuple<string, string, string, bool>> choices, string intro = null)
        {
            var w = Frame(owner, "Add More Tests", 520);
            System.Collections.Generic.HashSet<string> result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text("Add More Tests", 18, true));
            sp.Children.Add(Text(intro ?? "The required tests are always part of the inspection. Tick the extra tests to run on this laptop. Results already recorded are kept."));

            var boxes = new System.Collections.Generic.List<Tuple<CheckBox, string>>();
            var list = new StackPanel();
            foreach (var c in choices)
            {
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = c.Item2, FontSize = 15, FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrEmpty(c.Item3)) content.Children.Add(new TextBlock { Text = c.Item3, FontSize = 12, Foreground = Res("TextMuted"), TextWrapping = TextWrapping.Wrap });
                var cb = new CheckBox { Content = content, IsChecked = c.Item4, Margin = new Thickness(0, 4, 0, 6), VerticalContentAlignment = VerticalAlignment.Top };
                System.Windows.Automation.AutomationProperties.SetName(cb, c.Item2);
                boxes.Add(Tuple.Create(cb, c.Item1));
                list.Children.Add(cb);
            }
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height * 0.55), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

            var quick = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var allBtn = new Button { Content = "Select all", Style = St("LinkButton") };
            var noneBtn = new Button { Content = "Clear", Style = St("LinkButton") };
            allBtn.Click += (s, e) => boxes.ForEach(b => b.Item1.IsChecked = true);
            noneBtn.Click += (s, e) => boxes.ForEach(b => b.Item1.IsChecked = false);
            quick.Children.Add(allBtn); quick.Children.Add(noneBtn);
            sp.Children.Add(quick);

            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
            var ok = new Button { Content = "Add to inspection", Style = St("PrimaryButton"), MinWidth = 140, IsDefault = true };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            ok.Click += (s, e) =>
            {
                result = new System.Collections.Generic.HashSet<string>(boxes.Where(b => b.Item1.IsChecked == true).Select(b => b.Item2));
                w.Close();
            };
            cancel.Click += (s, e) => w.Close();
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.ShowDialog();
            return result;
        }

        /// <summary>
        /// Asks for one line of ordinary text (the name of a new test). <paramref name="check"/> returns why the text
        /// cannot be used, or null; the reason is shown and the window stays open. Returns null if cancelled.
        /// </summary>
        public static string Line(Window owner, string title, string heading, string message, string action, int maxLength, Func<string, string> check = null)
        {
            var w = Frame(owner, title, 480);
            string result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text(heading, 18, true));
            if (!string.IsNullOrEmpty(message)) sp.Children.Add(Text(message));
            var box = new TextBox { FontSize = 15, Padding = new Thickness(8, 6, 8, 6), MaxLength = maxLength };
            System.Windows.Automation.AutomationProperties.SetName(box, heading);
            sp.Children.Add(box);
            var problem = Text("", 13);
            problem.Foreground = Res("FailBrush"); problem.Margin = new Thickness(0, 6, 0, 0); problem.Visibility = Visibility.Collapsed;
            sp.Children.Add(problem);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var ok = new Button { Content = action, Style = St("PrimaryButton"), MinWidth = 120, IsDefault = true };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            ok.Click += (s, e) =>
            {
                string why = check?.Invoke(box.Text);
                if (why != null) { problem.Text = why; problem.Visibility = Visibility.Visible; box.Focus(); return; }
                result = box.Text; w.Close();
            };
            cancel.Click += (s, e) => w.Close();
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => box.Focus();
            w.ShowDialog();
            return result;
        }

        /// <summary>
        /// Chooses one of several named things with one button each (the department to continue in). options: (name,
        /// what it is). Returns the index, or -1 if cancelled.
        /// </summary>
        public static int Pick(Window owner, string title, string heading, string message, System.Collections.Generic.IList<Tuple<string, string>> options)
        {
            var w = Frame(owner, title, 480);
            int result = -1;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text(heading, 18, true));
            if (!string.IsNullOrEmpty(message)) sp.Children.Add(Text(message));
            var list = new StackPanel();
            for (int i = 0; i < options.Count; i++)
            {
                int index = i;
                var content = new StackPanel();
                content.Children.Add(new TextBlock { Text = options[i].Item1, FontSize = 15, FontWeight = FontWeights.SemiBold });
                if (!string.IsNullOrEmpty(options[i].Item2)) content.Children.Add(new TextBlock { Text = options[i].Item2, FontSize = 12, Foreground = Res("TextMuted"), TextWrapping = TextWrapping.Wrap });
                var b = new Button { Content = content, Style = St("BaseButton"), HorizontalContentAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 0, 0, 8) };
                System.Windows.Automation.AutomationProperties.SetName(b, options[i].Item1);
                b.Click += (s, e) => { result = index; w.Close(); };
                list.Children.Add(b);
            }
            sp.Children.Add(new ScrollViewer { Content = list, MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height * 0.55), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0), IsCancel = true };
            cancel.Click += (s, e) => w.Close();
            sp.Children.Add(cancel);
            w.Content = sp;
            w.ShowDialog();
            return result;
        }

        public sealed class NetworkInput
        {
            public string Ssid; public WifiSecurity Security; public string Password; public bool Hidden;
        }

        /// <summary>Add/edit a managed Wi-Fi network. The password is never shown unless the admin ticks "Show".</summary>
        public static NetworkInput Network(Window owner, string title, WifiNetwork existing)
        {
            var w = Frame(owner, title, 460);
            NetworkInput result = null;
            var sp = new StackPanel { Margin = new Thickness(22) };
            sp.Children.Add(Text("Network name (SSID)", 13, true));
            var ssid = new TextBox { Text = existing?.Ssid ?? "", FontSize = 15, Padding = new Thickness(6, 4, 6, 4), MaxLength = 32 };
            sp.Children.Add(ssid);
            sp.Children.Add(new Border { Height = 10 });
            sp.Children.Add(Text("Security", 13, true));
            var sec = new ComboBox { FontSize = 15 };
            sec.Items.Add("WPA2-Personal"); sec.Items.Add("WPA3-Personal"); sec.Items.Add("Open (no password)");
            sec.SelectedIndex = existing == null ? 0 : (int)existing.Security;
            sp.Children.Add(sec);
            sp.Children.Add(new Border { Height = 10 });
            sp.Children.Add(Text(existing == null ? "Password" : "Password (leave empty to keep the current one)", 13, true));
            var pw = new PasswordBox { FontSize = 15, Padding = new Thickness(6, 4, 6, 4), MaxLength = 64 };
            var pwPlain = new TextBox { FontSize = 15, Padding = new Thickness(6, 4, 6, 4), MaxLength = 64, Visibility = Visibility.Collapsed };
            sp.Children.Add(pw); sp.Children.Add(pwPlain);
            var show = new CheckBox { Content = "Show password while typing" };
            show.Checked += (s, e) => { pwPlain.Text = pw.Password; pw.Visibility = Visibility.Collapsed; pwPlain.Visibility = Visibility.Visible; };
            show.Unchecked += (s, e) => { pw.Password = pwPlain.Text; pwPlain.Visibility = Visibility.Collapsed; pw.Visibility = Visibility.Visible; pwPlain.Text = ""; };
            sp.Children.Add(show);
            var hidden = new CheckBox { Content = "Hidden network (does not broadcast its name)", IsChecked = existing?.Hidden == true };
            sp.Children.Add(hidden);
            var err = Text("", 13); err.Foreground = Res("FailBrush");
            sp.Children.Add(err);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var ok = new Button { Content = "Save", Style = St("PrimaryButton"), MinWidth = 90 };
            var cancel = new Button { Content = "Cancel", Style = St("BaseButton"), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
            ok.Click += (s, e) =>
            {
                string password = show.IsChecked == true ? pwPlain.Text : pw.Password;
                var security = (WifiSecurity)Math.Max(0, sec.SelectedIndex);
                if (password.Length == 0 && existing != null && existing.Security == security) password = existing.Password; // keep
                string v = Core.Wifi.WlanProfileXml.Validate(ssid.Text, security, password);
                if (v != null) { err.Text = v; return; }
                result = new NetworkInput { Ssid = ssid.Text, Security = security, Password = password, Hidden = hidden.IsChecked == true };
                w.Close();
            };
            cancel.Click += (s, e) => w.Close();
            row.Children.Add(ok); row.Children.Add(cancel);
            sp.Children.Add(row);
            w.Content = sp;
            w.Loaded += (s, e) => ssid.Focus();
            w.ShowDialog();
            return result;
        }
    }
}
