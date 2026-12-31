using System;
using System.Collections.Generic;

namespace StremioXbox.Core
{
    internal static class SubtitleSwitch
    {
        // Snapshot before the first write. A failed platform call may already have changed its track.
        public static void Apply<T>(int count, int target, Func<int, bool> isCaption,
            Func<int, T> read, Action<int, T> write, T disabled, T presented, Action<Exception> rollbackError)
        {
            if (target < -1 || target >= count || (target >= 0 && !isCaption(target)))
                throw new InvalidOperationException("Subtitle track is no longer available");

            var changes = new List<KeyValuePair<int, T>>();
            // Turn the old track off first for platforms that only allow one active subtitle.
            for (int i = 0; i < count; i++)
            {
                if (i == target || !isCaption(i)) continue;
                var mode = read(i);
                if (!EqualityComparer<T>.Default.Equals(mode, disabled))
                    changes.Add(new KeyValuePair<int, T>(i, mode));
            }
            if (target >= 0)
            {
                var mode = read(target);
                if (!EqualityComparer<T>.Default.Equals(mode, presented))
                    changes.Add(new KeyValuePair<int, T>(target, mode));
            }

            int current = 0;
            try
            {
                for (; current < changes.Count; current++)
                {
                    int i = changes[current].Key;
                    write(i, i == target ? presented : disabled);
                }
            }
            catch
            {
                for (; current >= 0; current--)
                {
                    var change = changes[current];
                    try { write(change.Key, change.Value); }
                    catch (Exception ex) { rollbackError(ex); }
                }
                throw;
            }
        }
    }

    // Each playback item owns its pending downloads and its own fallback timer.
    internal sealed class PendingSubtitles
    {
        private readonly Dictionary<string, string> _languages = new Dictionary<string, string>();
        public bool Waiting { get; set; }

        public void Add(string label, string language) => _languages.Add(label, language);
        public bool Finish(string label) => _languages.Remove(label);

        public bool HasLanguage(string preferred, Func<string, string, bool> matches, Func<string, bool> include = null)
        {
            foreach (var entry in _languages)
            {
                if ((include == null || include(entry.Key)) && matches(entry.Value, preferred)) return true;
            }

            return false;
        }
    }

    internal sealed class SubtitleKeys
    {
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>();

        public string Next(string label, bool downloaded = false)
        {
            label = (downloaded ? "download:" : "file:") + label;
            _counts.TryGetValue(label, out var previous);
            _counts[label] = previous + 1;
            return (previous + 1) + ":" + label;
        }

        public static string DownloadLabel(string original, IDictionary<string, string> assigned)
        {
            var label = original;
            for (var number = 2; assigned.ContainsKey(label); number++)
            {
                label = original.EndsWith(")")
                    ? original.Substring(0, original.Length - 1) + " #" + number + ")"
                    : original + " #" + number;
            }

            return label;
        }
    }
}
