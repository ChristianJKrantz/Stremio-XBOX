using System;

namespace StremioXbox.Core
{
    internal static class PlaybackTimeline
    {
        // Some MKV sessions keep advancing the clock while MediaEnded is pending.
        // Leave live streams with unknown duration free to advance.
        public static TimeSpan Position(TimeSpan value, TimeSpan duration)
        {
            if (value < TimeSpan.Zero) return TimeSpan.Zero;
            return duration > TimeSpan.Zero && value > duration ? duration : value;
        }

        public static TimeSpan Seek(TimeSpan from, TimeSpan duration, double seconds)
        {
            var target = Position(from, duration) + TimeSpan.FromSeconds(seconds);
            if (target < TimeSpan.Zero) return TimeSpan.Zero;
            if (duration <= TimeSpan.Zero) return target;
            var last = duration - TimeSpan.FromSeconds(1);
            if (last <= TimeSpan.Zero) return TimeSpan.Zero;
            return target > last ? last : target;
        }
    }
}
