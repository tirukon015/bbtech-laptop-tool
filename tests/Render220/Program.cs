using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BBTech.Core.Testing;
using BBTech.LaptopTool;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI;
using BBTech.LaptopTool.UI.Tests;
using BBTech.LaptopTool.UI.Views;

namespace Render220
{
    /// <summary>Draws the screens of release 2.2.0 off-screen and saves them as PNG files (reference pictures only).</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var domain = AppDomain.CreateDomain("screens", null, AppDomain.CurrentDomain.SetupInformation);
            domain.SetData("output", Path.GetFullPath(args.Length > 0 ? args[0] : "render-220"));
            domain.DoCallBack(InDomain);
            return 0;
        }

        private static Window _mine;

        private static void InDomain()
        {
            string output = (string)AppDomain.CurrentDomain.GetData("output");
            Directory.CreateDirectory(output);
            // Never hang: after six minutes keep what was drawn and stop.
            new Thread(() => { Thread.Sleep(360000); Console.WriteLine("time limit reached"); Environment.Exit(0); }) { IsBackground = true }.Start();

            Application.ResourceAssembly = typeof(App).Assembly;
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            app.DispatcherUnhandledException += (s, e) => { Console.WriteLine("UI error: " + e.Exception.GetType().Name + ": " + e.Exception.Message); e.Handled = true; };
            AppPaths.Init();
            AppLog.Init(AppPaths.LogsDir);

            // A message or question a screen opens by itself would wait for an answer for ever: it is closed.
            var closer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            closer.Tick += (s, e) =>
            {
                foreach (Window w in Application.Current.Windows.Cast<Window>().ToList())
                    if (w != _mine && w.IsVisible && !(w is MainWindow)) { Console.WriteLine("closed a dialog: " + w.Title); try { w.Close(); } catch { } }
            };
            closer.Start();

            foreach (var theme in new[] { ThemeManager.Light, ThemeManager.Dark })
            {
                try { ThemeManager.Apply(app, theme); } catch (Exception ex) { Console.WriteLine("theme: " + ex.Message); }
                string folder = Path.Combine(output, theme.ToLowerInvariant());
                Directory.CreateDirectory(folder);
                MainWindow shell = null;
                try { shell = new MainWindow(); } catch (Exception ex) { Console.WriteLine("main window: " + ex); }
                Draw(folder, "hardware", () => Host(new HardwareDashboardView(shell)), 1366, 860, 9000);
                Draw(folder, "hardware-1366x768-at-125", () => Host(new HardwareDashboardView(shell)), 1092, 580, 9000);
                Draw(folder, "qc", () => Host(new QcDashboardView(shell)), 1366, 860, 9000);
                Draw(folder, "software", () => Host(new SoftwareDashboardView(shell)), 1366, 860, 9000);
                Draw(folder, "ecommerce", () => Host(new EcommerceDashboardView(shell)), 1366, 860, 9000);
                Draw(folder, "test-touchpad", () => new TestHostWindow(new TestItem(HardwareTest.Touchpad, "Touchpad"), TestPanelFactory.Create(HardwareTest.Touchpad)), 1120, 720, 1500);
                try { shell?.Close(); } catch { }
            }
            Console.WriteLine("done: " + output);
            Environment.Exit(0);
        }

        private static Window Host(UIElement view) => new Window
        {
            Content = view, Background = (Brush)Application.Current.FindResource("AppBackground"), Foreground = (Brush)Application.Current.FindResource("TextPrimary"),
            FontFamily = new FontFamily("Segoe UI"), FontSize = 14,
        };

        private static void Draw(string folder, string name, Func<Window> create, double width, double height, int wait)
        {
            Console.WriteLine(Path.GetFileName(folder) + "/" + name);
            Window w = null;
            try
            {
                w = create(); _mine = w;
                w.WindowState = WindowState.Normal; w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.ShowInTaskbar = false; w.ShowActivated = false; w.Left = -20000; w.Top = -20000;
                w.Width = width; w.Height = height;
                w.Show();
                Wait(wait);
                var root = (FrameworkElement)w.Content;
                var size = new Size(Math.Max(1, root.ActualWidth), Math.Max(1, root.ActualHeight));
                var image = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                {
                    dc.DrawRectangle(w.Background, null, new Rect(size));
                    dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(size));
                }
                image.Render(visual);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(image));
                using (var f = File.Create(Path.Combine(folder, name + ".png"))) png.Save(f);
            }
            catch (Exception ex) { Console.WriteLine("FAILED " + name + ": " + ex.GetType().Name + ": " + ex.Message); }
            finally { try { w?.Close(); } catch { } _mine = null; }
        }

        private static void Wait(int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += (s, e) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}
