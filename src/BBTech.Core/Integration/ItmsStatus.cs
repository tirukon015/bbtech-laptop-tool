namespace BBTech.Core.Integration
{
    /// <summary>
    /// The words both programs use for sending to ITMS, kept in one place so the Hub and the Laptop Tool can never
    /// disagree. Two separate things: whether a Super Admin assigned this USB an ITMS website (since 2.12.0 that is the
    /// whole authorisation; the codes keep their 2.10 names) and the status (whether the USB can send right now, and if
    /// not, the one thing to fix first).
    /// </summary>
    public static class ItmsStatus
    {
        public const string Authorised = "AUTHORISED";
        public const string NotAuthorised = "NOT_AUTHORISED";
        public const string Suspended = "SUSPENDED";
        public const string SendingDisabled = "SENDING_DISABLED";
        public const string ConnectionNotConfigured = "CONNECTION_NOT_CONFIGURED";
        public const string ConnectionTestRequired = "CONNECTION_TEST_REQUIRED";
        public const string ConnectionInactive = "CONNECTION_INACTIVE";
        public const string Ready = "READY";

        /// <summary>2.12.1: what staff read when a Super Admin has not allowed this USB to send to ITMS.</summary>
        public const string NotEnabledSentence = "ITMS submission is not enabled for this USB.";

        /// <summary>The permission from the Hub's reason code ("" when ready). Also reads the codes of a 2.9 Hub.</summary>
        public static string PermissionOf(string reason) => reason switch
        {
            "USB_NOT_ACTIVE" or "USB_HELD" or "NOT_A_USB" => Suspended,
            "NOT_PERMITTED" => NotAuthorised,
            null => NotAuthorised,
            _ => Authorised,
        };

        public static string StatusOf(string reason) => reason switch
        {
            "" => Ready,
            "USB_NOT_ACTIVE" or "USB_HELD" or "NOT_A_USB" => Suspended,
            "NOT_PERMITTED" or null => NotAuthorised,
            "PATH_RELAY" => SendingDisabled,
            "NO_PROFILE" or "NOT_CONFIGURED" => ConnectionNotConfigured,
            "TEST_REQUIRED" => ConnectionTestRequired,
            "INTEGRATION_DISABLED" => ConnectionInactive,
            _ => Suspended,
        };

        public static string StatusText(string status) => status switch
        {
            Ready => "Ready to send",
            NotAuthorised => "ITMS submission not enabled",
            Suspended => "Suspended",
            SendingDisabled => "Sending disabled",
            ConnectionNotConfigured => "Connection not configured",
            ConnectionTestRequired => "Connection test required",
            ConnectionInactive => "Connection switched off",
            _ => status ?? "",
        };

        public static string PermissionText(string permission) => permission switch
        {
            Authorised => "Enabled",
            NotAuthorised => "Disabled",
            _ => "Suspended",
        };
    }
}
