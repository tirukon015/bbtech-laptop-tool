using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace BBTech.Core.Records
{
    /// <summary>
    /// 2.10.0: which plugged-in drive holds the enrolled BBTECH USB when the program is started from a copy on the
    /// computer. Windows reports many USB SSDs and enclosures as fixed disks, so those are considered too, after every
    /// removable drive and never the Windows drive. Only a drive with an enrollment (platform\usb.json) counts; a copy of
    /// a stick is caught by the Hub's hardware-identity check, which holds the USB until an administrator looks.
    /// </summary>
    public static class UsbDriveChoice
    {
        public sealed class Candidate
        {
            public string Root { get; set; }
            public DriveType Type { get; set; }
            public bool Ready { get; set; }
            public bool Enrolled { get; set; }
        }

        public static string Pick(IEnumerable<Candidate> drives, string systemRoot)
        {
            string sys = (systemRoot ?? "").TrimEnd('\\', '/');
            return (drives ?? Enumerable.Empty<Candidate>())
                .Where(d => d != null && d.Ready && d.Enrolled && !string.IsNullOrEmpty(d.Root))
                .Where(d => d.Type == DriveType.Removable || (d.Type == DriveType.Fixed && !string.Equals(d.Root.TrimEnd('\\', '/'), sys, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(d => d.Type == DriveType.Removable ? 0 : 1)
                .ThenBy(d => d.Root, StringComparer.OrdinalIgnoreCase)
                .Select(d => d.Root)
                .FirstOrDefault();
        }
    }
}
