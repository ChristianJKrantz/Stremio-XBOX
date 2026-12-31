using System;
using System.Collections.Generic;
using StremioXbox.Core;

// Checks the audio track chooser with the track lists real releases ship.
internal static class Program
{
    private static int failures;

    private static int Main()
    {
        var original = new string('x', 2);
        var duplicate = new string('x', 2);
        var list = new List<string> { original, duplicate };
        list.Reverse();
        if (TrackSelection.Resolve(list, original) != 1) throw new Exception("Lost reordered track");
        list.RemoveAt(1);
        try
        {
            TrackSelection.Resolve(list, original);
            throw new Exception("Replaced missing track with a duplicate");
        }
        catch (InvalidOperationException) { }

        var modes = new[] { 0, 2, 3 };
        int writes = 0;
        Action<int, int> switchTrack = (target, failAt) =>
            SubtitleSwitch.Apply(3, target, i => i != 2, i => modes[i], (i, mode) =>
            {
                modes[i] = mode;
                if (++writes == failAt) throw new InvalidOperationException("Rejected");
            }, 0, 1, ex => { throw ex; });

        foreach (var target in new[] { 3, 2, -2, -1, 0 })
        {
            writes = 0;
            try
            {
                switchTrack(target, target == -1 ? 1 : 2);
                throw new Exception("Expected a failed caption change");
            }
            catch (InvalidOperationException)
            {
                if (modes[0] != 0 || modes[1] != 2 || modes[2] != 3 ||
                    ((target < -1 || target >= 2) && writes != 0))
                    throw new Exception("Failed caption change lost the active track");
            }
        }
        switchTrack(0, -1);
        if (modes[0] != 1 || modes[1] != 0 || modes[2] != 3) throw new Exception("Caption selection failed");
        writes = 0;
        switchTrack(0, -1);
        if (writes != 0) throw new Exception("Unchanged captions were reset");
        switchTrack(-1, -1);
        if (modes[0] != 0 || modes[2] != 3) throw new Exception("Disabling captions failed");

        var before = new SubtitleKeys();
        var first = before.Next("English");
        before.Next("French");
        var second = before.Next("English");
        var after = new SubtitleKeys();
        after.Next("Spanish");
        if (first == second || first != after.Next("English") || second != after.Next("English"))
        {
            throw new Exception("Duplicate embedded captions did not retain their identities");
        }

        var collision = new SubtitleKeys();
        var fileKey = collision.Next("en (stream)");
        var downloadKey = collision.Next("en (stream)", true);
        var reversed = new SubtitleKeys();
        if (fileKey == downloadKey || reversed.Next("en (stream)", true) != downloadKey ||
            reversed.Next("en (stream)") != fileKey)
            throw new Exception("Embedded and downloaded tracks collided after reopening");

        var pending = new PendingSubtitles { Waiting = true };
        pending.Add("French", "fr");
        pending.Add("First", "en");
        pending.Add("Second", "EN");
        Func<string, string, bool> matches = (a, b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var order = new Dictionary<string, int> { ["French"] = 0, ["First"] = 1, ["Second"] = 2 };
        if (!pending.HasLanguage("en", matches, label => order[label] < 2) ||
            pending.HasLanguage("en", matches, label => order[label] < 1))
            throw new Exception("Only earlier matching captions should defer automatic selection");
        if (!pending.Finish("First") || pending.Finish("First") || !pending.HasLanguage("en", matches))
            throw new Exception("A duplicate result consumed another provider");
        if (pending.HasLanguage("en", matches, label => order[label] < 2))
            throw new Exception("Completed first choice still blocks fallback");
        var fresh = new PendingSubtitles();
        fresh.Add("Second", "en");
        pending.Finish("Second");
        if (pending.HasLanguage("en", matches) || !pending.HasLanguage("fr", matches))
            throw new Exception("An unrelated language delayed embedded subtitles");
        if (fresh.Waiting || !fresh.HasLanguage("en", matches))
            throw new Exception("An old playback item changed the new subtitle wait");
        Console.WriteLine("PASS independent caption waits, duplicate results and language fallback");

        var assigned = new Dictionary<string, string>();
        foreach (var label in new[] { "en (stream)", "en (stream #2)", "en (stream #3)" })
        {
            var actual = SubtitleKeys.DownloadLabel("en (stream)", assigned);
            if (label != actual) throw new Exception("Unexpected caption label " + actual);
            assigned.Add(actual, "en");
        }

        var downloads = new SubtitleKeys();
        var reopened = new SubtitleKeys();
        downloads.Next("en (stream)");
        if (downloads.Next("en (stream #2)") != reopened.Next("en (stream #2)"))
        {
            throw new Exception("Caption identity depends on download order");
        }

        // Quality within English.
        Check("DD+ Atmos beats the AC3 default", 1, false, "United States",
            T("en", "", AudioFormat.DolbyDigital, 6), T("en", "Dolby Atmos", AudioFormat.DolbyDigitalPlus, 6));
        Check("7.1 beats 5.1 in the same format", 1, false, "United States",
            T("en", "", AudioFormat.DolbyDigitalPlus, 6), T("en", "", AudioFormat.DolbyDigitalPlus, 8));
        Check("5.1 AC3 beats a stereo AAC default", 1, false, "United States",
            T("en", "", AudioFormat.Aac, 2), T("en", "", AudioFormat.DolbyDigital, 6));
        Check("TrueHD Atmos default loses to DD+", 1, false, "United States",
            T("en", "TrueHD Atmos 7.1", AudioFormat.TrueHd, 8), T("en", "", AudioFormat.DolbyDigitalPlus, 6));
        Check("TrueHD when it is the only English track", 0, false, "United States",
            T("en", "", AudioFormat.TrueHd, 8), T("fr", "", AudioFormat.DolbyDigital, 6));
        Check("Commentary never wins", 0, false, "United States",
            T("en", "", AudioFormat.Aac, 2), T("en", "Director's Commentary", AudioFormat.DolbyDigitalPlus, 6));
        Check("Audio description never wins", 0, false, "United States",
            T("en", "", AudioFormat.DolbyDigital, 6), T("en", "Audio Description", AudioFormat.DolbyDigitalPlus, 8));
        Check("Equal tracks keep the file's default", 0, false, "United States",
            T("en", "", AudioFormat.DolbyDigital, 6), T("en", "", AudioFormat.DolbyDigital, 6));

        // English first.
        Check("English over a German default", 1, false, "United States",
            T("de", "", AudioFormat.DolbyDigitalPlus, 6), T("en", "", AudioFormat.DolbyDigital, 6));
        Check("English when the country is unknown", 1, false, "",
            T("es", "", AudioFormat.DolbyDigital, 6), T("en", "", AudioFormat.Aac, 2));
        Check("Untagged single track still plays", 0, false, "United States",
            T("und", "", AudioFormat.Aac, 2));
        // Check() passes German ("de") as Stremio's audio language.
        Check("Stremio's language when there is no English", 1, false, "United States",
            T("fr", "", AudioFormat.DolbyDigital, 6), T("de", "", AudioFormat.DolbyDigital, 6));

        // Foreign titles: original language, best track in it.
        Check("Anime: Japanese over an English dub default", 1, true, "Japan",
            T("en", "", AudioFormat.DolbyDigitalPlus, 6), T("ja", "", AudioFormat.Aac, 2));
        Check("Korean film: best Korean track", 2, true, "South Korea",
            T("en", "", AudioFormat.DolbyDigital, 6), T("ko", "", AudioFormat.Aac, 2), T("ko", "", AudioFormat.DolbyDigitalPlus, 6));
        Check("French film with only an English dub plays English", 0, false, "France",
            T("en", "", AudioFormat.DolbyDigital, 6));
        Check("Co-production listed Japan first stays Japanese", 1, true, "Japan",
            T("en", "", AudioFormat.DolbyDigital, 6), T("ja", "", AudioFormat.DolbyDigital, 6));
        Check("Hong Kong: Cantonese", 1, true, "Hong Kong",
            T("en", "", AudioFormat.DolbyDigital, 6), T("yue", "", AudioFormat.DolbyDigital, 6), T("zh", "Mandarin", AudioFormat.DolbyDigital, 6));
        Check("India: the first Indian language in the file", 1, true, "India",
            T("en", "", AudioFormat.Aac, 2), T("te", "", AudioFormat.DolbyDigital, 6), T("hi", "", AudioFormat.DolbyDigital, 6));
        Check("Unlisted country: a non-English default is the original", 0, true, "Nigeria",
            T("yo", "", AudioFormat.Aac, 2), T("en", "", AudioFormat.Aac, 2));
        Check("Unlisted country: English default stays English", 0, false, "Nigeria",
            T("en", "", AudioFormat.Aac, 2), T("yo", "", AudioFormat.Aac, 2));
        Check("Foreign commentary track does not decide the language", 2, true, "Japan",
            T("ja", "Commentary", AudioFormat.Aac, 2), T("en", "", AudioFormat.DolbyDigital, 6), T("ja", "", AudioFormat.DolbyDigital, 6));
        Check("Japanese TrueHD loses to Japanese DD+", 2, true, "Japan",
            T("ja", "", AudioFormat.TrueHd, 8), T("en", "", AudioFormat.DolbyDigitalPlus, 6), T("ja", "", AudioFormat.DolbyDigitalPlus, 6));

        Check("Japanese DTS-HD 5.1 loses to Japanese FLAC stereo", 2, true, "Japan",
            T("ru", "", AudioFormat.DolbyDigital, 2), T("ja", "", AudioFormat.DtsHd, 6), T("ja", "", AudioFormat.Other, 2));
        Check("DTS-HD loses to TrueHD in the same language", 1, false, "United States",
            T("en", "", AudioFormat.DtsHd, 8), T("en", "", AudioFormat.TrueHd, 8));
        Check("DTS-HD when it is the only track", 0, true, "Japan",
            T("ja", "", AudioFormat.DtsHd, 2));

        Console.WriteLine(failures == 0 ? "ALL PASSED" : failures + " FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static AudioOption T(string language, string label, AudioFormat format, int channels)
    {
        return new AudioOption(language, label, format, channels);
    }

    private static void Check(string name, int index, bool original, string country, params AudioOption[] tracks)
    {
        var decision = AudioChoice.Choose(new List<AudioOption>(tracks), country, "de");
        var ok = decision.Index == index && decision.OriginalLanguage == original;
        if (!ok)
        {
            failures++;
        }

        Console.WriteLine((ok ? "PASS " : "FAIL ") + name + (ok ? string.Empty : string.Format(
            "  (got track {0}, original {1}; wanted track {2}, original {3})", decision.Index, decision.OriginalLanguage, index, original)));
    }
}
