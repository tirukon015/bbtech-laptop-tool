using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BBTech.Core.Testing
{
    /// <summary>One physical key. <see cref="Id"/> is the id the keyboard test gives to that key's presses.</summary>
    public sealed class KeyboardKey
    {
        public string Id { get; set; }
        public string Label { get; set; }
        /// <summary>
        /// False for a key that sends no key message to Windows by itself (Fn): it is drawn where it sits, but it
        /// can be neither tested nor counted.
        /// </summary>
        public bool Testable { get; set; } = true;
    }

    /// <summary>One position in a row: a key, two half-height keys above each other, or an empty gap.</summary>
    public sealed class KeySlot
    {
        /// <summary>Width in key units (1 = an ordinary letter key).</summary>
        public double Width { get; set; } = 1;
        public KeyboardKey Key { get; set; }
        /// <summary>The lower half-height key when two share one position (arrow clusters); otherwise null.</summary>
        public KeyboardKey Lower { get; set; }
        public bool IsGap => Key == null;
    }

    public static class KeyboardLayoutStatus
    {
        /// <summary>Read from the manufacturer's user guide or a photo of the genuine keyboard part for this model family. Not confirmed on a physical unit by BBTECH.</summary>
        public const string Documented = "DOCUMENTED";
        /// <summary>The model is not in the catalogue: only keys every laptop keyboard has are expected.</summary>
        public const string Unverified = "UNVERIFIED";
    }

    /// <summary>The physical keyboard of a model family: which keys exist and where they sit.</summary>
    public sealed class KeyboardLayout
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Manufacturer { get; set; } = "";
        /// <summary>The models this layout was documented for, as people write them.</summary>
        public string Models { get; set; } = "";
        /// <summary>Regular expressions matched against "model model-number family" (case-insensitive).</summary>
        public string[] ModelPatterns { get; set; } = new string[0];
        /// <summary>The regional variant drawn, for example "US (ANSI)".</summary>
        public string Region { get; set; } = "US (ANSI)";
        public string Status { get; set; } = KeyboardLayoutStatus.Unverified;
        /// <summary>Where the layout comes from (document title and address); empty for the generic layout.</summary>
        public string Source { get; set; } = "";
        public string Notes { get; set; } = "";
        public List<List<KeySlot>> Rows { get; } = new List<List<KeySlot>>();
        /// <summary>The numeric keypad block, when this model has one; empty otherwise.</summary>
        public List<List<KeySlot>> Numpad { get; } = new List<List<KeySlot>>();
        public bool IsVerifiedForModel => Status == KeyboardLayoutStatus.Documented;

        private static IEnumerable<KeyboardKey> KeysOf(IEnumerable<List<KeySlot>> rows) =>
            rows.SelectMany(r => r).SelectMany(s => new[] { s.Key, s.Lower }).Where(k => k != null);

        public IEnumerable<KeyboardKey> Keys => KeysOf(Rows).Concat(KeysOf(Numpad));
        /// <summary>The keys the test expects: every key of the layout that can be tested. Never a key the layout does not have.</summary>
        public List<string> ExpectedIds => Keys.Where(k => k.Testable).Select(k => k.Id).Distinct().ToList();
        public bool HasNumpad => Numpad.Count > 0;
        public string Label(string id) => Keys.FirstOrDefault(k => k.Id == id)?.Label ?? KeyboardKeys.Name(id);
    }

    /// <summary>The layout chosen for a laptop, and how sure that choice is.</summary>
    public sealed class KeyboardLayoutChoice
    {
        public KeyboardLayout Layout { get; set; }
        /// <summary>True when the laptop's model matched a catalogue entry; false for the generic fallback.</summary>
        public bool ModelMatched { get; set; }
        /// <summary>What the choice was made from ("Lenovo ThinkPad T480 20L5").</summary>
        public string DetectedAs { get; set; } = "";
        /// <summary>One sentence for the tester: what is shown and how far it can be trusted.</summary>
        public string Explanation { get; set; } = "";
    }

    /// <summary>Key ids and names shared by the layouts and the keyboard test.</summary>
    public static class KeyboardKeys
    {
        public const string Enter = "Enter", NumEnter = "NumEnter", LShift = "LShift", RShift = "RShift", LCtrl = "LCtrl", RCtrl = "RCtrl", LAlt = "LAlt", RAlt = "RAlt", Fn = "FN";
        /// <summary>The extra key of ISO keyboards between left Shift and Z.</summary>
        public const string IsoExtra = "VKE2";

        public static string Vk(int vk) => "VK" + vk.ToString("X2", CultureInfo.InvariantCulture);

        // Scan codes (set 1, as Windows reports them) of the keys of the main block, by POSITION. The id is the one the
        // US layout gives that position, so a French or German Windows input language does not move keys around in the test.
        private static readonly Dictionary<int, string> ByScan = BuildScanTable();

        private static Dictionary<int, string> BuildScanTable()
        {
            var m = new Dictionary<int, string> { [0x01] = Vk(0x1B), [0x0C] = Vk(0xBD), [0x0D] = Vk(0xBB), [0x0E] = Vk(0x08), [0x0F] = Vk(0x09),
                [0x1A] = Vk(0xDB), [0x1B] = Vk(0xDD), [0x27] = Vk(0xBA), [0x28] = Vk(0xDE), [0x29] = Vk(0xC0), [0x2B] = Vk(0xDC),
                [0x33] = Vk(0xBC), [0x34] = Vk(0xBE), [0x35] = Vk(0xBF), [0x39] = Vk(0x20), [0x3A] = Vk(0x14), [0x56] = IsoExtra, [0x57] = Vk(0x7A), [0x58] = Vk(0x7B) };
            const string digits = "1234567890", row1 = "QWERTYUIOP", row2 = "ASDFGHJKL", row3 = "ZXCVBNM";
            for (int i = 0; i < digits.Length; i++) m[0x02 + i] = Vk(digits[i]);
            for (int i = 0; i < row1.Length; i++) m[0x10 + i] = Vk(row1[i]);
            for (int i = 0; i < row2.Length; i++) m[0x1E + i] = Vk(row2[i]);
            for (int i = 0; i < row3.Length; i++) m[0x2C + i] = Vk(row3[i]);
            for (int i = 0; i < 10; i++) m[0x3B + i] = Vk(0x70 + i);   // F1-F10
            return m;
        }

        private static readonly Dictionary<int, string> NumpadByScan = new Dictionary<int, string>
        {
            { 0x47, "NP7" }, { 0x48, "NP8" }, { 0x49, "NP9" }, { 0x4B, "NP4" }, { 0x4C, "NP5" }, { 0x4D, "NP6" },
            { 0x4F, "NP1" }, { 0x50, "NP2" }, { 0x51, "NP3" }, { 0x52, "NP0" }, { 0x53, "NP_DEC" },
        };

        /// <summary>
        /// The id of the physical key behind one key message. Left and right modifiers, Enter and keypad Enter, and
        /// keypad keys are told apart; keys of the main block are identified by their position (scan code), so the
        /// Windows input language does not matter; everything else by its virtual key.
        /// </summary>
        public static string IdFor(int vk, int scan, bool extended)
        {
            switch (vk)
            {
                case 0x10: return scan == 0x36 ? RShift : LShift;
                case 0x11: return extended ? RCtrl : LCtrl;
                case 0x12: return extended ? RAlt : LAlt;
                case 0x0D: return extended ? NumEnter : Enter;
                case 0x6A: return "NP_MUL";
                case 0x6B: return "NP_ADD";
                case 0x6D: return "NP_SUB";
                case 0x6E: return "NP_DEC";
                case 0x6F: return "NP_DIV";
            }
            if (vk >= 0x60 && vk <= 0x69) return "NP" + (vk - 0x60);
            // Navigation keys without the extended flag come from the keypad (NumLock off).
            if (!extended && NumpadByScan.TryGetValue(scan, out string np) && (vk == 0x0C || (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E)) return np;
            if (!extended && ByScan.TryGetValue(scan, out string positional)) return positional;
            return Vk(vk);
        }

        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["VK1B"] = "Esc", ["VK2C"] = "PrtSc", ["VK2E"] = "Del", ["VK2D"] = "Ins", ["VK24"] = "Home", ["VK23"] = "End", ["VK21"] = "PgUp", ["VK22"] = "PgDn",
            ["VKC0"] = "`", ["VKBD"] = "-", ["VKBB"] = "=", ["VK08"] = "Backspace", ["VK09"] = "Tab", ["VKDB"] = "[", ["VKDD"] = "]", ["VKDC"] = "\\",
            ["VK14"] = "Caps", ["VKBA"] = ";", ["VKDE"] = "'", [Enter] = "Enter", [LShift] = "Shift", [RShift] = "Shift", ["VKBC"] = ",", ["VKBE"] = ".", ["VKBF"] = "/",
            ["VK26"] = "↑", ["VK25"] = "←", ["VK28"] = "↓", ["VK27"] = "→", [LCtrl] = "Ctrl", [RCtrl] = "Ctrl", ["VK5B"] = "Win", ["VK5C"] = "RWin", [LAlt] = "Alt", [RAlt] = "Alt",
            ["VK20"] = "Space", ["VK5D"] = "Menu", [IsoExtra] = "\\ |", ["VK90"] = "NumLk", ["VK91"] = "ScrLk", ["VK13"] = "Pause", [Fn] = "Fn",
            ["NP_DIV"] = "/", ["NP_MUL"] = "*", ["NP_SUB"] = "-", ["NP_ADD"] = "+", ["NP_DEC"] = ".", [NumEnter] = "Enter",
            ["VKAD"] = "Mute", ["VKAE"] = "Volume down", ["VKAF"] = "Volume up", ["VKB0"] = "Next track", ["VKB1"] = "Previous track", ["VKB2"] = "Stop", ["VKB3"] = "Play/Pause",
            ["VKA6"] = "Browser back", ["VKA7"] = "Browser forward", ["VKAC"] = "Browser home", ["VKB4"] = "Mail", ["VKB7"] = "Calculator", ["VK0C"] = "Clear", ["VK5F"] = "Sleep",
        };

        /// <summary>A short name for a key id, for lists ("PgUp", "F7", "Keypad 4").</summary>
        public static string Name(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            if (Names.TryGetValue(id, out string n)) return id.StartsWith("NP_", StringComparison.Ordinal) || id == NumEnter ? "Keypad " + n : n;
            if (id.StartsWith("NP", StringComparison.Ordinal) && id.Length == 3 && char.IsDigit(id[2])) return "Keypad " + id[2];
            if (id.Length == 4 && id.StartsWith("VK", StringComparison.Ordinal) && int.TryParse(id.Substring(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int vk))
            {
                if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
                if ((vk >= '0' && vk <= '9') || (vk >= 'A' && vk <= 'Z')) return ((char)vk).ToString();
                return "Key 0x" + vk.ToString("X2", CultureInfo.InvariantCulture);
            }
            return id;
        }

        // ---- the small language the catalogue is written in ----------------------------------------------------
        // A row is tokens separated by spaces. "Q" a key; "Bksp:2" a key two units wide; "_:0.5" a gap;
        // "PgUp|Left" two half-height keys in one position (upper|lower); "Fn" a key that cannot be tested.

        private static readonly Dictionary<string, string> Tokens = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Esc"] = "VK1B", ["PrtSc"] = "VK2C", ["Del"] = "VK2E", ["Ins"] = "VK2D", ["Home"] = "VK24", ["End"] = "VK23", ["PgUp"] = "VK21", ["PgDn"] = "VK22",
            ["`"] = "VKC0", ["-"] = "VKBD", ["="] = "VKBB", ["Bksp"] = "VK08", ["Tab"] = "VK09", ["["] = "VKDB", ["]"] = "VKDD", ["\\"] = "VKDC", ["Caps"] = "VK14",
            [";"] = "VKBA", ["'"] = "VKDE", ["Enter"] = Enter, ["LShift"] = LShift, ["RShift"] = RShift, [","] = "VKBC", ["."] = "VKBE", ["/"] = "VKBF",
            ["Up"] = "VK26", ["Left"] = "VK25", ["Down"] = "VK28", ["Right"] = "VK27", ["LCtrl"] = LCtrl, ["RCtrl"] = RCtrl, ["Win"] = "VK5B", ["LAlt"] = LAlt, ["RAlt"] = RAlt,
            ["Space"] = "VK20", ["Menu"] = "VK5D", ["Iso"] = IsoExtra, ["Fn"] = Fn, ["NumLk"] = "VK90", ["ScrLk"] = "VK91", ["Pause"] = "VK13",
            ["N/"] = "NP_DIV", ["N*"] = "NP_MUL", ["N-"] = "NP_SUB", ["N+"] = "NP_ADD", ["N."] = "NP_DEC", ["NEnter"] = NumEnter,
        };

        internal static KeyboardKey Key(string token)
        {
            string id;
            // "*Calc": a key that exists but whose signal to Windows is not documented (calculator, call, power keys): drawn, never counted.
            if (token.Length > 1 && token[0] == '*') return new KeyboardKey { Id = "SPECIAL:" + token.Substring(1), Label = token.Substring(1), Testable = false };
            if (Tokens.TryGetValue(token, out id)) { }
            else if (token.Length == 1 && (char.IsDigit(token[0]) || (token[0] >= 'A' && token[0] <= 'Z'))) id = Vk(token[0]);
            else if (token.Length >= 2 && token[0] == 'F' && int.TryParse(token.Substring(1), out int f) && f >= 1 && f <= 24) id = Vk(0x6F + f);
            else if (token.Length == 2 && token[0] == 'N' && char.IsDigit(token[1])) id = "NP" + token[1];
            else throw new FormatException("Keyboard layout: unknown key \"" + token + "\".");
            string label = Names.TryGetValue(id, out string n) ? n : Name(id);
            if (id.StartsWith("NP", StringComparison.Ordinal) && id.Length == 3) label = id.Substring(2);
            return new KeyboardKey { Id = id, Label = label, Testable = id != Fn };
        }

        public static List<KeySlot> Row(string spec)
        {
            var row = new List<KeySlot>();
            foreach (string raw in (spec ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string token = raw;
                double width = 1;
                int colon = token.LastIndexOf(':');
                if (colon > 0) { width = double.Parse(token.Substring(colon + 1), CultureInfo.InvariantCulture); token = token.Substring(0, colon); }
                if (token == "_") { row.Add(new KeySlot { Width = width }); continue; }
                int bar = token.Length > 2 ? token.IndexOf('|') : -1;
                if (bar > 0) row.Add(new KeySlot { Width = width, Key = Key(token.Substring(0, bar)), Lower = Key(token.Substring(bar + 1)) });
                else row.Add(new KeySlot { Width = width, Key = Key(token) });
            }
            return row;
        }
    }

    /// <summary>
    /// The keyboard layouts the program knows, stored in the program itself so they work offline. A laptop gets the
    /// layout of its model family when the catalogue has one; otherwise the generic layout, which expects only the
    /// keys every laptop keyboard has and says plainly that it is not verified for the model.
    ///
    /// Whether a built-in keyboard is ANSI or ISO, or has a numeric keypad, cannot be read from Windows or the
    /// firmware (the values Windows reports for built-in keyboards are generic), and the Windows input language is
    /// a setting, not hardware. So the model decides; the tester can correct it, and a key that is pressed proves
    /// that it exists.
    /// </summary>
    public static class KeyboardLayoutCatalog
    {
        // The four rows every layout shares; US (ANSI) and ISO (UK/EU) differ in the Enter key and two keys.
        private static readonly string[] AnsiBlock =
        {
            "` 1 2 3 4 5 6 7 8 9 0 - = Bksp:2",
            "Tab:1.5 Q W E R T Y U I O P [ ] \\:1.5",
            "Caps:1.75 A S D F G H J K L ; ' Enter:2.25",
        };
        private static readonly string[] IsoBlock =
        {
            "` 1 2 3 4 5 6 7 8 9 0 - = Bksp:2",
            "Tab:1.5 Q W E R T Y U I O P [ ] _:1.5",
            "Caps:1.75 A S D F G H J K L ; ' \\ Enter:1.25",
        };
        private const string AnsiShiftLetters = "LShift:2.25 Z X C V B N M , . /";
        private const string IsoShiftLetters = "LShift:1.25 Iso Z X C V B N M , . /";

        public const string GenericId = "generic";

        private static KeyboardLayout Build(string id, string name, string manufacturer, string models, string[] patterns, string status, string source, string notes,
            string topRow, string shiftRowEnd, string bottomRow, string[] numpad = null, bool iso = false, string[] rightColumn = null)
        {
            var l = new KeyboardLayout
            {
                Id = id + (iso ? "-iso" : ""), Name = name, Manufacturer = manufacturer, Models = models, ModelPatterns = patterns ?? new string[0], Status = status, Source = source ?? "", Notes = notes ?? "",
                Region = iso ? "ISO (UK / EU)" : "US (ANSI)",
            };
            l.Rows.Add(KeyboardKeys.Row(topRow));
            // rightColumn: one more key at the right end of the number, Tab, Caps and Shift rows (HP's Home / PgUp / PgDn / End column).
            string Right(int i) => rightColumn == null ? "" : " " + rightColumn[i];
            var block = iso ? IsoBlock : AnsiBlock;
            for (int i = 0; i < block.Length; i++) l.Rows.Add(KeyboardKeys.Row(block[i] + Right(i)));
            l.Rows.Add(KeyboardKeys.Row((iso ? IsoShiftLetters : AnsiShiftLetters) + " " + shiftRowEnd + Right(3)));
            l.Rows.Add(KeyboardKeys.Row(bottomRow));
            foreach (string r in numpad ?? new string[0]) l.Numpad.Add(KeyboardKeys.Row(r));
            return l;
        }

        private sealed class Entry
        {
            public string Id, Name, Manufacturer, Models, Source, Notes, Top, ShiftEnd, Bottom;
            public string[] Patterns, Numpad, RightColumn;
            /// <summary>"Lenovo's user guides" or "photos of the genuine keyboard part": what the entry was read from.</summary>
            public string Basis;
            // Only the US variant was documented. The ISO variant of the same model is offered to the tester, as unverified.
            public KeyboardLayout Make(bool iso) => Build(Id, Name, Manufacturer, Models, Patterns, iso ? KeyboardLayoutStatus.Unverified : KeyboardLayoutStatus.Documented, Source,
                (iso ? "The ISO variant of this model was not documented: the tall Enter key and the two extra keys are assumed. " : "") + Notes, Top, ShiftEnd, Bottom, Numpad, iso, RightColumn);
        }

        /// <summary>
        /// The generic layout: only the keys every Windows laptop keyboard has. Print Screen, Insert, Home, End,
        /// Page Up/Down, Menu, right Ctrl, the ISO key and a numeric keypad exist on some models only, so they are
        /// not drawn and not expected; pressing one shows it.
        /// </summary>
        public static KeyboardLayout Generic(bool iso = false) => Build(GenericId, "Generic laptop keyboard", "", "", null, KeyboardLayoutStatus.Unverified, "",
            "Only keys that every laptop keyboard has are expected. Other keys appear when they are pressed.",
            "Esc:1.25 F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12 _:1 Del:1.25", "RShift:1.75 Up", "LCtrl:1.25 Win:1.25 LAlt:1.25 Space:5.75 RAlt _:2 Left Down Right", null, iso);

        /// <summary>The standard numeric keypad block (17 keys), used when the tester says the laptop has one.</summary>
        public static readonly string[] StandardNumpad = { "NumLk N/ N* N-", "N7 N8 N9 N+", "N4 N5 N6", "N1 N2 N3 NEnter", "N0:2 N." };

        private static readonly List<Entry> Entries = CatalogueEntries();

        /// <summary>Every documented layout (US variant), for lists and tests.</summary>
        public static List<KeyboardLayout> All => Entries.Select(e => e.Make(false)).ToList();

        /// <summary>A layout by its id ("generic", "thinkpad-14", "thinkpad-14-iso"…); null when unknown.</summary>
        public static KeyboardLayout ById(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            bool iso = id.EndsWith("-iso", StringComparison.Ordinal);
            string baseId = iso ? id.Substring(0, id.Length - 4) : id;
            if (baseId == GenericId) return Generic(iso);
            return Entries.FirstOrDefault(e => e.Id == baseId)?.Make(iso);
        }

        private static string Words(params string[] parts) => string.Join(" ", parts.Where(p => !string.IsNullOrWhiteSpace(p) && !string.Equals(p.Trim(), "Unknown", StringComparison.OrdinalIgnoreCase)).Select(p => p.Trim()));

        /// <summary>
        /// The layout for a laptop identified by its manufacturer, model, model number, family and SKU (whatever of
        /// these is known). A model that is not in the catalogue gets the generic layout, never a guess.
        /// </summary>
        public static KeyboardLayoutChoice Select(string manufacturer, string model, string modelNumber = null, string family = null, string sku = null)
        {
            string brand = Parsing.BrandCatalog.Normalize(manufacturer ?? "") ?? "";
            string haystack = Words(model, modelNumber, family, sku);
            string detected = Words(brand, model, modelNumber);
            if (haystack.Length > 0)
                foreach (var e in Entries)
                {
                    if (!string.Equals(e.Manufacturer, brand, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!e.Patterns.Any(p => Regex.IsMatch(haystack, p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))) continue;
                    var layout = e.Make(false);
                    return new KeyboardLayoutChoice
                    {
                        Layout = layout, ModelMatched = true, DetectedAs = detected,
                        Explanation = "Layout of " + layout.Name + " (" + layout.Region + "), read from " + e.Basis + ". Not yet confirmed on a physical unit by BBTECH, and a UK/EU keyboard differs: " +
                                      "if a drawn key is not on this keyboard, right-click it. Grey keys cannot be tested and are not counted.",
                    };
                }
            return new KeyboardLayoutChoice
            {
                Layout = Generic(), ModelMatched = false, DetectedAs = detected,
                Explanation = (detected.Length == 0 ? "This laptop's model could not be read" : "No verified layout for " + detected) +
                              ": a generic layout is shown, NOT verified for this model. Only keys every laptop has are required; other keys appear when pressed.",
            };
        }

        // ---- the catalogue ---------------------------------------------------------------------------------------
        // Every entry was read from the manufacturer's own illustration or from a photo of the genuine keyboard part
        // (each entry names its source). Nothing is filled in from memory:
        // a model that is not listed gets the generic layout. Only the US variant of each model was documented.
        // Key sizes and the arrow cluster are schematic; which keys exist is what the entry states.

        private const string F = "F1 F2 F3 F4 F5 F6 F7 F8 F9 F10 F11 F12";
        private static string Fit(string row, double units)   // spreads a top row over the width of the rows below it
        {
            string[] keys = row.Split(' ');
            string w = (units / keys.Length).ToString("0.###", CultureInfo.InvariantCulture);
            return string.Join(" ", keys.Select(k => k + ":" + w));
        }
        private const string ArrowsWithPage = "PgUp|Left Up|Down PgDn|Right";     // PgUp ↑ PgDn above ← ↓ →
        private const string ArrowsPlain = "Left Up|Down Right";                  // ← [↑ over ↓] →, no PgUp/PgDn keys
        // A property, not a field: the catalogue above is built before fields declared here are initialised.
        private static string[] HpRightColumn => new[] { "Home", "PgUp", "PgDn", "End" };
        private const string PartsPhoto = "photos of the genuine keyboard part";

        private static List<Entry> CatalogueEntries() => new List<Entry>
        {
            new Entry
            {
                Id = "thinkpad-15-numpad", Name = "ThinkPad 15-inch with keypad (T580, T590, T15 Gen 1, L15 Gen 1)", Manufacturer = "Lenovo",
                Models = "ThinkPad T580, T590, T15 Gen 1, L15 Gen 1, P52s, P53s, P15s Gen 1", Basis = "Lenovo's user guides",
                Patterns = new[] { @"\b(T580|T590|P52s|P53s)\b", @"\b(T15|L15|P15s)\b(?!.*Gen\s*[2-9])" },
                Source = "Lenovo user guides: download.lenovo.com/pccbbs/mobiles_pdf/t580_p52s_ug_en.pdf, t490_t590_p43s_p53s_ug_en.pdf, t14_t15_p14s_p15s_ug_en.pdf, l14_gen1_l15_gen1_ug_en.pdf",
                Top = Fit("Esc " + F + " Home End Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "Fn LCtrl:1.25 Win LAlt Space:5 RAlt PrtSc RCtrl " + ArrowsWithPage,
                Numpad = new[] { "*Calc *( *) *Bksp", "NumLk N/ N* N-", "N7 N8 N9 N+", "N4 N5 N6", "N1 N2 N3 NEnter", "N0:2 N." },
            },
            new Entry
            {
                Id = "thinkpad-14", Name = "ThinkPad 14-inch (T480, T490, T14 Gen 1)", Manufacturer = "Lenovo",
                Models = "ThinkPad T480, T490, T14 Gen 1, P43s, P14s Gen 1, L14 Gen 1", Basis = "Lenovo's user guides",
                Patterns = new[] { @"\b(T480|T490|P43s)\b", @"\b(T14|L14|P14s)\b(?!.*Gen\s*[2-9])" },
                Source = "Lenovo user guides: download.lenovo.com/pccbbs/mobiles_pdf/t480_ug_en.pdf, t490_t590_p43s_p53s_ug_en.pdf, t14_t15_p14s_p15s_ug_en.pdf",
                Notes = "T480s, T490s, T14s and Gen 2 or later were not confirmed and are not matched.",
                Top = Fit("Esc " + F + " Home End Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "Fn LCtrl:1.25 Win LAlt Space:5 RAlt PrtSc RCtrl " + ArrowsWithPage,
            },
            new Entry
            {
                Id = "latitude-5490", Name = "Dell Latitude 5480 / 5490 / 7480 / 7490", Manufacturer = "Dell", Models = "Latitude E5450, E7450, 5480, 7480, 5490, 7490", Basis = PartsPhoto,
                Patterns = new[] { @"Latitude\s*(E?5450|E?7450|5480|7480|5490|7490)\b" },
                Source = "Dell keyboard D19TR, parts-people.com item 19966",
                Notes = "No Menu key. Home and End are Fn legends on the arrow keys.",
                Top = Fit("Esc " + F + " PrtSc Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl " + ArrowsWithPage,
            },
            new Entry
            {
                Id = "latitude-5400", Name = "Dell Latitude 5400 / 5410 / 5411 / 7400", Manufacturer = "Dell", Models = "Latitude 5400, 5410, 5411, 7400", Basis = PartsPhoto,
                Patterns = new[] { @"Latitude\s*(5400|5410|5411|7400)\b" },
                Source = "Dell keyboards 3J9FC, H2DXX, RN86F, parts-people.com items 30340, 33883, 30880",
                Notes = "Print Screen, Home and End are Fn legends on F10 to F12, not keys of their own. No Menu key.",
                Top = Fit("Esc " + F + " Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl " + ArrowsWithPage,
            },
            new Entry
            {
                Id = "latitude-5420", Name = "Dell Latitude 5420 / 7420 / 7520", Manufacturer = "Dell", Models = "Latitude 5420, 7420, 7520", Basis = PartsPhoto,
                Patterns = new[] { @"Latitude\s*(5420|7420|7520)\b" },
                Source = "Dell keyboard CW3R5, parts-people.com item 33978",
                Notes = "No Page Up / Page Down keys (Fn legends on the arrows), no Print Screen key, no Menu key.",
                Top = Fit("Esc " + F + " Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl:1.25 _:0.5 " + ArrowsPlain,
            },
            new Entry
            {
                Id = "latitude-5500", Name = "Dell Latitude 5500 / 5501 / 5510 / 5511 (keypad)", Manufacturer = "Dell", Models = "Latitude 5500, 5501, 5510, 5511; Precision 3540, 3550", Basis = PartsPhoto,
                Patterns = new[] { @"Latitude\s*(5500|5501|5510|5511)\b", @"Precision\s*(3540|3550)\b" },
                Source = "Dell keyboards MMH7V, THDMY, parts-people.com items 30430, 33878",
                Notes = "Print Screen, Home and End are Fn legends on F10 to F12.",
                Top = Fit("Esc " + F + " Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl " + ArrowsWithPage,
                Numpad = new[] { "*Calc *CE *+/- *Bksp", "NumLk N/ N* N-", "N7 N8 N9 N+", "N4 N5 N6", "N1 N2 N3 NEnter", "N0:2 N." },
            },
            new Entry
            {
                Id = "latitude-5520", Name = "Dell Latitude 5520 / 5521 / 5530 (keypad)", Manufacturer = "Dell", Models = "Latitude 5520, 5521, 5530; Precision 3560, 3561", Basis = PartsPhoto,
                Patterns = new[] { @"Latitude\s*(5520|5521|5530)\b", @"Precision\s*(3560|3561)\b" },
                Source = "Dell keyboard N7N16, parts-people.com item 34571",
                Notes = "No Page Up / Page Down keys and no Print Screen key.",
                Top = Fit("Esc " + F + " Ins Del", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl:1.25 _:0.5 " + ArrowsPlain,
                Numpad = new[] { "*Calc *CE *+/-", "NumLk N/ N* N-", "N7 N8 N9 N+", "N4 N5 N6", "N1 N2 N3 NEnter", "N0:2 N." },
            },
            new Entry
            {
                Id = "xps-13-9310", Name = "Dell XPS 13 9310", Manufacturer = "Dell", Models = "XPS 13 9310 (clamshell)", Basis = PartsPhoto,
                Patterns = new[] { @"XPS\s*13\s*9310\b(?!.*2.?in.?1)" },
                Source = "Dell palmrest TY3HD, parts-people.com item 45031",
                Notes = "Print Screen, Home and End are Fn legends on F10 to F12. The power button is at the end of the top row.",
                Top = Fit("Esc " + F + " Ins Del *Power", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl:1.25 _:0.5 " + ArrowsPlain,
            },
            new Entry
            {
                Id = "elitebook-840-g5", Name = "HP EliteBook 840 G5 / G6", Manufacturer = "HP", Models = "EliteBook 840 G5, 840 G6", Basis = PartsPhoto,
                Patterns = new[] { @"EliteBook\s*840\s*G[56]\b" },
                Source = "HP EliteBook 840 G5 / G6 backlit keyboard, ifixit.com/products/hp-elitebook-840-g5-backlit-keyboard",
                Notes = "No Print Screen key (Fn legend on the right Shift). Three keys at the end of the top row (display, answer call, end call) are drawn but not counted.",
                Top = Fit("Esc " + F + " *Display *Call *Hang-up Del", 16), ShiftEnd = "RShift:2.75", RightColumn = HpRightColumn,
                Bottom = "LCtrl:1.25 Fn Win LAlt Space:5 RAlt Menu RCtrl:1.25 _:0.5 " + ArrowsPlain,
            },
            new Entry
            {
                Id = "elitebook-840-g7", Name = "HP EliteBook 840 / 845 G7", Manufacturer = "HP", Models = "EliteBook 840 G7, 845 G7", Basis = PartsPhoto,
                Patterns = new[] { @"EliteBook\s*84[05](\s*14\s*inch)?\s*G7\b" },
                Source = "HP keyboards M07089 / M07090-001, ifixit.com/products/hp-elitebook-840-and-845-g7-non-backlit-keyboard-m07089-xx1",
                Notes = "Insert is an Fn legend on F10. The power key sits in the top row and is not counted. G8 was not confirmed and is not matched.",
                Top = Fit("Esc " + F + " PrtSc *Power Del", 16), ShiftEnd = "RShift:2.75", RightColumn = HpRightColumn,
                Bottom = "LCtrl:1.25 Fn Win LAlt Space:5 RAlt Menu RCtrl:1.25 _:0.5 " + ArrowsPlain,
            },
            new Entry
            {
                Id = "probook-450-g6", Name = "HP ProBook 450 G6 (keypad)", Manufacturer = "HP", Models = "ProBook 450 G6", Basis = PartsPhoto,
                Patterns = new[] { @"ProBook\s*450\s*G6\b" },
                Source = "HP keyboard L45090-001, ifixit.com/products/hp-probook-450-g6-backlit-keyboard",
                Notes = "No Menu key. Home, End, Page Up and Page Down are above the keypad.",
                Top = Fit("Esc " + F + " PrtSc Del", 15), ShiftEnd = "RShift:2.75", Bottom = "LCtrl:1.25 Fn Win LAlt Space:5.5 RAlt RCtrl:1.25 _:0.5 " + ArrowsPlain,
                Numpad = new[] { "Home End PgUp PgDn", "NumLk N/ N* N-", "N7 N8 N9 N+", "N4 N5 N6", "N1 N2 N3 NEnter", "N0:2 N." },
            },
        };
    }

    /// <summary>
    /// One run of the keyboard test against one layout: which keys are expected, pressed, marked as not working or
    /// marked as not on this keyboard. Completion counts the expected keys of the chosen layout only; a detected
    /// layout says nothing about whether the keys work.
    /// </summary>
    public sealed class KeyboardRun
    {
        private readonly HashSet<string> _expected = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _pressed = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _failed = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> _absent = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _order = new List<string>();

        public KeyboardLayout Layout { get; }
        public bool NumpadIncluded { get; private set; }

        /// <param name="includeNumpad">Whether the layout's keypad block counts (a layout without one ignores this).</param>
        public KeyboardRun(KeyboardLayout layout, bool includeNumpad = true)
        {
            Layout = layout ?? throw new ArgumentNullException(nameof(layout));
            NumpadIncluded = includeNumpad && layout.HasNumpad;
            var numpad = new HashSet<string>(layout.Numpad.SelectMany(r => r).SelectMany(s => new[] { s.Key, s.Lower }).Where(k => k != null).Select(k => k.Id));
            foreach (string id in layout.ExpectedIds)
            {
                if (!NumpadIncluded && numpad.Contains(id)) continue;
                if (_expected.Add(id)) _order.Add(id);
            }
        }

        /// <summary>Adds keys to the expected set (the keypad the tester says the laptop has). Keys already expected are not counted twice.</summary>
        public void Expect(IEnumerable<string> ids) { foreach (string id in ids ?? Enumerable.Empty<string>()) if (id != KeyboardKeys.Fn && _expected.Add(id)) { _order.Add(id); _absent.Remove(id); } }
        public void StopExpecting(IEnumerable<string> ids) { foreach (string id in ids ?? Enumerable.Empty<string>()) if (_expected.Remove(id)) _order.Remove(id); }

        public bool IsExpected(string id) => _expected.Contains(id) && !_absent.Contains(id);
        public bool IsPressed(string id) => _pressed.Contains(id);
        public bool IsFailed(string id) => _failed.Contains(id);
        public bool IsAbsent(string id) => _absent.Contains(id);

        /// <summary>A key message arrived. A press proves the key exists (it is no longer "not on this keyboard") and works now.</summary>
        /// <returns>True when the key belongs to the expected set.</returns>
        public bool Press(string id)
        {
            if (string.IsNullOrEmpty(id)) return false;
            _pressed.Add(id);
            _absent.Remove(id);
            return _expected.Contains(id);
        }

        /// <summary>The tester marks a key as not working (pressed, but nothing or the wrong thing happens), or takes the mark back.</summary>
        public void SetFailed(string id, bool failed)
        {
            if (!_expected.Contains(id)) return;
            if (failed) { _failed.Add(id); _absent.Remove(id); } else _failed.Remove(id);
        }

        /// <summary>The tester says this drawn key is not on the physical keyboard: it is no longer expected and never counts as missing.</summary>
        public void SetAbsent(string id, bool absent)
        {
            if (!_expected.Contains(id)) return;
            if (absent && !_pressed.Contains(id)) { _absent.Add(id); _failed.Remove(id); } else _absent.Remove(id);
        }

        /// <summary>The keys that count, in layout order.</summary>
        public List<string> Expected => _order.Where(id => !_absent.Contains(id)).ToList();
        public List<string> Failed => Expected.Where(_failed.Contains).ToList();
        /// <summary>Expected keys that were pressed and are not marked as not working.</summary>
        public List<string> Working => Expected.Where(id => _pressed.Contains(id) && !_failed.Contains(id)).ToList();
        public List<string> Untested => Expected.Where(id => !_pressed.Contains(id) && !_failed.Contains(id)).ToList();
        public List<string> Absent => _order.Where(_absent.Contains).ToList();
        /// <summary>Keys that were pressed although the layout does not have them (they exist, but they are not counted).</summary>
        public List<string> Extra => _pressed.Where(id => !_expected.Contains(id)).OrderBy(id => id, StringComparer.Ordinal).ToList();

        public int Total => Expected.Count;
        public int Done => Working.Count + Failed.Count;
        /// <summary>Every expected key was pressed and none is marked as not working.</summary>
        public bool Complete => Total > 0 && Untested.Count == 0 && Failed.Count == 0;

        public void Reset() { _pressed.Clear(); _failed.Clear(); _absent.Clear(); }

        private string NamesOf(IEnumerable<string> ids, int max = 20)
        {
            var list = ids.Select(Layout.Label).ToList();
            return string.Join(" ", list.Take(max)) + (list.Count > max ? " …" : "");
        }

        /// <summary>The line stored with the result ("Keys 82/84; not pressed: PrtSc Menu; …").</summary>
        public string Summary()
        {
            var parts = new List<string> { "Keys " + Working.Count + "/" + Total };
            if (Untested.Count > 0) parts.Add("not pressed: " + NamesOf(Untested, 15));
            if (Failed.Count > 0) parts.Add("not working: " + NamesOf(Failed));
            if (Absent.Count > 0) parts.Add("not on this keyboard: " + NamesOf(Absent));
            parts.Add("layout: " + Layout.Name + " " + Layout.Region + (Layout.IsVerifiedForModel ? "" : " (not verified for this model)"));
            return string.Join("; ", parts);
        }

        /// <summary>The same facts as "key=value" lines, kept in the record's Details for "View more details".</summary>
        public string Evidence(string detectedAs) => DetailLines.Build(
            DetailLines.L("keyboard_layout=", Layout.Name + ", " + Layout.Region),
            DetailLines.L("layout_status=", Layout.IsVerifiedForModel ? "Documented for this model family (" + Layout.Source + "); not confirmed on a physical unit" : "Generic layout, not verified for this model"),
            DetailLines.L("layout_source=", Layout.Source),
            DetailLines.L("laptop_detected_as=", detectedAs),
            DetailLines.L("keys_expected=", Total.ToString(CultureInfo.InvariantCulture)),
            DetailLines.L("keys_working=", Working.Count.ToString(CultureInfo.InvariantCulture)),
            DetailLines.L("keys_not_pressed=", NamesOf(Untested, 40)),
            DetailLines.L("keys_not_working=", NamesOf(Failed, 40)),
            DetailLines.L("keys_not_on_this_keyboard=", NamesOf(Absent, 40)),
            DetailLines.L("other_keys_pressed=", string.Join(" ", Extra.Select(KeyboardKeys.Name).Take(40))));
    }
}
