using System.Text;
using BBTech.Core.Storage;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>2.4.0: "46 �C" in DETECT. A Hard Disk Sentinel report in Windows text was read as UTF-8.</summary>
    public sealed class ReportTextTests
    {
        private const string Line = "<Current_Temperature>46 °C</Current_Temperature>";

        [Fact]
        public void The_degree_sign_survives_whatever_encoding_the_report_was_written_in()
        {
            Assert.Equal(Line, ReportText.Decode(Encoding.GetEncoding(1252).GetBytes(Line)));          // Windows text, no signature
            Assert.Equal(Line, ReportText.Decode(new UTF8Encoding(false).GetBytes(Line)));             // UTF-8, no signature
            Assert.Equal(Line, ReportText.Decode(Concat(Encoding.UTF8.GetPreamble(), Encoding.UTF8.GetBytes(Line))));
            Assert.Equal(Line, ReportText.Decode(Concat(Encoding.Unicode.GetPreamble(), Encoding.Unicode.GetBytes(Line))));
            Assert.Equal("", ReportText.Decode(new byte[0]));
        }

        [Fact]
        public void An_already_damaged_value_is_repaired()
        {
            Assert.Equal("46 °C", ReportText.FixDegree("46 �C"));
            Assert.Equal("46 °C", ReportText.FixDegree("46 Â°C"));
            Assert.Equal("46 °C", ReportText.FixDegree("46 °C"));
            Assert.Equal("", ReportText.FixDegree(""));
        }

        private static byte[] Concat(byte[] a, byte[] b) { var r = new byte[a.Length + b.Length]; a.CopyTo(r, 0); b.CopyTo(r, a.Length); return r; }
    }
}
