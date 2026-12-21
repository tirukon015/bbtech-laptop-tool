using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;
using BBTech.LaptopTool.UI;

namespace BBTech.LaptopTool
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            AppPaths.Init();
            AppLog.Init(AppPaths.LogsDir);

            string exePath = "";
            string exeHash = "";
            try
            {
                exePath = System.Reflection.Assembly.GetExecutingAssembly().Location;
                if (System.IO.File.Exists(exePath))
                {
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    using (var fs = System.IO.File.OpenRead(exePath))
                    {
                        exeHash = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                    }
                }
            }
            catch { }

            AppLog.Info("==== BBTech Laptop Tool " + AppPaths.Version + " started from " +
                        (AppPaths.IsRunningFromRemovableDrive ? "removable drive" : "fixed drive") +
                        (AppPaths.UsingFallbackStorage ? " (USB not writable, using local data folder)" : "") +
                        " | Exe: " + exePath + " | SHA256: " + exeHash +
                        " | " + OsName() + (Environment.Is64BitProcess ? " x64" : " x86") +
                        (ElevationHelper.IsAdministrator ? " [Admin]" : " [Standard User]"));

            // Never crash with a raw error dialog: log and show a friendly message.
            DispatcherUnhandledException += OnUiException;
            AppDomain.CurrentDomain.UnhandledException += (s, a) => AppLog.Error("Unhandled exception", a.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (s, a) => { AppLog.Error("Unobserved task exception", a.Exception); a.SetObserved(); };

            base.OnStartup(e);

            // Requests carry their body at once (no "Expect: 100-continue" wait) and small requests are not held back
            // by Nagle's algorithm. Connections to the Hub and to ITMS stay open between requests (shared clients).
            try
            {
                System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
                System.Net.ServicePointManager.Expect100Continue = false;
                System.Net.ServicePointManager.UseNagleAlgorithm = false;
                System.Net.ServicePointManager.DefaultConnectionLimit = Math.Max(System.Net.ServicePointManager.DefaultConnectionLimit, 6);
            }
            catch (Exception ex) { AppLog.Warn("Network defaults not applied: " + ex.Message); }
            // Windows' hardware interface (WMI) is connected in the background while the first screen is drawn, so the
            // first detection does not wait for it.
            System.Threading.Tasks.Task.Run(() => Wmi.Warm());
            UI.SmoothWheel.Install();

            // Windows 10/11 x64 are the supported targets; older systems get a clear notice.
            if (Environment.OSVersion.Version.Major < 10)
                MessageBox.Show("BBTech Laptop Tool supports Windows 10 and Windows 11.\nSome features may not work on this version of Windows.",
                                "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Information);

            if (!ElevationHelper.IsAdministrator)
            {
                AppLog.Info("Application running as standard user. Full hardware diagnostics can be elevated via header button.");
            }

            // Theme before any window exists, so every view picks it up.
            string theme = ThemeManager.System;
            try { theme = SettingsService.Store.Settings.UiTheme ?? ThemeManager.System; } catch (Exception ex) { AppLog.Warn("Theme setting unreadable", ex); }
            string forced = Environment.GetEnvironmentVariable("BBTECH_THEME");   // for checking a theme without changing settings
            if (!string.IsNullOrEmpty(forced)) theme = forced;
            ThemeManager.Apply(this, theme);
            AppLog.Info("Theme: " + theme + (ThemeManager.IsDarkActive ? " (dark)" : " (light)"));

            // Only the UI is loaded here: no scans, no hardware access, no tool extraction.
            new MainWindow().Show();

            // Retry anything left on the USB queue (also recovers uploads interrupted by a crash/restart).
            // Background only; does nothing until a BBTech server is configured.
            // (The activation check in the main window runs the first sync pass.)
            System.Threading.Tasks.Task.Run(async () =>
            {
                AppLog.Info(await MasterDataService.RefreshAsync(null));
                UsbSyncService.TriggerInBackground(null);
            });

            // Back up automatically as soon as the network returns: no Sync button needed.
            System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += (s, a) =>
            {
                AppLog.Info("Network " + (a.IsAvailable ? "available: syncing" : "lost: inspections stay queued on the USB"));
                if (a.IsAvailable) PlatformRecordService.TriggerSyncInBackground();
            };
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += (s, a) => PlatformRecordService.TriggerSyncInBackground();

            // Automatic synchronisation (no Sync page needed): at start-up (the activation check above runs the first full pass),
            // after every saved inspection, when the network returns, and every 15 minutes (or the Hub's interval). Each pass also
            // checks the update metadata; installing stays a separate, verified step and is refused during an inspection.
            long? minutes = null;
            try { minutes = BBTech.Core.Records.RemoteSettings.Int(PlatformRecordService.Store.ReadConfig()?.Settings, BBTech.Core.Records.RemoteSettings.SyncIntervalMinutes); }
            catch (Exception ex) { AppLog.Warn("Sync interval unreadable; using 15 minutes", ex); }
            var syncTimer = new DispatcherTimer { Interval = BBTech.Core.Records.AutoSync.Interval(minutes) };
            syncTimer.Tick += (s, a) => PlatformRecordService.TriggerSyncInBackground();
            syncTimer.Start();
            // Between sync passes, only ask whether an administrator requested a hardware scan of this laptop.
            var scanTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
            scanTimer.Tick += (s, a) => RemoteScanService.Poll();
            scanTimer.Start();
            AppLog.Info("Automatic sync every " + syncTimer.Interval.TotalMinutes + " minutes, after each saved inspection and when the network returns.");
        }

        private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            AppLog.Error("UI exception", e.Exception);
            MessageBox.Show("Something went wrong, but the tool is still running.\n\n" + Friendly(e.Exception) +
                            "\n\nDetails were written to the log (BBTech Data\\logs\\app.log).", "BBTech Laptop Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Handled = true;
        }

        public static string OsName()
        {
            var v = Environment.OSVersion.Version; // correct thanks to the Windows 10 manifest entry
            string name = v.Major == 10 ? (v.Build >= 22000 ? "Windows 11" : "Windows 10") : "Windows " + v.Major + "." + v.Minor;
            return name + " (build " + v.Build + ")";
        }

        private static string Friendly(Exception ex) =>
            ex is InvalidOperationException && !string.IsNullOrEmpty(ex.Message) ? ex.Message : "The last action could not be completed.";

        protected override void OnExit(ExitEventArgs e)
        {
            AppLog.Info("==== Application closed");
            ToolBundle.Cleanup(); // remove extracted tools from %TEMP%
            base.OnExit(e);
        }
    }
}


