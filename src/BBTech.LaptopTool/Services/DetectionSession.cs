using System;
using System.Threading.Tasks;
using BBTech.Core.Models;
using BBTech.LaptopTool.Detect;
using BBTech.LaptopTool.Logging;

namespace BBTech.LaptopTool.Services
{
    /// <summary>
    /// Holds the current laptop's <see cref="DetectionResult"/> for this session.
    /// DETECT stores its result here; TEST reuses it for the report name and header.
    /// If DETECT was not run, the same <see cref="HardwareDetector"/> runs once on demand,
    /// so there is one detection system, not two.
    /// </summary>
    public static class DetectionSession
    {
        private static Task<DetectionResult> _pending;

        public static DetectionResult Current { get; private set; }

        /// <summary>Raised (on any thread) when a new result is available.</summary>
        public static event Action Changed;

        public static void Set(DetectionResult result)
        {
            Current = result;
            try { Changed?.Invoke(); } catch (Exception ex) { AppLog.Warn("Detection result not shown: " + ex.Message); }
        }

        public static async Task<DetectionResult> GetOrDetectAsync()
        {
            if (Current != null) return Current;
            return await RunAsync(false);
        }

        /// <summary>Reads the hardware again instead of using the values of this session.</summary>
        public static Task<DetectionResult> RescanAsync() => RunAsync(true);

        private static async Task<DetectionResult> RunAsync(bool forceRefresh)
        {
            var task = _pending ?? (_pending = HardwareDetector.DetectAsync(null, forceRefresh));
            try
            {
                var r = await task;
                // Several callers may wait for the same scan; it is published once.
                if (!ReferenceEquals(Current, r)) Set(r);
                return r;
            }
            finally { if (ReferenceEquals(_pending, task)) _pending = null; }   // a failed scan can be tried again
        }
    }
}
