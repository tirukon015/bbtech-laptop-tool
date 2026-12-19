using System.IO;
using System.Text;

namespace BBTech.Core.Storage
{
    /// <summary>
    /// Reads a report written by another program (Hard Disk Sentinel, BatteryInfoView). Such tools write UTF-16 or
    /// UTF-8 with a signature, or plain Windows text where "°" is the single byte B0; reading that as UTF-8 turned
    /// "46 °C" into "46 �C". The signature decides; without one, valid UTF-8 is UTF-8 and anything else is
    /// Windows-1252.
    /// </summary>
    public static class ReportText
    {
        public static string Read(string path) => Decode(File.ReadAllBytes(path));

        public static string Decode(byte[] b)
        {
            if (b == null || b.Length == 0) return "";
            if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
            if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
            if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(b, 2, b.Length - 2);
            try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(b); }
            catch (DecoderFallbackException) { return Encoding.GetEncoding(1252).GetString(b); }
        }

        /// <summary>Repairs a value already damaged by a wrong decoding ("46 �C", "46 Â°C") so it is shown as "46 °C".</summary>
        public static string FixDegree(string value) =>
            string.IsNullOrEmpty(value) ? value : value.Replace("Â°", "°").Replace("�C", "°C").Replace("�F", "°F");
    }
}
