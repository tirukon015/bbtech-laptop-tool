using System;
using System.Windows;
using BBTech.Core.Audit;
using BBTech.Core.Settings;
using BBTech.LaptopTool.Logging;
using BBTech.LaptopTool.Services;

namespace BBTech.LaptopTool.UI.Views
{
    /// <summary>
    /// Protected technical operations on the desktop (preparing to format, recovery, installing or undoing an update,
    /// the local audit log, deleting a wrong record). There is no PIN and no administration on the USB: an
    /// administrator creates a one-time technician code for this USB in the bbtech Inspection Hub (USB devices → the
    /// USB → Create technician code), the app checks it online, and the unlock lasts 15 minutes on this computer.
    /// </summary>
    public static class TechnicianGate
    {
        private static DateTime _until = DateTime.MinValue;
        public static readonly TimeSpan Duration = TimeSpan.FromMinutes(15);

        /// <summary>The identity recorded for actions done while unlocked; null when locked.</summary>
        public static OperatorRecord Principal => DateTime.UtcNow < _until ? _principal : null;
        private static OperatorRecord _principal;

        public static bool IsUnlocked => Principal != null;

        public static void Lock() { _until = DateTime.MinValue; _principal = null; }

        /// <summary>
        /// The Hub address decides who gets this USB's records and who approves codes and updates. Another address than BBTECH's own
        /// needs a technician code on a USB that is already in use, and always a clear confirmation.
        /// </summary>
        public static bool AllowHubAddress(Window owner, string url)
        {
            string Site(string u) => Uri.TryCreate((u ?? "").Trim(), UriKind.Absolute, out var x) ? x.GetLeftPart(UriPartial.Authority) : null;
            string wanted = Site(url), current = Site(SettingsService.Store.EffectiveBbtechApiUrl);
            if (wanted == null || string.Equals(wanted, Site(SettingsStore.InspectionHubSuggestedUrl), StringComparison.OrdinalIgnoreCase)) return true;   // an unreadable address is refused later
            bool inUse = PlatformRecordService.Registration != null;
            if (inUse && string.Equals(wanted, current, StringComparison.OrdinalIgnoreCase)) return true;
            if (inUse && !Unlock(owner)) return false;
            bool yes = Dialogs.Choice(owner, "Another Hub address", "This is not BBTECH's Inspection Hub", "All records of this USB would be sent to " + wanted +
                ", and that server would approve technician codes and updates.\n\nContinue only if you are testing with your own Hub. If someone asked you to enter this address, stop and ask your administrator.", "Cancel", "Use this address") == 1;
            Audit(yes ? "HUB_ADDRESS_ALLOWED" : "HUB_ADDRESS_REFUSED", wanted);
            return yes;
        }

        public static bool Unlock(Window owner)
        {
            if (IsUnlocked) return true;
            var client = PlatformRecordService.CreateClient();
            if (!client.IsConfigured)
            {
                Dialogs.Info(owner, "Technician authorization", "This USB is not activated, so the bbtech Inspection Hub cannot authorize this operation.");
                return false;
            }
            string code = Dialogs.TextInput(owner, "Technician authorization",
                "This operation needs a one-time technician code from the bbtech Inspection Hub (USB devices → " +
                (PlatformRecordService.Registration?.RegistrationId.ToString() ?? "this USB") + " → Create technician code). The app checks it online.");
            if (string.IsNullOrWhiteSpace(code)) return false;
            bool ok;
            try { ok = System.Threading.Tasks.Task.Run(() => client.RedeemAdminAuthorizationAsync(code.Trim())).GetAwaiter().GetResult(); }
            catch (Exception ex)
            {
                AppLog.Warn("Technician code could not be checked: " + ex.Message);
                Dialogs.Info(owner, "Technician authorization", "The bbtech Inspection Hub could not check the code (" + ex.Message + "). Connect to the internet and try again.");
                return false;
            }
            if (!ok)
            {
                Audit(AuditActions.AdminUnlockFailed, "Technician code refused by the Hub");
                Dialogs.Info(owner, "Technician authorization", "This code is not valid for this USB, was already used or has expired.");
                return false;
            }
            _principal = new OperatorRecord
            {
                OperatorId = "technician-hub-code", Name = "Technician (Hub code)", Role = "Admin", Active = true,
                Permissions = new System.Collections.Generic.List<string> { BBTech.Core.Security.AppPermissions.All },
            };
            _until = DateTime.UtcNow + Duration;
            Audit(AuditActions.AdminUnlocked, "Technician code accepted by the Hub (15 minutes)");
            AppLog.Info("Technician operations unlocked with a Hub code for 15 minutes");
            return true;
        }

        private static void Audit(string action, string details)
        {
            try { new AuditStore(AppPaths.AuditLogPath).Log(SettingsService.Store.CurrentOperator ?? _principal, action, "Technician", null, null, details); }
            catch (Exception ex) { AppLog.Warn("Technician audit failed: " + ex.Message); }
        }
    }
}
