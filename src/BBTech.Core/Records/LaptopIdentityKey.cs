using System;
using System.Text.RegularExpressions;
using BBTech.Core.Identity;
using BBTech.Core.Parsing;

namespace BBTech.Core.Records
{
    /// <summary>How a physical laptop was identified. Persisted as text; values never change meaning.</summary>
    public static class LaptopIdentityMethod
    {
        /// <summary>Manufacturer plus hardware serial number (first choice).</summary>
        public const string Serial = "SERIAL";
        /// <summary>SMBIOS system UUID, used when the serial is missing or a placeholder.</summary>
        public const string SystemUuid = "SYSTEM_UUID";
        /// <summary>Manufacturer plus mainboard serial; only when the policy approves it.</summary>
        public const string Board = "BOARD";
        /// <summary>No reliable identifier. The record is never merged with any other record.</summary>
        public const string Unverified = "UNVERIFIED";

        public static bool IsKnown(string method) =>
            method == Serial || method == SystemUuid || method == Board || method == Unverified;
    }

    /// <summary>
    /// The identity of a PHYSICAL laptop, used to count unique laptops and to show one laptop's history
    /// across inspections and USB sticks. It is derived from firmware identifiers in a fixed order:
    ///
    ///   1. manufacturer + hardware serial number
    ///   2. system UUID
    ///   3. manufacturer + mainboard serial (only when <c>allowBoardSerial</c> is set by policy)
    ///   otherwise: identity-unverified
    ///
    /// Hostname, model name, MAC address and disk serials are never used. Placeholder values that many
    /// machines share are rejected by <see cref="DeviceIdentity"/> before they reach this class.
    ///
    /// The same source file is meant to be compiled into the server, so client and server always derive
    /// the same key from the same identifiers.
    /// </summary>
    public sealed class LaptopIdentityKey : IEquatable<LaptopIdentityKey>
    {
        /// <summary>
        /// A serial shorter than this (letters and digits only) is too weak to tell laptops apart;
        /// such a laptop falls through to the next rule.
        /// </summary>
        public const int MinSerialLength = 5;

        /// <summary>One of <see cref="LaptopIdentityMethod"/>.</summary>
        public string Method { get; }

        /// <summary>
        /// Canonical key, for example <c>serial:LENOVO:PF3ABCDE</c> or
        /// <c>uuid:4C4C4544-0042-3510-8054-B7C04F503033</c>. Null when unverified.
        /// </summary>
        public string Key { get; }

        public bool IsVerified => Method != LaptopIdentityMethod.Unverified;

        /// <summary>Why the identity could not be verified; null when it could.</summary>
        public string Reason { get; }

        private LaptopIdentityKey(string method, string key, string reason)
        {
            Method = method;
            Key = key;
            Reason = reason;
        }

        public static LaptopIdentityKey Unverified(string reason) =>
            new LaptopIdentityKey(LaptopIdentityMethod.Unverified, null, string.IsNullOrWhiteSpace(reason) ? "No reliable identifier." : reason.Trim());

        /// <summary>Rebuilds a key that was stored in a record. Returns false when method and key do not fit together.</summary>
        public static bool TryRestore(string method, string key, string reason, out LaptopIdentityKey result)
        {
            result = null;
            if (!LaptopIdentityMethod.IsKnown(method)) return false;
            if (method == LaptopIdentityMethod.Unverified)
            {
                if (!string.IsNullOrEmpty(key)) return false;
                result = Unverified(reason);
                return true;
            }
            string prefix = method == LaptopIdentityMethod.Serial ? "serial:" : method == LaptopIdentityMethod.SystemUuid ? "uuid:" : "board:";
            if (string.IsNullOrEmpty(key) || !key.StartsWith(prefix, StringComparison.Ordinal) || key.Length == prefix.Length) return false;
            result = new LaptopIdentityKey(method, key, null);
            return true;
        }

        public static LaptopIdentityKey From(DeviceIdentity device, bool allowBoardSerial = false)
        {
            if (device == null) return Unverified("No identifiers were read from the laptop.");
            return From(device.Manufacturer, device.SerialNumber, device.SystemUuid, device.BoardSerial, allowBoardSerial);
        }

        /// <summary>
        /// Derives the key from raw identifiers. Every argument may be null, empty or a firmware
        /// placeholder; cleaning uses the same rules as <see cref="DeviceIdentity"/>.
        /// </summary>
        public static LaptopIdentityKey From(string manufacturer, string serial, string systemUuid, string boardSerial, bool allowBoardSerial = false)
        {
            string maker = CanonicalMaker(manufacturer);
            string cleanSerial = Compact(DeviceIdentity.CleanSerial(serial));
            string cleanUuid = DeviceIdentity.CleanUuid(systemUuid);
            string cleanBoard = Compact(DeviceIdentity.CleanSerial(boardSerial));

            bool serialUsable = cleanSerial != null && cleanSerial.Length >= MinSerialLength;
            if (serialUsable && maker != null)
                return new LaptopIdentityKey(LaptopIdentityMethod.Serial, "serial:" + maker + ":" + cleanSerial, null);

            if (cleanUuid != null)
                return new LaptopIdentityKey(LaptopIdentityMethod.SystemUuid, "uuid:" + cleanUuid, null);

            bool boardUsable = cleanBoard != null && cleanBoard.Length >= MinSerialLength;
            if (allowBoardSerial && boardUsable && maker != null)
                return new LaptopIdentityKey(LaptopIdentityMethod.Board, "board:" + maker + ":" + cleanBoard, null);

            string reason;
            if (serialUsable && maker == null) reason = "A serial number was read but the manufacturer is unknown, and no usable system UUID was reported.";
            else if (cleanSerial != null) reason = "The serial number is too short to be reliable, and no usable system UUID was reported.";
            else if (boardUsable && !allowBoardSerial) reason = "Only a mainboard serial was reported; it is not an approved identifier.";
            else reason = "The laptop reports no usable serial number or system UUID (missing or a firmware placeholder).";
            return Unverified(reason);
        }

        /// <summary>Upper-case manufacturer with no punctuation, after brand normalisation; null when unknown.</summary>
        public static string CanonicalMaker(string manufacturer)
        {
            if (string.IsNullOrWhiteSpace(manufacturer) || BrandCatalog.IsPlaceholder(manufacturer)) return null;
            string brand = BrandCatalog.Normalize(manufacturer);
            string name = DeviceIdentity.NormalizeName(string.IsNullOrWhiteSpace(brand) ? manufacturer : brand);
            return name.Length == 0 || name == "UNKNOWN" || name == "UNKNOWNBRAND" ? null : name;
        }

        private static string Compact(string cleaned) =>
            cleaned == null ? null : Regex.Replace(cleaned, @"[^A-Z0-9]", "");

        public bool Equals(LaptopIdentityKey other) =>
            other != null && IsVerified && other.IsVerified && string.Equals(Key, other.Key, StringComparison.Ordinal);

        /// <summary>Two unverified identities are never equal: they must not be merged.</summary>
        public override bool Equals(object obj) => ReferenceEquals(this, obj) || Equals(obj as LaptopIdentityKey);
        public override int GetHashCode() => IsVerified ? Key.GetHashCode() : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
        public override string ToString() => IsVerified ? Key : "unverified (" + Reason + ")";
    }
}
