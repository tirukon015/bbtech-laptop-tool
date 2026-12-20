using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Testing;
using Xunit;

namespace BBTech.Core.Tests
{
    /// <summary>
    /// 2.11: the keyboard drawn and counted is the one of the laptop's model, an unknown model gets a clearly
    /// unverified generic layout, and only keys of the chosen layout decide completion. These are simulated: no
    /// test here proves a layout against a physical keyboard.
    /// </summary>
    public sealed class KeyboardLayoutTests
    {
        private static List<string> Ids(KeyboardLayout l) => l.ExpectedIds;
        private const string PrtSc = "VK2C", Menu = "VK5D", Home = "VK24", PgUp = "VK21", Ins = "VK2D", Del = "VK2E";

        // ---------------------------------------------------------------- detection by model

        [Theory]
        [InlineData("Lenovo", "ThinkPad T480", "20L5", "thinkpad-14")]
        [InlineData("LENOVO", "ThinkPad T14 Gen 1", "20S0", "thinkpad-14")]
        [InlineData("Lenovo", "ThinkPad T590", "20N4", "thinkpad-15-numpad")]
        [InlineData("Dell Inc.", "Latitude 7490", "", "latitude-5490")]
        [InlineData("Dell", "Latitude 5410", "", "latitude-5400")]
        [InlineData("Dell", "Latitude 5420", "", "latitude-5420")]
        [InlineData("Dell", "Latitude 5520", "", "latitude-5520")]
        [InlineData("Dell", "XPS 13 9310", "", "xps-13-9310")]
        [InlineData("HP", "HP EliteBook 840 G5", "", "elitebook-840-g5")]
        [InlineData("Hewlett-Packard", "HP EliteBook 845 G7 Notebook PC", "", "elitebook-840-g7")]
        [InlineData("HP", "HP ProBook 450 G6", "", "probook-450-g6")]
        public void A_known_model_gets_its_own_layout(string manufacturer, string model, string number, string layoutId)
        {
            var c = KeyboardLayoutCatalog.Select(manufacturer, model, number);
            Assert.True(c.ModelMatched);
            Assert.Equal(layoutId, c.Layout.Id);
            Assert.Equal(KeyboardLayoutStatus.Documented, c.Layout.Status);
            Assert.NotEqual("", c.Layout.Source);
            Assert.Contains("Not yet confirmed on a physical unit", c.Explanation);   // documented is not the same as verified on hardware
        }

        [Theory]
        [InlineData("Lenovo", "ThinkPad T480s")]            // the "s" models were not confirmed
        [InlineData("Lenovo", "ThinkPad T14 Gen 3")]
        [InlineData("Lenovo", "ThinkPad T14s Gen 1")]
        [InlineData("HP", "HP EliteBook 840 G8 Notebook PC")]
        [InlineData("HP", "HP EliteBook 850 G5")]
        [InlineData("Dell", "Latitude 5590")]
        [InlineData("Dell", "XPS 13 9310 2-in-1")]
        [InlineData("Acer", "Aspire A515-56")]
        [InlineData("HP", "Latitude 7490")]                 // another maker's model name never matches
        [InlineData("", "")]
        [InlineData(null, null)]
        [InlineData("Dell", "Unknown")]
        public void An_unknown_or_unconfirmed_model_gets_the_generic_layout_and_is_told_so(string manufacturer, string model)
        {
            var c = KeyboardLayoutCatalog.Select(manufacturer, model);
            Assert.False(c.ModelMatched);
            Assert.Equal(KeyboardLayoutCatalog.GenericId, c.Layout.Id);
            Assert.Equal(KeyboardLayoutStatus.Unverified, c.Layout.Status);
            Assert.False(c.Layout.IsVerifiedForModel);
            Assert.Contains("NOT verified", c.Explanation);
        }

        [Fact]
        public void The_generic_layout_never_shows_keys_that_only_some_laptops_have()
        {
            var ids = Ids(KeyboardLayoutCatalog.Generic());
            foreach (string id in new[] { PrtSc, Menu, Home, "VK23", PgUp, "VK22", Ins, KeyboardKeys.RCtrl, KeyboardKeys.IsoExtra, "NP5", "VK90" }) Assert.DoesNotContain(id, ids);
            foreach (string id in new[] { "VK1B", "VK70", "VK7B", Del, "VK51", KeyboardKeys.Enter, KeyboardKeys.LShift, KeyboardKeys.RShift, KeyboardKeys.LCtrl, KeyboardKeys.LAlt, KeyboardKeys.RAlt, "VK20", "VK25", "VK26" })
                Assert.Contains(id, ids);
            Assert.False(KeyboardLayoutCatalog.Generic().HasNumpad);
        }

        // ---------------------------------------------------------------- models really differ

        [Fact]
        public void Different_models_expect_different_keys()
        {
            var thinkpad = Ids(KeyboardLayoutCatalog.ById("thinkpad-14"));
            var dell5420 = Ids(KeyboardLayoutCatalog.ById("latitude-5420"));
            var dell5490 = Ids(KeyboardLayoutCatalog.ById("latitude-5490"));
            var hp840 = Ids(KeyboardLayoutCatalog.ById("elitebook-840-g5"));

            Assert.Contains(PrtSc, thinkpad); Assert.Contains(Home, thinkpad); Assert.Contains(PgUp, thinkpad); Assert.DoesNotContain(Menu, thinkpad);
            Assert.DoesNotContain(PrtSc, dell5420); Assert.DoesNotContain(PgUp, dell5420); Assert.DoesNotContain(Home, dell5420); Assert.Contains(Ins, dell5420);
            Assert.Contains(PrtSc, dell5490); Assert.Contains(PgUp, dell5490); Assert.DoesNotContain(Home, dell5490);
            Assert.Contains(Menu, hp840); Assert.Contains(Home, hp840); Assert.DoesNotContain(PrtSc, hp840); Assert.DoesNotContain(Ins, hp840);

            Assert.True(KeyboardLayoutCatalog.ById("thinkpad-15-numpad").HasNumpad);
            Assert.Contains("NP7", Ids(KeyboardLayoutCatalog.ById("latitude-5520")));
            Assert.False(KeyboardLayoutCatalog.ById("thinkpad-14").HasNumpad);
        }

        [Fact]
        public void Every_layout_is_well_formed_no_key_twice_and_Fn_and_special_keys_are_never_counted()
        {
            var all = KeyboardLayoutCatalog.All.Concat(new[] { KeyboardLayoutCatalog.Generic(), KeyboardLayoutCatalog.Generic(true) })
                .Concat(KeyboardLayoutCatalog.All.Select(l => KeyboardLayoutCatalog.ById(l.Id + "-iso"))).ToList();
            Assert.True(KeyboardLayoutCatalog.All.Count >= 11);
            Assert.Equal(all.Count, all.Select(l => l.Id).Distinct().Count());
            foreach (var l in all)
            {
                var testable = l.Keys.Where(k => k.Testable).Select(k => k.Id).ToList();
                Assert.True(testable.Count == testable.Distinct().Count(), l.Id + " draws a key twice: " + string.Join(",", testable.GroupBy(x => x).Where(g => g.Count() > 1).Select(g => g.Key)));
                Assert.DoesNotContain(KeyboardKeys.Fn, l.ExpectedIds);
                Assert.DoesNotContain(l.ExpectedIds, id => id.StartsWith("SPECIAL:"));
                Assert.InRange(l.ExpectedIds.Count, 70, 110);
                foreach (var letter in "QWERTYUIOPASDFGHJKLZXCVBNM") Assert.Contains(KeyboardKeys.Vk(letter), l.ExpectedIds);
            }
        }

        [Fact]
        public void The_ISO_variant_has_the_extra_key_and_is_never_called_verified()
        {
            var iso = KeyboardLayoutCatalog.ById("thinkpad-14-iso");
            Assert.Contains(KeyboardKeys.IsoExtra, iso.ExpectedIds);
            Assert.Equal(KeyboardLayoutCatalog.ById("thinkpad-14").ExpectedIds.Count + 1, iso.ExpectedIds.Count);
            Assert.Equal(KeyboardLayoutStatus.Unverified, iso.Status);          // only the US variant was documented
            Assert.Contains(KeyboardKeys.IsoExtra, KeyboardLayoutCatalog.Generic(true).ExpectedIds);
            Assert.Null(KeyboardLayoutCatalog.ById("no-such-layout"));
        }

        // ---------------------------------------------------------------- completion from the expected keys only

        [Fact]
        public void Completion_counts_only_the_keys_of_the_chosen_layout()
        {
            var layout = KeyboardLayoutCatalog.ById("latitude-5420");
            var run = new KeyboardRun(layout);
            foreach (string id in layout.ExpectedIds) Assert.True(run.Press(id));
            Assert.True(run.Complete);                                           // nothing is missing although this keyboard has no PrtSc, Menu, PgUp…
            Assert.Equal(layout.ExpectedIds.Count, run.Total);
            Assert.Empty(run.Untested);

            // The same presses on the old one-size-fits-all idea would have left PrtSc and Menu "not pressed".
            var thinkpad = new KeyboardRun(KeyboardLayoutCatalog.ById("thinkpad-14"));
            foreach (string id in layout.ExpectedIds) thinkpad.Press(id);
            Assert.False(thinkpad.Complete);
            Assert.Contains(PrtSc, thinkpad.Untested);
        }

        [Fact]
        public void A_key_outside_the_layout_is_shown_as_extra_and_never_counted_and_no_key_counts_twice()
        {
            var run = new KeyboardRun(KeyboardLayoutCatalog.Generic());
            int total = run.Total;
            Assert.False(run.Press(PrtSc));
            Assert.False(run.Press("VKAD"));
            Assert.True(run.Press("VK51")); Assert.True(run.Press("VK51")); Assert.True(run.Press("VK51"));
            Assert.Equal(total, run.Total);
            Assert.Equal(1, run.Done);
            Assert.Equal(new[] { PrtSc, "VKAD" }.OrderBy(x => x), run.Extra.OrderBy(x => x));
        }

        [Fact]
        public void Untested_failed_and_working_keys_are_told_apart_and_a_detected_layout_is_not_a_tested_keyboard()
        {
            var layout = KeyboardLayoutCatalog.ById("thinkpad-14");
            var run = new KeyboardRun(layout);
            Assert.False(run.Complete);                                          // a layout alone tests nothing
            Assert.Equal(0, run.Done);
            foreach (string id in layout.ExpectedIds.Where(i => i != PrtSc && i != "VK4E")) run.Press(id);
            run.SetFailed("VK4E", true);                                         // N does not work
            Assert.Equal(new[] { "VK4E" }, run.Failed);
            Assert.Equal(new[] { PrtSc }, run.Untested);
            Assert.Equal(run.Total - 2, run.Working.Count);
            Assert.False(run.Complete);

            run.Press(PrtSc);
            Assert.False(run.Complete);                                          // every key pressed, but one is marked as not working
            Assert.Contains("not working: N", run.Summary());
            run.SetFailed("VK4E", false); run.Press("VK4E");
            Assert.True(run.Complete);
            Assert.StartsWith("Keys " + run.Total + "/" + run.Total, run.Summary());
        }

        [Fact]
        public void A_drawn_key_that_this_unit_does_not_have_is_taken_out_of_the_count_until_it_is_pressed()
        {
            var layout = KeyboardLayoutCatalog.ById("elitebook-840-g5");
            var run = new KeyboardRun(layout);
            int total = run.Total;
            run.SetAbsent(Menu, true);
            Assert.Equal(total - 1, run.Total);
            Assert.DoesNotContain(Menu, run.Untested);
            foreach (string id in layout.ExpectedIds.Where(i => i != Menu)) run.Press(id);
            Assert.True(run.Complete);
            Assert.Contains("not on this keyboard: Menu", run.Summary());
            run.Press(Menu);                                                     // it reported itself: it exists after all
            Assert.Equal(total, run.Total);
            Assert.False(run.IsAbsent(Menu));
            run.SetAbsent("VK51", true);                                         // a key that was pressed cannot be declared absent
            Assert.False(run.IsAbsent("VK51"));
        }

        [Fact]
        public void A_keypad_the_tester_adds_counts_and_one_that_is_removed_does_not()
        {
            var run = new KeyboardRun(KeyboardLayoutCatalog.Generic());
            int total = run.Total;
            var pad = KeyboardLayoutCatalog.StandardNumpad.SelectMany(r => KeyboardKeys.Row(r)).Select(s => s.Key.Id).ToList();
            Assert.Equal(17, pad.Count);
            run.Expect(pad); run.Expect(pad);
            Assert.Equal(total + 17, run.Total);
            run.StopExpecting(pad);
            Assert.Equal(total, run.Total);
            Assert.Equal(KeyboardLayoutCatalog.ById("thinkpad-14").ExpectedIds.Count + 17, new KeyboardRun(KeyboardLayoutCatalog.ById("thinkpad-15-numpad")).Total);
        }

        [Fact]
        public void The_record_says_which_layout_was_used_and_whether_it_was_verified()
        {
            var generic = new KeyboardRun(KeyboardLayoutCatalog.Generic());
            Assert.Contains("not verified for this model", generic.Summary());
            Assert.Contains("layout_status=Generic layout, not verified for this model", generic.Evidence("Acer Aspire A515"));
            Assert.Contains("laptop_detected_as=Acer Aspire A515", generic.Evidence("Acer Aspire A515"));
            var known = new KeyboardRun(KeyboardLayoutCatalog.ById("thinkpad-14"));
            Assert.DoesNotContain("not verified", known.Summary());
            Assert.Contains("keys_expected=" + known.Total, known.Evidence("Lenovo ThinkPad T480"));
            Assert.Contains("layout_source=Lenovo user guides", known.Evidence(""));
        }

        // ---------------------------------------------------------------- which physical key a message came from

        [Theory]
        [InlineData(0x10, 0x2A, false, "LShift")] [InlineData(0x10, 0x36, false, "RShift")]
        [InlineData(0x11, 0x1D, false, "LCtrl")] [InlineData(0x11, 0x1D, true, "RCtrl")]
        [InlineData(0x12, 0x38, true, "RAlt")] [InlineData(0x0D, 0x1C, false, "Enter")] [InlineData(0x0D, 0x1C, true, "NumEnter")]
        [InlineData(0x67, 0x47, false, "NP7")] [InlineData(0x24, 0x47, false, "NP7")] [InlineData(0x24, 0x47, true, "VK24")]
        [InlineData(0x6F, 0x35, true, "NP_DIV")] [InlineData(0x2E, 0x53, true, "VK2E")] [InlineData(0x2C, 0x37, true, "VK2C")]
        [InlineData(0x51, 0x10, false, "VK51")]             // Q on a US input language
        [InlineData(0x41, 0x10, false, "VK51")]             // the same physical key with a French (AZERTY) input language sends "A"
        [InlineData(0x5A, 0x15, false, "VK59")]             // German: the key in the Y position sends "Z"
        [InlineData(0xE2, 0x56, false, "VKE2")] [InlineData(0xDC, 0x56, false, "VKE2")]   // the ISO key, whatever the language calls it
        [InlineData(0x7A, 0x57, false, "VK7A")] [InlineData(0xAD, 0x20, true, "VKAD")] [InlineData(0xFF, 0x00, false, "VKFF")]
        public void A_key_is_identified_by_where_it_is_not_by_the_Windows_input_language(int vk, int scan, bool extended, string id) =>
            Assert.Equal(id, KeyboardKeys.IdFor(vk, scan, extended));

        // ---------------------------------------------------------------- USB device details

        [Fact]
        public void Usb_details_are_read_from_what_Windows_reports_and_nothing_is_made_up()
        {
            var stick = UsbDeviceInfo.FromDeviceId(@"USB\VID_0781&PID_5581\4C530001230515116284", "USB Mass Storage Device", "Compatible USB storage device");
            Assert.Equal("0781", stick.VendorId); Assert.Equal("5581", stick.ProductId); Assert.Equal("4C530001230515116284", stick.Serial);
            Assert.Equal("", stick.Manufacturer);                                // Windows' placeholder is not a manufacturer
            Assert.True(stick.OwnsDisk(@"USBSTOR\DISK&VEN_SANDISK&PROD_ULTRA&REV_1.00\4C530001230515116284&0"));
            Assert.False(stick.OwnsDisk(@"USBSTOR\DISK&VEN_KINGSTON&PROD_DT&REV_1.00\AA00000000000489&0"));
            stick.Model = "SanDisk Ultra USB Device"; stick.CapacityBytes = 30752636928; stick.Port = 2;
            Assert.Equal("USB Mass Storage Device, model SanDisk Ultra USB Device, 31 GB, VID 0781 PID 5581, serial 4C530001230515116284", stick.Describe());

            var mouse = UsbDeviceInfo.FromDeviceId(@"USB\VID_046D&PID_C077\6&2A1B3C4D&0&2", "HID-compliant mouse", "Logitech");
            Assert.Equal("", mouse.Serial);                                      // an id Windows generated is not a serial number
            Assert.Equal("", mouse.CapacityText); Assert.Equal("", mouse.Model);
            mouse.Port = 1;
            Assert.Equal("HID-compliant mouse, by Logitech, VID 046D PID C077", mouse.Describe());

            string evidence = UsbDeviceInfo.Evidence(new[] { stick, mouse, new UsbDeviceInfo { Name = "not counted" } }, 3, 2);
            Assert.Equal(new[] { "usb_ports_on_laptop=3", "usb_ports_confirmed=2", "usb_port_1=" + mouse.Describe(), "usb_port_2=" + stick.Describe() }, evidence.Split('\n'));
            Assert.Equal("USB device", new UsbDeviceInfo().Describe());
        }
    }
}
