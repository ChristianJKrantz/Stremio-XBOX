using System.Collections.Generic;

namespace StremioXbox.Core
{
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
