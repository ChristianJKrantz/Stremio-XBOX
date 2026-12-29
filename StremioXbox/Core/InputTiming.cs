using System;

namespace StremioXbox.Core
{
    internal static class InputTiming
    {
        // Environment.TickCount crosses the signed boundary after about 25 days.
        internal static uint Elapsed(int now, int then) => unchecked((uint)(now - then));

        // Limit the first step after a pause so a slow frame cannot fling the pointer.
        internal static double FrameSeconds(int now, int? previous) =>
            previous.HasValue ? Math.Min(50u, Elapsed(now, previous.Value)) / 1000.0 : 1.0 / 60;

        internal static double CursorDistance(double magnitude, double seconds)
        {
            var deflection = Math.Max(0, Math.Min(1, (magnitude - 0.15) / 0.85));
            return 1500 * seconds * deflection * deflection;
        }
    }
}
