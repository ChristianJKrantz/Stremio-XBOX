using System.Collections.Generic;

namespace StremioXbox.Core
{
    // Each playback item owns its pending downloads and its own fallback timer.
    internal sealed class PendingSubtitles
    {
        private readonly Dictionary<string, string> _languages = new Dictionary<string, string>();
        public bool Waiting { get; set; }

        public void Add(string label, string language) => _languages.Add(label, language);
        public bool Finish(string label) => _languages.Remove(label);

        public bool HasLanguage(string preferred, System.Func<string, string, bool> matches)
        {
            foreach (var language in _languages.Values)
            {
                if (matches(language, preferred)) return true;
            }

            return false;
        }
    }

    internal sealed class SubtitleKeys
    {
        private readonly Dictionary<string, int> _counts = new Dictionary<string, int>();

        public string Next(string label)
        {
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
