using System;
using System.Globalization;

namespace BBTech.Core.Records
{
    public enum ActivationState
    {
        /// <summary>This USB has no credential from the Hub yet: an administrator must activate it.</summary>
        NotEnrolled,
        /// <summary>The Hub confirmed this USB and this computer just now.</summary>
        Activated,
        /// <summary>The Hub could not be reached; the last confirmation is recent enough (administrator's offline policy).</summary>
        OfflineAllowed,
        /// <summary>The Hub could not be reached and the offline allowance is used up (or was never earned on this computer/stick).</summary>
        NeedsConnection,
        ComputerPending,
        ComputerRevoked,
        /// <summary>The Hub holds this credential because it is used from a different stick.</summary>
        UsbHeld,
        /// <summary>The USB is suspended, lost or retired, or its credential no longer works.</summary>
        UsbBlocked,
        /// <summary>The administrator set a minimum app version above this one.</summary>
        UpdateRequired,
    }

    /// <summary>What the app last confirmed with the Hub. Kept in the USB's encrypted settings; the Hub never relies on it.</summary>
    public sealed class LocalAuthorization
    {
        public string ComputerId { get; set; }
        public string UsbVolumeSerial { get; set; }
        public DateTime? ConfirmedAtUtc { get; set; }
        public int OfflineDays { get; set; } = 7;
        public string MinimumVersion { get; set; } = "";
        /// <summary>
        /// The administrator's "approve each computer" policy was on at the last confirmation. Only then is offline
        /// use limited to the computer confirmed last; otherwise the registered USB works offline on any computer.
        /// </summary>
        public bool BindComputer { get; set; }
    }

    public sealed class ActivationDecision
    {
        public ActivationState State { get; set; }
        public string Message { get; set; } = "";
        public string ComputerReference { get; set; } = "";
        public DateTime? OfflineUntilUtc { get; set; }
        /// <summary>
        /// The program was opened from this USB's saved activation and the Hub has not answered yet in this run. It is
        /// not "confirmed just now" and not "offline": the question is still on its way.
        /// </summary>
        public bool Unconfirmed { get; set; }
        public bool MayWork => State == ActivationState.Activated || State == ActivationState.OfflineAllowed;
    }

    /// <summary>
    /// Decides whether the app may be used, from the Hub's answer or, offline, from the last confirmation. A new
    /// computer or a different stick never inherits an earlier confirmation: offline use is allowed only for the
    /// same computer id and the same volume serial that were confirmed.
    /// </summary>
    public static class ActivationPolicy
    {
        /// <summary>
        /// At the start of the program, before the Hub has answered: may work begin from the saved activation? Exactly
        /// the offline rule (same stick, same computer where the administrator binds computers, inside the offline
        /// allowance, clock not turned back), so a USB that may not work offline never opens this way. The decision is
        /// marked <see cref="ActivationDecision.Unconfirmed"/>; the Hub's answer replaces it.
        /// </summary>
        public static ActivationDecision FromSaved(LocalAuthorization a, string computerId, string usbVolumeSerial, DateTime nowUtc, string appVersion)
        {
            var d = Offline(a, computerId, usbVolumeSerial, nowUtc, appVersion);
            if (d.State != ActivationState.OfflineAllowed) return d;
            d.Unconfirmed = true;
            d.Message = "This USB was activated before. The bbtech Inspection Hub is being asked to confirm it.";
            return d;
        }

        public static ActivationDecision Online(SyncPassResult r, ComputerIdentity computer, string appVersion, string minimumVersion)
        {
            string reference = computer?.Reference ?? "";
            if (r.Reachable && r.Heartbeat != null && !r.UsbBlocked)
            {
                if (IsBelow(appVersion, minimumVersion))
                    return new ActivationDecision { State = ActivationState.UpdateRequired, ComputerReference = reference,
                        Message = "This version (" + appVersion + ") is no longer allowed. The administrator requires " + minimumVersion + " or later. Open USB & Sync → Updates." };
                return new ActivationDecision { State = ActivationState.Activated, ComputerReference = reference, Message = "Activated." };
            }
            string msg = r.Errors.Count > 0 ? r.Errors[0] : "";
            switch (r.RefusalCode)
            {
                case "COMPUTER_NOT_ACTIVATED":
                    return new ActivationDecision { State = ActivationState.ComputerPending, ComputerReference = reference, Message = msg };
                case "COMPUTER_REVOKED":
                    return new ActivationDecision { State = ActivationState.ComputerRevoked, ComputerReference = reference, Message = msg };
                case "COMPUTER_ID_REQUIRED":
                    return new ActivationDecision { State = ActivationState.ComputerPending, ComputerReference = reference, Message = msg };
                case "USB_IDENTITY_CHANGED":
                    return new ActivationDecision { State = ActivationState.UsbHeld, ComputerReference = reference, Message = msg };
            }
            if (r.UsbBlocked) return new ActivationDecision { State = ActivationState.UsbBlocked, ComputerReference = reference, Message = msg };
            return null;   // not reachable: decide offline
        }

        public static ActivationDecision Offline(LocalAuthorization a, string computerId, string usbVolumeSerial, DateTime nowUtc, string appVersion)
        {
            var no = new ActivationDecision { State = ActivationState.NeedsConnection };
            if (a == null || a.ConfirmedAtUtc == null)
            { no.Message = "Connect to the internet once so the bbtech Inspection Hub can confirm this USB."; return no; }
            // Portability: the USB, not the computer, carries the authorization, unless the administrator binds USBs to approved computers.
            if (a.BindComputer && !string.Equals(a.ComputerId ?? "", computerId ?? "", StringComparison.OrdinalIgnoreCase))
            { no.Message = "This computer has not been confirmed for this USB. Connect to the internet so the bbtech Inspection Hub can check it."; return no; }
            if (!string.IsNullOrEmpty(a.UsbVolumeSerial) && !string.IsNullOrEmpty(usbVolumeSerial) && !string.Equals(a.UsbVolumeSerial, usbVolumeSerial, StringComparison.OrdinalIgnoreCase))
            { no.Message = "This stick is not the one that was confirmed. Connect to the internet so the bbtech Inspection Hub can check it."; return no; }
            if (IsBelow(appVersion, a.MinimumVersion))
                return new ActivationDecision { State = ActivationState.UpdateRequired, Message = "The administrator requires version " + a.MinimumVersion + " or later." };
            var confirmed = a.ConfirmedAtUtc.Value;
            if (nowUtc < confirmed.AddMinutes(-5))
            { no.Message = "The computer's clock is earlier than the last confirmation. Correct the clock or connect to the internet."; return no; }
            var until = confirmed.AddDays(Math.Max(0, a.OfflineDays));
            if (nowUtc >= until)
            {
                no.Message = a.OfflineDays == 0 ? "The administrator requires an internet connection every time the app starts."
                    : "The app has been offline for more than " + a.OfflineDays + " day(s). Connect to the internet to continue.";
                no.OfflineUntilUtc = until;
                return no;
            }
            return new ActivationDecision { State = ActivationState.OfflineAllowed, OfflineUntilUtc = until,
                Message = "Offline. Inspections are saved on the USB and backed up when the internet is back (allowed offline until " + until.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture) + ")." };
        }

        /// <summary>True when <paramref name="version"/> is lower than a non-empty <paramref name="minimum"/> (numeric parts).</summary>
        public static bool IsBelow(string version, string minimum)
        {
            if (string.IsNullOrWhiteSpace(minimum)) return false;
            if (!TryParse(minimum, out var min)) return false;
            if (!TryParse(version, out var v)) return true;
            return v < min;
        }

        private static bool TryParse(string s, out Version v)
        {
            s = (s ?? "").Trim();
            int plus = s.IndexOfAny(new[] { '+', '-' });
            if (plus > 0) s = s.Substring(0, plus);
            return Version.TryParse(s, out v);
        }
    }

    /// <summary>Escalating lockout after wrong admin PINs; kept in the encrypted settings so a restart does not reset it.</summary>
    public static class PinLockout
    {
        public const int FreeAttempts = 5;

        /// <summary>The lockout after <paramref name="failures"/> consecutive wrong PINs (zero when none applies).</summary>
        public static TimeSpan After(int failures)
        {
            if (failures < FreeAttempts || failures % FreeAttempts != 0) return TimeSpan.Zero;
            switch (failures / FreeAttempts)
            {
                case 1: return TimeSpan.FromMinutes(1);
                case 2: return TimeSpan.FromMinutes(5);
                case 3: return TimeSpan.FromMinutes(30);
                default: return TimeSpan.FromHours(2);
            }
        }
    }
}
