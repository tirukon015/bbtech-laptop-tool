using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BBTech.Core.Records
{
    /// <summary>
    /// Identifies the computer the app runs on, for computer activation in the bbtech Inspection Hub. The id is
    /// a SHA-256 over firmware and Windows identifiers (SMBIOS UUID, board serial, Windows MachineGuid) under a
    /// fixed domain prefix, so the raw identifiers never leave the computer. It is evidence, not a secret: the
    /// Hub also requires the USB's own credential. No user name or other personal data is used. Reading the
    /// identifiers is done by the Windows app; this type only combines them.
    /// </summary>
    public sealed class ComputerIdentity
    {
        public const string Domain = "bbtech-computer/1";

        /// <summary>64 lowercase hex characters.</summary>
        public string Id { get; private set; }
        public string Name { get; private set; } = "";
        public string Model { get; private set; } = "";
        /// <summary>Which identifiers were available (for the log; never the values).</summary>
        public string Sources { get; private set; } = "";

        /// <summary>The short reference shown to the employee and in the Hub (first 8 hex characters, e.g. 3F2A-91C0).</summary>
        public string Reference => (Id.Substring(0, 4) + "-" + Id.Substring(4, 4)).ToUpperInvariant();

        private static bool Usable(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return false;
            string t = v.Trim().ToUpperInvariant();
            // Placeholder values firmware vendors leave in place identify nothing.
            return !(t.Trim('0', 'F', '-', ' ').Length == 0 || t == "TO BE FILLED BY O.E.M." || t == "DEFAULT STRING" || t == "SYSTEM SERIAL NUMBER" || t == "NONE" || t == "N/A");
        }

        /// <summary>Combines whatever identifiers are available. At least one must be usable.</summary>
        public static ComputerIdentity FromEvidence(string smbiosUuid, string boardSerial, string machineGuid, string computerName, string model)
        {
            var parts = new List<KeyValuePair<string, string>>();
            if (Usable(smbiosUuid)) parts.Add(new KeyValuePair<string, string>("uuid", smbiosUuid.Trim().ToUpperInvariant()));
            if (Usable(boardSerial)) parts.Add(new KeyValuePair<string, string>("board", boardSerial.Trim().ToUpperInvariant()));
            if (Usable(machineGuid)) parts.Add(new KeyValuePair<string, string>("windows", machineGuid.Trim().ToUpperInvariant()));
            if (parts.Count == 0) throw new InvalidOperationException("This computer reports no usable identifier.");
            string material = Domain + "\n" + string.Join("\n", parts.Select(p => p.Key + "=" + p.Value));
            using (var sha = SHA256.Create())
            {
                return new ComputerIdentity
                {
                    Id = string.Concat(sha.ComputeHash(new UTF8Encoding(false).GetBytes(material)).Select(b => b.ToString("x2"))),
                    Name = Clip(computerName, 80), Model = Clip(model, 120), Sources = string.Join("+", parts.Select(p => p.Key)),
                };
            }
        }

        /// <summary>A labelled identity for automated tests only.</summary>
        public static ComputerIdentity ForTests(string label) => FromEvidence(null, null, "TEST-ONLY-" + label, "TEST-" + label, "test computer");

        private static string Clip(string s, int n) => string.IsNullOrEmpty(s) ? "" : (s.Length > n ? s.Substring(0, n) : s).Trim();
    }
}
