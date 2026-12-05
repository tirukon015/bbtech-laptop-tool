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

            // Whether the Hub offers a newer version (shown as an indicator; installing stays an administrator action).
            var updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(1) };
            EventHandler checkUpdate = (s, a) => System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    var c = PlatformRecordService.CreateClient();
                    if (!c.IsConfigured || PlatformRecordService.Activation?.MayWork != true) return;
                    PlatformRecordService.SetUpdateAvailable(await c.CheckForUpdateAsync(AppPaths.Version) != null);
                }
                catch (Exception ex) { AppLog.Warn("Update check failed: " + ex.Message); }
            });
            updateTimer.Tick += checkUpdate;
            updateTimer.Start();
            var firstUpdateCheck = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            firstUpdateCheck.Tick += (s, a) => { firstUpdateCheck.Stop(); checkUpdate(s, a); };
            firstUpdateCheck.Start();

            // Keep backing up while the app runs, at the interval the Hub configured (default 15 minutes).
            long minutes = 15;
            try { minutes = BBTech.Core.Records.RemoteSettings.Int(PlatformRecordService.Store.ReadConfig()?.Settings, BBTech.Core.Records.RemoteSettings.SyncIntervalMinutes); }
            catch (Exception ex) { AppLog.Warn("Sync interval unreadable; using 15 minutes", ex); }
            var syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(Math.Max(5, minutes)) };
            syncTimer.Tick += (s, a) => PlatformRecordService.TriggerSyncInBackground();
            syncTimer.Start();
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


