using System;
using BBTech.Core.Records;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using BBTech.Core.Export;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Parsing;
using BBTech.LaptopTool.Detect;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.Tools;

namespace BBTech.LaptopTool.UI.Views
{
    public partial class DetectView : UserControl
    {
        private DetectionResult _result;
        private bool _busy;

        public DetectView()
        {
            InitializeComponent();
            AuditButton.IsEnabled = FreePcAuditTool.IsAvailable;
            BivButton.IsEnabled = BatteryInfoViewTool.IsAvailable;
            HdsButton.IsEnabled = HdSentinelTool.IsAvailable;
            if (!FreePcAuditTool.IsAvailable) AuditButton.ToolTip = "Free PC Audit is not available in this build.";
            if (!BatteryInfoViewTool.IsAvailable) BivButton.ToolTip = "BatteryInfoView is not available in this build.";
            if (!HdSentinelTool.IsAvailable) HdsButton.ToolTip = "HD Sentinel is not available in this build.";
            SetActionsEnabled(false);
            // The permission to send to ITMS can change at any sync: the button follows it while this screen is shown.
            Action itmsChanged = () => Dispatcher.BeginInvoke(new Action(ShowItmsPermission));
            Loaded += (s, e) => { ItmsService.Changed -= itmsChanged; ItmsService.Changed += itmsChanged; ShowItmsPermission(); };
            Unloaded += (s, e) => ItmsService.Changed -= itmsChanged;
            ApplyLayout(ActualWidth > 0 ? ActualWidth : 1180);
            SizeChanged += (s, e) => ApplyLayout(e.NewSize.Width);
        }

        /// <summary>Adapts the layout to the available width (small laptops, DPI scaling).</summary>
        private void ApplyLayout(double width) => FieldGrid.Columns = width >= 1040 ? 5 : width >= 700 ? 3 : 2;

        private void Export_Click(object sender, RoutedEventArgs e) => ExportPopup.IsOpen = !ExportPopup.IsOpen;

        /// <summary>The earlier inspections of this laptop are read by themselves after detection; this brings them into view.</summary>
        private void History_Click(object sender, RoutedEventArgs e)
        {
            if (HistoryBox.Visibility == Visibility.Visible) HistoryBox.BringIntoView();
            else Dialogs.Info(Window.GetWindow(this), "History", _result == null ? "The laptop is still being detected." : "No earlier inspection of this laptop was found on this laptop or this USB.");
        }

        /// <summary>
        /// An inspection is saved on the test screens, under a department and the employee who did the work; DETECT only
        /// reads the laptop. This opens TEST for the laptop just detected.
        /// </summary>
        /// <summary>For DETECT shown inside a department's work screen, where "Start inspection" has no meaning.</summary>
        public void HideStartInspection() => InspectButton.Visibility = Visibility.Collapsed;

        private void Inspect_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.ShowTest();

        /// <summary>For the screen check only: shows a result without reading the hardware, with every detail opened or closed.</summary>
        public void ShowSample(DetectionResult r, bool expanded, bool itmsNotEnabled = false)
        {
            _previewItmsOff = itmsNotEnabled;
            _result = r;
            Render(r);
            SetActionsEnabled(true);
            if (expanded) foreach (var e in DetailsLeft.Children.OfType<Border>().Select(x => x.Child).OfType<Expander>()) e.IsExpanded = true;
        }

        public async void StartDetection()
        {
            if (_busy) return;
            _busy = true;
            Notice.Visibility = Visibility.Collapsed;
            Overlay.Visibility = Visibility.Visible;
            SetActionsEnabled(false);
            RescanButton.IsEnabled = false;
            try
            {
                var progress = new Progress<string>(s => ProgressText.Text = s);
                _result = await HardwareDetector.DetectAsync(progress);
                DetectionSession.Set(_result); // shared with TEST (report name + header)
                Render(_result);
                _ = LoadHistoryAsync(_result); // automatic: no manual search, no serial typing
                SetActionsEnabled(true);
            }
            catch (Exception ex)
            {
                AppLog.Error("Detection failed", ex);
                SubTitle.Text = "Detection could not be completed. See logs\\app.log for details.";
            }
            finally
            {
                Overlay.Visibility = Visibility.Collapsed;
                RescanButton.IsEnabled = true;
                _busy = false;
            }
        }

        private void SetActionsEnabled(bool on)
        {
            JsonButton.IsEnabled = on;
            CsvButton.IsEnabled = on;
            ExportButton.IsEnabled = on;
            CopyButton.IsEnabled = on;
            _actionsOn = on;
            QrButton.IsEnabled = on;
            ShowItmsPermission();
        }

        private bool _actionsOn, _previewItmsOff;

        /// <summary>
        /// 2.12.1: a USB without the ITMS permission has no Send to ITMS button, and the
        /// screen says so. Everything else on this screen works as before.
        /// </summary>
        private void ShowItmsPermission()
        {
            bool off = _previewItmsOff;   // only the screen check sets this; the program asks the permission it holds
            if (!off) try { off = ItmsService.Authorization.SubmissionNotEnabled; } catch (Exception) { }
            ItmsButton.IsEnabled = _actionsOn && !off;
            ItmsButton.Visibility = off ? Visibility.Collapsed : Visibility.Visible;   // without the permission there is no button at all
            ItmsNote.Visibility = off ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Render(DetectionResult r)
        {
            SubTitle.Text = "Detected " + DisplayFormat.DateTime(r.DetectedAt);

            string fullName = ModelParser.BuildFullName(r);
            FullNameValue.Text = string.IsNullOrEmpty(fullName) ? "This laptop" : fullName;
            FullNameBox.Visibility = string.IsNullOrEmpty(fullName) ? Visibility.Collapsed : Visibility.Visible;
            string serial = r.System?.SerialNumber;
            if (!string.IsNullOrWhiteSpace(serial) && !BrandCatalog.IsPlaceholder(serial)) SubTitle.Text = "Serial " + serial + "  ·  " + SubTitle.Text;

            FieldGrid.Children.Clear();
            // Each value is its own field. Where ITMS names a field differently, the ITMS name is shown beside the label,
            // so nothing sent to ITMS changed: only the wording on this screen.
            AddField("Brand", r.Brand);
            AddField("Product Family", r.Model, hint: "ITMS: Model");
            AddField("Model", r.ModelNumber, hint: "ITMS: Model Number", dashWhenUnknown: true);
            string modelGeneration = BBTech.Core.Parsing.ModelGeneration.From(r.ModelNumber);
            if (modelGeneration.Length > 0) AddField("Generation", modelGeneration, hint: "of the model");
            AddField("Processor", r.Cpu, hint: "ITMS: CPU");
            AddField("Processor Generation", r.Generation, hint: "ITMS: Generation");
            AddField("RAM", r.Ram);
            var internalDrives = r.StorageDevices.Where(d => !d.IsExternal).ToList();
            // The Windows system disk (by evidence) when known; see StorageOrdering.
            var primeDrive = BBTech.Core.Storage.StorageOrdering.Primary(r.StorageDevices);
            AddField("Storage", internalDrives.Count > 1 ? string.Join("\n", internalDrives.Select(d => d.DisplayValue)) : r.Storage);
            AddField("Battery Health", r.BatteryHealth, BatteryAccent(r.Battery.HealthPercent));
            AddField("SSD Health", r.SsdHealth, SsdAccent(primeDrive), onSsdClick: async (tb) =>
            {
                try
                {
                    tb.Text = "Scanning…";
                    await SsdHealthEngine.InspectAsync(r, forceRefresh: true);
                    Render(r);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Manual SSD health re-scan failed", ex);
                }
            }, ssdTooltip: primeDrive != null
                ? $"{primeDrive.Model}\nStatus: {BBTech.Core.Storage.SsdHealthStatusText.Normalize(primeDrive.HealthAssessment)}" +
                  (primeDrive.HealthPercent.HasValue ? $" {primeDrive.HealthPercent}%" : "") +
                  $"\nSource: {(string.IsNullOrWhiteSpace(primeDrive.HealthSource) ? "not read" : primeDrive.HealthSource)}\nClick to re-scan SSD Health"
                : null);

            WarningsList.ItemsSource = r.Warnings;
            WarningsBox.Visibility = r.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            DetailsLeft.Children.Clear();
            DetailsLeft.Children.Clear();

            var s = r.System;
            var sysSection = Section("System", new[]
            {
                Row("Manufacturer (firmware)", s.RawManufacturer),
                Row("Model (firmware)", s.RawModel),
                Row("Product version", s.ProductVersion),
                Row("System family", s.SystemFamily),
                Row("Product code", s.ProductCode),
                Row("Serial number", s.SerialNumber),
                Row("Motherboard serial", s.BoardSerial),
                Row("System UUID", s.SystemUuid),
                Row("Asset tag", s.FirmwareAssetTag),
                Row("Chassis", s.ChassisType),
                Row("BIOS", s.BiosVersion),
                Row("Windows", s.OperatingSystem),
            });
            if (sysSection != null) DetailsLeft.Children.Add(sysSection);

            var procSection = Section("Processor", new[]
            {
                Row("Full name", r.CpuDetails.FullName),
                Row("Model code", r.CpuDetails.ModelCode),
                Row("Cores / threads", r.CpuDetails.Cores > 0 ? r.CpuDetails.Cores + " / " + r.CpuDetails.LogicalProcessors : ""),
                Row("Max clock", r.CpuDetails.MaxClockMhz > 0 ? (r.CpuDetails.MaxClockMhz / 1000.0).ToString("0.00") + " GHz" : ""),
            });
            if (procSection != null) DetailsLeft.Children.Add(procSection);

            // 2.13: memory in a fixed order. A value the laptop does not report says "Not reported"; it is not left out.
            var memRows = new List<UIElement>();
            if (!string.IsNullOrWhiteSpace(r.Ram))
                memRows.Add(Row("RAM", r.Ram + (r.Memory.FromModules ? "" : " (estimated from Windows)")));
            if (r.Memory.Modules != null && r.Memory.Modules.Count > 0)
            {
                string generation = HardwareFacts.MemoryGenerationOf(r.Memory);
                int speed = HardwareFacts.OperatingSpeedOf(r.Memory);
                memRows.Add(Row("Memory modules", HardwareFacts.ModulesLabel(r.Memory)));
                memRows.Add(Row("Generation", HardwareFacts.OrNotReported(generation)));
                memRows.Add(Row("Speed", speed > 0 ? HardwareFacts.SpeedLabel(r.Memory.Modules.First(m => m.SpeedMhz == speed)) : r.Memory.Modules.Any(m => m.SpeedMhz > 0) ? "Different per module (see below)" : HardwareFacts.NotReported));
                memRows.Add(Row("Slots used", HardwareFacts.SlotsLabel(r.Memory)));
                memRows.Add(Row("Empty slots", r.Memory.EmptySlots.HasValue ? r.Memory.EmptySlots.Value.ToString() : HardwareFacts.NotReported));
                for (int i = 0; i < r.Memory.Modules.Count; i++)
                {
                    var m = r.Memory.Modules[i];
                    memRows.Add(Row("Module " + (i + 1) + (m.Slot.Length > 0 ? " (" + m.Slot + ")" : ""),
                        CapacityFormatter.FormatRamFromModules(m.CapacityBytes) + ", " + HardwareFacts.OrNotReported(m.Type) + ", " + HardwareFacts.SpeedLabel(m)));
                    memRows.Add(Row("  Manufacturer, part number", HardwareFacts.OrNotReported(m.Manufacturer) + ", " + HardwareFacts.OrNotReported(m.PartNumber)));
                }
            }
            else if (!string.IsNullOrWhiteSpace(r.Ram))
            {
                memRows.Add(Row("Memory modules", "Not reported by this laptop (generation, speed and slots unknown)"));
            }
            var memSection = Section("Memory", memRows.ToArray());
            if (memSection != null) DetailsLeft.Children.Add(memSection);

            if (r.Gpus != null && r.Gpus.Count > 0)
            {
                var gpuRows = r.Gpus.Select((g, i) => Row(r.Gpus.Count > 1 ? "GPU " + (i + 1) : "GPU",
                    g.Name + (!string.IsNullOrEmpty(g.DedicatedVramLabel) ? "  ·  " + g.DedicatedVramLabel : "") +
                    (!string.IsNullOrEmpty(g.DriverVersion) ? "  ·  Driver: " + g.DriverVersion : ""))).ToArray();
                var gpuSection = Section("Graphics", gpuRows);
                if (gpuSection != null) DetailsLeft.Children.Add(gpuSection);
            }

            // One block per drive, one value per row. A value the drive did not report is said to be not reported;
            // nothing is estimated or filled in.
            const string notReported = "Not reported by this drive";
            for (int di = 0; di < r.StorageDevices.Count; di++)
            {
                var d = r.StorageDevices[di];
                string status = BBTech.Core.Storage.SsdHealthStatusText.Normalize(!string.IsNullOrEmpty(d.HealthAssessment) ? d.HealthAssessment : d.WindowsHealth);
                var rows = new List<UIElement>
                {
                    Row("Storage device " + (di + 1), d.DisplayValue + (d.IsSystemDisk == true ? " (Windows disk)" : "") + (d.IsExternal ? " (external)" : "")),
                    Row("Interface", HardwareFacts.OrNotReported(d.InterfaceOrBus)),
                    Row("Type", HardwareFacts.OrNotReported(d.Kind)),
                    Row("Manufacturer", HardwareFacts.OrNotReported(d.Manufacturer)),
                    Row("Model", HardwareFacts.OrNotReported(d.Model)),
                    Row("Serial number", d.SerialNumber),
                    Row("Firmware", d.FirmwareVersion),
                    Row("Health", d.HealthPercent.HasValue ? d.HealthPercent + "%" : notReported),
                    Row("Status", string.IsNullOrWhiteSpace(status) ? "Not read" : status),
                    Row("Wear (life used)", d.WearPercentUsed.HasValue ? d.WearPercentUsed + "%" : notReported),
                    Row("Remaining life", d.WearPercentUsed.HasValue ? Math.Max(0, 100 - d.WearPercentUsed.Value) + "%" : notReported),
                    Row("Power-on time", !string.IsNullOrEmpty(d.PowerOnTime) ? d.PowerOnTime : d.PowerOnHours.HasValue ? d.PowerOnHours + " hours" : notReported),
                    Row("Temperature", !string.IsNullOrEmpty(d.Temperature) ? BBTech.Core.Storage.ReportText.FixDegree(d.Temperature) : d.TemperatureC.HasValue ? d.TemperatureC + " \u00B0C" : notReported),
                    d.PerformancePercent.HasValue ? Row("Performance", d.PerformancePercent + "%") : null,
                    Row("SMART status (Windows)", string.IsNullOrWhiteSpace(d.WindowsHealth) ? notReported : d.WindowsHealth),
                    Row("Source of the reading", string.IsNullOrWhiteSpace(d.HealthSource) ? "Not read" : d.HealthSource),
                    Row("Read at", DisplayFormat.DateTime(r.DetectedAt)),
                };
                var driveSection = Section(d.IsExternal ? "External drive" : r.StorageDevices.Count(x => !x.IsExternal) > 1 ? "Storage drive " + (di + 1) : "Storage drive (SSD health)", rows.Where(x => x != null).ToArray());
                if (driveSection != null) DetailsLeft.Children.Add(driveSection);
            }

            var b = r.Battery;
            if (b.Present)
            {
                var batSection = Section("Battery", new[]
                {
                    Row("Health", r.BatteryHealth + (b.HealthPercent != null ? "  (exact " + b.HealthPercent.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%)" : "")),
                    Row("Wear", b.HealthPercent != null ? Math.Max(0, 100 - b.HealthPercent.Value).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "%" : ""),
                    Row("Design capacity", Mwh(b.DesignCapacityMWh)),
                    Row("Full charge capacity", Mwh(b.FullChargeCapacityMWh)),
                    Row("Current capacity", Mwh(b.CurrentCapacityMWh) + (b.ChargePercent != null ? "  (" + b.ChargePercent.Value.ToString("0") + "%)" : "")),
                    Row("Cycle count", b.CycleCount?.ToString()),
                    b.BatteryCount > 1 ? Row("Batteries", b.BatteryCount.ToString()) : null,
                    Row("Chemistry", b.Chemistry),
                    Row("Power state", b.PowerState),
                    Row("Source", b.Source),
                });
                if (batSection != null) DetailsLeft.Children.Add(batSection);
            }

            // Display, Windows and firmware, network: the same rows the work screens show.
            foreach (var g in HardwareOverview.Build(r).Groups)
            {
                string title = g.Title == "Graphics and display" ? "Display" : g.Title == "Windows and firmware" || g.Title == "Network" ? g.Title : null;
                if (title == null) continue;
                var groupSection = Section(title, g.Rows.Where(x => x.Available && !(title == "Display" && x.Label == "Graphics")).Select(x => Row(x.Label, x.Value)).ToArray());
                if (groupSection != null) DetailsLeft.Children.Add(groupSection);
            }
        }

        private static string Mwh(long? v) => v == null ? "" : v.Value.ToString("N0") + " mWh";

        private static Brush BatteryAccent(double? pct)
        {
            if (pct == null) return null;
            if (pct >= 80) return (Brush)Application.Current.FindResource("PassBrush");
            if (pct >= 60) return (Brush)Application.Current.FindResource("WarnBrush");
            return (Brush)Application.Current.FindResource("FailBrush");
        }

        private static Brush SsdAccent(StorageDevice d)
        {
            if (d == null) return null;
            if (d.HealthPercent.HasValue)
            {
                if (d.HealthPercent.Value >= 80) return (Brush)Application.Current.FindResource("PassBrush");
                if (d.HealthPercent.Value >= 50) return (Brush)Application.Current.FindResource("WarnBrush");
                return (Brush)Application.Current.FindResource("FailBrush");
            }
            // Parse accepts the six current labels and the older stored ones (OPTIMAL / GOOD / FAILED).
            var status = BBTech.Core.Storage.SsdHealthStatusText.Parse(d.HealthAssessment);
            if (status == BBTech.Core.Storage.SsdHealthStatus.Unknown) status = BBTech.Core.Storage.SsdHealthStatusText.Parse(d.WindowsHealth);
            if (status == BBTech.Core.Storage.SsdHealthStatus.Healthy)
                return (Brush)Application.Current.FindResource("PassBrush");
            if (status == BBTech.Core.Storage.SsdHealthStatus.Warning)
                return (Brush)Application.Current.FindResource("WarnBrush");
            if (status == BBTech.Core.Storage.SsdHealthStatus.Critical)
                return (Brush)Application.Current.FindResource("FailBrush");
            return null;
        }

        private void AddField(string label, string value, Brush accent = null, Func<TextBlock, Task> onSsdClick = null, string ssdTooltip = null, string hint = null, bool dashWhenUnknown = false)
        {
            bool isModelNumber = dashWhenUnknown;
            bool unknown = value == DetectionResult.Unknown || string.IsNullOrEmpty(value) || value == "-" || value == "—";
            var card = new Border { Background = Brushes.Transparent, Margin = new Thickness(0, 8, 16, 8) };
            if (!string.IsNullOrEmpty(ssdTooltip))
            {
                card.ToolTip = ssdTooltip;
            }
            if (onSsdClick != null)
            {
                card.Cursor = Cursors.Hand;
            }
            var sp = new StackPanel();

            // Header grid with label on left and hover-copy badge on right
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = label,
                Style = (Style)FindResource("FieldLabel"),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrEmpty(hint))
            {
                lbl.ToolTip = hint;   // the ITMS name of the field: said on request, not printed on every tile
                System.Windows.Automation.AutomationProperties.SetName(lbl, label);
            }
            Grid.SetColumn(lbl, 0);
            headerGrid.Children.Add(lbl);

            // Copy badge: pre-laid out with initial Opacity = 0 to ensure ZERO layout shift on hover
            bool isCopyable = IsCopyableValue(value);
            if (isCopyable)
            {
                var copyBadge = new Border
                {
                    Background = Brushes.Transparent,
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(6, 2, 6, 2),
                    Opacity = 0.0,
                    Cursor = Cursors.Hand,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Copy " + label
                };

                var badgePanel = new StackPanel { Orientation = Orientation.Horizontal };
                var copyIcon = new TextBlock
                {
                    FontFamily = (FontFamily)FindResource("IconFont"),
                    Text = "\uE8C8", // Copy icon
                    FontSize = 12,
                    Foreground = (Brush)FindResource("TextMuted"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                var copyText = new TextBlock
                {
                    Text = "Copy",
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = (Brush)FindResource("TextMuted"),
                    Margin = new Thickness(4, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                badgePanel.Children.Add(copyIcon);
                badgePanel.Children.Add(copyText);
                copyBadge.Child = badgePanel;

                DispatcherTimer badgeResetTimer = null;

                copyBadge.MouseEnter += (s, e) =>
                {
                    if (badgeResetTimer == null || !badgeResetTimer.IsEnabled)
                    {
                        copyBadge.Background = (Brush)FindResource("NeutralSoft");
                    }
                };
                copyBadge.MouseLeave += (s, e) =>
                {
                    if (badgeResetTimer == null || !badgeResetTimer.IsEnabled)
                    {
                        copyBadge.Background = Brushes.Transparent;
                    }
                };

                copyBadge.MouseLeftButtonUp += (s, e) =>
                {
                    e.Handled = true; // Crucial: prevent triggering onSsdClick or card click
                    string copyVal = (value ?? "").Trim();
                    if (!IsCopyableValue(copyVal)) return;

                    if (SafeSetClipboard(copyVal))
                    {
                        copyIcon.Text = "\uE73E"; // Checkmark
                        copyIcon.Foreground = (Brush)FindResource("PassBrush");
                        copyText.Text = "Copied";
                        copyText.Foreground = (Brush)FindResource("PassBrush");
                        copyBadge.Background = (Brush)FindResource("PassSoft");
                        copyBadge.Opacity = 1.0;

                        if (badgeResetTimer != null) badgeResetTimer.Stop();
                        badgeResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                        badgeResetTimer.Tick += (ts, te) =>
                        {
                            badgeResetTimer.Stop();
                            copyIcon.Text = "\uE8C8";
                            copyIcon.Foreground = (Brush)FindResource("TextMuted");
                            copyText.Text = "Copy";
                            copyText.Foreground = (Brush)FindResource("TextMuted");
                            copyBadge.Background = Brushes.Transparent;
                            if (!card.IsMouseOver)
                            {
                                copyBadge.Opacity = 0.0;
                            }
                        };
                        badgeResetTimer.Start();
                    }
                };

                card.MouseEnter += (s, e) =>
                {
                    if (badgeResetTimer == null || !badgeResetTimer.IsEnabled)
                    {
                        copyBadge.Opacity = 1.0;
                    }
                };
                card.MouseLeave += (s, e) =>
                {
                    if (badgeResetTimer == null || !badgeResetTimer.IsEnabled)
                    {
                        copyBadge.Opacity = 0.0;
                    }
                };

                Grid.SetColumn(copyBadge, 1);
                headerGrid.Children.Add(copyBadge);
            }

            sp.Children.Add(headerGrid);
            
            string displayText;
            Brush displayBrush;
            if (isModelNumber && unknown)
            {
                displayText = "—";
                displayBrush = (Brush)FindResource("TextMuted");
            }
            else if (unknown)
            {
                displayText = "Not available";
                displayBrush = (Brush)FindResource("NeutralBrush");
            }
            else
            {
                displayText = value;
                displayBrush = accent ?? (Brush)FindResource("TextPrimary");
            }

            var tb = new TextBlock
            {
                Text = displayText,
                FontSize = 16,
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 2, 0, 0),
                Foreground = displayBrush,
            };
            if (onSsdClick != null)
            {
                card.MouseLeftButtonUp += (s, e) => onSsdClick(tb);
            }
            sp.Children.Add(tb);
            card.Child = sp;
            FieldGrid.Children.Add(card);
        }

        /// <summary>One area of the details: a line with its most important value, opened on request.</summary>
        private Border Section(string title, UIElement[] rows)
        {
            var validRows = rows.Where(x => x != null).ToList();
            if (validRows.Count == 0) return null;

            string lead = validRows[0] is Grid first && first.Children.Count > 1 && first.Children[1] is TextBlock value ? value.Text : "";
            var header = new DockPanel();
            var name = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, MinWidth = 190 };
            DockPanel.SetDock(name, Dock.Left);
            header.Children.Add(name);
            header.Children.Add(new TextBlock { Text = lead, Style = (Style)FindResource("Muted"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
            var sp = new StackPanel { Margin = new Thickness(20, 4, 0, 10) };
            foreach (var r in validRows) sp.Children.Add(r);
            var expander = new Expander { Header = header, Content = sp };
            System.Windows.Automation.AutomationProperties.SetName(expander, title);
            return new Border { Child = expander, Padding = new Thickness(20, 6, 20, 6), BorderBrush = (Brush)FindResource("CardBorder"), BorderThickness = new Thickness(0, 0, 0, 1) };
        }

        private UIElement Row(string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value) || BrandCatalog.IsPlaceholder(value) ||
                value == "-" || value == "—" || value == "Unavailable" || value == "Not detected" || value == "None")
                return null;

            var g = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Muted") });
            var v = new TextBlock { Text = value, FontSize = 13 };
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
            return g;
        }

        private void Rescan_Click(object sender, RoutedEventArgs e) => StartDetection();

        private void Json_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null) return;
            var sealedRecord = PlatformRecordService.LatestFor(_result);
            if (sealedRecord == null) { Save("json", DetectionExporter.ToJson(_result)); return; }
            // The complete sealed record (same inspection id as the server, QR and ITMS), not a summary.
            var who = SettingsService.Store.CurrentOperator?.Name;
            string path = SaveNamed("inspection-" + sealedRecord.Record.InspectionId + "-r" + sealedRecord.Record.Revision + ".json",
                RecordHandover.ExportJson(sealedRecord, DateTime.UtcNow, who));
            if (path != null) PlatformRecordService.RecordEvent(sealedRecord.Record.InspectionId, DeliveryEventType.JsonExported, who, System.IO.Path.GetFileName(path));
        }
        private void Csv_Click(object sender, RoutedEventArgs e) => Save("csv", DetectionExporter.ToCsv(_result));

        /// <summary>
        /// "Send to ITMS" opens the sending window. The laptop goes straight from this program to ITMS, and only while
        /// the Inspection Hub allows this USB to send. No inspection or QC result is needed first.
        /// </summary>
        private void Itms_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null || _busy) return;
            if (ItmsService.Authorization.SubmissionNotEnabled) { ShowItmsPermission(); return; }
            try { new ItmsSendWindow(_result) { Owner = Window.GetWindow(this) }.ShowDialog(); }
            catch (Exception ex)
            {
                AppLog.Warn("Send to ITMS window could not be opened: " + ex.Message);
                MessageBox.Show("The Send to ITMS window could not be opened. Nothing was sent. Please try again.", "Send to ITMS", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>2.15: "Final Testing before delivery" for the laptop that was just read. Nothing is sent by opening it.</summary>
        private void FinalTesting_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            (Window.GetWindow(this) as MainWindow)?.ShowFinalTesting();
        }

        private void QrCode_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null || _busy)
            {
                AppLog.Warn("[QR-Diag] QR Code button clicked, but _result is null or _busy=true.");
                return;
            }

            AppLog.Info($"[QR-Diag] Stage 0: QR Code button clicked on DetectView for device '{_result.Brand} {_result.Model}'. Initializing QrCodeWindow...");
            try
            {
                var sealedRecord = PlatformRecordService.LatestFor(_result);
                QrCodeWindow win;
                if (sealedRecord != null)
                {
                    var payload = RecordHandover.QrPayload(sealedRecord.Record);
                    var encoded = RecordHandover.Encode(payload);
                    string notice = "Inspection " + sealedRecord.Record.InspectionId + " (revision " + sealedRecord.Record.Revision + "), " +
                        payload.Bytes + " bytes, QR version " + encoded.Version + " (" + encoded.Size + "x" + encoded.Size + " modules). " +
                        "Not included: " + string.Join("; ", payload.Omitted) + ".";
                    win = new QrCodeWindow(_result, payload.Json, notice) { Owner = Window.GetWindow(this) };
                    PlatformRecordService.RecordEvent(sealedRecord.Record.InspectionId, DeliveryEventType.QrGenerated, SettingsService.Store.CurrentOperator?.Name);
                }
                else
                {
                    win = new QrCodeWindow(_result, null,
                        "No saved inspection for this laptop yet. This code carries detection data only, under a temporary id. " +
                        "If the inspection is saved and sent later, ITMS will receive it as a separate item.") { Owner = Window.GetWindow(this) };
                }
                win.ShowDialog();
            }
            catch (Exception ex)
            {
                AppLog.Error("[QR-Diag] Failed to open QrCodeWindow", ex);
                MessageBox.Show("Failed to open QR Code window: " + ex.Message, "QR Code Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Save(string ext, string content)
        {
            if (_result == null) return;
            try
            {
                string name = "detect_" + _result.DetectedAt.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + Safe(_result.Brand) + "_" + Safe(_result.Model) + "_" + Safe(_result.ModelNumber) + "." + ext;
                string path = Path.Combine(AppPaths.Ensure(AppPaths.ExportsDir), name);
                File.WriteAllText(path, content, new UTF8Encoding(false));
                NoticeText.Text = "Saved: " + path;
                Notice.Visibility = Visibility.Visible;
                AppLog.Info("Detection exported (" + ext + "): " + name);
            }
            catch (Exception ex)
            {
                AppLog.Error("Export failed", ex);
                MessageBox.Show("The file could not be saved. Check that the USB drive is not full or write-protected.", "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>Writes an export under a given file name; returns the path, or null when it could not be saved.</summary>
        private string SaveNamed(string name, string content)
        {
            try
            {
                string path = Path.Combine(AppPaths.Ensure(AppPaths.ExportsDir), name);
                File.WriteAllText(path, content, new UTF8Encoding(false));
                NoticeText.Text = "Saved: " + path;
                Notice.Visibility = Visibility.Visible;
                AppLog.Info("Inspection record exported: " + name);
                return path;
            }
            catch (Exception ex)
            {
                AppLog.Error("Export failed", ex);
                MessageBox.Show("The file could not be saved. Check that the USB drive is not full or write-protected.", "Export", MessageBoxButton.OK, MessageBoxImage.Warning);
                return null;
            }
        }

        private static string Safe(string s)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new string((s ?? "").Select(c => invalid.Contains(c) || c == ' ' ? '-' : c).ToArray());
            return clean.Length > 30 ? clean.Substring(0, 30) : clean;
        }

        private DispatcherTimer _fullNameCopyTimer;

        private void CopyFullName_Click(object sender, RoutedEventArgs e)
        {
            string fullName = FullNameValue?.Text;
            if (string.IsNullOrWhiteSpace(fullName)) return;

            if (SafeSetClipboard(fullName.Trim()))
            {
                CopyFullNameIcon.Text = "\uE73E"; // Checkmark
                CopyFullNameLabel.Text = "Copied!";
                CopyFullNameBtn.BorderBrush = (Brush)FindResource("PassBrush");

                if (_fullNameCopyTimer != null) _fullNameCopyTimer.Stop();
                _fullNameCopyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
                _fullNameCopyTimer.Tick += (s, ev) =>
                {
                    _fullNameCopyTimer.Stop();
                    CopyFullNameIcon.Text = "\uE8C8"; // Copy icon
                    CopyFullNameLabel.Text = "Copy Name";
                    CopyFullNameBtn.BorderBrush = (Brush)FindResource("CardBorder");
                };
                _fullNameCopyTimer.Start();
            }
        }

        private static bool SafeSetClipboard(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    Clipboard.SetDataObject(text, true);
                    return true;
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                    System.Threading.Thread.Sleep(30);
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Clipboard copy failed", ex);
                    return false;
                }
            }
            return false;
        }

        private static bool IsCopyableValue(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            string v = value.Trim();
            if (string.Equals(v, DetectionResult.Unknown, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(v, "Unknown", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(v, "Not detected", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(v, "Unavailable", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(v, "-", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(v, "—", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(v, "None", StringComparison.OrdinalIgnoreCase)) return false;
            if (BrandCatalog.IsPlaceholder(v)) return false;
            return true;
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            if (_result == null) return;
            var r = _result;
            string text = "Brand: " + r.Brand + "\r\nModel: " + r.Model + "\r\nModel Number: " + r.ModelNumber + "\r\nCPU: " + r.Cpu +
                          "\r\nGeneration: " + r.Generation + "\r\nRAM: " + r.Ram + "\r\nStorage: " + r.Storage + "\r\nBattery Health: " + r.BatteryHealth + "\r\nSSD Health: " + r.SsdHealth;
            if (SafeSetClipboard(text))
            {
                NoticeText.Text = "Copied the ITMS fields to the clipboard.";
                Notice.Visibility = Visibility.Visible;
            }
        }

        private void OpenExports_Click(object sender, RoutedEventArgs e) => ProcessRunner.OpenShell(AppPaths.Ensure(AppPaths.ExportsDir));

        private void Audit_Click(object sender, RoutedEventArgs e) => OpenTool((Button)sender, FreePcAuditTool.OpenGui);
        private void Biv_Click(object sender, RoutedEventArgs e) => OpenTool((Button)sender, BatteryInfoViewTool.OpenGui);
        private void Hds_Click(object sender, RoutedEventArgs e) => OpenTool((Button)sender, HdSentinelTool.OpenGui);

        /// <summary>Starts a tool in the background (first use extracts it) so the UI never freezes.</summary>
        public static async void OpenTool(Button button, Func<string> open)
        {
            object label = button.Content;
            button.IsEnabled = false;
            button.Content = "Loading…";
            string error = await System.Threading.Tasks.Task.Run(open);
            button.Content = label;
            button.IsEnabled = true;
            if (error != null) MessageBox.Show(error, "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}


