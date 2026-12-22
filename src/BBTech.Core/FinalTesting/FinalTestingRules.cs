using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using BBTech.Core.Identity;
using BBTech.Core.Storage;
using BBTech.Core.Testing;

namespace BBTech.Core.FinalTesting
{
    // =====================================================================================================
    // Identity: is the laptop on the bench the laptop of this ITMS record?
    // =====================================================================================================

    public enum FinalIdentityStatus
    {
        /// <summary>ITMS found nothing. The work stops.</summary>
        NoMatch,
        /// <summary>ITMS found several records. The employee must pick one and confirm its Stock ID.</summary>
        ChooseOne,
        /// <summary>The Stock ID on the label must be typed or scanned before this record is accepted.</summary>
        ConfirmStockId,
        /// <summary>ITMS has another hardware serial on record than the one read from this computer. The work stops; there is no override.</summary>
        SerialMismatch,
        /// <summary>The record has no ITMS laptop ID, so nothing can be updated.</summary>
        NoLaptopId,
        /// <summary>The record has no Stock ID, so it cannot be confirmed against the label.</summary>
        NoStockId,
        /// <summary>The identity rules are met. The employee still confirms "This is the laptop on the bench" on the screen.</summary>
        Accepted,
    }

    public sealed class FinalIdentityDecision
    {
        public FinalIdentityStatus Status { get; set; }
        /// <summary>One plain sentence for the screen.</summary>
        public string Message { get; set; } = "";
        /// <summary>The record the decision is about; null when there is none yet.</summary>
        public ItmsLaptopRecord Laptop { get; set; }
        /// <summary>ITMS has no hardware serial for this laptop. The screen must say so.</summary>
        public bool HwSerialNotOnRecord { get; set; }
        /// <summary>This program could not read a usable hardware serial from this computer.</summary>
        public bool HwSerialNotDetected { get; set; }
        /// <summary>The Stock ID had to be confirmed for this record (and was, when <see cref="Status"/> is Accepted).</summary>
        public bool StockIdRequired { get; set; }
        public bool Accepted => Status == FinalIdentityStatus.Accepted;
        /// <summary>True when nothing the employee can type changes the outcome.</summary>
        public bool Stops => Status == FinalIdentityStatus.NoMatch || Status == FinalIdentityStatus.SerialMismatch || Status == FinalIdentityStatus.NoLaptopId || Status == FinalIdentityStatus.NoStockId;
    }

    /// <summary>
    /// The safety rules for tying Final Testing to an existing ITMS laptop. A laptop is never matched by its model
    /// name: only by ITMS laptop ID, Stock ID or hardware serial, and a doubtful match is never accepted quietly.
    /// </summary>
    public static class FinalIdentity
    {
        /// <summary>Letters and digits only, upper case: how two serials or Stock IDs are compared.</summary>
        public static string Compact(string value) => Regex.Replace((value ?? "").ToUpperInvariant(), "[^A-Z0-9]", "");

        /// <summary>The hardware serial read from this computer, or empty when it is missing or a placeholder ("To be filled by O.E.M.").</summary>
        public static string UsableSerial(string detected) => DeviceIdentity.CleanSerial(detected) ?? "";

        /// <param name="matches">What "lookup" answered.</param>
        /// <param name="detectedHwSerial">The serial this program read from the hardware (may be empty).</param>
        /// <param name="chosenDeviceId">With several matches: the ITMS laptop ID the employee picked.</param>
        /// <param name="typedStockId">The Stock ID typed or scanned from the label, when one was asked for.</param>
        public static FinalIdentityDecision Evaluate(IList<ItmsLaptopRecord> matches, string detectedHwSerial, string chosenDeviceId = null, string typedStockId = null)
        {
            if (matches == null || matches.Count == 0)
                return new FinalIdentityDecision { Status = FinalIdentityStatus.NoMatch, Message = "ITMS has no laptop that matches. Nothing can be updated. Check the ITMS laptop ID or the Stock ID on the label, or register the laptop in ITMS first." };

            bool several = matches.Count > 1;
            ItmsLaptopRecord laptop;
            if (!several) laptop = matches[0];
            else
            {
                laptop = string.IsNullOrWhiteSpace(chosenDeviceId) ? null : matches.FirstOrDefault(m => string.Equals(m.DeviceId, chosenDeviceId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (laptop == null)
                    return new FinalIdentityDecision { Status = FinalIdentityStatus.ChooseOne, StockIdRequired = true,
                        Message = "ITMS has " + matches.Count.ToString(CultureInfo.InvariantCulture) + " laptops that match. Choose the right one, then type or scan the Stock ID on its label to confirm." };
            }

            var d = new FinalIdentityDecision { Laptop = laptop, StockIdRequired = several };
            if (!laptop.HasLaptopId)
            {
                d.Status = FinalIdentityStatus.NoLaptopId;
                d.Message = "This ITMS record has no ITMS laptop ID, so it cannot be updated from here.";
                return d;
            }

            string onRecord = Compact(laptop.HwSerial);
            string detected = Compact(UsableSerial(detectedHwSerial));
            if (onRecord.Length > 0 && detected.Length > 0 && onRecord != detected)
            {
                d.Status = FinalIdentityStatus.SerialMismatch;
                d.Message = "This is not the same laptop. ITMS has hardware serial " + laptop.HwSerial + " on record for " + Named(laptop) + ", and this computer's hardware serial is " +
                            UsableSerial(detectedHwSerial) + ". Nothing can be updated. Find the right laptop in ITMS, or ask an administrator to correct the ITMS record.";
                return d;
            }
            if (onRecord.Length == 0) { d.HwSerialNotOnRecord = true; d.StockIdRequired = true; }
            else if (detected.Length == 0) { d.HwSerialNotDetected = true; d.StockIdRequired = true; }

            if (d.StockIdRequired)
            {
                string stock = Compact(laptop.StockId);
                if (stock.Length == 0)
                {
                    d.Status = FinalIdentityStatus.NoStockId;
                    d.Message = "This ITMS record has no Stock ID, so it cannot be confirmed against the label. Nothing can be updated from here.";
                    return d;
                }
                string why = several ? "Several ITMS laptops match."
                    : d.HwSerialNotOnRecord ? "The hardware serial is not on record in ITMS, so the laptop cannot be checked by its serial."
                    : "This program could not read a hardware serial from this computer, so the laptop cannot be checked by its serial.";
                string typed = Compact(typedStockId);
                if (typed.Length == 0)
                {
                    d.Status = FinalIdentityStatus.ConfirmStockId;
                    d.Message = why + " Type or scan the Stock ID on the label of the laptop on the bench to confirm it.";
                    return d;
                }
                if (typed != stock)
                {
                    d.Status = FinalIdentityStatus.ConfirmStockId;
                    d.Message = "The Stock ID you entered is not the Stock ID of this ITMS record. Check the label on the laptop and the record you chose.";
                    return d;
                }
            }

            d.Status = FinalIdentityStatus.Accepted;
            d.Message = d.HwSerialNotOnRecord ? "Stock ID confirmed. The hardware serial is not on record in ITMS."
                : d.HwSerialNotDetected ? "Stock ID confirmed. This computer's hardware serial could not be read."
                : d.StockIdRequired ? "Stock ID confirmed, and the hardware serial is the one ITMS has on record."
                : "The hardware serial of this computer is the one ITMS has on record.";
            return d;
        }

        private static string Named(ItmsLaptopRecord l) => l.StockId.Length > 0 ? "Stock ID " + l.StockId : "this laptop";

        /// <summary>
        /// What the employee typed in "Find the laptop": an ITMS laptop ID (a UUID) or a Stock ID. A model name is
        /// never searched for: text that is not an ID is sent as a Stock ID and simply finds nothing.
        /// </summary>
        public static void ReadSearch(string typed, out string deviceId, out string stockId)
        {
            string t = (typed ?? "").Trim();
            deviceId = Guid.TryParse(t, out Guid g) ? g.ToString("D") : "";
            stockId = deviceId.Length > 0 ? "" : t;
        }
    }

    // =====================================================================================================
    // Checklist
    // =====================================================================================================

    public static class FinalAnswer
    {
        public const string Pass = "pass";
        public const string Fail = "fail";
        public const string NotTested = "not_tested";
        public const string Na = "na";

        public static string Label(string answer)
        {
            switch (answer)
            {
                case Pass: return "Pass";
                case Fail: return "Fail";
                case NotTested: return "Not tested";
                case Na: return "N/A";
                default: return "Not answered";
            }
        }
    }

    public static class FinalResult
    {
        public const string Pass = "pass";
        public const string Fail = "fail";
        public const string NeedsCorrection = "needs_correction";

        public static bool IsValid(string result) => result == Pass || result == Fail || result == NeedsCorrection;

        public static string Label(string result)
        {
            switch (result)
            {
                case Pass: return "Passed";
                case Fail: return "Failed";
                case NeedsCorrection: return "Needs correction";
                default: return "Not decided";
            }
        }
    }

    /// <summary>What stands in the way of the result "Passed", by reason, as the items' labels.</summary>
    public sealed class FinalBlockers
    {
        public List<string> Failed { get; } = new List<string>();
        public List<string> NotTested { get; } = new List<string>();
        public List<string> Unanswered { get; } = new List<string>();
        public bool Any => Failed.Count + NotTested.Count + Unanswered.Count > 0;
        public int Count => Failed.Count + NotTested.Count + Unanswered.Count;

        /// <summary>One line per reason: "Failed: Camera, Speakers".</summary>
        public List<string> Lines()
        {
            var lines = new List<string>();
            if (Failed.Count > 0) lines.Add("Failed: " + string.Join(", ", Failed));
            if (NotTested.Count > 0) lines.Add("Not tested: " + string.Join(", ", NotTested));
            if (Unanswered.Count > 0) lines.Add("Not answered: " + string.Join(", ", Unanswered));
            return lines;
        }
    }

    /// <summary>
    /// The rules of the Final Testing checklist, the same ones ITMS enforces. The checklist itself always comes from
    /// ITMS ("lookup"); nothing here knows which items exist.
    /// </summary>
    public static class FinalChecklist
    {
        public const int MaxRemark = 500;
        public const string Ungrouped = "Other checks";

        /// <summary>The answers offered for an item: N/A only where ITMS allows it.</summary>
        public static IList<string> AllowedAnswers(FinalChecklistItem item) =>
            item != null && item.AllowNa ? new[] { FinalAnswer.Pass, FinalAnswer.Fail, FinalAnswer.NotTested, FinalAnswer.Na } : new[] { FinalAnswer.Pass, FinalAnswer.Fail, FinalAnswer.NotTested };

        public static bool IsAllowed(FinalChecklistItem item, string answer) => AllowedAnswers(item).Contains(answer);

        /// <summary>The items in ITMS's order, split by group (the first appearance of a group decides its place).</summary>
        public static List<KeyValuePair<string, List<FinalChecklistItem>>> Groups(IEnumerable<FinalChecklistItem> items)
        {
            var result = new List<KeyValuePair<string, List<FinalChecklistItem>>>();
            foreach (var item in items ?? Enumerable.Empty<FinalChecklistItem>())
            {
                string name = string.IsNullOrWhiteSpace(item.Group) ? Ungrouped : item.Group.Trim();
                var group = result.FirstOrDefault(g => g.Key == name);
                if (group.Value == null) { group = new KeyValuePair<string, List<FinalChecklistItem>>(name, new List<FinalChecklistItem>()); result.Add(group); }
                group.Value.Add(item);
            }
            return result;
        }

        /// <summary>Why the result cannot be "Passed" yet. An answer that is not allowed for its item counts as not answered.</summary>
        public static FinalBlockers PassBlockers(IEnumerable<FinalChecklistItem> items, IDictionary<string, string> answers)
        {
            var b = new FinalBlockers();
            foreach (var item in items ?? Enumerable.Empty<FinalChecklistItem>())
            {
                string a = Answer(answers, item.Key);
                if (a == FinalAnswer.Fail) b.Failed.Add(item.Label);
                else if (a == FinalAnswer.NotTested) b.NotTested.Add(item.Label);
                else if (a == FinalAnswer.Pass || (a == FinalAnswer.Na && item.AllowNa)) continue;
                else b.Unanswered.Add(item.Label);
            }
            return b;
        }

        public static string Answer(IDictionary<string, string> answers, string key) =>
            answers != null && key != null && answers.TryGetValue(key, out string a) ? (a ?? "") : "";

        /// <summary>"18 passed, 1 failed, 2 not tested, 1 N/A, 1 not answered" for the items of this checklist.</summary>
        public static string Summary(IEnumerable<FinalChecklistItem> items, IDictionary<string, string> answers)
        {
            int pass = 0, fail = 0, notTested = 0, na = 0, open = 0;
            foreach (var item in items ?? Enumerable.Empty<FinalChecklistItem>())
            {
                string a = Answer(answers, item.Key);
                if (a == FinalAnswer.Pass) pass++;
                else if (a == FinalAnswer.Fail) fail++;
                else if (a == FinalAnswer.NotTested) notTested++;
                else if (a == FinalAnswer.Na && item.AllowNa) na++;
                else open++;
            }
            var parts = new List<string> { pass.ToString(CultureInfo.InvariantCulture) + " passed" };
            if (fail > 0) parts.Add(fail.ToString(CultureInfo.InvariantCulture) + " failed");
            if (notTested > 0) parts.Add(notTested.ToString(CultureInfo.InvariantCulture) + " not tested");
            if (na > 0) parts.Add(na.ToString(CultureInfo.InvariantCulture) + " N/A");
            if (open > 0) parts.Add(open.ToString(CultureInfo.InvariantCulture) + " not answered");
            return string.Join(", ", parts);
        }

        /// <summary>
        /// Everything that stops this Final Testing from being sent, as plain sentences. Empty means it may be sent.
        /// </summary>
        /// <param name="sold">The laptop is Sold in ITMS: a failed test is not sent back to a stage then.</param>
        public static List<string> Problems(string result, IList<FinalChecklistItem> items, IDictionary<string, string> answers, string notes, string issues,
            string returnStage, IList<string> returnStages, bool sold)
        {
            var problems = new List<string>();
            if (items == null || items.Count == 0) problems.Add("The checklist from ITMS is missing. Find the laptop in ITMS again.");
            if (!FinalResult.IsValid(result)) { problems.Add("Choose the result: Passed, Failed or Needs correction."); return problems; }

            foreach (var item in items ?? new List<FinalChecklistItem>())
            {
                string a = Answer(answers, item.Key);
                if (a.Length > 0 && !IsAllowed(item, a)) problems.Add(a == FinalAnswer.Na ? "\"" + item.Label + "\" cannot be answered N/A." : "\"" + item.Label + "\" has an answer ITMS does not know.");
            }

            bool hasText = !string.IsNullOrWhiteSpace(notes) || !string.IsNullOrWhiteSpace(issues);
            string stage = (returnStage ?? "").Trim();
            if (result == FinalResult.Pass)
            {
                var blockers = PassBlockers(items, answers);
                if (blockers.Any) problems.Add("Passed needs every item answered Pass (or N/A where it is offered). " + string.Join(". ", blockers.Lines()) + ".");
                if (stage.Length > 0) problems.Add("A passed test is not sent back to a stage.");
            }
            else
            {
                if (!hasText) problems.Add("Write what was found: fill in Issues found or Overall remarks.");
                if (result == FinalResult.Fail && !sold)
                {
                    if (stage.Length == 0) problems.Add("Choose where the laptop is sent back to.");
                    else if (returnStages == null || !returnStages.Contains(stage)) problems.Add("\"" + stage + "\" is not a stage ITMS offers for sending back.");
                }
                else if (stage.Length > 0) problems.Add(sold ? "A Sold laptop is not sent back to a stage." : "Only a failed test is sent back to a stage.");
            }
            return problems;
        }

        /// <summary>The answers that are sent: only items of this checklist, only answers allowed for them. Unanswered items are left out.</summary>
        public static Dictionary<string, string> CleanAnswers(IEnumerable<FinalChecklistItem> items, IDictionary<string, string> answers)
        {
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in items ?? Enumerable.Empty<FinalChecklistItem>())
            {
                string a = Answer(answers, item.Key);
                if (a.Length > 0 && IsAllowed(item, a)) clean[item.Key] = a;
            }
            return clean;
        }

        /// <summary>The remarks that are sent: only for items of this checklist, trimmed, at most 500 characters each.</summary>
        public static Dictionary<string, string> CleanRemarks(IEnumerable<FinalChecklistItem> items, IDictionary<string, string> remarks)
        {
            var clean = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in items ?? Enumerable.Empty<FinalChecklistItem>())
            {
                string r = remarks != null && remarks.TryGetValue(item.Key, out string text) ? (text ?? "").Trim() : "";
                if (r.Length > 0) clean[item.Key] = r.Length > MaxRemark ? r.Substring(0, MaxRemark) : r;
            }
            return clean;
        }
    }

    // =====================================================================================================
    // What this program already knows about an item
    // =====================================================================================================

    /// <summary>A result this program recorded earlier for a test that belongs to a checklist item.</summary>
    public sealed class FinalEvidence
    {
        public string TestId { get; set; } = "";
        public string Label { get; set; } = "";
        public string Status { get; set; } = "";
        public string Detail { get; set; } = "";
        public DateTime? At { get; set; }
        public string By { get; set; } = "";
    }

    public sealed class FinalSuggestion
    {
        /// <summary>"pass", "fail" or empty. From a test run inside this Final Testing it is filled in; from an earlier result it is only offered. The tester can always change it.</summary>
        public string Answer { get; set; } = "";
        public List<FinalEvidence> Evidence { get; } = new List<FinalEvidence>();
        public bool HasEvidence => Evidence.Count > 0;
        /// <summary>"Keyboard: PASS on 21 Dec 2026 by Sample Employee A; Touchpad: FAIL ..." for the screen.</summary>
        public string Text => string.Join("; ", Evidence.Select(e => e.Label + ": " + e.Status + (e.At == null ? "" : " on " + e.At.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)) + (e.By.Length > 0 ? " by " + e.By : "")));
    }

    /// <summary>
    /// The one table from ITMS checklist keys to this program's own tests. Each key lists the parts it consists of;
    /// each part lists the tests that can stand for it (the Hardware test and its Software counterpart). A key that is
    /// not in the table (a new item in ITMS, or one only a person can judge) is shown and answered like any other, just
    /// without a suggestion. Checklist keys are ITMS's: this table only reads them and never changes one.
    /// </summary>
    public static class FinalChecklistMap
    {
        private static string[] Any(params string[] testIds) => testIds;

        public static readonly IReadOnlyDictionary<string, string[][]> Table = new Dictionary<string, string[][]>(StringComparer.Ordinal)
        {
            ["screen"] = new[] { Any("Display", "SoftwareDisplay", "DeliveryDisplay") },
            ["keyboard"] = new[] { Any("Keyboard", "SoftwareKeyboard", "DeliveryKeyboard"), Any("Touchpad", "SoftwareTouchpad") },
            ["keyboard_keys"] = new[] { Any("Keyboard", "SoftwareKeyboard") },
            ["touchpad"] = new[] { Any("Touchpad", "SoftwareTouchpad") },
            ["speakers"] = new[] { Any("Speaker", "SoftwareAudio") },
            ["microphone"] = new[] { Any("Microphone", "SoftwareMicrophone") },
            ["camera"] = new[] { Any("Camera", "SoftwareCamera") },
            ["wifi"] = new[] { Any("WiFi") },
            ["bluetooth"] = new[] { Any("Bluetooth") },
            ["usb_ports"] = new[] { Any("Usb") },
            ["battery"] = new[] { Any("Battery") },
            ["charger"] = new[] { Any("DeliveryCharger"), Any("DeliveryAccessories", "QcAccessories") },
            ["windows_activation"] = new[] { Any("SoftwareWindowsActivation") },
            ["ssd_health"] = new[] { Any("Storage") },
            ["physical"] = new[] { Any("PhysicalInspection", "DeliveryPhysical") },
        };

        /// <summary>
        /// The tests that can be run from the Final Testing screen, in the order they are shown: the normal test
        /// screens of a Hardware inspection. The ones a checklist item uses come first.
        /// </summary>
        public static readonly IReadOnlyList<string> RunnableTests = new[]
        {
            "Display", "Keyboard", "Touchpad", "Speaker", "Microphone", "Camera", "WiFi", "Bluetooth", "Usb", "Battery", "Storage", "PhysicalInspection",
            "ScreenColour", "Ram", "Headphone",
        };

        /// <summary>
        /// The tests to run for a checklist item, from the Final Testing screen: of each part of the item, the first
        /// test that has a test screen. Empty for an item no test stands for (it is answered by hand).
        /// </summary>
        public static List<string> TestsFor(string key)
        {
            var tests = new List<string>();
            if (!IsMapped(key)) return tests;
            foreach (var part in Table[key])
            {
                string id = part.FirstOrDefault(t => RunnableTests.Contains(t));
                if (id != null && !tests.Contains(id)) tests.Add(id);
            }
            return tests;
        }

        /// <summary>The checklist keys a test fills in.</summary>
        public static List<string> KeysFor(string testId) =>
            Table.Where(kv => kv.Value.Any(part => part.Contains(testId))).Select(kv => kv.Key).ToList();

        private static DateTime Utc(DateTime d) => d.Kind == DateTimeKind.Utc ? d : d.ToUniversalTime();
        private static DateTime When(TestResultRecord r) => Utc(r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue);

        /// <summary>The records made at or after a moment: the tests run inside one Final Testing.</summary>
        public static List<TestResultRecord> Since(IEnumerable<TestResultRecord> history, DateTime? sinceUtc) =>
            (history ?? Enumerable.Empty<TestResultRecord>()).Where(r => r != null && (sinceUtc == null || When(r) >= Utc(sinceUtc.Value))).ToList();

        /// <summary>
        /// Fills in the answers of the items whose tests were run inside this Final Testing (records at or after
        /// <paramref name="sinceUtc"/>): Pass when every part of the item has a newest result of PASS, Fail when any
        /// part's newest result is FAIL. A warning, a skipped test or one that could not be checked fills in nothing,
        /// and takes back an answer that an earlier run had filled in. An answer the tester chose by hand is changed
        /// only by a newer test run of that item. The tester can change every answer afterwards.
        /// </summary>
        /// <param name="onlyTestId">When given: only the items this test belongs to (the test that was just run).</param>
        /// <returns>The keys whose answer changed.</returns>
        public static List<string> Prefill(FinalTestingRecord r, IEnumerable<TestResultRecord> history, DateTime? sinceUtc, string onlyTestId = null)
        {
            var changed = new List<string>();
            if (r == null || r.AnswersLocked) return changed;
            var inside = Since(history, sinceUtc);
            foreach (var item in r.Checklist)
            {
                if (!IsMapped(item.Key)) continue;
                if (onlyTestId != null && !Table[item.Key].Any(part => part.Contains(onlyTestId))) continue;
                var s = Suggest(item.Key, inside);
                if (!s.HasEvidence) continue;   // no test of this item was run inside this Final Testing
                string before = FinalChecklist.Answer(r.Answers, item.Key);
                bool filled = r.AnswerSources.ContainsKey(item.Key);
                if (s.Answer.Length > 0)
                {
                    // Not on a mere redraw over a choice made by hand: only when this item's test was just run, or the answer was a filled-in one.
                    if (onlyTestId == null && before.Length > 0 && !filled) continue;
                    r.Answers[item.Key] = s.Answer;
                    r.AnswerSources[item.Key] = "test";
                    if (before != s.Answer) changed.Add(item.Key);
                }
                else if (filled)
                {
                    r.Answers.Remove(item.Key);
                    r.AnswerSources.Remove(item.Key);
                    changed.Add(item.Key);
                }
            }
            return changed;
        }

        /// <summary>The employee named on the result itself (the tester of the Final Testing); otherwise the session it was recorded in.</summary>
        private static string TesterName(TestResultRecord r)
        {
            string own = InspectionSessions.PerformedBy(r.Details).Name;
            return own.Length > 0 ? own : (r.OperatorName ?? "").Trim();
        }

        /// <summary>The tester chose this answer by hand (or took it back): it is no longer a filled-in one.</summary>
        public static void AnsweredByHand(FinalTestingRecord r, string key) { if (r != null && key != null) r.AnswerSources.Remove(key); }

        /// <summary>
        /// What is sent as "results" and kept in the record: the newest result of every test run inside this Final
        /// Testing, and for the tests a checklist item uses also the newest earlier result. Evidence only: the answers
        /// are the tester's.
        /// </summary>
        public static List<FinalEvidence> Results(IEnumerable<FinalChecklistItem> items, IEnumerable<TestResultRecord> history, DateTime? sinceUtc)
        {
            var list = history?.Where(r => r != null && !r.Deleted).ToList() ?? new List<TestResultRecord>();
            var all = new List<FinalEvidence>();
            foreach (var g in Since(list, sinceUtc).Where(r => !string.IsNullOrEmpty(r.TestId) && LifecycleEvents.IsPlainTest(r.TestId) && IsResult(r.Status)).GroupBy(r => r.TestId, StringComparer.Ordinal))
            {
                var newest = g.OrderBy(When).Last();
                all.Add(new FinalEvidence
                {
                    TestId = newest.TestId, Label = QcGate.Label(newest.TestId), Status = newest.Status.Trim().ToUpperInvariant(),
                    Detail = (newest.Comment ?? "").Trim(), At = newest.CompletedAt ?? newest.StartedAt, By = TesterName(newest),
                });
            }
            foreach (var e in Evidence(items, list)) if (!all.Any(x => x.TestId == e.TestId)) all.Add(e);
            return all;
        }

        /// <summary>Every test id the table names.</summary>
        public static IEnumerable<string> MappedTestIds => Table.Values.SelectMany(parts => parts).SelectMany(ids => ids).Distinct(StringComparer.Ordinal);

        public static bool IsMapped(string key) => key != null && Table.ContainsKey(key);

        /// <summary>
        /// The newest result of each part of the item. "pass" is suggested only when every part has a newest result of
        /// PASS; "fail" when any part's newest result is FAIL; otherwise nothing is suggested (a warning, a skipped or
        /// a missing test is shown as it is and left to the tester).
        /// </summary>
        public static FinalSuggestion Suggest(string key, IEnumerable<TestResultRecord> history)
        {
            var s = new FinalSuggestion();
            if (!IsMapped(key) || history == null) return s;
            var records = history.Where(r => r != null && !r.Deleted && !string.IsNullOrEmpty(r.TestId) && !string.IsNullOrEmpty(r.Status)).ToList();
            bool allPass = true, anyFail = false;
            foreach (var part in Table[key])
            {
                var newest = records.Where(r => part.Contains(r.TestId) && IsResult(r.Status)).OrderBy(r => r.CompletedAt ?? r.StartedAt ?? DateTime.MinValue).LastOrDefault();
                if (newest == null) { allPass = false; continue; }
                string status = newest.Status.Trim().ToUpperInvariant();
                s.Evidence.Add(new FinalEvidence
                {
                    TestId = newest.TestId, Label = QcGate.Label(newest.TestId), Status = status, Detail = (newest.Comment ?? "").Trim(),
                    At = newest.CompletedAt ?? newest.StartedAt, By = (newest.OperatorName ?? "").Trim(),
                });
                if (status == "FAIL") anyFail = true;
                if (status != "PASS") allPass = false;
            }
            s.Answer = anyFail ? FinalAnswer.Fail : allPass && s.Evidence.Count > 0 ? FinalAnswer.Pass : "";
            return s;
        }

        private static bool IsResult(string status)
        {
            string s = (status ?? "").Trim().ToUpperInvariant();
            return s.Length > 0 && s != "NOT TESTED" && s != "TESTING";
        }

        /// <summary>
        /// This program's own results for the tests the checklist can use, newest per test, sent with "submit" as
        /// evidence ("results"). They are never the answers: the tester's answers are.
        /// </summary>
        public static List<FinalEvidence> Evidence(IEnumerable<FinalChecklistItem> items, IEnumerable<TestResultRecord> history)
        {
            var all = new List<FinalEvidence>();
            var list = history?.ToList();
            foreach (var item in items ?? Enumerable.Empty<FinalChecklistItem>())
                foreach (var e in Suggest(item.Key, list).Evidence)
                    if (!all.Any(x => x.TestId == e.TestId)) all.Add(e);
            return all;
        }
    }
}
