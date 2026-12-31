// Seek benchmark for HttpChunkCache (runs on a Windows PC, no Xbox needed) against a local server that
// behaves like a debrid CDN: range requests, MBPS MB/s per connection (default 25), and a slow first byte
// (COLD_MS, default 1500 ms) when a request starts far from anything served recently, 150 ms otherwise.
// Every byte read is checked. Example: set MBPS=5 and COLD_MS=3000, then dotnet run -c Release
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using StremioXbox.Core;
using Windows.Media.Playback;

internal static class Program
{
    private static long FileSize = 2L * 1024 * 1024 * 1024; // 2 GB, generated on the fly.
    private static readonly int BytesPerSecond = int.Parse(Environment.GetEnvironmentVariable("MBPS") ?? "25") * 1024 * 1024;
    private static readonly int ColdMs = int.Parse(Environment.GetEnvironmentVariable("COLD_MS") ?? "1500");
    private static readonly List<long> Served = new List<long>();
    private static readonly int Limit = int.Parse(Environment.GetEnvironmentVariable("LIMIT") ?? "0"); // Connections the server allows (0 = any).
    private static int _requests;
    private static int _active;
    private static long _busyTicks;
    private static int _refused;

    // Mix high offset bits too. The same byte within two different GiB ranges must not
    // produce identical test blocks if a reader accidentally truncates a 64-bit offset.
    private static byte At(long p) => (byte)((p * 31) ^ (p >> 8) ^ (p >> 16) ^ (p >> 24) ^ (p >> 32) ^ (p >> 40));

    private static int _faults;
    private static readonly long[] PauseStarts = { -1, -1, -1, -1, -1 };
    private static int _earlyRetries;
    private static int _wave;
    private static long _resumeAt;
    private static int _partialStarts;
    private static readonly Stopwatch TraceClock = Stopwatch.StartNew();
    private static readonly bool TraceRanges = Environment.GetEnvironmentVariable("TRACE_RANGES") == "1";
    private static readonly TaskCompletionSource<bool>[] HeaderGates = new TaskCompletionSource<bool>[StressRounds];
    private const int StressRounds = 1000;
    private static readonly int[] Stalled = new int[StressRounds + 1], Closed = new int[StressRounds + 1];

    private static async Task Main(string[] args)
    {
        if (Array.IndexOf(args, "--timeline") >= 0)
        {
            TimeSpan At(double seconds) => TimeSpan.FromSeconds(seconds);
            if (PlaybackTimeline.Position(At(316), At(300)) != At(300) ||
                PlaybackTimeline.Position(At(-1), At(300)) != At(0) ||
                PlaybackTimeline.Position(At(316), At(0)) != At(316) ||
                PlaybackTimeline.Seek(At(316), At(300), -10) != At(290) ||
                PlaybackTimeline.Seek(At(299), At(300), 10) != At(299) ||
                PlaybackTimeline.Seek(At(3), At(300), -30) != At(0) ||
                PlaybackTimeline.Seek(At(0), At(0.5), 10) != At(0) ||
                PlaybackTimeline.Seek(At(30), At(0), 10) != At(40))
                throw new Exception("Unexpected position or seek target");
            foreach (var paused in new[] { true, false })
            {
                if (PlaybackTimeline.IsPaused(MediaPlaybackState.Buffering, paused) != paused ||
                    PlaybackTimeline.IsPaused(MediaPlaybackState.Playing, paused) ||
                    !PlaybackTimeline.IsPaused(MediaPlaybackState.Paused, paused))
                    throw new Exception("Playback intent lost during buffering");
            }
            var wait = new DecoderWait();
            if (wait.Update(At(3), 0) || wait.Update(At(3), 1999) || !wait.Update(At(3), 2000) ||
                wait.Update(At(4), 3000) || wait.Update(At(0), 6000))
                throw new Exception("Unexpected buffering indicator during playback");
            wait.Reset();
            if (wait.Update(At(0), int.MaxValue) || !wait.Update(At(0), int.MinValue + 1999))
                throw new Exception("Incorrect wait after reset or timer wrap");
            Console.WriteLine("PASS decoder wait, recovery, reset and timer wrap");
            Console.WriteLine("PASS paused and playing seeks through buffering");
            Console.WriteLine("PASS clock overrun, rewind, short clips and unknown duration");
            return;
        }
        var large = Array.IndexOf(args, "--large") >= 0;
        if (large) FileSize = (128L << 30) + 731;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(() => Serve(listener));
        var url = "http://127.0.0.1:" + port + "/file.mkv";
        if (Array.IndexOf(args, "--complete") >= 0)
        {
            FileSize = (5L << 20) + 731;
            using (var clip = new HttpChunkCache(url, new Uri(url), FileSize, 2, 16L << 20, (level, message) => { }))
            {
                await ReadRange(clip, 0, (int)FileSize, "short clip");
                for (var i = 0; !clip.FullyCached && i < 100; i++) await Task.Delay(10);
                if (!clip.FullyCached) throw new Exception("Final partial chunk not counted");
            }
            Console.WriteLine("PASS full clip with short final chunk");
            return;
        }
        if (Array.IndexOf(args, "--reserve") >= 0)
        {
            const long mib = 1L << 20;
            long Reserve(double target = 250, double from = 40, double speed = 12000000,
                uint age = 0, long tail = 650000000) =>
                new SeekBudget(300, from, target, speed, age).Reserve(tail);
            if (Reserve() != 40 * mib || Reserve(280, tail: 260000000) != 20000000 || Reserve(295) != 0 || Reserve(310) != 0 ||
                Reserve(180) != 0 || Reserve(from: 200) != 0 || Reserve(from: 270) != 0 ||
                Reserve(speed: 13000000) != 0 || Reserve(speed: 0) != 0 || Reserve(speed: -1) != 0 || Reserve(age: 30001) != 0 ||
                Reserve(speed: 1000000, tail: 150000000) != 0 || Reserve(tail: 580000000) != 0 ||
                Reserve(tail: 660000000) != 40 * mib || default(SeekBudget).Reserve(660000000) != 0)
                throw new Exception("Unexpected seek reserve");
            int CheckRate(long bytes, long waits, int ms = 1000)
            {
                const int start = int.MaxValue - 400;
                var check = new SeekRateCheck(13000000, 256, start);
                if (check.Finish(0, 0, 0, start, out _) ||
                    check.Finish(257, 100, 100, start + 100, out _) ||
                    check.Finish(259, 200, 120, unchecked(start + 1099), out _) ||
                    !check.Finish(270, 100 + bytes, 100 + waits, unchecked(start + 100 + ms), out var left))
                    throw new Exception("Unexpected seek sample interval");
                return left;
            }
            if (CheckRate(12000000, 100) != 2300 || CheckRate(13000000, 100) != 0 ||
                CheckRate(12000000, 5) != 0 || CheckRate(12000000, 100, 2500) != 0)
                throw new Exception("Unexpected response to a change of speed");
            using (var reserveCache = new HttpChunkCache(url, new Uri(url), FileSize, 4, 16 * mib, (level, message) => { }))
            {
                await ReadRange(reserveCache, 0, 4096, "open");
                reserveCache.SeekStarted(true, new SeekBudget(300, 40, 250, (FileSize - 260 * mib) / 50.0, 0));
                var cold = await ReadRange(reserveCache, 256 * mib, 4096, "cold seek");
                var buffered = reserveCache.BufferedAheadBytes;
                if (ColdMs <= 200 && buffered < 4 * mib) throw new Exception("Seek reserve missing");
                reserveCache.SeekStarted(true, new SeekBudget(300, 40, 250, (FileSize - 260 * mib) / 50.0, 0));
                var warm = await ReadRange(reserveCache, 256 * mib, 4096, "warm seek");
                if (warm > 100) throw new Exception("Cached seek held");
                using (var cancel = new CancellationTokenSource())
                {
                    reserveCache.SeekStarted(true, new SeekBudget(300, 40, 250, 12000000, 0));
                    var pending = reserveCache.ReadAsync(640 * mib, new Windows.Storage.Streams.Buffer(64), 0, 64, cancel.Token);
                    if (!reserveCache.WaitingForData) throw new Exception("Invisible reserve wait");
                    cancel.Cancel();
                    await AssertCancelled(pending);
                    if (reserveCache.WaitingForData) throw new Exception("Stale reserve wait");
                }
                reserveCache.SeekStarted(true);
                await ReadRange(reserveCache, 1024 * mib, 4096, "after cancellation");
                Console.WriteLine($"PASS cold {cold} ms, {buffered >> 20} MiB ahead, warm {warm} ms, cancelled reserve");
            }
            return;
        }
        if (Array.IndexOf(args, "--handoff") >= 0)
        {
            await VerifySeekHandoff(url);
            return;
        }
        if (Array.IndexOf(args, "--throttle") >= 0)
        {
            foreach (var workers in new[] { 4, 3, 2, 1 })
            using (var limited = new HttpChunkCache(url, new Uri(url + "?throttle=" + workers), FileSize, workers, 32L << 20, (level, text) => { }))
            {
                var read = ReadRange(limited, 0, 16 << 20, "after 429");
                if (await Task.WhenAny(read, Task.Delay(15000)) != read) throw new Exception("Reader stalled after backoff");
                await read;
                var expected = workers >= 3 ? 2 : 1;
                if (PauseStarts[workers] < 0 || _earlyRetries != 0 || limited.Connections != expected || limited.AddConnections(3) != 0)
                    throw new Exception("Retry-After or the reduced connection ceiling was ignored");
                limited.SetMemoryPressure(true);
                limited.SeekStarted(true);
                await ReadRange(limited, 600L << 20, 4 << 20, "seek after 429");
                await WaitForBuffer(limited, limited.AheadBytes);
                if (limited.ChunksInMemory > 32) throw new Exception("Idle refill exceeded the pressure budget");
                Console.WriteLine("PASS shared backoff, {0} to {1} read-ahead workers and seek after throttling", workers, expected);
            }
            return;
        }
        if (Array.IndexOf(args, "--cancel-headers") >= 0)
        {
            await VerifyShutdown(url, 300, true);
            return;
        }
        var stressShutdown = Array.IndexOf(args, "--cancel-stress") >= 0;
        if (stressShutdown || Array.IndexOf(args, "--cancel") >= 0)
        {
            await VerifyShutdown(url, stressShutdown ? StressRounds : 16);
            return;
        }
        if (Array.IndexOf(args, "--small-reads") >= 0)
        {
            await VerifySmallReads(url);
            return;
        }

        if (Array.IndexOf(args, "--edges") >= 0)
        {
            await VerifyEdges(url);
            return;
        }

        if (large)
        {
            await VerifyLargeFile(url, Array.IndexOf(args, "--pressure") >= 0, Array.IndexOf(args, "--dual") >= 0,
                Array.IndexOf(args, "--reverse") >= 0, Array.IndexOf(args, "--parallel") >= 0);
            return;
        }

        if (Array.IndexOf(args, "--subtitles") >= 0)
        {
            await VerifySubtitles(new Uri(url));
            return;
        }

        if (Array.IndexOf(args, "--views") >= 0)
        {
            using (var source = new HttpChunkCache(url, new Uri(url), FileSize, 2, 32L << 20, (level, text) => { }))
            using (var stream = new BufferedHttpStream(source, 4096))
            {
                var samples = (System.Collections.IDictionary)typeof(HttpChunkCache)
                    .GetField("_views", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .GetValue(source);
                for (var i = 0; i < 10000; i++)
                {
                    using (var clone = stream.CloneStream())
                    {
                        if (clone.Position != 0) throw new Exception("Unexpected clone position");
                        clone.Seek(512);
                    }
                }
                if (stream.Position != 4096 || samples.Count != 0) throw new Exception("Unused views retained");
                var id = source.RegisterView("sample", 0, 0);
                var seq = source.ReadStarted(id, 0);
                source.TakeViewSummary();
                source.ReadFinished(seq, id, 0, 4096, 35);
                var summary = source.TakeViewSummary();
                if (!summary.Contains("v" + id + " 1 reads") || !summary.Contains("waits 1") ||
                    samples.Count != 0 || source.TakeViewSummary().Contains(" reads"))
                    throw new Exception("Read spanning samples lost or counted twice");
                Console.WriteLine("PASS 10000 independent clones, no retained samples, late read counted once");
            }
            return;
        }
        if (Array.IndexOf(args, "--allocations") >= 0)
        {
            using (var growing = new HttpChunkCache(url, new Uri(url), FileSize, 6, 256L << 20, (level, text) => { }))
            {
                var peak = 0;
                var timer = Stopwatch.StartNew();
                while (growing.BufferedAheadBytes < (160L << 20))
                {
                    peak = Math.Max(peak, growing.PartialChunks);
                    if (timer.Elapsed.TotalSeconds > 60) throw new TimeoutException("Read-ahead did not reach 160 MiB");
                    await Task.Delay(10);
                }
                Console.WriteLine("Peak in-flight MiB {0}, elapsed {1} ms", peak, timer.ElapsedMilliseconds);
                if (peak > 7) throw new Exception("More partial buffers than active workers");
            }
            return;
        }
        if (Array.IndexOf(args, "--memory") >= 0)
        {
            await VerifyMemoryPressure(url);
            return;
        }

        if (Array.IndexOf(args, "--recovery") >= 0)
        {
            await VerifyRecovery(url);
            return;
        }

        var log = new List<string>();
        var cache = new HttpChunkCache(url, new Uri(url), FileSize, 6, 256L << 20, (level, text) => { lock (log) { log.Add(level + " " + text); } });

        // Play from the start for a while so all connections are busy with read-ahead.
        await ReadRange(cache, 0, 24 << 20, "start");
        await Task.Delay(1500);

        // Far seek, like +20 min in a remux.
        var results = new List<string>();
        foreach (var target in new[] { 1200L << 20, 1700L << 20 })
        {
            cache.SeekStarted();
            if (TraceRanges) Console.WriteLine("{0} ms seek {1} MiB", TraceClock.ElapsedMilliseconds, target >> 20);
            var first = Stopwatch.StartNew();
            var buffer = new Windows.Storage.Streams.Buffer(65536);
            var got = await cache.ReadAsync(target, buffer, 0, 65536, CancellationToken.None, 1);
            var firstMs = first.ElapsedMilliseconds;
            Verify(buffer, target, got);
            var eight = await ReadRange(cache, target + got, (32 << 20) - got, "after seek");
            results.Add(string.Format("seek to {0} MB: first 64 KB after {1} ms, first 32 MB after {2} ms", target >> 20, firstMs, firstMs + eight));
            await Task.Delay(1000);
        }

        // Playing on: read at a video's pace while read-ahead fills the window, as during a film. Debrid CDNs
        // block an address that sends too many requests, so the requests per MB matter.
        var before = _requests;
        var downloaded = cache.DownloadedBytes;
        var playhead = (1700L << 20) + (32 << 20);
        var play = Stopwatch.StartNew();
        while (play.Elapsed < TimeSpan.FromSeconds(20))
        {
            await ReadRange(cache, playhead, 1 << 20, "playing");
            playhead += 1 << 20;
            await Task.Delay(250); // 4 MB/s, a 32 Mbps film.
        }

        var playedMb = (cache.DownloadedBytes - downloaded) / 1048576.0;
        results.Add(string.Format("playing 20 s: {0:0} MB downloaded with {1} requests ({2:0.0} MB per request)",
            playedMb, _requests - before, playedMb / Math.Max(1, _requests - before)));

        // Two cursors, as the Xbox player reads some remuxes: a slow one and the video 150 MB ahead of it.
        cache.SeekStarted(true);
        var slowAt = 600L << 20;
        var fastAt = slowAt + (150L << 20);
        var fastWaits = 0L;
        var fastStalls = 0;
        var two = Stopwatch.StartNew();
        var slowTask = Task.Run(async () =>
        {
            while (two.Elapsed < TimeSpan.FromSeconds(20))
            {
                await ReadRange(cache, slowAt, 64 * 1024, "slow cursor");
                slowAt += 64 * 1024;
                await Task.Delay(500);
            }
        });
        while (two.Elapsed < TimeSpan.FromSeconds(20))
        {
            var took = await ReadRange(cache, fastAt, 1 << 20, "fast cursor");
            if (took > 50)
            {
                fastWaits += took;
                fastStalls++;
            }

            fastAt += 1 << 20;
            await Task.Delay(Math.Max(0, 250 - (int)took)); // 4 MB/s, a 32 Mbps film.
        }

        await slowTask;
        results.Add(string.Format("two cursors 20 s: fast cursor waited {0} times, {1} ms in all, reached {2} MB",
            fastStalls, fastWaits, (fastAt - (750L << 20)) >> 20));

        foreach (var line in results)
        {
            Console.WriteLine(line);
        }

        Console.WriteLine("requests: " + _requests + (Limit > 0 ? ", refused with 429: " + _refused : string.Empty) + ", data verified OK");
        lock (log)
        {
            foreach (var line in log)
            {
                if (line.Contains("Seek:") || line.Contains("failed") || line.StartsWith("error") || line.Contains("too many"))
                {
                    Console.WriteLine("  log: " + line);
                }
            }
        }

        cache.Dispose();
    }

    private static async Task VerifySmallReads(string url)
    {
        const int count = 8192;
        const int block = 4096;
        const long start = 64L << 20;
        using (var cache = new HttpChunkCache(url, new Uri(url), FileSize, 4, 64L << 20, (level, text) => { }))
        {
            await ReadRange(cache, start, block * count, "warmup");
            var buffer = new Windows.Storage.Streams.Buffer(block);
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < count; i++)
            {
                var at = start + i * block;
                var got = await cache.ReadAsync(at, buffer, 0, block, CancellationToken.None, 1);
                if (got != block) throw new Exception("Incomplete cached read");
                Verify(buffer, at, got);
            }

            Console.WriteLine("{0} cached 4 KiB reads verified in {1} ms", count, watch.ElapsedMilliseconds);
        }
    }

    private static async Task VerifyLargeFile(string url, bool pressure, bool dual, bool reverse, bool parallel)
    {
        const int mib = 1 << 20;
        var seconds = int.Parse(Environment.GetEnvironmentVariable("PLAY_SECONDS") ?? "60");
        if (seconds < 1 || seconds > 3600) throw new ArgumentOutOfRangeException("PLAY_SECONDS");
        using (var cache = new HttpChunkCache(url, new Uri(url), FileSize, 6, 128L << 20, (level, text) =>
        {
            if (TraceRanges && text.Contains("too many connections"))
                Console.WriteLine("{0} ms {1}", TraceClock.ElapsedMilliseconds, text);
        }))
        {
            foreach (var boundary in new[] { 2L << 30, 4L << 30, 100L << 30, 128L << 30, 32L << 30 })
            {
                cache.SeekStarted(true);
                var ms = await ReadRange(cache, boundary - 173, Math.Min(4 * mib, FileSize - boundary + 173), "boundary");
                Console.WriteLine("Verified {0} GiB crossing in {1} ms", boundary >> 30, ms);
                if (boundary == 128L << 30)
                {
                    var end = new Windows.Storage.Streams.Buffer(1);
                    if (await cache.ReadAsync(FileSize, end, 0, 1, CancellationToken.None) != 0)
                        throw new Exception("Expected EOF");
                }
            }

            if (pressure) cache.SetMemoryPressure(true);
            var position = (32L << 30) + 4 * mib - 173;
            var secondary = (32L << 30) + (reverse ? 150 : -150) * mib;
            var peak = 0;
            var slow = 0;
            long worst = 0;
            long secondaryTime = 0, secondaryWorst = 0, maxLag = 0, primaryTime = 0;
            long firstRead = 0;
            int late = 0;
            var busyStart = Interlocked.Read(ref _busyTicks);
            var clock = Stopwatch.StartNew();
            async Task ReadSecondaryAsync()
            {
                for (int i = 0; i < seconds * 2; i++)
                {
                    var wait = i * 500L - clock.ElapsedMilliseconds;
                    if (wait > 0) await Task.Delay((int)wait);
                    var elapsed = await ReadRange(cache, secondary + (long)i * 65536, 65536, "independent cursor");
                    secondaryTime += elapsed;
                    secondaryWorst = Math.Max(secondaryWorst, elapsed);
                    if (pressure && cache.ChunksInMemory > 32) throw new Exception("Secondary reader exceeded cache budget");
                }
            }

            var background = parallel ? ReadSecondaryAsync() : Task.CompletedTask;
            for (int i = 0; i < seconds * 16; i++)
            {
                if (dual && !parallel && i % 8 == 0)
                {
                    var other = await ReadRange(cache, secondary + (long)i / 8 * 65536, 65536, "secondary cursor");
                    secondaryTime += other;
                    secondaryWorst = Math.Max(secondaryWorst, other);
                }

                var ms = await ReadRange(cache, position, mib, "high bitrate");
                primaryTime += ms;
                if (i == 0) firstRead = clock.ElapsedMilliseconds;
                position += mib;
                peak = Math.Max(peak, cache.ChunksInMemory);
                if (pressure && peak > 32) throw new Exception("Pressure cache exceeded 32 MiB");
                if (pressure && i >= 8 && (cache.PlayheadChunk + 28 <= (position - 1) / mib || cache.PlayheadChunk > (position - 1) / mib))
                    throw new Exception("Read-ahead window missed the decoder");
                worst = Math.Max(worst, ms);
                if (ms > 125) slow++;
                var delay = (i + 1) * 1000L / 16 - clock.ElapsedMilliseconds;
                maxLag = Math.Max(maxLag, -delay);
                if (delay < 0) late++;
                if (delay > 0) await Task.Delay((int)delay);
                if ((i + 1) % 480 == 0)
                    Console.WriteLine("{0} MiB verified, cached {1} MiB, slow reads {2}", i + 1, cache.ChunksInMemory, slow);
            }

            var videoTime = clock.ElapsedMilliseconds;
            var busy = Interlocked.Read(ref _busyTicks) - busyStart;
            Console.WriteLine("Approximate mean concurrent requests {0:F2} (finished transfers during paced reads)",
                busy * 1000.0 / Stopwatch.Frequency / Math.Max(1, videoTime));
            await background;
            if (parallel) Console.WriteLine("Independent reader completed {0} blocks, both finished at {1} ms", seconds * 2, clock.ElapsedMilliseconds);
            Console.WriteLine("First MiB {0} ms, primary reads {1} ms, secondary reads {2} ms (worst {3} ms), late blocks {4}, max lag {5} ms",
                firstRead, primaryTime, secondaryTime, secondaryWorst, late, maxLag);
            Console.WriteLine("{0} MiB in {1} ms, peak cached {2} MiB, slow reads (>125 ms) {3}, worst {4} ms, requests {5}, refused {6}, read-ahead workers {7}",
                seconds * 16, videoTime, peak, slow, worst, _requests, _refused, cache.Connections);
        }
    }

    private static async Task VerifySeekHandoff(string url)
    {
        // Only the regular worker can start the next speculative range. A successful
        // urgent read alone cannot show whether that worker survived a cancelled read.
        const int mib = 1 << 20;
        using (var cache = new HttpChunkCache(url, new Uri(url + "?handoff"), FileSize, 1, 4L * mib, (level, text) => { }))
        {
            for (int i = 0; i < 16; i++)
            {
                var position = (long)i * 64 * mib;
                if (i > 0) cache.SeekStarted(true);
                await ReadRange(cache, position, 65536, "handoff target");
                var watch = Stopwatch.StartNew();
                while (Volatile.Read(ref _partialStarts) <= i && watch.ElapsedMilliseconds < 5000)
                    await Task.Delay(10);
                if (_partialStarts <= i) throw new Exception("Read-ahead stopped after seek " + i);
                await Task.Delay(20);
            }
            cache.SeekStarted(true);
            await ReadRange(cache, 1024L * mib, 65536, "after handoffs");
            await WaitForBuffer(cache, 3L * mib);
            await ReadRange(cache, 1025L * mib, mib, "after handoff prefetch");
            Console.WriteLine("PASS read-ahead after 16 seeks during partial transfers");
        }
    }

    private static async Task VerifyShutdown(string url, int rounds, bool raceHeaders = false)
    {
        var worst = 0L;
        for (var round = 0; round < rounds; round++)
        {
            var gate = raceHeaders ? new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously) : null;
            HeaderGates[round] = gate;
            using (var cache = new HttpChunkCache(url, new Uri(url + "?stall=" + round), FileSize, 1, 2L << 20, (level, text) => { }))
            using (var cancel = new CancellationTokenSource())
            {
                var reads = new Task<int>[24];
                for (int i = 0; i < reads.Length; i++)
                    reads[i] = cache.ReadAsync(4096 + i * 65536, new Windows.Storage.Streams.Buffer(64), 0, 64,
                        i % 2 == 0 ? cancel.Token : CancellationToken.None);
                var watch = Stopwatch.StartNew();
                while (Volatile.Read(ref Stalled[round]) == 0 && watch.ElapsedMilliseconds < 3000) await Task.Delay(10);
                if (Stalled[round] == 0)
                    throw new Exception($"Round {round} never reached server stall after {watch.ElapsedMilliseconds} ms, " +
                        $"waiting {cache.WaitingForData}, received {cache.DownloadedBytes} bytes, first read {reads[0].Status}");
                watch.Restart();
                cancel.Cancel();
                for (int i = 0; i < reads.Length; i += 2) await AssertCancelled(reads[i]);
                if (!cache.WaitingForData) throw new Exception("Missing stalled reader");
                if (reads[1].IsCompleted) throw new Exception("Independent read was interrupted");
                if (gate != null)
                {
                    // Sweep both sides of the race between cancellation and receiving headers.
                    gate.SetResult(true);
                    Thread.SpinWait(100 * (round % 120));
                }
                cache.Dispose();
                for (int i = 1; i < reads.Length; i += 2) await AssertCancelled(reads[i]);
                if (cache.WaitingForData) throw new Exception("Reader still waiting after cancellation");
                while (Volatile.Read(ref Closed[round]) != Volatile.Read(ref Stalled[round]) && watch.ElapsedMilliseconds < 3000) await Task.Delay(10);
                if (Closed[round] != Stalled[round]) throw new Exception($"Round {round} closed {Closed[round]}/{Stalled[round]} stalled connections after {watch.ElapsedMilliseconds} ms");
                worst = Math.Max(worst, watch.ElapsedMilliseconds);
            }
        }
        Console.WriteLine($"{24 * rounds} cancelled reads across {rounds} sessions, worst shutdown {worst} ms");
        using (var cancel = new CancellationTokenSource())
        {
            var probe = HttpChunkCache.ResolveAsync(url + "?stall=" + rounds, (level, text) => { }, cancel.Token);
            var watch = Stopwatch.StartNew();
            while (Volatile.Read(ref Stalled[rounds]) == 0 && watch.ElapsedMilliseconds < 3000) await Task.Delay(10);
            if (Stalled[rounds] == 0) throw new Exception("Probe did not reach server");
            watch.Restart();
            cancel.Cancel();
            if (await Task.WhenAny(probe, Task.Delay(2000)) != probe || await probe != null)
                throw new Exception("Probe survived cancellation");
            while (Volatile.Read(ref Closed[rounds]) != Volatile.Read(ref Stalled[rounds]) && watch.ElapsedMilliseconds < 2000) await Task.Delay(10);
            if (Closed[rounds] != Stalled[rounds]) throw new Exception("Probe connection leaked");
            Console.WriteLine("Stalled probe disconnected in {0} ms", watch.ElapsedMilliseconds);
        }
        var healthy = await HttpChunkCache.ResolveAsync(url, (level, text) => { });
        if (healthy == null || !healthy.AcceptsRanges || healthy.Size != FileSize)
            throw new Exception("Fresh probe after cancellation failed");
    }

    private static async Task AssertCancelled(Task<int> read)
    {
        if (await Task.WhenAny(read, Task.Delay(2000)) != read || !read.IsCanceled)
            throw new Exception("Read failed to cancel: " + read.Status);
    }

    private static async Task VerifyEdges(string url)
    {
        const int mib = 1 << 20;
        using (var late = new HttpChunkCache(url, new Uri(url), FileSize, 4, 96L << 20, (level, message) => { }))
        {
            await WaitForBuffer(late, 16L * mib);
            await ReadRange(late, 2L * mib, 4096, "old position");
            await ReadRange(late, 12L * mib, 4096, "decoder read-ahead");
            late.SeekStarted(true);
            await ReadRange(late, 12L * mib + 4096, 4096, "late old read");
            await ReadRange(late, 12L * mib + 8192, 4096, "late old read");
            await ReadRange(late, 600L * mib, 4096, "actual seek");
            late.RestorePausedWindow(300);
            if (late.PlayheadChunk != 600) throw new Exception("Late decoder read absorbed the seek");
            late.SeekStarted(true);
            await ReadRange(late, 1L * mib, 4096, "audio reopen header");
            late.SeekStarted(true);
            late.RestorePausedWindow(600);
            if (late.PlayheadChunk != 600) throw new Exception("Paused reopen lost the previous window");
            late.SeekStarted(true);
            await ReadRange(late, 1L * mib, 4096, "reopen header");
            late.SeekStarted(true);
            await ReadRange(late, 10L * mib, 4096, "continued header read");
            await ReadRange(late, 600L * mib, 4096, "decoder at restored position");
            late.RestorePausedWindow(580);
            if (late.PlayheadChunk != 600) throw new Exception("Stale header displaced restored playback");
            Console.WriteLine("PASS paused audio reopen and newer decoder read precedence");
            await WaitForBuffer(late, 8L * mib);
            await ReadRange(late, 600L * mib, 4096, "resume from paused window");
            late.SeekStarted(true);
            await ReadRange(late, 602L * mib, 4096, "nearby seek");
            if (late.PlayheadChunk != 600) throw new Exception("Nearby seek skipped the late-read grace period");
            await Task.Delay(1100);
            await ReadRange(late, 602L * mib + 4096, 4096, "nearby seek after grace period");
            if (late.PlayheadChunk != 602) throw new Exception("Nearby seek never advanced read-ahead");
            late.SeekStarted(false);
            await ReadRange(late, 603L * mib, 4096, "startup probe");
            if (late.PlayheadChunk != 603) throw new Exception("Startup probe used the explicit seek delay");
            Console.WriteLine("PASS repositioned after late decoder reads");
        }
        using (var cache = new HttpChunkCache(url, new Uri(url), FileSize, 4, 96L << 20, (level, message) => { }))
        {
            cache.SetMemoryPressure(true);
            cache.SeekStarted(true);
            await ReadRange(cache, 600L * mib, mib, "middle");
            cache.SeekStarted(true);
            await ReadRange(cache, FileSize - 4096, 4096, "footer probe");
            if (cache.PlayheadChunk != 600) throw new Exception("Footer displaced playback");
            var start = (FileSize / mib - 24) * mib;
            var elapsed = await ReadRange(cache, start, 24L * mib, "closing sequence");
            Console.WriteLine("24 MiB tail in {0} ms, playhead {1}, target {2}", elapsed, cache.PlayheadChunk, start / mib);
            if (cache.FullyCached) throw new Exception("Tail playback mistaken for a complete file");
            if (cache.PlayheadChunk < start / mib) throw new Exception("Read-ahead abandoned tail playback");
            cache.SeekStarted(true);
            await ReadRange(cache, 0, 3 * mib, "restart");
            if (cache.PlayheadChunk > 2) throw new Exception("Restart failed to move read-ahead");
            cache.SeekStarted(true);
            await ReadRange(cache, start - 12L * mib, 36L * mib, "continuous ending");
            if (cache.PlayheadChunk < start / mib || cache.ChunksInMemory > 32)
                throw new Exception("Pressure window lost continuous playback at the tail boundary");
        }
    }

    private static async Task VerifyMemoryPressure(string url)
    {
        const ulong unit = 1UL << 20;
        using (var large = new HttpChunkCache(url, new Uri(url), FileSize, 6, 256L << 20, (level, text) => { }))
        {
            await WaitForBuffer(large, 170L << 20);
            await ReadRange(large, 0, 4096, "video");
            await ReadRange(large, 65L << 20, 4096, "second cursor");
            large.UpdateMemoryBudget(2700 * unit, 3328 * unit, false);
            if (large.ChunksInMemory > 160 || large.BufferedAheadBytes < (100L << 20))
                throw new Exception("Early trim discarded the second cursor");
            large.UpdateMemoryBudget(2900 * unit, 3328 * unit, false);
            if (large.ChunksInMemory > 32) throw new Exception("Low headroom did not trigger tight budget");
            large.UpdateMemoryBudget(2400 * unit, 3328 * unit, false);
            if (large.AheadBytes > (32L << 20)) throw new Exception("Partial recovery grew the window");
            large.UpdateMemoryBudget(1700 * unit, 3328 * unit, false);
            if (large.AheadBytes != (256L << 20)) throw new Exception("Normal window not restored");
            Console.WriteLine("PASS two cursors 65 MiB apart, staged trim and recovery");
        }
        const long normalAhead = 96L << 20;
        using (var cache = new HttpChunkCache(url, new Uri(url), FileSize, 4, normalAhead, (level, text) => { }))
        {
            await WaitForBuffer(cache, 64L << 20);
            var before = cache.ChunksInMemory;
            await ReadRange(cache, 0, 4096, "trailing reader");
            await ReadRange(cache, 50L << 20, 4096, "leading reader");
            var reserve = cache.BufferedBytes(out var atEnd, forDisplay: true);
            if (atEnd || reserve < (14L << 20) || reserve + (50L << 20) > cache.BufferedAheadBytes)
                throw new Exception("Buffer gauge counted bytes behind the leading reader");
            cache.SeekStarted(true);
            if (cache.BufferedBytes(out _, forDisplay: true) < (64L << 20))
                throw new Exception("Seek retained the previous reader");
            // The decoder asks for the MKV index while the system cuts the memory budget.
            var tailRead = ReadRange(cache, FileSize - (2 << 20), 2 << 20, "index");
            cache.UpdateMemoryBudget(2600, 3328, false);
            if (cache.AheadBytes <= (32L << 20)) throw new Exception("Premature trim");
            cache.UpdateMemoryBudget(2781, 3328, false);
            cache.UpdateMemoryBudget(2481, 3328, false);
            if (cache.AheadBytes > (32L << 20)) throw new Exception("Premature cache expansion");
            await tailRead;
            if (cache.ChunksInMemory > 32 || cache.AheadBytes > (32L << 20))
            {
                throw new Exception("Cache did not trim under pressure.");
            }

            cache.SeekStarted(true);
            await ReadRange(cache, 600L << 20, 40 << 20, "constrained seek");
            await WaitForBuffer(cache, cache.AheadBytes);
            await Task.Delay(750);
            var trimmed = cache.ChunksInMemory;
            if (trimmed > 32 || cache.BufferedAheadBytes > (32L << 20))
            {
                throw new Exception("Speculative downloads exceeded the constrained budget.");
            }

            // A single probe must not start a second read-ahead stream.
            const long other = 800L << 20;
            var probe = ReadRange(cache, other, 64 * 1024, "isolated probe");
            // Keep the decoder moving while the remote position waits for a cold connection.
            var cursor = 640L << 20;
            var deadline = Stopwatch.StartNew();
            do
            {
                if (deadline.ElapsedMilliseconds > 15000) throw new TimeoutException("Probe stalled");
                await ReadRange(cache, cursor, 4 << 20, "primary reader");
                cursor += 4 << 20;
                await Task.WhenAny(probe, Task.Delay(500));
            } while (!probe.IsCompleted);
            await probe;
            await Task.Delay(550);
            if (cache.IsAvailable(other + (1 << 20))) throw new Exception("Probe started prefetch");
            for (var i = 1; i <= 9; i++)
                await ReadRange(cache, other + i * 65536, 65536, "secondary reader");
            var watch = Stopwatch.StartNew();
            while (!cache.IsAvailable(other + (1 << 20)) && watch.ElapsedMilliseconds < 4000)
                await Task.Delay(20);
            if (!cache.IsAvailable(other + (1 << 20)) || cache.IsAvailable(other + (2 << 20)) ||
                cache.ChunksInMemory > 32 || cache.PlayheadChunk >= 800)
                throw new Exception("Expected one secondary chunk within the pressure budget");
            await ReadRange(cache, other + (1 << 20), 65536, "prefetched secondary data");

            cache.UpdateMemoryBudget(1800, 3328, false);
            if (cache.AheadBytes <= (32L << 20)) throw new Exception("Cache did not recover");
            cache.UpdateMemoryBudget(1800, 3328, true);
            if (cache.AheadBytes > (32L << 20)) throw new Exception("Forced trim ignored");
            cache.UpdateMemoryBudget(1800, 3328, false);
            await WaitForBuffer(cache, 64L << 20);
            if (cache.AheadBytes != normalAhead)
            {
                throw new Exception("Read-ahead capacity was not restored.");
            }

            await ReadRange(cache, cursor, 2 << 20, "after pressure");
            Console.WriteLine("Cached MiB before/limited/restored: {0}/{1}/{2}. All data verified.", before, trimmed, cache.ChunksInMemory);
        }
    }

    private static async Task WaitForBuffer(HttpChunkCache cache, long bytes)
    {
        var watch = Stopwatch.StartNew();
        while (cache.BufferedAheadBytes < bytes)
        {
            if (watch.Elapsed > TimeSpan.FromSeconds(30))
            {
                throw new TimeoutException("Read-ahead stalled at " + cache.BufferedAheadBytes + " bytes.");
            }

            await Task.Delay(50);
        }
    }

    // Run with --recovery to exercise invalid and interrupted responses independently of timing runs.
    private static async Task VerifyRecovery(string url)
    {
        if (HttpChunkCache.BufferedSeconds(100, 100, 4, 5, true) != 1 ||
            HttpChunkCache.BufferedSeconds(90, 100, 4, 5, false) != 1 ||
            HttpChunkCache.BufferedSeconds(25, 100, 2, 8, false) != 2 ||
            HttpChunkCache.BufferedSeconds(10, 100, 9, 8, true) != 0 ||
            HttpChunkCache.BufferedSeconds(1, 0, 0, 0, false) != 0)
            throw new Exception("Buffered duration outside playback bounds");

        var faultyUrl = new Uri(url + "?faults");
        using (var cache = new HttpChunkCache(url, faultyUrl, FileSize, 1, 2L << 20, (level, text) => { }))
        {
            await ReadRange(cache, 0, 1 << 20, "recovery");
            if (_faults < 4)
            {
                throw new Exception("The cache accepted a malformed response.");
            }

            var buffer = new Windows.Storage.Streams.Buffer(64);
            try
            {
                await cache.ReadAsync(0, buffer, 0, 64, new CancellationToken(true));
                throw new Exception("A cancelled cache hit returned data.");
            }
            catch (OperationCanceledException)
            {
                Console.WriteLine("Invalid ranges, interrupted transfer, cancelled cache hit: verified OK");
            }
        }
    }

    private static async Task<long> ReadRange(HttpChunkCache cache, long start, long length, string what)
    {
        var watch = Stopwatch.StartNew();
        var position = start;
        var buffer = new Windows.Storage.Streams.Buffer(256 * 1024);
        while (position < start + length)
        {
            var want = (int)Math.Min(256 * 1024, start + length - position);
            var got = await cache.ReadAsync(position, buffer, 0, want, CancellationToken.None, 1);
            if (got <= 0)
            {
                throw new Exception("read returned " + got + " at " + position);
            }

            Verify(buffer, position, got);
            position += got;
        }

        return watch.ElapsedMilliseconds;
    }

    private static void Verify(Windows.Storage.Streams.IBuffer buffer, long position, int count)
    {
        buffer.Length = (uint)count;
        var bytes = buffer.ToArray(0, count);
        for (var i = 0; i < count; i++)
        {
            if (bytes[i] != At(position + i))
            {
                throw new Exception("DATA MISMATCH at " + (position + i));
            }
        }
    }

    private static async Task VerifySubtitles(Uri server)
    {
        foreach (var name in new[] { "exact", "excess", "declared", "stall", "busy", "dated", "ok" })
        {
            var cancel = name == "stall" || name == "busy";
            using (var timeout = new CancellationTokenSource(cancel ? 500 : 5000))
            {
                var elapsed = Stopwatch.StartNew();
                try
                {
                    var bytes = await SubtitleDownload.FetchAsync(new Uri(server, "/caption/" + name), timeout.Token, Console.WriteLine);
                    var expected = name == "exact" ? SubtitleDownload.MaxBytes : name == "ok" || name == "dated" ? 3 : -1;
                    if (name == "dated" && elapsed.ElapsedMilliseconds < 2900)
                        throw new Exception("Retried before server date after " + elapsed.ElapsedMilliseconds + " ms");
                    if (cancel || (bytes?.Length ?? -1) != expected) throw new Exception("Unexpected response for " + name);
                }
                catch (OperationCanceledException) when (cancel && timeout.IsCancellationRequested)
                {
                    if (elapsed.ElapsedMilliseconds > 2000) throw new Exception("Slow cancellation");
                }

                Console.WriteLine("PASS " + name + " " + elapsed.ElapsedMilliseconds + " ms");
            }
        }
    }

    private static int _datedAttempts;

    private static string DatedRetry(int seconds)
    {
        var serverTime = DateTime.UtcNow.AddMinutes(-10);
        return "Date: " + serverTime.ToString("R") + "\r\nRetry-After: " + serverTime.AddSeconds(seconds).ToString("R");
    }

    private static async Task ServeCaption(NetworkStream stream, string name)
    {
        if (name == "dated")
        {
            if (Interlocked.Increment(ref _datedAttempts) == 1)
            {
                var busy = Encoding.ASCII.GetBytes("HTTP/1.1 503 Busy\r\n" + DatedRetry(3) + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(busy, 0, busy.Length);
                return;
            }
            name = "ok";
        }
        var length = SubtitleDownload.MaxBytes + (name == "exact" ? 0 : 1);
        var response = name == "busy" ? "429 Busy\r\nRetry-After: 10\r\nContent-Length: 0" :
            name == "declared" ? "200 OK\r\nContent-Length: " + length :
            name == "ok" ? "200 OK\r\nContent-Length: 3" : "200 OK\r\nTransfer-Encoding: chunked";
        var header = Encoding.ASCII.GetBytes("HTTP/1.1 " + response + "\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(header, 0, header.Length);
        if (name == "declared" || name == "stall")
        {
            await Task.Delay(8000);
            return;
        }

        if (name == "busy") return;
        var body = Encoding.ASCII.GetBytes(name == "ok" ? "abc" : length.ToString("X") + "\r\n" + new string('a', length) + "\r\n0\r\n\r\n");
        await stream.WriteAsync(body, 0, body.Length);
    }

    private static async Task Serve(TcpListener listener)
    {
        while (true)
        {
            var client = await listener.AcceptTcpClientAsync();
            _ = Task.Run(() => Handle(client));
        }
    }

    private static async Task Handle(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                while (true)
                {
                    var requestLine = await reader.ReadLineAsync();
                    if (string.IsNullOrEmpty(requestLine))
                    {
                        return;
                    }

                    long from = 0, to = FileSize - 1;
                    string line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync()))
                    {
                        if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        {
                            var spec = line.Substring(line.IndexOf('=') + 1).Split('-');
                            from = long.Parse(spec[0]);
                            if (spec[1].Length > 0)
                            {
                                to = long.Parse(spec[1]);
                            }
                        }
                    }

                    if (requestLine.StartsWith("GET /caption/"))
                    {
                        await ServeCaption(stream, requestLine.Split(' ')[1].Substring(9));
                        return;
                    }

                    if (requestLine.Contains("?handoff") && from < (1L << 30) && (from >> 20) % 64 == 1)
                    {
                        var partial = Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{to}/{FileSize}\r\nContent-Length: {to - from + 1}\r\n\r\n");
                        await stream.WriteAsync(partial, 0, partial.Length);
                        // Alternate stalled bodies and active reads. The latter
                        // exercise a seek arriving as WinRT completes a block.
                        if (((from >> 26) & 1) == 0)
                        {
                            await stream.WriteAsync(new[] { At(from) }, 0, 1);
                            Interlocked.Increment(ref _partialStarts);
                            await stream.ReadAsync(new byte[1], 0, 1);
                        }
                        else
                        {
                            var block = new byte[16384];
                            for (var pos = from; pos <= to; pos += block.Length)
                            {
                                for (int j = 0; j < block.Length; j++) block[j] = At(pos + j);
                                await stream.WriteAsync(block, 0, block.Length);
                                if (pos == from) Interlocked.Increment(ref _partialStarts);
                                await Task.Delay(10);
                            }
                        }
                        return;
                    }

                    if (requestLine.Contains("?stall"))
                    {
                        var session = int.Parse(requestLine.Split(' ')[1].Split('=')[1]);
                        var gate = session < HeaderGates.Length ? HeaderGates[session] : null;
                        bool counted = gate != null;
                        if (counted) Interlocked.Increment(ref Stalled[session]);
                        try
                        {
                            if (gate != null) await gate.Task;
                            if (gate != null || (session & 1) != 0)
                            {
                                var header = Encoding.ASCII.GetBytes($"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{to}/{FileSize}\r\nContent-Length: {to - from + 1}\r\n\r\nx");
                                await stream.WriteAsync(header, 0, header.Length);
                            }
                            if (!counted)
                            {
                                Interlocked.Increment(ref Stalled[session]);
                                counted = true;
                            }
                            await stream.ReadAsync(new byte[1], 0, 1);
                        }
                        finally { if (counted) Interlocked.Increment(ref Closed[session]); }
                        return;
                    }

                    Interlocked.Increment(ref _requests);
                    if (requestLine.Contains("?throttle="))
                    {
                        var workers = int.Parse(requestLine.Split(' ')[1].Split('=')[1]);
                        var now = TraceClock.ElapsedMilliseconds;
                        Interlocked.CompareExchange(ref PauseStarts[workers], now, -1);
                        var elapsed = now - Interlocked.Read(ref PauseStarts[workers]);
                        if (workers == 4 && elapsed >= 1000 && now < Interlocked.Read(ref _resumeAt) - 50)
                            Interlocked.Increment(ref _earlyRetries);
                        if (elapsed < (workers == 2 ? 3950 : 1950))
                        {
                            // Allow the initial wave that was already in flight.
                            if (elapsed > 250) Interlocked.Increment(ref _earlyRetries);
                            if (workers == 4)
                            {
                                await Task.Delay(200 * Interlocked.Increment(ref _wave));
                                Interlocked.Exchange(ref _resumeAt, TraceClock.ElapsedMilliseconds + 2000);
                            }
                            var retry = workers == 2 ? DatedRetry(4) : "Retry-After: 2";
                            var busy = Encoding.ASCII.GetBytes("HTTP/1.1 429 Too Many Requests\r\n" + retry + "\r\nContent-Length: 0\r\n\r\n");
                            await stream.WriteAsync(busy, 0, busy.Length);
                            continue;
                        }
                    }
                    if (TraceRanges) Console.WriteLine("{0} ms range {1}-{2} MiB", TraceClock.ElapsedMilliseconds, from >> 20, to >> 20);
                    if (Limit > 0 && Interlocked.Increment(ref _active) > Limit)
                    {
                        if (TraceRanges) Console.WriteLine("{0} ms 429 at {1} MiB", TraceClock.ElapsedMilliseconds, from >> 20);
                        // Like TorBox's CDN past 20 connections per server: refuse with 429.
                        Interlocked.Decrement(ref _active);
                        Interlocked.Increment(ref _refused);
                        var refusal = Encoding.ASCII.GetBytes("HTTP/1.1 429 Too Many Requests\r\nRetry-After: 2\r\nContent-Length: 0\r\n\r\n");
                        await stream.WriteAsync(refusal, 0, refusal.Length);
                        continue;
                    }

                    var start = Stopwatch.GetTimestamp();
                    try
                    {
                        var fault = requestLine.Contains("?faults") && from == 0 ? Interlocked.Increment(ref _faults) : 0;
                        await Send(stream, from, to, fault);
                        if (fault == 3)
                        {
                            return; // Simulate the server closing halfway through the response.
                        }
                    }
                    finally
                    {
                        Interlocked.Add(ref _busyTicks, Stopwatch.GetTimestamp() - start);
                        if (Limit > 0)
                        {
                            Interlocked.Decrement(ref _active);
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Client went away (e.g. a cancelled download).
            }
        }
    }

    private static async Task Send(NetworkStream stream, long from, long to, int fault)
    {
        bool cold;
        lock (Served)
        {
            cold = !Served.Exists(p => Math.Abs(p - from) < (64L << 20));
            Served.Add(from);
        }

        await Task.Delay(cold ? ColdMs : 150);
        if (fault == 1)
        {
            from++;
            to++;
        }

        var size = fault == 2 ? FileSize + 1 : FileSize;
        var header = "HTTP/1.1 206 Partial Content\r\nContent-Type: video/x-matroska\r\nAccept-Ranges: bytes\r\n" +
            "Content-Range: bytes " + from + "-" + to + "/" + size + "\r\nContent-Length: " + (to - from + 1) + "\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
        if (fault == 3)
        {
            to = from + (to - from) / 2;
        }
        var block = new byte[64 * 1024];
        var watch = Stopwatch.StartNew();
        long sent = 0;
        for (var p = from; p <= to;)
        {
            var n = (int)Math.Min(block.Length, to - p + 1);
            for (var i = 0; i < n; i++)
            {
                block[i] = At(p + i);
            }

            await stream.WriteAsync(block, 0, n);
            p += n;
            sent += n;
            var due = sent * 1000L / BytesPerSecond - watch.ElapsedMilliseconds;
            if (due > 0)
            {
                await Task.Delay((int)due);
            }
        }
    }
}
