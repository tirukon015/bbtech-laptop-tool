using System;

namespace BBTech.LaptopTool.Services
{
    /// <summary>What the header indicators show. Every value comes from the last real check; nothing is assumed.</summary>
    public sealed class PlatformStatus
    {
        public bool Activated { get; set; }
        public bool Offline { get; set; }
        /// <summary>Opened from the saved activation; the Hub has not answered yet in this run.</summary>
        public bool Confirming { get; set; }
        public bool UsbRecognized { get; set; }
        public string RegistrationId { get; set; } = "";
        /// <summary>2.10.0: the USB's name from the Hub (or from its enrollment when the Hub has not answered yet).</summary>
        public string UsbLabel { get; set; } = "";
        public bool Internet { get; set; }
        public bool HubConnected { get; set; }
        public bool ConfigUpToDate { get; set; }
        public bool Uploading { get; set; }
        public int BackupPending { get; set; }
        public int BackedUp { get; set; }
        public bool UpdateAvailable { get; set; }
        public string UpdateVersion { get; set; } = "";
        public bool UsbProblem { get; set; }
        public DateTime? LastSyncUtc { get; set; }
        public string Message { get; set; } = "";

        public PlatformStatus Copy() => (PlatformStatus)MemberwiseClone();
    }
}
