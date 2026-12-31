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

        internal double RequiredRate(long remainingBytes)
        {
            if (_bytesPerSecond <= 0 || _seconds < 10 || _seconds > 60 || remainingBytes < 8000000 * _seconds)
                return 0;
            return remainingBytes / _seconds;
        }

        internal long Reserve(long remainingBytes)
        {
            var required = RequiredRate(remainingBytes);
            if (required <= 0 || required <= _bytesPerSecond) return 0;
            return (long)Math.Min(40L << 20, remainingBytes - _bytesPerSecond * _seconds);
        }
    }

    // Recheck once after the first data arrives. A fast pre-seek sample can become stale
    // when a new set of range requests competes for a slower connection.
    internal sealed class SeekRateCheck
    {
        private readonly double _required;
        private readonly long _first;
        private readonly int _started;
        private long _bytes = -1;
        private long _waits;
        private int _sample;

        internal SeekRateCheck(double required, long first, int now)
        {
            _required = required;
            _first = first;
            _started = now;
        }

        // Return true when the check can be discarded. Only a slow transfer with
        // repeated blocked reads can spend the unused portion of the seek deadline.
        internal bool Finish(long index, long downloaded, long waits, int now, out int remainingMs)
        {
            remainingMs = 0;
            var age = unchecked((uint)(now - _started));
            if (age >= 2400) return true;
            if (index < _first || index > _first + 64) return false;
            if (_bytes < 0)
            {
                _bytes = downloaded;
                _waits = waits;
                _sample = now;
                return false;
            }

            var elapsed = unchecked((uint)(now - _sample));
            if (elapsed < 1000) return false;
            if (waits - _waits >= 32 && (downloaded - _bytes) * 1000.0 < _required * elapsed)
                remainingMs = 3400 - (int)age;
            return true;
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
