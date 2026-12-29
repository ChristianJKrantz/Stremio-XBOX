using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using StremioXbox.Core;
using Windows.Graphics.Display.Core;

// Simulate the asynchronous HDMI calls without changing the test PC's display.
namespace Windows.Graphics.Display.Core
{
    public enum HdmiDisplayHdrOption { None, Eotf2084, DolbyVisionLowLatency }

    public class HdmiDisplayMode
    {
        public bool StereoEnabled { get; set; }
        public bool IsSmpte2084Supported { get; set; } = true;
        public bool IsDolbyVisionLowLatencySupported { get; set; }
        public uint ResolutionWidthInRawPixels => ResolutionHeightInRawPixels == 2160 ? 3840u : 1920u;
        public uint ResolutionHeightInRawPixels { get; set; } = 2160;
        public double RefreshRate { get; set; }
    }

    public class HdmiDisplayInformation
    {
        private static readonly HdmiDisplayInformation Display = new HdmiDisplayInformation();
        public static HdmiDisplayInformation GetForCurrentView() => Display;
        public readonly List<HdmiDisplayMode> Modes = new List<HdmiDisplayMode>();
        public IEnumerable<HdmiDisplayMode> GetSupportedDisplayModes() => Modes;
        public HdmiDisplayMode GetCurrentDisplayMode() => Modes[0];
        public Func<Task<bool>> Respond = () => Task.FromResult(true);
        public double Rate;
        public uint Height;
        public HdmiDisplayHdrOption Hdr;
        public int Resets;

        public async Task<bool> RequestSetCurrentDisplayModeAsync(HdmiDisplayMode mode, HdmiDisplayHdrOption option)
        {
            if (!await Respond()) return false;
            Height = mode.ResolutionHeightInRawPixels;
            Rate = mode.RefreshRate;
            Hdr = option;
            return true;
        }

        public Task SetDefaultDisplayModeAsync()
        {
            Resets++;
            Rate = Modes[0].RefreshRate;
            Hdr = HdmiDisplayHdrOption.None;
            return Task.CompletedTask;
        }
    }
}

namespace StremioXbox.Core
{
    internal static class FileLog
    {
        public static void Write(string level, string text) => Console.WriteLine(text);
    }
}

internal static class Program
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    private static async Task Main(string[] args)
    {
        var header = new byte[]
        {
            0x1A, 0x45, 0xDF, 0xA3, 0x80, 0x18, 0x53, 0x80, 0x67, 0xFF,
            0x16, 0x54, 0xAE, 0x6B, 0x92,
            0xAE, 0x83, 0x83, 0x81, 2,
            0xAE, 0x8B, 0x83, 0x81, 1, 0x23, 0xE3, 0x83, 0x84, 0x02, 0x7C, 0x6B, 0x2D
        };
        Check(Math.Abs(MatroskaTiming.Resolve(11.988, header, header.Length) - 23.976) < 0.001, "HEVC half-rate with audio first");
        Check(MatroskaTiming.Resolve(23.976, header, header.Length) == 23.976, "Correct rate unchanged");
        Check(MatroskaTiming.Resolve(12.5, header, header.Length) == 12.5, "Unrelated low rate unchanged");
        for (int i = 0; i < header.Length; i++)
        {
            if (MatroskaTiming.Resolve(11.988, header, i) != 11.988) throw new Exception("Truncated header " + i);
        }

        header[21] = 0xFF;
        Check(MatroskaTiming.Resolve(11.988, header, header.Length) == 11.988, "Invalid track size ignored");
        if (args.Length == 1)
        {
            using (var file = System.IO.File.OpenRead(args[0]))
            using (var reader = new System.IO.BinaryReader(file))
            {
                var prefix = reader.ReadBytes(65536);
                var rate = MatroskaTiming.Resolve(11.988, prefix, prefix.Length);
                Check(Math.Abs(rate - 23.976) < 0.001, "23.976 fps MKV fixture");
            }
        }

        var display = HdmiDisplayInformation.GetForCurrentView();
        foreach (var rate in new[] { 59.94, 23.976, 50 })
        {
            display.Modes.Add(new HdmiDisplayMode { RefreshRate = rate });
        }

        var manager = new DisplayModeManager();
        await manager.SwitchAsync(1920, 1080, 30, VideoRange.Sdr);
        Check(display.Rate == 59.94, "30 fps avoids a 24 Hz output");
        await manager.SwitchAsync(3840, 2160, 24, VideoRange.DolbyVision);
        Check(display.Rate == 23.976 && display.Hdr == HdmiDisplayHdrOption.Eotf2084, "HDR fallback");

        var pending = new TaskCompletionSource<bool>();
        display.Respond = () => pending.Task;
        var start = manager.SwitchAsync(1920, 1080, 25, VideoRange.Hdr10);
        var stop = manager.ResetAsync();
        Check(!stop.IsCompleted, "stop waits for the HDMI request");
        pending.SetResult(true);
        await Task.WhenAll(start, stop);
        Check(display.Resets == 1 && display.Hdr == HdmiDisplayHdrOption.None, "stop restores SDR");

        pending = new TaskCompletionSource<bool>();
        start = manager.SwitchAsync(3840, 2160, 24, VideoRange.Hdr10);
        stop = manager.ResetAsync();
        var next = manager.SwitchAsync(1920, 1080, 25, VideoRange.Sdr);
        pending.SetResult(true);
        await Task.WhenAll(start, stop, next);
        Check(display.Resets == 1 && display.Rate == 50, "latest video supersedes queued reset");
        display.Respond = () => throw new InvalidOperationException("HDMI unavailable");
        await manager.SwitchAsync(1920, 1080, 24, VideoRange.Hdr10);
        Check(display.Resets == 2, "failed switch restores default");
        display.Respond = () => Task.FromResult(true);
        await manager.SwitchAsync(1920, 1080, 24, VideoRange.Sdr);
        Check(display.Rate == 23.976, "later requests recover");

        display.Modes.Clear();
        display.Modes.Add(new HdmiDisplayMode { RefreshRate = 30 });
        display.Modes.Add(new HdmiDisplayMode { RefreshRate = 59.94, ResolutionHeightInRawPixels = 1080 });
        await manager.SwitchAsync(1920, 1080, 60, VideoRange.Sdr);
        Check(display.Height == 1080 && display.Rate == 59.94, "Full HD 60 fps avoids 4K at 30 Hz");
        await manager.SwitchAsync(3840, 1080, 60, VideoRange.Sdr);
        Check(display.Height == 2160, "Wide video preserves horizontal detail");
        await manager.SwitchAsync(3840, 2160, 30, VideoRange.Sdr);
        Check(display.Height == 2160 && display.Rate == 30, "4K source keeps native resolution");
        display.Modes.Add(new HdmiDisplayMode { RefreshRate = 59.94 });
        await manager.SwitchAsync(1920, 1080, 60, VideoRange.Hdr10);
        Check(display.Height == 2160 && display.Rate == 59.94, "Prefer 4K when refresh is sufficient");
        var attempts = 0;
        display.Respond = () => Task.FromResult(++attempts > 1);
        await manager.SwitchAsync(1920, 1080, 60, VideoRange.Hdr10);
        Check(attempts == 2 && display.Height == 1080 && display.Rate == 59.94 &&
            display.Hdr == HdmiDisplayHdrOption.Eotf2084, "Refused 4K60 falls back to full-rate HDR");
        display.Respond = () => Task.FromResult(true);
        manager.MatchResolution = true;
        await manager.SwitchAsync(1920, 1080, 60, VideoRange.Sdr);
        Check(display.Height == 1080, "Match resolution preference respected");
        manager.MatchResolution = false;
        manager.MatchRefreshRate = false;
        await manager.SwitchAsync(1920, 1080, 60, VideoRange.Sdr);
        Check(display.Height == 2160 && display.Rate == 30, "Refresh matching can be disabled");
    }
}
