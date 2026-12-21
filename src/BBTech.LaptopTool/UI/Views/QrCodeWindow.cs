using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using BBTech.Core.Integration;
using BBTech.Core.Models;
using BBTech.Core.Qr;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// Displays a single, high-contrast QR code containing the complete offline inspection record.
    /// Supports standard UTF-8 JSON format (universal scanner compatibility) and compressed BBT1 format.
    /// Can be scanned by another computer running Central ITMS Tracker via USB barcode scanner or camera.
    /// </summary>
    public sealed class QrCodeWindow : Window
    {
        private readonly DetectionResult _detection;
        private readonly string _compactUtf8Payload;
        private readonly Image _qrImage;
        private readonly TextBlock _statusText;

        public QrCodeWindow(DetectionResult detection) : this(detection, null, null) { }

        /// <param name="presetPayload">The QR text to show (from the sealed record); null builds the detection-only payload.</param>
        /// <param name="notice">Shown above the code: what the QR contains and what it leaves out.</param>
        public QrCodeWindow(DetectionResult detection, string presetPayload, string notice)
        {
            _detection = detection ?? throw new ArgumentNullException(nameof(detection));
            AppLog.Info($"[QR-Diag] Stage 1: QrCodeWindow initialized for device '{_detection.Brand} {_detection.Model}' (S/N: {_detection.System?.SerialNumber ?? "Unknown"})");

            Title = "Offline inspection QR code";
            Width = 620;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ShowInTaskbar = false;
            FontFamily = new FontFamily("Segoe UI");
            Background = (Brush)Application.Current.FindResource("AppBackground");
            Foreground = (Brush)Application.Current.FindResource("TextPrimary");

            // 2.12.1: the code is at the top of the window and always whole on the screen; everything to read is below it.
            var mainPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };

            // 1. Header
            mainPanel.Children.Add(new TextBlock
            {
                Text = "Offline inspection QR code",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 4)
            });
            mainPanel.Children.Add(new TextBlock
            {
                Text = WhereToScan,
                FontSize = 13,
                Foreground = (Brush)Application.Current.FindResource("TextPrimary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 12)
            });

            // 2. Device Specs Summary Card
            var summaryBorder = new Border
            {
                Background = (Brush)Application.Current.FindResource("CardBackground"),
                BorderBrush = (Brush)Application.Current.FindResource("CardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var summaryPanel = new StackPanel();

            string brand = !string.IsNullOrEmpty(_detection.Brand) ? _detection.Brand : "Unknown Brand";
            string model = !string.IsNullOrEmpty(_detection.Model) ? _detection.Model : "Unknown Model";
            string serial = !string.IsNullOrEmpty(_detection.System?.SerialNumber) ? _detection.System.SerialNumber : "Unknown S/N";

            summaryPanel.Children.Add(new TextBlock
            {
                Text = $"{brand} {model}",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 3)
            });

            string ssdHealth = "";
            // The Windows system disk (by evidence), the same drive the QR payload describes.
            var primeDisk = BBTech.Core.Storage.StorageOrdering.Primary(_detection.StorageDevices);
            if (primeDisk != null && !string.IsNullOrEmpty(primeDisk.HealthAssessment))
            {
                ssdHealth = $"  ·  SSD: {BBTech.Core.Storage.SsdHealthStatusText.Normalize(primeDisk.HealthAssessment)}";
                if (primeDisk.HealthPercent.HasValue) ssdHealth += $" ({primeDisk.HealthPercent}%)";
            }

            summaryPanel.Children.Add(new TextBlock
            {
                Text = $"S/N: {serial}  ·  CPU: {_detection.Cpu}  ·  RAM: {_detection.Ram}  ·  Storage: {_detection.Storage}{ssdHealth}",
                FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("TextMuted"),
                TextWrapping = TextWrapping.Wrap
            });
            summaryBorder.Child = summaryPanel;
            mainPanel.Children.Add(summaryBorder);

            if (!string.IsNullOrEmpty(notice))
                mainPanel.Children.Add(new TextBlock
                {
                    Text = notice, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10),
                    Foreground = (Brush)Application.Current.FindResource(presetPayload == null ? "WarnBrush" : "TextMuted"),
                });

            // 4. QR Code Image Container
            var qrBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = (Brush)Application.Current.FindResource("CardBorder"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(QrPadding),
                HorizontalAlignment = HorizontalAlignment.Center,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };

            // The picture is shown one image pixel on one screen pixel (see RenderCurrentQrCode): never resized, so every
            // square of the code has the same width.
            _qrImage = new Image
            {
                Stretch = Stretch.Fill,
                SnapsToDevicePixels = true,
                UseLayoutRounding = true
            };
            RenderOptions.SetBitmapScalingMode(_qrImage, BitmapScalingMode.NearestNeighbor);
            RenderOptions.SetEdgeMode(_qrImage, EdgeMode.Aliased);
            qrBorder.Child = _qrImage;

            // 5. Status & Telemetry
            _statusText = new TextBlock
            {
                FontSize = 12,
                Foreground = (Brush)Application.Current.FindResource("TextMuted"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            mainPanel.Children.Add(_statusText);

            // 6. Action Buttons (Copy, Save, Close)
            var btnPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right
            };

            var copyBtn = new Button
            {
                Content = "Copy data",
                Style = (Style)Application.Current.FindResource("BaseButton"),
                Margin = new Thickness(0, 0, 8, 0),
                MinWidth = 100
            };
            copyBtn.Click += (s, e) =>
            {
                try
                {
                    if (!string.IsNullOrEmpty(_compactUtf8Payload))
                    {
                        Clipboard.SetText(_compactUtf8Payload);
                        MessageBox.Show("Offline inspection QR payload (UTF-8 JSON) copied to clipboard.", "Copied", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Failed to copy QR payload to clipboard", ex);
                    MessageBox.Show("Could not copy to clipboard: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };

            var saveBtn = new Button
            {
                Content = "Save image…",
                Style = (Style)Application.Current.FindResource("BaseButton"),
                Margin = new Thickness(0, 0, 8, 0),
                MinWidth = 100
            };
            saveBtn.Click += SaveImage_Click;

            var closeBtn = new Button
            {
                Content = "Close",
                Style = (Style)Application.Current.FindResource("PrimaryButton"),
                MinWidth = 80,
                IsCancel = true
            };
            closeBtn.Click += (s, e) => Close();

            btnPanel.Children.Add(copyBtn);
            btnPanel.Children.Add(saveBtn);
            btnPanel.Children.Add(closeBtn);
            btnPanel.Margin = new Thickness(0, 12, 0, 0);

            // Small or scaled screens: the code and the buttons are always on the screen; only the text below the code scrolls.
            MaxHeight = SystemParameters.WorkArea.Height;
            var root = new DockPanel { Margin = new Thickness(24, 18, 24, 18), LastChildFill = true };
            DockPanel.SetDock(btnPanel, Dock.Bottom);
            DockPanel.SetDock(qrBorder, Dock.Top);
            root.Children.Add(btnPanel);
            root.Children.Add(qrBorder);
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = mainPanel });
            Content = root;

            // 7. Prepare payload and render mandatory UTF-8 JSON QR code
            try
            {
                if (presetPayload != null) { _compactUtf8Payload = presetPayload; RenderCurrentQrCode(); return; }
                string requestId = !string.IsNullOrEmpty(_detection.SubmissionId)
                    ? _detection.SubmissionId
                    : Guid.NewGuid().ToString("D");

                // Guaranteed Standard UTF-8 JSON (<800 bytes)
                _compactUtf8Payload = ItmsPayload.BuildCompactInspectionPayload(
                    _detection,
                    requestId,
                    testedBy: null,
                    overallResult: "DETECTED"
                );

                AppLog.Info($"[QR-Diag] Stage 2: Payload prepared. UTF-8 JSON={_compactUtf8Payload.Length} bytes.");

                RenderCurrentQrCode();
            }
            catch (Exception ex)
            {
                AppLog.Error("[QR-Diag] Failed to generate offline QR code", ex);
                _statusText.Text = "Failed to generate QR code: " + ex.Message;
                _statusText.Foreground = (Brush)Application.Current.FindResource("FailBrush");
            }

            Loaded += (s, e) =>
            {
                // The real scale of the screen this window is on is known now: draw again if it is not the one assumed.
                double scale = ScreenScale();
                if (Math.Abs(scale - _drawnScale) > 0.001) RenderCurrentQrCode();
                AppLog.Info($"[QR-Diag] Stage 7: QrCodeWindow displayed successfully. WindowSize={ActualWidth:0}x{ActualHeight:0}, ImageSize={_qrImage.ActualWidth:0}x{_qrImage.ActualHeight:0}, ImageVisible={_qrImage.IsVisible}, ImageHasSource={(_qrImage.Source != null)}.");
            };
        }

        /// <summary>Where this code belongs in ITMS. Scanned into Lookup Barcode it is searched for as a serial number and never found.</summary>
        public const string WhereToScan =
            "Where to scan it: in ITMS open Devices, Inspection Queue, press Physical Scanner or Camera Scanner, then scan this code. " +
            "It does not work on the Lookup Barcode page: that page only looks up a serial number or a stock barcode. No internet is needed on this laptop.";

        private const int QuietZone = 4;         // the white margin the QR standard asks for, in squares
        private const double QrPadding = 10;     // more white around it
        private double _drawnScale;

        /// <summary>
        /// Screen pixels for one square of the code: the largest whole number with which the code and its white margin
        /// fit into <paramref name="availableSide"/> (in WPF units) at this screen scale; never under 2, never over 8.
        /// </summary>
        public static int ModulePixels(int modules, int quietZone, double availableSide, double screenScale)
        {
            int total = modules + 2 * quietZone;
            int px = (int)Math.Floor(availableSide * Math.Max(0.5, screenScale) / total);
            return Math.Max(2, Math.Min(8, px));
        }

        /// <summary>The side the code may take: the window's width, and the screen's height less the title bar, the buttons and room for some text.</summary>
        private double AvailableSide()
        {
            double byWidth = Width - 48 - 2 * QrPadding - 2;
            double byHeight = SystemParameters.WorkArea.Height - 250;
            return Math.Max(260, Math.Min(byWidth, byHeight));
        }

        private double ScreenScale()
        {
            try
            {
                var source = PresentationSource.FromVisual(this) ?? (Application.Current?.MainWindow == null ? null : PresentationSource.FromVisual(Application.Current.MainWindow));
                double m = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
                return m > 0 ? m : 1.0;
            }
            catch (Exception) { return 1.0; }
        }

        private QrCodeEncoder RenderCurrentQrCode()
        {
            if (string.IsNullOrEmpty(_compactUtf8Payload))
            {
                AppLog.Warn("[QR-Diag] RenderCurrentQrCode aborted: payload is empty");
                return null;
            }

            QrCodeEncoder qr;
            try
            {
                // Mandatory UTF-8 JSON with screen-optimized EccLevel.L (7%)
                // Minimizes module density and maximizes module pixel size for instant 1-frame reading
                qr = QrCodeEncoder.EncodeText(_compactUtf8Payload, EccLevel.L);
            }
            catch (Exception ex)
            {
                AppLog.Error("[QR-Diag] Failed to encode UTF-8 QR code", ex);
                _statusText.Text = "Failed to generate QR code: " + ex.Message;
                _statusText.Foreground = (Brush)Application.Current.FindResource("FailBrush");
                return null;
            }

            int blackCount = 0;
            for (int r = 0; r < qr.Size; r++)
                for (int c = 0; c < qr.Size; c++)
                    if (qr.Modules[r, c]) blackCount++;

            bool matrixSuccess = qr.Modules != null && qr.Size > 0 && blackCount > 0;
            AppLog.Info($"[QR-Diag] Stage 3 & 4: Format=UTF-8 JSON, PayloadBytes={qr.DataBytes}, EncodingMode={qr.EncodingMode}, SelectedVersion={qr.Version}, SelectedEcc={qr.ErrorCorrection}, MaxCapacity={qr.MaxCapacityBytes} bytes, MatrixDimensions={qr.Size}x{qr.Size}, MatrixGenerationSuccess={matrixSuccess} (ActiveModules={blackCount}/{qr.Size * qr.Size}).");

            // A whole number of screen pixels for each square, as large as fits above the buttons on this screen.
            double scale = ScreenScale();
            _drawnScale = scale;
            int modulePixelSize = ModulePixels(qr.Size, QuietZone, AvailableSide(), scale);
            byte[] bmpBytes = qr.ToBmp(modulePixelSize: modulePixelSize, quietZoneModules: QuietZone);

            using (var ms = new MemoryStream(bmpBytes))
            {
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = ms;
                bitmap.EndInit();
                bitmap.Freeze();

                _qrImage.Source = bitmap;
                _qrImage.Width = bitmap.PixelWidth / scale;     // one image pixel on one screen pixel
                _qrImage.Height = bitmap.PixelHeight / scale;
                bool bitmapSuccess = bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0;
                AppLog.Info($"[QR-Diag] Stage 5 & 6: BitmapGenerationSuccess={bitmapSuccess}, Dimensions={bitmap.PixelWidth}x{bitmap.PixelHeight}, Dpi={bitmap.DpiX:0}x{bitmap.DpiY:0}, ImageControlAssigned=True.");
            }

            _statusText.Text = $"UTF-8 JSON · Version {qr.Version} ({qr.Size}×{qr.Size}) · {qr.DataBytes} bytes (ECC {qr.ErrorCorrection}) · Ready to scan";
            _statusText.Foreground = (Brush)Application.Current.FindResource("TextMuted");

            return qr;
        }

        private void SaveImage_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (string.IsNullOrEmpty(_compactUtf8Payload))
                {
                    MessageBox.Show("No QR code payload available to save.", "Save Error", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var dialog = new SaveFileDialog
                {
                    Title = "Save Inspection QR Code (UTF-8 JSON)",
                    Filter = "Bitmap Image (*.bmp)|*.bmp",
                    FileName = $"Inspection-QR-{_detection.System?.SerialNumber ?? "Laptop"}-UTF8.bmp"
                };

                if (dialog.ShowDialog() == true)
                {
                    var qr = QrCodeEncoder.EncodeText(_compactUtf8Payload, EccLevel.L);
                    byte[] bmpBytes = qr.ToBmp(modulePixelSize: 6, quietZoneModules: QuietZone);
                    File.WriteAllBytes(dialog.FileName, bmpBytes);
                    MessageBox.Show("QR code image saved successfully (UTF-8 JSON).", "Saved", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                AppLog.Error("Failed to save QR code image", ex);
                MessageBox.Show("Failed to save image: " + ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}
