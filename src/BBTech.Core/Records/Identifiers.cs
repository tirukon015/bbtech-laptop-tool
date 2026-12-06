using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BBTech.Core.Records
{
    /// <summary>
    /// Identity of ONE act of inspecting a laptop in one mode. It is created when the inspection starts
    /// and never changes. Every delivery method (server backup, ITMS relay, QR, JSON export) carries this
    /// same id, and it is the ITMS <c>request_id</c>, so ITMS can never receive one inspection twice.
    ///
    /// It says nothing about which laptop was inspected (<see cref="LaptopIdentityKey"/>) or which USB
    /// stick was used (<see cref="UsbRegistrationId"/>). The three are separate types on purpose.
    ///
    /// Text form: lower-case dashed UUID ("D" format), which is what ITMS validates.
    /// </summary>
    public struct InspectionId : IEquatable<InspectionId>
    {
        private readonly Guid _value;

        private InspectionId(Guid value) { _value = value; }

        public static InspectionId New() => new InspectionId(Guid.NewGuid());

        public bool IsEmpty => _value == Guid.Empty;

        /// <summary>Accepts dashed, braced or 32-digit forms (older records used the 32-digit form).</summary>
        public static bool TryParse(string text, out InspectionId id)
        {
            id = default(InspectionId);
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (!Guid.TryParse(text.Trim(), out Guid g) || g == Guid.Empty) return false;
            id = new InspectionId(g);
            return true;
        }

        public static InspectionId Parse(string text) =>
            TryParse(text, out InspectionId id) ? id : throw new FormatException("Not a valid inspection id: \"" + text + "\".");

        public override string ToString() => _value.ToString("D").ToLowerInvariant();

        public bool Equals(InspectionId other) => _value == other._value;
        public override bool Equals(object obj) => obj is InspectionId other && Equals(other);
        public override int GetHashCode() => _value.GetHashCode();
        public static bool operator ==(InspectionId a, InspectionId b) => a.Equals(b);
        public static bool operator !=(InspectionId a, InspectionId b) => !a.Equals(b);
    }

    /// <summary>
    /// Registration id of an inspection USB stick, issued by the BBTech server when an administrator
    /// registers the stick: <c>BBT-USB-0007</c>. It identifies the stick across laptops, drive letters,
    /// volume labels and re-formatting. It is an identifier, not a credential: the server trusts a stick
    /// only when its requests are signed with the key registered for the current generation.
    /// </summary>
    public struct UsbRegistrationId : IEquatable<UsbRegistrationId>
    {
        public const string Prefix = "BBT-USB-";
        private static readonly Regex Pattern = new Regex(@"^BBT-USB-([0-9]{4,9})$", RegexOptions.CultureInvariant);

        private readonly string _value;

        private UsbRegistrationId(string value) { _value = value; }

        public bool IsEmpty => string.IsNullOrEmpty(_value);

        /// <summary>The sequence number inside the id (7 for BBT-USB-0007).</summary>
        public int Number => IsEmpty ? 0 : int.Parse(_value.Substring(Prefix.Length), CultureInfo.InvariantCulture);

        public static UsbRegistrationId FromNumber(int number)
        {
            if (number < 1 || number > 999999999) throw new ArgumentOutOfRangeException(nameof(number));
            return new UsbRegistrationId(Prefix + number.ToString("0000", CultureInfo.InvariantCulture));
        }

        public static bool TryParse(string text, out UsbRegistrationId id)
        {
            id = default(UsbRegistrationId);
            if (string.IsNullOrWhiteSpace(text)) return false;
            string t = text.Trim().ToUpperInvariant();
            var m = Pattern.Match(t);
            if (!m.Success) return false;
            if (!int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 1) return false;
            id = FromNumber(n); // one canonical spelling per number
            return true;
        }

        public static UsbRegistrationId Parse(string text) =>
            TryParse(text, out UsbRegistrationId id) ? id : throw new FormatException("Not a valid USB registration id: \"" + text + "\".");

        public override string ToString() => _value ?? "";

        public bool Equals(UsbRegistrationId other) => string.Equals(_value ?? "", other._value ?? "", StringComparison.Ordinal);
        public override bool Equals(object obj) => obj is UsbRegistrationId other && Equals(other);
        public override int GetHashCode() => (_value ?? "").GetHashCode();
        public static bool operator ==(UsbRegistrationId a, UsbRegistrationId b) => a.Equals(b);
        public static bool operator !=(UsbRegistrationId a, UsbRegistrationId b) => !a.Equals(b);
    }

    /// <summary>
    /// The USB a record came from: its registration id and the credential generation in force when the
    /// record was sealed. The generation starts at 1 and increases each time the stick is recovered after
    /// formatting, so two physical sticks can never be active under one identity.
    /// </summary>
    public sealed class UsbSource
    {
        public UsbRegistrationId RegistrationId { get; }
        public int Generation { get; }

        public UsbSource(UsbRegistrationId registrationId, int generation)
        {
            if (registrationId.IsEmpty) throw new ArgumentException("A USB source needs a registration id.", nameof(registrationId));
            if (generation < 1) throw new ArgumentOutOfRangeException(nameof(generation), "Generation starts at 1.");
            RegistrationId = registrationId;
            Generation = generation;
        }

        public override string ToString() => RegistrationId + " (generation " + Generation.ToString(CultureInfo.InvariantCulture) + ")";
    }
}
