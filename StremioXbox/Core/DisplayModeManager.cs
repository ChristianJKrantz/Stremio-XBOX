// Adapted from Jellyfin for Xbox, Jellyfin/Core/FullScreenManager.cs
// https://github.com/jellyfin/jellyfin-xbox (GPL-2.0).
// Changes: standalone class (no DI or settings service), explicit HDR option passed to
// RequestSetCurrentDisplayModeAsync, and a simpler resolution / refresh-rate ranking.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Display.Core;

namespace StremioXbox.Core
{
    /// <summary>Dynamic range of the video being played.</summary>
    public enum VideoRange
    {
        Sdr,
        Hdr10,
        Hlg,
        DolbyVision,
    }

    /// <summary>Switches the Xbox HDMI output mode to suit the video, and back.</summary>
    public sealed class DisplayModeManager
    {
        // HDMI calls cannot be cancelled once submitted. Serialize them on the view's
        // context and skip stale queued requests, including old fallback attempts.
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private int _request;
        private bool _modeChanged;
        private const string Superseded = "Display mode request superseded";

        /// <summary>Gets or sets a value indicating whether the output resolution follows the video (otherwise the highest is kept).</summary>
        public bool MatchResolution { get; set; }

        /// <summary>Gets or sets a value indicating whether the refresh rate follows the video frame rate.</summary>
        public bool MatchRefreshRate { get; set; } = true;

        /// <summary>Describes what the connected display reports, for the debug log.</summary>
        public static string DescribeDisplay()
        {
            try
            {
                return ReadDisplayInfo();
            }
            catch (Exception ex)
            {
                return "HDMI display information unavailable: " + ex.Message;
            }
        }

        private static string ReadDisplayInfo()
        {
            var hdmi = HdmiDisplayInformation.GetForCurrentView();
            if (hdmi == null)
            {
                return "No HDMI display information (not running on an Xbox?)";
            }

            var modes = hdmi.GetSupportedDisplayModes().Where(m => !m.StereoEnabled).ToList();
            var current = hdmi.GetCurrentDisplayMode();
            return string.Format(
                "Display: {0} modes, HDR10 {1}, Dolby Vision LL {2}, current {3}",
                modes.Count,
                modes.Any(m => m.IsSmpte2084Supported) ? "yes" : "no",
                modes.Any(m => m.IsDolbyVisionLowLatencySupported) ? "yes" : "no",
                current == null ? "unknown" : Describe(current));
        }

        /// <summary>Requests the best display mode for the video.</summary>
        /// <returns>A description of the outcome, for the debug log.</returns>
        public Task<string> SwitchAsync(uint width, uint height, double frameRate, VideoRange range)
        {
            return ApplyAsync(width, height, frameRate, range);
        }

        /// <summary>Returns the display to the console's default mode.</summary>
        public Task ResetAsync()
        {
            return ApplyAsync(0, 0, 0, null);
        }

        private async Task<string> ApplyAsync(uint width, uint height, double frameRate, VideoRange? range)
        {
            var request = Interlocked.Increment(ref _request);
            await _gate.WaitAsync();
            try
            {
                if (request != Volatile.Read(ref _request))
                {
                    return Superseded;
                }

                if (!range.HasValue)
                {
                    await RestoreDefaultAsync();
                    return "Display reset requested";
                }

                string failure;
                try
                {
                    var hdmi = HdmiDisplayInformation.GetForCurrentView();
                    if (hdmi == null)
                    {
                        return "No HDMI display information; mode not changed";
                    }

                    var result = await TrySwitchAsync(hdmi, request, width, height, frameRate, range.Value);
                    if (result.Applied)
                    {
                        _modeChanged = true;
                        return result.Message;
                    }

                    failure = result.Message;
                }
                catch (Exception ex)
                {
                    failure = "Display mode request failed: " + ex.Message;
                }

                // A new video may have superseded a queued reset. Don't leave the
                // old video's HDR output active when the new mode was refused.
                if (_modeChanged && request == Volatile.Read(ref _request))
                {
                    await RestoreDefaultAsync();
                }

                return failure;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<(bool Applied, string Message)> TrySwitchAsync(
            HdmiDisplayInformation hdmi, int request, uint width, uint height, double frameRate, VideoRange range)
        {
            var modes = hdmi.GetSupportedDisplayModes().Where(m => !m.StereoEnabled).ToList();
            var option = PickHdrOption(modes, range);
            var candidates = modes.Where(m => Supports(m, option)).ToList();
            if (candidates.Count == 0)
            {
                return (false, "No display mode supports " + option);
            }

            var maxHeight = candidates.Max(m => m.ResolutionHeightInRawPixels);
            var targetHeight = MatchResolution && height > 0 ? height : maxHeight;
            var atOrAbove = candidates
                .Where(m => m.ResolutionHeightInRawPixels >= targetHeight && m.ResolutionWidthInRawPixels >= width)
                .Select(m => m.ResolutionHeightInRawPixels)
                .DefaultIfEmpty(maxHeight)
                .Min();
            var currentRefresh = hdmi.GetCurrentDisplayMode()?.RefreshRate ?? 60;
            var matchRate = MatchRefreshRate && frameRate > 1;
            // A 1080p60 title should not lose half its frames merely to upscale to
            // 2160p30. Keep native detail, then prefer the highest usable mode.
            var minimumHeight = height > 0 ? Math.Min(height, atOrAbove) : atOrAbove;
            var ordered = candidates
                .Where(m => m.ResolutionHeightInRawPixels == atOrAbove ||
                    (m.ResolutionHeightInRawPixels < atOrAbove && m.ResolutionHeightInRawPixels >= minimumHeight &&
                     m.ResolutionWidthInRawPixels >= width))
                .OrderBy(m => matchRate && m.RefreshRate < frameRate * (1 - RateTolerance))
                .ThenByDescending(m => m.ResolutionHeightInRawPixels)
                .ThenBy(m => matchRate ? RefreshPenalty(m.RefreshRate, frameRate, currentRefresh) : Math.Abs(m.RefreshRate - currentRefresh));

            var refused = new List<string>();
            foreach (var mode in ordered)
            {
                if (request != Volatile.Read(ref _request))
                {
                    return (false, Superseded);
                }

                if (await hdmi.RequestSetCurrentDisplayModeAsync(mode, option))
                {
                    var rates = string.Join(", ", candidates.Where(m => m.ResolutionHeightInRawPixels == mode.ResolutionHeightInRawPixels)
                        .Select(m => m.RefreshRate.ToString("0.###")).Distinct());
                    var matched = matchRate && RefreshPenalty(mode.RefreshRate, frameRate, currentRefresh) < 100;
                    var message = string.Format("Display mode set: {0} {1} for {2:0.###} fps ({3}; {4}p offers {5} Hz{6})",
                        Describe(mode), option, frameRate, matched ? "matches the video" : "previous rate " + currentRefresh.ToString("0.###") + " Hz",
                        mode.ResolutionHeightInRawPixels, rates, refused.Count > 0 ? "; refused " + string.Join(", ", refused) : string.Empty);
                    return (true, message);
                }

                refused.Add(Describe(mode));
            }

            return (false, "Every display mode request was refused (" + option + "; " + string.Join(", ", refused) + ")");
        }

        private async Task RestoreDefaultAsync()
        {
            try
            {
                var hdmi = HdmiDisplayInformation.GetForCurrentView();
                if (hdmi != null)
                {
                    await hdmi.SetDefaultDisplayModeAsync();
                    _modeChanged = false;
                }
            }
            catch (Exception ex)
            {
                FileLog.Write("warn", "Display reset failed: " + ex.Message);
            }
        }

        // From Jellyfin's GetHdmiDisplayHdrOption: use the richest mode the display supports.
        // Note from Jellyfin's code: "Xbox only supports DOVI profile 5". They send profile 8
        // (DV with HDR10 base layer) as HDR10. Here the caller decides via VideoRange.
        private static HdmiDisplayHdrOption PickHdrOption(IList<HdmiDisplayMode> modes, VideoRange range)
        {
            var supportsDolbyVision = modes.Any(m => m.IsDolbyVisionLowLatencySupported);
            var supportsHdr = modes.Any(m => m.IsSmpte2084Supported);
            var hdrOrSdr = supportsHdr ? HdmiDisplayHdrOption.Eotf2084 : HdmiDisplayHdrOption.None;

            switch (range)
            {
                case VideoRange.DolbyVision:
                    return supportsDolbyVision ? HdmiDisplayHdrOption.DolbyVisionLowLatency : hdrOrSdr;
                case VideoRange.Hdr10:
                case VideoRange.Hlg:
                    return hdrOrSdr;
                default:
                    return HdmiDisplayHdrOption.None;
            }
        }

        private static bool Supports(HdmiDisplayMode mode, HdmiDisplayHdrOption option)
        {
            switch (option)
            {
                case HdmiDisplayHdrOption.DolbyVisionLowLatency:
                    return mode.IsDolbyVisionLowLatencySupported;
                case HdmiDisplayHdrOption.Eotf2084:
                    return mode.IsSmpte2084Supported;
                default:
                    return true;
            }
        }

        // A refresh rate that is a whole multiple of the frame rate shows every frame for the same time.
        // NTSC rates are 1000/1001 of the round ones (59.94 vs 60 Hz, 0.1 %), so they count as a multiple
        // too, ranked after an exact one: 30 fps gets 30 or 60 Hz first, then 29.97 or 59.94 Hz.
        // 0.2.3 and earlier allowed only 0.05 Hz, so on a TV offering 23.976/59.94 Hz a 30 fps file matched
        // nothing and fell back to the rate nearest 30, 23.976 Hz, which drops every fifth frame (skipping).
        // If no multiple exists, stay near the current rate unless it would drop frames.
        private const double RateTolerance = 0.0015;

        private static double RefreshPenalty(double refreshRate, double frameRate, double currentRefresh)
        {
            for (var multiple = 1; multiple <= 5; multiple++)
            {
                var target = frameRate * multiple;
                var difference = Math.Abs(refreshRate - target);
                if (difference <= target * RateTolerance)
                {
                    return (difference * 100) + ((multiple - 1) * 0.5);
                }
            }

            return refreshRate < frameRate
                ? 1000 + (frameRate - refreshRate)
                : 100 + Math.Abs(refreshRate - currentRefresh);
        }

        private static string Describe(HdmiDisplayMode mode)
        {
            return string.Format("{0}x{1}@{2:0.###}", mode.ResolutionWidthInRawPixels, mode.ResolutionHeightInRawPixels, mode.RefreshRate);
        }
    }
}
