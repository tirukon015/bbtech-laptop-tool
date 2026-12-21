using System;
using System.Collections.Generic;
using System.Linq;
using BBTech.Core.Storage;

namespace BBTech.Core.Testing
{
    /// <summary>
    /// 2.13: the sales channel QC chooses for a laptop. FC = Facebook and Carousel, SHP = Shopee. The codes are the
    /// values ITMS stores in its FC/SHP field, so the choice made here is the one ITMS, E-commerce and delivery see.
    /// The choice is a record of its own (<see cref="LifecycleEvents.SalesChannel"/>): changing it adds a record, the
    /// earlier ones stay in the history. Nothing is ever chosen by the program.
    /// </summary>
    public static class SalesChannels
    {
        public const string Fc = "FC", Shp = "SHP";
        public static readonly string[] Codes = { Fc, Shp };

        /// <summary>"FC" or "SHP" from any spelling of the code; null for everything else (never a guess).</summary>
        public static string Normalize(string value)
        {
            string v = (value ?? "").Trim().ToUpperInvariant();
            return v == Fc ? Fc : v == Shp ? Shp : null;
        }

        /// <summary>The full label staff read. No long dash: the code, a colon and the meaning.</summary>
        public static string Label(string code)
        {
            switch (Normalize(code))
            {
                case Fc: return "FC: Facebook & Carousel";
                case Shp: return "SHP: Shopee";
                default: return "Sales channel: not selected";
            }
        }

        /// <summary>The meaning alone ("Facebook & Carousel").</summary>
        public static string Meaning(string code) => Normalize(code) == Fc ? "Facebook & Carousel" : Normalize(code) == Shp ? "Shopee" : "";

        /// <summary>The record that holds the current choice among <paramref name="records"/> (the latest one), or null.</summary>
        public static TestResultRecord CurrentRecord(IEnumerable<TestResultRecord> records) =>
            (records ?? Enumerable.Empty<TestResultRecord>())
                .Where(r => r != null && !r.Deleted && r.TestId == LifecycleEvents.SalesChannel && Normalize(r.Comment) != null)
                .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).LastOrDefault();

        /// <summary>The channel chosen in <paramref name="records"/>, or null when QC has not chosen one.</summary>
        public static string Current(IEnumerable<TestResultRecord> records) => Normalize(CurrentRecord(records)?.Comment);

        /// <summary>
        /// The records of the laptop's latest inspection: everything from its last "Save as new inspection" on. A new
        /// inspection starts without a channel, so QC decides again for the laptop as it is now.
        /// </summary>
        public static List<TestResultRecord> LatestInspection(IEnumerable<TestResultRecord> history)
        {
            var all = (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && !r.Deleted)
                .OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).ToList();
            int start = all.FindLastIndex(r => r.TestId == InspectionSessions.NewInspection);
            return start < 0 ? all : all.Skip(start).ToList();
        }

        /// <summary>The channel of the latest inspection in a laptop's whole history, or null.</summary>
        public static string ForLaptop(IEnumerable<TestResultRecord> history) => Current(LatestInspection(history));
    }
}
