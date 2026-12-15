using System.Text.RegularExpressions;

namespace BBTech.Core.Parsing
{
    /// <summary>The generation a manufacturer writes into the model name ("T14 Gen 2", "845 G11", "X1 Carbon 9th Gen"). Empty when the name has none: it is never guessed.</summary>
    public static class ModelGeneration
    {
        public static string From(string modelNumber)
        {
            if (string.IsNullOrWhiteSpace(modelNumber)) return "";
            var m = Regex.Match(modelNumber, @"\bGen(?:eration)?\.?\s*(\d{1,2})\b", RegexOptions.IgnoreCase);
            if (m.Success) return "Gen " + m.Groups[1].Value;
            m = Regex.Match(modelNumber, @"\b(\d{1,2})(?:st|nd|rd|th)\s+Gen(?:eration)?\b", RegexOptions.IgnoreCase);
            if (m.Success) return "Gen " + m.Groups[1].Value;
            m = Regex.Match(modelNumber, @"(?<![A-Za-z0-9])G(\d{1,2})(?![A-Za-z0-9])");
            return m.Success ? "G" + m.Groups[1].Value : "";
        }
    }
}
