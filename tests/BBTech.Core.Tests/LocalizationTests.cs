using System;
using System.IO;
using System.Text;
using BBTech.Core.Localization;
using Xunit;

namespace BBTech.Core.Tests
{
    [Collection("localization")]
    public sealed class LocalizationTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "bbtech-lang-" + Guid.NewGuid().ToString("N"));
        public LocalizationTests() { Directory.CreateDirectory(_dir); L.Reset(); }
        public void Dispose() { L.Reset(); try { Directory.Delete(_dir, true); } catch { } }

        [Fact]
        public void English_is_the_default_and_a_missing_translation_falls_back_to_it()
        {
            Assert.Equal("Send to ITMS", L.T("Send to ITMS"));
            File.WriteAllText(Path.Combine(_dir, "bn.json"), "{\"Home\":\"হোম\",\"{0} waiting\":\"অপেক্ষায় {0}\",\"Broken {0}\":\"ভাঙা {5}\"}", new UTF8Encoding(false));
            Assert.True(L.Load(_dir, "bn"));
            Assert.Equal("bn", L.Language);
            Assert.Equal("হোম", L.T("Home"));                       // Unicode text survives
            Assert.Equal("অপেক্ষায় 3", L.T("{0} waiting", 3));      // the translator may move the placeholder
            Assert.Equal("Send to ITMS", L.T("Send to ITMS"));      // not translated: English
            Assert.Equal("Broken 1", L.T("Broken {0}", 1));         // a broken translation never breaks the screen
        }

        [Fact]
        public void A_missing_or_damaged_language_file_leaves_English()
        {
            Assert.False(L.Load(_dir, "xx"));
            File.WriteAllText(Path.Combine(_dir, "de.json"), "not json");
            Assert.False(L.Load(_dir, "de"));
            Assert.False(L.Load(_dir, "..\\..\\x"));
            Assert.Equal("en", L.Language);
            Assert.Equal("Home", L.T("Home"));
        }

        [Fact]
        public void Numbers_units_and_dates_do_not_depend_on_the_Windows_region()
        {
            var before = System.Threading.Thread.CurrentThread.CurrentCulture;
            try
            {
                System.Threading.Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
                Assert.Equal("46.5", L.Number(46.5, 1));
                Assert.Equal("46 °C", L.Unit(46, "°C"));
                Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$", L.DateTimeText(DateTime.UtcNow));
            }
            finally { System.Threading.Thread.CurrentThread.CurrentCulture = before; }
        }
    }
}
