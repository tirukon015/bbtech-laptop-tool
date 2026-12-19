using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BBTech.Core.Input;

namespace BBTech.LaptopTool.UI
{
    /// <summary>
    /// Wheel and two-finger scrolling for every scroll area of the program. WPF moves a full step for each wheel
    /// message, so the many small messages of a touchpad scrolled far too fast; the distance now follows the message.
    /// An ordinary mouse wheel moves exactly as before.
    /// </summary>
    internal static class SmoothWheel
    {
        private sealed class Carry { public int Value; }
        private static readonly ConditionalWeakTable<ScrollViewer, Carry> Carried = new ConditionalWeakTable<ScrollViewer, Carry>();
        private static bool _installed;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            // A class handler of ScrollViewer runs before the one WPF itself uses for the wheel.
            EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.MouseWheelEvent, new MouseWheelEventHandler(OnWheel));
        }

        private static void OnWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || e.Delta == 0) return;
            var view = sender as ScrollViewer;
            if (view == null) return;
            try
            {
                if (view.ScrollableHeight <= 0) return;   // nothing to scroll: WPF's own handling applies

                int lines = SystemParameters.WheelScrollLines;
                // A list counts its offsets in items, every other scroll area in pixels.
                bool byItem = view.CanContentScroll && view.TemplatedParent is ItemsControl;
                if (byItem)
                {
                    var carry = Carried.GetOrCreateValue(view);
                    int items = WheelScroll.Items(e.Delta, lines, (int)view.ViewportHeight, ref carry.Value);
                    if (items != 0) view.ScrollToVerticalOffset(view.VerticalOffset + items);
                }
                else
                {
                    view.ScrollToVerticalOffset(view.VerticalOffset + WheelScroll.Pixels(e.Delta, lines, view.ViewportHeight));
                }
                e.Handled = true;
            }
            catch (Exception)
            {
                // Scrolling must never stop the program; WPF's own handling takes over when this is left unhandled.
            }
        }
    }
}
