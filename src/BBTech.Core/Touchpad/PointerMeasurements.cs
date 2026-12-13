using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BBTech.Core.Touchpad
{
    public struct PathPoint
    {
        public double X, Y;
        public PathPoint(double x, double y) { X = x; Y = y; }
        public double DistanceTo(PathPoint o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
    }

    /// <summary>
    /// Follow-the-line check: the pointer is moved along a drawn path. Measured: the distance from the line and sudden
    /// jumps. Lengths are in device-independent pixels (1/96 inch).
    /// </summary>
    public sealed class PathTracker
    {
        /// <summary>
        /// Half the width of the lane. 24 gives a 48 px lane (about 12 mm at 100 % scaling): clearly wider than the line,
        /// so an untrained hand stays inside on a healthy pad, and the same size as the app's other large targets.
        /// </summary>
        public const double LaneHalfWidth = 24;
        /// <summary>
        /// Two reports at most 50 ms apart that are more than 200 px apart count as a jump. A hand following a line moves
        /// at 200-800 px/s, so it covers at most about 40 px in that time; 200 px is five times that.
        /// </summary>
        public const double JumpDistance = 200, JumpWindowMs = 50;
        /// <summary>At least this share of the samples must be inside the lane, otherwise the technician is asked to repeat or judge.</summary>
        public const double InsideShare = 0.85;

        private readonly List<PathPoint> _path;
        private readonly List<double> _deviation = new List<double>();
        private int _next;
        private PathPoint? _last;
        private double _lastMs;

        public PathTracker(IEnumerable<PathPoint> path)
        {
            _path = path?.ToList() ?? new List<PathPoint>();
            if (_path.Count < 2) throw new ArgumentException("A path needs at least two points.", nameof(path));
        }

        public IReadOnlyList<PathPoint> Path => _path;
        /// <summary>Corner points reached, in order.</summary>
        public int Reached => _next;
        public bool Started => _next > 0;
        public bool Complete => _next >= _path.Count;
        public int Samples => _deviation.Count;
        public int Jumps { get; private set; }
        public double AverageDeviation => _deviation.Count == 0 ? 0 : _deviation.Average();
        public double LargestDeviation => _deviation.Count == 0 ? 0 : _deviation.Max();
        public double Inside => _deviation.Count == 0 ? 0 : _deviation.Count(d => d <= LaneHalfWidth) / (double)_deviation.Count;

        public void Add(double x, double y, double ms)
        {
            if (Complete) return;
            var p = new PathPoint(x, y);
            if (_next == 0)
            {
                if (p.DistanceTo(_path[0]) > LaneHalfWidth) return;      // not at the start yet: nothing is measured
                _next = 1; _last = p; _lastMs = ms;
                return;
            }
            if (_last.HasValue && ms - _lastMs <= JumpWindowMs && p.DistanceTo(_last.Value) > JumpDistance) Jumps++;
            _last = p; _lastMs = ms;
            // Distance to the part of the line being followed (the corner just left and the two pieces around it).
            double d = Enumerable.Range(Math.Max(0, _next - 2), Math.Min(_path.Count - 1, _next + 1) - Math.Max(0, _next - 2)).Min(i => ToSegment(p, _path[i], _path[i + 1]));
            _deviation.Add(d);
            if (p.DistanceTo(_path[_next]) <= LaneHalfWidth) _next++;
        }

        private static double ToSegment(PathPoint p, PathPoint a, PathPoint b)
        {
            double lx = b.X - a.X, ly = b.Y - a.Y, length = lx * lx + ly * ly;
            double t = length <= 0 ? 0 : Math.Max(0, Math.Min(1, ((p.X - a.X) * lx + (p.Y - a.Y) * ly) / length));
            return p.DistanceTo(new PathPoint(a.X + t * lx, a.Y + t * ly));
        }

        /// <summary>Finished, without jumps, and mostly inside the lane. Otherwise it is repeated or judged by the technician, never failed automatically.</summary>
        public bool Clean => Complete && Jumps == 0 && Inside >= InsideShare;

        public string Describe() => string.Format(CultureInfo.InvariantCulture, "{0:0} px average and {1:0} px largest distance from the line, {2:0}% inside the lane, {3} jump(s)",
            AverageDeviation, LargestDeviation, Inside * 100, Jumps);
    }

    /// <summary>Time between the pad's reports while a finger is moving. A measurement for the record: there is no pass limit.</summary>
    public sealed class ReportTiming
    {
        /// <summary>A longer silence means the finger stopped or was lifted, not that the pad was slow.</summary>
        public const double PauseMs = 100;
        public const int MinimumIntervals = 100;
        private readonly List<double> _intervals = new List<double>();
        private double? _last;

        public void Add(double ms)
        {
            if (_last.HasValue)
            {
                double d = ms - _last.Value;
                if (d >= 0 && d < PauseMs) _intervals.Add(d);
            }
            _last = ms;
        }

        public void Pause() => _last = null;
        public int Count => _intervals.Count;
        public bool Ready => Count >= MinimumIntervals;

        private double At(double share)
        {
            if (_intervals.Count == 0) return 0;
            var sorted = _intervals.OrderBy(x => x).ToList();
            return sorted[Math.Min(sorted.Count - 1, (int)(share * sorted.Count))];
        }

        public double TypicalMs => At(0.5);
        public double SlowestMs => At(1);
        public double Slow95Ms => At(0.95);
        public string Describe() => string.Format(CultureInfo.InvariantCulture, "typically {0:0.#} ms between reports, 95% within {1:0.#} ms, longest {2:0.#} ms ({3} measured)", TypicalMs, Slow95Ms, SlowestMs, Count);
    }

    /// <summary>Two clicks close together in time and place, by Windows' own double-click settings.</summary>
    public sealed class DoubleClickDetector
    {
        private readonly double _maxMs, _maxDistance;
        private double? _ms; private PathPoint _at;
        public DoubleClickDetector(double maxMs = 500, double maxDistance = 8) { _maxMs = maxMs; _maxDistance = maxDistance; }

        public bool Add(double x, double y, double ms)
        {
            var p = new PathPoint(x, y);
            bool twice = _ms.HasValue && ms >= _ms.Value && ms - _ms.Value <= _maxMs && p.DistanceTo(_at) <= _maxDistance;
            _ms = twice ? (double?)null : ms;      // a third click starts over
            _at = p;
            return twice;
        }
    }
}
