using System;
using System.Collections.Generic;
using System.Linq;

namespace BBTech.Core.Touchpad
{
    /// <summary>One finger in a report. X and Y run from 0 to 1 over the pad (left to right, top to bottom).</summary>
    public struct TouchContact
    {
        public int Id;
        /// <summary>The finger touches the surface (false = it was just lifted).</summary>
        public bool Tip;
        /// <summary>False when the pad itself says this is probably a palm.</summary>
        public bool Confident;
        public double X, Y;
    }

    /// <summary>The decoded values of one HID report (one link collection per finger).</summary>
    public sealed class TouchReport
    {
        /// <summary>Number of fingers in the whole frame; 0 in the follow-up reports of a frame (hybrid mode).</summary>
        public int ContactCount { get; set; }
        public bool Button { get; set; }
        public double TimeMs { get; set; }
        public List<TouchContact> Contacts { get; } = new List<TouchContact>();
    }

    /// <summary>All fingers on the pad at one moment.</summary>
    public sealed class TouchFrame
    {
        public double TimeMs { get; set; }
        public bool Button { get; set; }
        public List<TouchContact> Contacts { get; set; } = new List<TouchContact>();
        /// <summary>Fingers touching now; palms the pad itself rejected are left out.</summary>
        public List<TouchContact> Fingers => Contacts.Where(c => c.Tip && c.Confident).ToList();
    }

    /// <summary>The logical range of a HID value (from the device's own descriptor).</summary>
    public struct AxisRange
    {
        public int Min, Max;
        public AxisRange(int min, int max) { Min = min; Max = max; }
        public bool IsValid => Max > Min;
        /// <summary>0..1 over the pad; null when the value is outside the range the device declared (such a value must be ignored).</summary>
        public double? Scale(int value) => !IsValid || value < Min || value > Max ? (double?)null : (value - (double)Min) / ((double)Max - Min);
    }

    /// <summary>
    /// Puts the reports of one frame together. Pads may send all fingers in one report (parallel mode) or spread them
    /// over several, where only the first carries the contact count (serial and hybrid mode).
    /// </summary>
    public sealed class TouchFrameAssembler
    {
        private TouchFrame _open;
        private int _expected;

        /// <summary>Returns a frame when this report completes one; null while more reports are expected.</summary>
        public TouchFrame Add(TouchReport r)
        {
            if (r == null) return null;
            if (r.ContactCount > 0 || _open == null)
            {
                // A new frame. An unfinished one is dropped: incomplete data must not look like lifted fingers.
                _open = new TouchFrame { TimeMs = r.TimeMs, Button = r.Button };
                _expected = r.ContactCount;
            }
            foreach (var c in r.Contacts)
            {
                if (_open.Contacts.Count >= _expected) break;              // unused slots of the report
                if (_open.Contacts.Any(x => x.Id == c.Id)) continue;       // padding repeated by the device
                _open.Contacts.Add(c);
            }
            _open.Button |= r.Button;
            if (_open.Contacts.Count < _expected) return null;
            var done = _open;
            _open = null;
            return done;
        }

        public void Reset() { _open = null; _expected = 0; }
    }

    public enum TouchGesture { None, ScrollUp, ScrollDown, ScrollSideways, Pinch, Spread, ThreeFingerSwipe, FourFingerSwipe }

    /// <summary>
    /// Recognises multi-finger movements from real finger positions. Distances are fractions of the pad height, so they
    /// mean the same on small and large pads. One gesture is reported per touch (until every finger is lifted).
    /// </summary>
    public sealed class GestureRecognizer
    {
        /// <summary>A two-finger scroll must move both fingers at least this far: well above finger wobble (about 1-2 mm), below a normal stroke.</summary>
        public const double ScrollDistance = 0.12;
        /// <summary>The distance between two fingers must change at least this much for a pinch.</summary>
        public const double PinchChange = 0.20;
        public const double SwipeDistance = 0.15;

        private readonly double _aspect;
        private Dictionary<int, TouchContact> _start = new Dictionary<int, TouchContact>();
        private bool _reported;

        /// <param name="widthToHeight">Pad width divided by height, from the device's physical or logical size.</param>
        public GestureRecognizer(double widthToHeight = 1.6) { _aspect = widthToHeight > 0.2 && widthToHeight < 10 ? widthToHeight : 1.6; }

        public TouchGesture Add(TouchFrame f)
        {
            var now = f.Fingers;
            if (now.Count == 0) { _start.Clear(); _reported = false; return TouchGesture.None; }
            // A finger joined or left: measure from here, with the new set of fingers.
            if (now.Count != _start.Count || now.Any(c => !_start.ContainsKey(c.Id))) { _start = now.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First()); return TouchGesture.None; }
            if (_reported || now.Count < 2) return TouchGesture.None;
            var g2 = Detect(now);
            if (g2 != TouchGesture.None) _reported = true;
            return g2;
        }

        private TouchGesture Detect(List<TouchContact> now)
        {
            var dx = now.Select(c => (c.X - _start[c.Id].X) * _aspect).ToList();
            var dy = now.Select(c => c.Y - _start[c.Id].Y).ToList();
            double ax = dx.Average(), ay = dy.Average();
            bool together(List<double> d, double average) => d.All(v => Math.Sign(v) == Math.Sign(average) && Math.Abs(v) >= Math.Abs(average) * 0.4);

            if (now.Count == 2)
            {
                double Distance(TouchContact a, TouchContact b) => Math.Sqrt(Math.Pow((a.X - b.X) * _aspect, 2) + Math.Pow(a.Y - b.Y, 2));
                double change = Distance(now[0], now[1]) - Distance(_start[now[0].Id], _start[now[1].Id]);
                // Pinching means the fingers move apart or together, not in the same direction.
                double opposite = dx[0] * dx[1] + dy[0] * dy[1];
                if (Math.Abs(change) >= PinchChange && opposite < 0) return change < 0 ? TouchGesture.Pinch : TouchGesture.Spread;
                if (Math.Abs(change) > PinchChange / 2) return TouchGesture.None;
                if (Math.Abs(ay) >= ScrollDistance && Math.Abs(ay) > 2 * Math.Abs(ax) && together(dy, ay)) return ay < 0 ? TouchGesture.ScrollUp : TouchGesture.ScrollDown;
                if (Math.Abs(ax) >= ScrollDistance && Math.Abs(ax) > 2 * Math.Abs(ay) && together(dx, ax)) return TouchGesture.ScrollSideways;
                return TouchGesture.None;
            }
            bool vertical = Math.Abs(ay) >= Math.Abs(ax);
            if (Math.Max(Math.Abs(ax), Math.Abs(ay)) < SwipeDistance || !(vertical ? together(dy, ay) : together(dx, ax))) return TouchGesture.None;
            return now.Count == 3 ? TouchGesture.ThreeFingerSwipe : now.Count == 4 ? TouchGesture.FourFingerSwipe : TouchGesture.None;
        }
    }

    /// <summary>
    /// Which parts of the pad reported a finger. Only positions the pad really sent count; nothing is filled in between
    /// two reports, because that would hide a dead area.
    /// </summary>
    public sealed class SurfaceMap
    {
        public const int Columns = 12, Rows = 7;
        private readonly bool[,] _hit = new bool[Columns, Rows];

        public bool this[int column, int row] => _hit[column, row];
        public static bool IsEdge(int column, int row) => column == 0 || row == 0 || column == Columns - 1 || row == Rows - 1;

        /// <summary>Returns true when a new cell was reached.</summary>
        public bool Add(TouchFrame f)
        {
            bool added = false;
            foreach (var c in f.Fingers)
            {
                int x = Math.Max(0, Math.Min(Columns - 1, (int)(c.X * Columns))), y = Math.Max(0, Math.Min(Rows - 1, (int)(c.Y * Rows)));
                if (!_hit[x, y]) { _hit[x, y] = true; added = true; }
            }
            return added;
        }

        private int Count(bool edge, bool onlyHit)
        {
            int n = 0;
            for (int x = 0; x < Columns; x++) for (int y = 0; y < Rows; y++) if (IsEdge(x, y) == edge && (!onlyHit || _hit[x, y])) n++;
            return n;
        }

        public int InnerCells => Count(false, false);
        public int InnerHit => Count(false, true);
        public int EdgeCells => Count(true, false);
        public int EdgeHit => Count(true, true);

        /// <summary>
        /// Complete when every inner cell reported a finger. The outer ring is shown but not required: the case, rounded
        /// corners and the pad's own palm rejection keep some edge positions from being reported on healthy pads.
        /// </summary>
        public bool IsComplete => InnerHit == InnerCells;
        public string Describe() => InnerHit + " of " + InnerCells + " inner areas, " + EdgeHit + " of " + EdgeCells + " edge areas";
    }
}
