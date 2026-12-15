using System;

namespace BBTech.Core.Input
{
    /// <summary>
    /// How far one wheel message moves a scroll area. Windows sends 120 for one notch of an ordinary wheel, and many
    /// much smaller values from a touchpad or a smooth wheel. WPF moves a full step for every message whatever its
    /// size, which makes two-finger scrolling race through a page; here the distance follows the size of the message.
    /// </summary>
    public static class WheelScroll
    {
        public const int Notch = 120;
        public const double LinePixels = 16;

        /// <summary>Pixels to move for a wheel message; negative moves up. One notch is the Windows "lines per notch" setting of 16-pixel lines.</summary>
        public static double Pixels(int delta, int linesPerNotch, double viewport)
        {
            if (delta == 0) return 0;
            double perNotch = linesPerNotch < 0 ? Math.Max(LinePixels, viewport - LinePixels)   // "one screen at a time"
                : Math.Max(1, linesPerNotch) * LinePixels;
            return -delta / (double)Notch * perNotch;
        }

        /// <summary>
        /// Whole items to move in a list that scrolls item by item. The part of a notch that is not yet a whole item is
        /// kept in <paramref name="carried"/> for the next message; a change of direction starts again from nothing.
        /// </summary>
        public static int Items(int delta, int linesPerNotch, int viewportItems, ref int carried)
        {
            if (delta == 0) return 0;
            if (carried != 0 && Math.Sign(carried) != Math.Sign(delta)) carried = 0;
            int perNotch = linesPerNotch < 0 ? Math.Max(1, viewportItems - 1) : Math.Max(1, linesPerNotch);
            long total = (long)carried + delta;
            long units = total * perNotch / Notch;          // rounds toward zero
            carried = (int)(total - units * Notch / perNotch);
            if (Math.Abs(carried) >= Notch) carried = 0;    // cannot happen with sensible values; never let it grow
            return (int)-units;
        }
    }
}
