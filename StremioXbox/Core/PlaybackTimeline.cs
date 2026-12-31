using System;
using Windows.Media.Playback;

namespace StremioXbox.Core
{
    // Media Foundation can report Playing while waiting for a range after a seek.
    internal sealed class DecoderWait
    {
        private TimeSpan? _position;
        private int _since;

        public bool Update(TimeSpan position, int now)
        {
            if (_position != position)
            {
                _position = position;
                _since = now;
            }
            return unchecked((uint)(now - _since)) >= 2000;
        }

        public void Reset() => _position = null;
    }

    // A variable-bitrate ending can be much heavier or lighter than the file average.
    // Capture the network sample at seek time and wait for the actual decoder byte offset.
    internal readonly struct SeekBudget
    {
        private readonly double _seconds;
        private readonly double _bytesPerSecond;

        internal SeekBudget(double duration, double position, double target, double bytesPerSecond, uint sampleAgeMs)
        {
            _seconds = duration - target;
            _bytesPerSecond = target - position >= 90 && sampleAgeMs <= 30000 ? bytesPerSecond : 0;
        }

        internal long Reserve(long remainingBytes)
        {
            if (_bytesPerSecond <= 0 || _seconds < 10 || _seconds > 60 || remainingBytes < 8000000 * _seconds)
                return 0;

            var deficit = remainingBytes - _bytesPerSecond * _seconds;
            return (long)Math.Max(0, Math.Min(40L << 20, deficit));
        }
    }

    internal static class PlaybackTimeline
    {
        // Buffering can follow a seek from either a paused or a playing session.
        public static bool IsPaused(MediaPlaybackState state, bool lastPaused)
        {
            return state == MediaPlaybackState.Buffering ? lastPaused : state != MediaPlaybackState.Playing;
        }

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
