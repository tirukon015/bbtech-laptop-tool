using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BBTech.Core.Records
{
    /// <summary>Reads JSON produced by other systems.</summary>
    public static class LenientJson
    {
        /// <summary>The parsed object, or null when the text is valid JSON but not an object. Throws <see cref="FormatException"/> when it is not JSON.</summary>
        public static Dictionary<string, object> ParseObject(string json) => CanonicalJson.ParseLenient(json) as Dictionary<string, object>;
    }

    /// <summary>
    /// Canonical JSON for sealed inspection records.
    ///
    /// A record is hashed, stored on a USB, backed up on the server and sent to ITMS. The same record
    /// must produce the same bytes everywhere, even after another system has parsed and re-serialised
    /// it, so the format is deliberately a small subset of JSON:
    ///
    ///   object   keys sorted by ordinal (UTF-16 code unit) order, no duplicate keys
    ///   array    order preserved
    ///   string   UTF-8, minimal escaping
    ///   number   integers only (64-bit signed); no fraction, no exponent
    ///   true / false / null
    ///   no insignificant whitespace
    ///
    /// Fractions are not allowed because their text form differs between runtimes and databases.
    /// A measured value that needs decimals is carried as a string with its unit beside it.
    ///
    /// In memory a document is built from <see cref="Dictionary{TKey,TValue}"/> (string to object),
    /// <see cref="List{T}"/> of object, <see cref="string"/>, <see cref="long"/>, <see cref="bool"/> and null.
    /// </summary>
    public static class CanonicalJson
    {
        /// <summary>Deepest nesting accepted by <see cref="Parse"/>; a record needs about six levels.</summary>
        public const int MaxDepth = 32;

        public static string Write(object value)
        {
            var sb = new StringBuilder(1024);
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        public static byte[] WriteBytes(object value) => new UTF8Encoding(false).GetBytes(Write(value));

        /// <summary>Lower-case hexadecimal SHA-256 of the canonical bytes.</summary>
        public static string Sha256Hex(object value) => Sha256Hex(WriteBytes(value));

        public static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
        }

        private static void WriteValue(StringBuilder sb, object value, int depth)
        {
            if (depth > MaxDepth) throw new FormatException("Canonical JSON: nesting deeper than " + MaxDepth + ".");
            switch (value)
            {
                case null: sb.Append("null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case IDictionary<string, object> map:
                    sb.Append('{');
                    bool firstKey = true;
                    foreach (var key in map.Keys.OrderBy(k => k, StringComparer.Ordinal))
                    {
                        if (key == null) throw new FormatException("Canonical JSON: null object key.");
                        if (!firstKey) sb.Append(',');
                        firstKey = false;
                        WriteString(sb, key);
                        sb.Append(':');
                        WriteValue(sb, map[key], depth + 1);
                    }
                    sb.Append('}');
                    return;
                case IEnumerable<object> list:
                    sb.Append('[');
                    bool firstItem = true;
                    foreach (var item in list)
                    {
                        if (!firstItem) sb.Append(',');
                        firstItem = false;
                        WriteValue(sb, item, depth + 1);
                    }
                    sb.Append(']');
                    return;
                default:
                    throw new FormatException("Canonical JSON: unsupported value type " + value.GetType().Name +
                                              " (only object, array, string, integer, boolean and null are allowed).");
            }
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // ------------------------------------------------------------------ parsing

        /// <summary>
        /// Parses JSON into dictionaries, lists, strings, longs, booleans and null. Accepts ordinary JSON
        /// whitespace and any key order, but rejects what the canonical form cannot represent: duplicate
        /// keys, fractional or exponent numbers, integers outside 64 bits, and trailing content.
        /// </summary>
        public static object Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            int pos = 0;
            object value = ReadValue(json, ref pos, 0, false);
            SkipWhitespace(json, ref pos);
            if (pos != json.Length) throw Error("unexpected content after the document", pos);
            return value;
        }

        /// <summary>
        /// Parses JSON written by another system (for example an ITMS reply). Unlike <see cref="Parse(string)"/>
        /// it accepts fractional and exponent numbers, returned as <see cref="decimal"/> or <see cref="double"/>,
        /// and lets a repeated key overwrite the earlier one. The result is for reading only; it is not canonical.
        /// </summary>
        public static object ParseLenient(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            int pos = 0;
            object value = ReadValue(json, ref pos, 0, true);
            SkipWhitespace(json, ref pos);
            if (pos != json.Length) throw Error("unexpected content after the document", pos);
            return value;
        }

        public static object Parse(byte[] utf8)
        {
            if (utf8 == null) throw new ArgumentNullException(nameof(utf8));
            int offset = utf8.Length >= 3 && utf8[0] == 0xEF && utf8[1] == 0xBB && utf8[2] == 0xBF ? 3 : 0;
            return Parse(new UTF8Encoding(false, true).GetString(utf8, offset, utf8.Length - offset));
        }

        public static bool TryParse(string json, out object value, out string error)
        {
            try { value = Parse(json); error = null; return true; }
            catch (Exception ex) when (ex is FormatException || ex is ArgumentException)
            {
                value = null; error = ex.Message; return false;
            }
        }

        private static FormatException Error(string message, int pos) =>
            new FormatException("JSON: " + message + " at character " + pos.ToString(CultureInfo.InvariantCulture) + ".");

        private static void SkipWhitespace(string s, ref int pos)
        {
            while (pos < s.Length && (s[pos] == ' ' || s[pos] == '\t' || s[pos] == '\n' || s[pos] == '\r')) pos++;
        }

        private static object ReadValue(string s, ref int pos, int depth, bool lenient)
        {
            if (depth > MaxDepth) throw Error("nesting deeper than " + MaxDepth, pos);
            SkipWhitespace(s, ref pos);
            if (pos >= s.Length) throw Error("unexpected end", pos);
            char c = s[pos];
            if (c == '{') return ReadObject(s, ref pos, depth, lenient);
            if (c == '[') return ReadArray(s, ref pos, depth, lenient);
            if (c == '"') return ReadString(s, ref pos);
            if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber(s, ref pos, lenient);
            if (Literal(s, ref pos, "true")) return true;
            if (Literal(s, ref pos, "false")) return false;
            if (Literal(s, ref pos, "null")) return null;
            throw Error("unexpected character '" + c + "'", pos);
        }

        private static bool Literal(string s, ref int pos, string word)
        {
            if (string.CompareOrdinal(s, pos, word, 0, word.Length) != 0) return false;
            pos += word.Length;
            return true;
        }

        private static Dictionary<string, object> ReadObject(string s, ref int pos, int depth, bool lenient)
        {
            var map = new Dictionary<string, object>(StringComparer.Ordinal);
            pos++; // {
            SkipWhitespace(s, ref pos);
            if (pos < s.Length && s[pos] == '}') { pos++; return map; }
            while (true)
            {
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length || s[pos] != '"') throw Error("expected a string key", pos);
                int keyPos = pos;
                string key = ReadString(s, ref pos);
                if (!lenient && map.ContainsKey(key)) throw Error("duplicate key \"" + key + "\"", keyPos);
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length || s[pos] != ':') throw Error("expected ':'", pos);
                pos++;
                map[key] = ReadValue(s, ref pos, depth + 1, lenient);
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length) throw Error("unexpected end inside an object", pos);
                if (s[pos] == ',') { pos++; continue; }
                if (s[pos] == '}') { pos++; return map; }
                throw Error("expected ',' or '}'", pos);
            }
        }

        private static List<object> ReadArray(string s, ref int pos, int depth, bool lenient)
        {
            var list = new List<object>();
            pos++; // [
            SkipWhitespace(s, ref pos);
            if (pos < s.Length && s[pos] == ']') { pos++; return list; }
            while (true)
            {
                list.Add(ReadValue(s, ref pos, depth + 1, lenient));
                SkipWhitespace(s, ref pos);
                if (pos >= s.Length) throw Error("unexpected end inside an array", pos);
                if (s[pos] == ',') { pos++; continue; }
                if (s[pos] == ']') { pos++; return list; }
                throw Error("expected ',' or ']'", pos);
            }
        }

        private static object ReadNumber(string s, ref int pos, bool lenient)
        {
            int start = pos;
            if (s[pos] == '-') pos++;
            int digits = pos;
            while (pos < s.Length && s[pos] >= '0' && s[pos] <= '9') pos++;
            if (pos == digits) throw Error("expected digits", pos);
            if (s[digits] == '0' && pos - digits > 1) throw Error("leading zero in a number", digits);
            if (pos < s.Length && (s[pos] == '.' || s[pos] == 'e' || s[pos] == 'E'))
            {
                if (!lenient) throw Error("fractional or exponent numbers are not allowed in a record (carry decimals as strings)", pos);
                while (pos < s.Length && (char.IsDigit(s[pos]) || s[pos] == '.' || s[pos] == 'e' || s[pos] == 'E' || s[pos] == '+' || s[pos] == '-')) pos++;
                string num = s.Substring(start, pos - start);
                if (decimal.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal dec)) return dec;
                if (double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl)) return dbl;
                throw Error("invalid number", start);
            }
            string text = s.Substring(start, pos - start);
            if (text == "-0") { if (lenient) return 0L; throw Error("negative zero is not allowed", start); }
            if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            {
                if (lenient && decimal.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal big)) return big;
                throw Error("integer outside the 64-bit range", start);
            }
            return value;
        }

        private static string ReadString(string s, ref int pos)
        {
            var sb = new StringBuilder();
            pos++; // opening quote
            while (true)
            {
                if (pos >= s.Length) throw Error("unterminated string", pos);
                char c = s[pos++];
                if (c == '"') return sb.ToString();
                if (c < 0x20) throw Error("unescaped control character in a string", pos - 1);
                if (c != '\\') { sb.Append(c); continue; }
                if (pos >= s.Length) throw Error("unterminated escape", pos);
                char e = s[pos++];
                switch (e)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > s.Length || !ushort.TryParse(s.Substring(pos, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ushort code))
                            throw Error("invalid \\u escape", pos);
                        sb.Append((char)code);
                        pos += 4;
                        break;
                    default: throw Error("invalid escape '\\" + e + "'", pos - 1);
                }
            }
        }

        // ------------------------------------------------------------------ typed accessors

        /// <summary>Reads a string member; null when absent or JSON null. Throws when present with another type.</summary>
        public static string Str(IDictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out object v) || v == null) return null;
            return v as string ?? throw new FormatException("Record field \"" + key + "\" must be a string.");
        }

        public static long? Int(IDictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out object v) || v == null) return null;
            if (v is long l) return l;
            if (v is int i) return i;
            throw new FormatException("Record field \"" + key + "\" must be an integer.");
        }

        public static bool? Bool(IDictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out object v) || v == null) return null;
            return v is bool b ? b : throw new FormatException("Record field \"" + key + "\" must be true or false.");
        }

        public static Dictionary<string, object> Obj(IDictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out object v) || v == null) return null;
            return v as Dictionary<string, object> ?? throw new FormatException("Record field \"" + key + "\" must be an object.");
        }

        public static List<object> Arr(IDictionary<string, object> map, string key)
        {
            if (!map.TryGetValue(key, out object v) || v == null) return null;
            return v as List<object> ?? throw new FormatException("Record field \"" + key + "\" must be an array.");
        }
    }
}
