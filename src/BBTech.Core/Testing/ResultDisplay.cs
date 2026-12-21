namespace BBTech.Core.Testing
{
    /// <summary>
    /// How a stored result is shown everywhere: a mark and a word together, so it never depends on colour alone.
    /// <see cref="Tone"/> is Pass, Fail, Warn or Neutral.
    /// </summary>
    public sealed class ResultDisplay
    {
        public string Mark { get; private set; }
        public string Word { get; private set; }
        public string Tone { get; private set; }
        public bool Done { get; private set; }
        public string Text => Mark + " " + Word;

        public static ResultDisplay For(string status)
        {
            switch ((status ?? "").Trim().ToUpperInvariant())
            {
                case "PASS": return Make("✓", "Passed", "Pass", true);
                case "FAIL": return Make("✕", "Failed", "Fail", true);
                case "WARNING": return Make("!", "Warning", "Warn", true);
                case "SKIPPED": return Make("-", "Skipped", "Neutral", true);
                case "COULD NOT CHECK": return Make("?", "Could not check", "Neutral", true);
                case "TESTING": return Make("…", "Not finished", "Neutral", false);
                default: return Make("○", "Not tested", "Neutral", false);
            }
        }

        private static ResultDisplay Make(string mark, string word, string tone, bool done) => new ResultDisplay { Mark = mark, Word = word, Tone = tone, Done = done };
    }
}
