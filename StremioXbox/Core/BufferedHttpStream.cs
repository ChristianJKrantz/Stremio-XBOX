using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Storage.Streams;
using Windows.Web.Http;
using Windows.Web.Http.Filters;

namespace StremioXbox.Core
{
    /// <summary>What a stream URL resolves to after following redirects.</summary>
    public sealed class StreamProbe
    {
        public Uri FinalUrl { get; set; }
        public int StatusCode { get; set; }

        public long Size { get; set; }

        public string ContentType { get; set; }

        public bool AcceptsRanges { get; set; }
    }

    /// <summary>
    /// Downloads a remote file in fixed-size chunks over several HTTP range connections and keeps a
    /// read-ahead window in RAM. The same idea as segmented download managers (aria2) combined with the
    /// read-ahead cache of players such as mpv and Kodi. The player reads it through <see cref="BufferedHttpStream"/>.
    /// </summary>
    public sealed class HttpChunkCache : IDisposable
    {
        // 1 MB: debrid servers give each connection only 3-8 Mbps, so a 4 MB piece took 5-9 s and every seek (open,
        // resume, scrub) waited that long for its first piece; 1 MB pieces arrive in about a second.
        public const int ChunkSize = 1024 * 1024;

        // MKV keeps its seek index (cues) near the end; the header is in the first chunk. Both stay cached.
        private const int PinnedTailChunks = 32; // 32 MB: the MKV index (cues) the player reads at the end.
        private const int PressureBudget = 32;
        private const int ReducedBudget = 160; // Keep two nearby decoder positions in the same window.
        private const int MaxAttempts = 4;

        // A connection that delivers nothing for this long is cut and the chunk retried.
        private static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(10);
        private const int LoggedReads = 40;
        private const int LoggedWaits = 200;

        private readonly object _lock = new object();
        private readonly Dictionary<long, Chunk> _chunks = new Dictionary<long, Chunk>();
        private readonly Stack<byte[]> _pool = new Stack<byte[]>();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly SemaphoreSlim _wake = new SemaphoreSlim(0, int.MaxValue);
        private readonly SemaphoreSlim _resolving = new SemaphoreSlim(1, 1);
        private readonly HttpClient _client;
        private readonly string _sourceUrl;
        private readonly long _chunkCount;
        private readonly long _aheadChunks;
        private readonly long _normalAheadBytes;
        private volatile int _trimBudget; // Zero uses the normal per-stream budget.
        private bool TightWindow => _trimBudget == PressureBudget;
        private readonly long _behindChunks;
        private int _connections; // Read-ahead connections; AddConnections raises it up to _connectionCeiling.
        private int _connectionCeiling = MaxConnections; // Lowered when the server says too many.
        private int _retiring; // Read-ahead workers to stop (the server said too many connections).
        private DateTime _throttledUntil = DateTime.MinValue;
        private DateTime _lastThrottleCut = DateTime.MinValue;
        private DateTime _lastRangeCancellation = DateTime.MinValue;
        private bool _singleConnection;
        private readonly Action<string, string> _log;
        private Uri _url;
        private DateTime _resolvedAt = DateTime.UtcNow;
        private long _playheadChunk;
        private long _leadChunk; // The player's second cursor, if it reads in two places (see PickNextLocked).
        private long _lastReadChunk = -1;
        private long _pressureStart;
        private long _secondaryEnd = -1;
        private long _secondaryNext = -1;
        private long _frontChunk; // The furthest recent read (the playhead trails the reads by up to 3 s).
        private long _downloadedBytes;
        private long _waitedReads;
        private int _waitingReaders;
        private int _readCount;
        private int _waitLogs;
        private long _useCounter;
        private int _moveLogs;
        private bool _stopStale; // Set by SeekStarted(true); used up by the first read at the new position.
        private long _seekOrigin = -1;
        private int _seekTick;
        private SeekBudget _seekBudget;
        private SeekRateCheck _seekRateCheck;
        private long _tailProbe = -1;
        private int _tailRun;
        private volatile bool _holdReadAhead;
        // Only the latest read of each chunk affects the three-second cursor window.
        private readonly Dictionary<long, int> _recentReads = new Dictionary<long, int>();
        private readonly List<long> _expiredReads = new List<long>();
        private readonly List<long> _cursorChunks = new List<long>();
        private bool _disposed;

        // Diagnostics (0.1.3.8): which stream view the player reads through, and whether reads overlap.
        private const int LoggedViewEvents = 200;
        private const int LoggedOverlaps = 60;
        private readonly Dictionary<int, ViewStats> _views = new Dictionary<int, ViewStats>();
        private readonly Dictionary<long, KeyValuePair<int, long>> _inFlightReads = new Dictionary<long, KeyValuePair<int, long>>(); // read -> (view, start tick)
        private int _viewCount;
        private int _viewEvents;
        private long _readSeq;
        private int _maxInFlight;
        private int _overlapped;
        private int _behindBlocked;
        private int _overlapLogs;

        public HttpChunkCache(string sourceUrl, Uri resolvedUrl, long size, int connections, long aheadBytes, Action<string, string> log)
        {
            _sourceUrl = sourceUrl;
            _url = resolvedUrl;
            Size = size;
            _normalAheadBytes = aheadBytes;
            _connections = connections;
            _log = log;
            _chunkCount = (size + ChunkSize - 1) / ChunkSize;
            _aheadChunks = Math.Max(2, aheadBytes / ChunkSize);
            _behindChunks = 64; // 64 MB kept behind the playhead for short rewinds.

            var filter = new HttpBaseProtocolFilter();
            filter.CacheControl.ReadBehavior = HttpCacheReadBehavior.NoCache;
            filter.CacheControl.WriteBehavior = HttpCacheWriteBehavior.NoCache;
            filter.MaxConnectionsPerServer = (uint)Math.Max(MaxConnections, connections) + 2;
            _client = new HttpClient(filter);

            for (var i = 0; i < connections; i++)
            {
                Task.Run(() => WorkerAsync(false));
            }

            // One extra connection that only fetches chunks a read is blocked on, so a seek or a
            // missing chunk never queues behind read-ahead downloads.
            Task.Run(() => WorkerAsync(true));
        }

        /// <summary>
        /// Sets whether read-ahead stays at the next few chunks: while the player opens a file it will resume
        /// further on, reading ahead from the start only took connections from the resume position.
        /// </summary>
        public void HoldReadAhead(bool hold)
        {
            _holdReadAhead = hold;
            if (!hold)
            {
                Wake();
            }
        }

        /// <summary>The most read-ahead connections AddConnections goes to (each holds one chunk in flight).</summary>
        // TorBox's CDN answers HTTP 429 past about 10 connections per server for one account (a single extra
        // request from a PC got 429 while the Xbox held 10), and an address that keeps going over gets blocked
        // for about an hour. 8 read-ahead connections and the urgent one stay under it; more never made the
        // download faster anyway (5-8 Mbps each, ~60 Mbps in all).
        public const int MaxConnections = 8;
        // Leave room for the urgent worker even on servers allowing just two concurrent reads.
        private const int MinConnections = 1;

        public long Size { get; }

        /// <summary>Gets the number of read-ahead connections.</summary>
        public int Connections => Volatile.Read(ref _connections);

        /// <summary>
        /// Starts more read-ahead connections (up to MaxConnections), for a file whose bitrate the current ones
        /// can't keep up with: debrid servers give each connection only 5-8 Mbps. Returns how many were added.
        /// </summary>
        public int AddConnections(int count)
        {
            int added;
            lock (_lock)
            {
                if (_disposed)
                {
                    return 0;
                }

                added = Math.Max(0, Math.Min(count, _connectionCeiling - _connections));
                _connections += added;
            }

            for (var i = 0; i < added; i++)
            {
                Task.Run(() => WorkerAsync(false));
            }

            if (added > 0)
            {
                Wake();
            }

            return added;
        }

        private long WindowBytes(int budget) => budget == 0 ? _normalAheadBytes :
            Math.Min(_normalAheadBytes, (budget - 4L) * ChunkSize);

        public long AheadBytes => WindowBytes(_trimBudget);

        // Inclusive last chunk for both initial scheduling and multi-chunk range expansion.
        private long ReadAheadEnd => _playheadChunk + (_trimBudget == 0 ? _aheadChunks : Math.Min(_aheadChunks, _trimBudget - 5));

        // Rebuilding the full window immediately after a High -> Medium notification
        // can exhaust the decoder's remaining headroom on the next seek.
        internal void UpdateMemoryBudget(ulong used, ulong limit, bool forceTrim)
        {
            var current = _trimBudget;
            var threshold = current == 0 ? 0.80 : 0.60;
            if (!forceTrim && (limit == 0 || used < limit * threshold))
            {
                ApplyBudget(0);
                return;
            }

            // The two decoder positions can be over 64 MiB apart after a seek.
            // Keep both until free memory falls below 512 MiB or Windows requests a trim.
            var moderate = !forceTrim && current != PressureBudget && _aheadChunks >= ReducedBudget &&
                limit > used && limit - used >= (512UL << 20);
            ApplyBudget(moderate ? ReducedBudget : PressureBudget);
        }

        /// <summary>Release speculative storage while the system has a lower memory budget.</summary>
        public void SetMemoryPressure(bool constrained) => ApplyBudget(constrained ? PressureBudget : 0);

        private void ApplyBudget(int budget)
        {
            List<CancellationTokenSource> stale = null;
            lock (_lock)
            {
                if (_disposed || budget == _trimBudget)
                {
                    return;
                }

                _trimBudget = budget;
                _secondaryEnd = _secondaryNext = -1;
                if (budget != 0)
                {
                    _pool.Clear();
                    stale = TakeStaleDownloadsLocked(trimming: true);
                    EvictLocked();
                }
            }

            CancelDownloads(stale);
            Wake();
            _log("info", "Cache budget changed: " + (budget == 0 ? "normal" : budget + " MiB") +
                ", completed chunks " + ChunksInMemory);
        }

        /// <summary>Gets the chunk the read-ahead window starts at (where the player last read).</summary>
        public long PlayheadChunk => Interlocked.Read(ref _playheadChunk);

        /// <summary>Gets how many reads the player has made.</summary>
        public int ReadCount => Volatile.Read(ref _readCount);

        /// <summary>Gets the total bytes received from the network.</summary>
        public long DownloadedBytes => Interlocked.Read(ref _downloadedBytes);

        internal bool WaitingForData => Volatile.Read(ref _waitingReaders) > 0;

        /// <summary>Gets how many player reads had to wait for the network (each one is a potential stall).</summary>
        public long WaitedReads => Interlocked.Read(ref _waitedReads);

        // Sample the position and the contiguous bytes under one lock. A concurrent
        // seek must never combine the previous position with the new window.
        internal long BufferedBytes(out bool toEnd, bool forDisplay = false)
        {
            lock (_lock)
            {
                var bytes = ContiguousBytesLocked(_playheadChunk, out toEnd);
                // A second decoder cursor may already be waiting at the far edge
                // of the buffered range. Show the smaller reserve unless that
                // reader has everything it needs through the end of the file.
                if (forDisplay && !toEnd && _recentReads.Count > 0 && _frontChunk > _playheadChunk)
                {
                    var distance = (_frontChunk - _playheadChunk) * ChunkSize;
                    if (distance <= bytes)
                    {
                        return bytes - distance;
                    }

                    var front = ContiguousBytesLocked(_frontChunk, out var frontAtEnd);
                    if (!frontAtEnd) return Math.Min(bytes, front);
                }

                return bytes;
            }
        }

        private long ContiguousBytesLocked(long first, out bool toEnd)
        {
            long bytes = 0;
            var i = first;
            while (i < _chunkCount && _chunks.TryGetValue(i, out var chunk) && chunk.Data != null)
            {
                bytes += chunk.Length;
                i++;
            }
            toEnd = bytes > 0 && i == _chunkCount;
            return bytes;
        }

        public long BufferedAheadBytes => BufferedBytes(out _);

        internal bool FullyCached => ChunksInMemory == _chunkCount;

        public bool CachedToEnd
        {
            get
            {
                BufferedBytes(out var toEnd);
                return toEnd;
            }
        }

        // Approximate time from the average bitrate. Never show more than the
        // remaining playback time, even when the entire file fits in one chunk.
        internal static double BufferedSeconds(long bytes, long size, double position, double duration, bool toEnd)
        {
            if (duration <= 0 || size <= 0 || bytes <= 0) return 0;
            var remaining = Math.Max(0, duration - Math.Max(0, position));
            return toEnd ? remaining : Math.Min(remaining, duration * bytes / size);
        }

        internal int PartialChunks
        {
            get
            {
                lock (_lock)
                {
                    var count = 0;
                    foreach (var chunk in _chunks.Values)
                    {
                        if (chunk.Partial != null) count++;
                    }
                    return count;
                }
            }
        }

        /// <summary>Gets the number of chunks held in memory.</summary>
        public int ChunksInMemory
        {
            get
            {
                lock (_lock)
                {
                    var count = 0;
                    foreach (var chunk in _chunks.Values)
                    {
                        if (chunk.Data != null)
                        {
                            count++;
                        }
                    }

                    return count;
                }
            }
        }

        /// <summary>
        /// Follows redirects by hand (e.g. AIOStreams -> Comet -> TorBox CDN), logging each hop, and reads
        /// the file size from a 1-byte range request. Returns null if the URL cannot be resolved.
        /// </summary>
        public static async Task<StreamProbe> ResolveAsync(string url, Action<string, string> log, CancellationToken token = default(CancellationToken))
        {
            try
            {
                var filter = new HttpBaseProtocolFilter { AllowAutoRedirect = false };
                filter.CacheControl.ReadBehavior = HttpCacheReadBehavior.NoCache;
                filter.CacheControl.WriteBehavior = HttpCacheWriteBehavior.NoCache;
                using (var client = new HttpClient(filter))
                {
                    var uri = new Uri(url);
                    for (var hop = 0; hop < 6; hop++)
                    {
                        var started = DateTime.UtcNow;
                        token.ThrowIfCancellationRequested();
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
                        using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
                        {
                            request.Headers.TryAppendWithoutValidation("Range", "bytes=0-0");
                            timeout.CancelAfter(TimeSpan.FromSeconds(15));
                            using (var response = await client.SendRequestAsync(request, HttpCompletionOption.ResponseHeadersRead).AsTask(timeout.Token))
                            {
                                var code = (int)response.StatusCode;
                                log("info", string.Format("Probe {0}: {1} {2} in {3:0} ms", hop, uri.Host, code, (DateTime.UtcNow - started).TotalMilliseconds));
                                if (code >= 300 && code < 400 && response.Headers.Location != null)
                                {
                                    uri = response.Headers.Location.IsAbsoluteUri ? response.Headers.Location : new Uri(uri, response.Headers.Location);
                                    continue;
                                }

                                var headers = response.Content.Headers;
                                var size = (long)(headers.ContentRange?.Length ?? (code == 206 ? 0UL : headers.ContentLength ?? 0UL));
                                var probe = new StreamProbe
                                {
                                    FinalUrl = uri,
                                    StatusCode = code,
                                    Size = size,
                                    ContentType = headers.ContentType?.MediaType ?? string.Empty,
                                    AcceptsRanges = code == 206,
                                };
                                log("info", string.Format(
                                    "Probe result: final host {0}, size {1} bytes, type '{2}', ranges {3}, server '{4}'",
                                    uri.Host, size, probe.ContentType, probe.AcceptsRanges ? "yes" : "no", response.Headers.TryGetValue("Server", out var server) ? server : string.Empty));
                                return probe;
                            }
                        }
                    }

                    log("warn", "Probe: too many redirects");
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                log("warn", "Probe failed: " + ex.GetType().Name + " " + ex.Message);
            }

            return null;
        }

        /// <summary>Copies up to <paramref name="count"/> bytes at <paramref name="position"/> (within one chunk), waiting for the network if needed.</summary>
        /// <returns>The number of bytes copied; 0 at the end of the file.</returns>
        public async Task<int> ReadAsync(long position, IBuffer destination, uint destinationOffset, int count, CancellationToken token, int view = 0)
        {
            token.ThrowIfCancellationRequested();
            _cts.Token.ThrowIfCancellationRequested();
            if (position >= Size || count <= 0)
            {
                return 0;
            }

            var index = position / ChunkSize;
            var offset = (int)(position - (index * ChunkSize));
            if (Interlocked.Increment(ref _readCount) <= LoggedReads)
            {
                _log("info", string.Format("Read {0}: view {1}, position {2} (chunk {3}), {4} bytes", _readCount, view, position, index, count));
            }

            List<CancellationTokenSource> stale;
            // Only a new uncached forward window can start a reserve or a one-shot rate check.
            // Old decoder reads and probes of the file header or tail stay immediate.
            long reserve = 0;
            var limitMs = 3400;
            int seek;
            lock (_lock)
            {
                var wasSeeking = _stopStale;
                var previous = _playheadChunk;
                stale = MovePlayheadLocked(index);
                seek = _seekTick;
                if (wasSeeking && !_stopStale)
                {
                    if (index == _playheadChunk && index > previous + 64 && !_chunks.ContainsKey(index))
                    {
                        reserve = _seekBudget.Reserve(Size - position);
                        var required = _seekBudget.RequiredRate(Size - position);
                        if (reserve == 0 && required > 0)
                            _seekRateCheck = new SeekRateCheck(required, index, Environment.TickCount);
                    }
                    _seekBudget = default;
                }
                else if (_seekRateCheck != null &&
                    _seekRateCheck.Finish(index, DownloadedBytes, WaitedReads, Environment.TickCount, out limitMs))
                {
                    _seekRateCheck = null;
                    if (limitMs > 0) reserve = 40L << 20;
                }
            }

            CancelDownloads(stale);
            if (reserve > 0)
            {
                lock (_lock) _waitingReaders++;
                try { await BufferSeekAsync(index, seek, reserve, limitMs, token); }
                finally { lock (_lock) _waitingReaders--; }
            }

            string state = null;
            var started = DateTime.UtcNow;
            while (true)
            {
                Chunk chunk;
                Task progress;
                lock (_lock)
                {
                    if (!_chunks.TryGetValue(index, out chunk))
                    {
                        chunk = new Chunk(index);
                        _chunks[index] = chunk;
                    }

                    chunk.LastUsed = ++_useCounter;
                    var copied = CopyAvailableLocked(chunk, offset, destination, destinationOffset, count);
                    if (copied > 0)
                    {
                        // A slow, independent reader can sit outside the pressure window.
                        // Confirm contiguous reads before reserving its next MiB.
                        if (TightWindow && !_holdReadAhead && index > 0 && index < _chunkCount - PinnedTailChunks &&
                            (index < _playheadChunk || index > ReadAheadEnd))
                        {
                            if (_secondaryEnd == position && offset >= ChunkSize / 2 && _secondaryNext != index + 1)
                            {
                                _secondaryNext = index + 1;
                                Wake();
                            }
                            _secondaryEnd = position + copied;
                        }
                        // Waits of a few ms happen on every read inside the chunk still arriving: only the
                        // ones long enough to matter are logged (the Views summary counts them all).
                        if (state != null && (DateTime.UtcNow - started).TotalMilliseconds >= 50 &&
                            Interlocked.Increment(ref _waitLogs) <= LoggedWaits)
                        {
                            _log("warn", string.Format(
                                "Read waited {0:0} ms: view {6}, position {1} (chunk {2}, was {3}), playhead chunk {4}, served {5} KB",
                                (DateTime.UtcNow - started).TotalMilliseconds, position, index, state, Interlocked.Read(ref _playheadChunk), copied >> 10, view));
                        }

                        return copied;
                    }

                    if (state == null)
                    {
                        state = chunk.Downloading ? "downloading" : "queued";
                        Interlocked.Increment(ref _waitedReads);
                    }

                    chunk.Waiters++;
                    _waitingReaders++;
                    progress = chunk.Progress.Task;
                    EvictLocked();
                }

                Wake();
                try
                {
                    // Wake on the chunk finishing (or failing) or on more of it arriving: a read needs only
                    // its own bytes, not the whole chunk, which after a seek is the difference between the
                    // first video frame and a frozen picture.
                    using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _cts.Token))
                    {
                        await Task.WhenAny(chunk.Ready.Task, progress, Task.Delay(Timeout.Infinite, linked.Token));
                        linked.Token.ThrowIfCancellationRequested();
                    }

                    if (chunk.Ready.Task.IsFaulted || chunk.Ready.Task.IsCanceled)
                    {
                        await chunk.Ready.Task; // Rethrows a download failure.
                    }
                }
                finally
                {
                    lock (_lock)
                    {
                        chunk.Waiters--;
                        _waitingReaders--;
                    }
                }
            }
        }

        private async Task BufferSeekAsync(long index, int seek, long reserve, int limitMs, CancellationToken token)
        {
            var watch = Stopwatch.StartNew();
            long bytes = 0;
            Wake();
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _cts.Token))
            {
                while (watch.ElapsedMilliseconds < limitMs)
                {
                    lock (_lock)
                    {
                        if (_seekTick != seek || _playheadChunk > index || TightWindow) break;
                        bytes = ContiguousBytesLocked(index, out var end);
                        // Fall back to normal urgent scheduling if read-ahead cannot start.
                        if (end || bytes >= reserve || (bytes == 0 && watch.ElapsedMilliseconds >= 900)) break;
                    }
                    await Task.Delay(40, linked.Token);
                }
            }
            _log("info", $"Seek reserve {bytes >> 20} MiB in {watch.ElapsedMilliseconds} ms");
        }

        // Copies what is in memory at offset: the finished chunk, or the part of it already downloaded.
        private static int CopyAvailableLocked(Chunk chunk, int offset, IBuffer destination, uint destinationOffset, int count)
        {
            if (chunk.Data != null)
            {
                var length = Math.Min(count, chunk.Length - offset);
                chunk.Data.CopyTo(offset, destination, destinationOffset, length);
                return length;
            }

            if (chunk.Partial != null && chunk.Received > offset)
            {
                var length = Math.Min(count, chunk.Received - offset);
                chunk.Partial.CopyTo(offset, destination, destinationOffset, length);
                return length;
            }

            return 0;
        }

        internal int RegisterView(string origin, ulong position, int parent)
        {
            var id = Interlocked.Increment(ref _viewCount);
            LogViewEvent(string.Format("Stream view {0} created by {1} at {2} MB{3}", id, origin, position >> 20, parent > 0 ? " (from view " + parent + ")" : string.Empty));
            return id;
        }

        internal void LogViewEvent(string text)
        {
            if (Interlocked.Increment(ref _viewEvents) <= LoggedViewEvents)
            {
                _log("info", text);
            }
        }

        internal long ReadStarted(int view, long position)
        {
            var now = Environment.TickCount;
            var seq = Interlocked.Increment(ref _readSeq);
            lock (_views)
            {
                if (_inFlightReads.Count > 0)
                {
                    _overlapped++;
                    foreach (var other in _inFlightReads.Values)
                    {
                        var age = unchecked(now - (int)other.Value);
                        if (age > 100)
                        {
                            // A read issued while another has been pending > 100 ms: the player does not
                            // serialize its reads behind the blocked one.
                            _behindBlocked++;
                            if (++_overlapLogs <= LoggedOverlaps)
                            {
                                _log("info", string.Format("Read overlap: view {0} at {1} MB started while view {2} pending {3} ms",
                                    view, position >> 20, other.Key, age));
                            }

                            break;
                        }
                    }
                }

                _inFlightReads[seq] = new KeyValuePair<int, long>(view, now);
                _maxInFlight = Math.Max(_maxInFlight, _inFlightReads.Count);
            }

            return seq;
        }

        internal void ReadFinished(long seq, int view, long position, int bytes, int elapsedMs)
        {
            lock (_views)
            {
                _inFlightReads.Remove(seq);
                // A read can finish after its view closes or a reporting interval ends.
                // Retain only views that contributed to the current sample.
                if (!_views.TryGetValue(view, out var stats))
                {
                    _views[view] = stats = new ViewStats();
                }

                stats.Reads++;
                stats.Bytes += bytes;
                stats.MinPosition = Math.Min(stats.MinPosition, position);
                stats.MaxPosition = Math.Max(stats.MaxPosition, position + bytes);
                if (elapsedMs > 20)
                {
                    stats.Waits++;
                    stats.WaitMs += elapsedMs;
                    stats.MaxWaitMs = Math.Max(stats.MaxWaitMs, elapsedMs);

                    // Where the slow reads were, relative to the read-ahead playhead: near it (the video being
                    // played is late) or far ahead (the player buffering ahead at the download edge).
                    var ahead = position - (Interlocked.Read(ref _playheadChunk) * ChunkSize);
                    stats.WaitAheadMin = Math.Min(stats.WaitAheadMin, ahead);
                    stats.WaitAheadMax = Math.Max(stats.WaitAheadMax, ahead);
                }
            }
        }

        /// <summary>Per-view read activity since the last call (then reset), for the 5 s pace log.</summary>
        public string TakeViewSummary()
        {
            var text = new System.Text.StringBuilder("Views:");
            lock (_views)
            {

                foreach (var pair in _views)
                {
                    var stats = pair.Value;
                    text.AppendFormat(" v{0} {1} reads {2} MB at {3}-{4} MB, waits {5} ({6} ms total, max {7}{8});",
                        pair.Key, stats.Reads, stats.Bytes >> 20, stats.MinPosition >> 20, stats.MaxPosition >> 20, stats.Waits, stats.WaitMs, stats.MaxWaitMs,
                        stats.Waits > 0 ? string.Format(", at {0}..{1} MB from the playhead", stats.WaitAheadMin >> 20, stats.WaitAheadMax >> 20) : string.Empty);
                }
                _views.Clear();

                text.AppendFormat(" in flight max {0}, overlapped {1}, behind a pending read {2}", _maxInFlight, _overlapped, _behindBlocked);
                _maxInFlight = _inFlightReads.Count;
                _overlapped = 0;
                _behindBlocked = 0;
            }

            return text.ToString();
        }

        private sealed class ViewStats
        {
            public int Reads;
            public long Bytes;
            public long MinPosition = long.MaxValue;
            public long MaxPosition;
            public int Waits;
            public long WaitMs;
            public int MaxWaitMs;
            public long WaitAheadMin = long.MaxValue;
            public long WaitAheadMax = long.MinValue;
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                foreach (var chunk in _chunks.Values)
                {
                    chunk.Ready.TrySetCanceled();
                }

                _chunks.Clear();
                _pool.Clear();
            }

            _cts.Cancel();
            _client.Dispose();
        }

        // The player reads from two places: playback itself (trailing) and a reader that takes whatever is
        // already buffered (leading, up to the edge of the window). The window is anchored on the trailing
        // one: the lowest chunk read in the last 3 s. 0.1.3.3/0.1.3.4 followed the latest read, so playback's
        // own chunks fell behind the window and were evicted once memory filled up.
        // Ignore isolated header and tail probes (container header, MKV cues).
        /// <summary>
        /// Called by the page before every seek. Forgets recent read positions so the next read sets the
        /// read-ahead window at once; otherwise a jump forward kept downloading the old area for ~3 s
        /// (two quick +60 s jumps froze playback ~15 s in 0.1.3.8).
        /// With <paramref name="stopOldDownloads"/> (a seek the viewer asked for, or the resume point), the
        /// next jump of the window also stops downloads left behind. The page's own short probe seeks pass
        /// false: they jump back a second later, and stopping the downloads there drained the buffer.
        /// </summary>
        internal void SeekStarted(bool stopOldDownloads = false, SeekBudget budget = default)
        {
            lock (_lock)
            {
                _recentReads.Clear();
                _secondaryEnd = _secondaryNext = -1;
                _tailProbe = -1;
                _tailRun = 0;
                _seekOrigin = _lastReadChunk;
                _seekTick = Environment.TickCount;
                _seekBudget = budget;
                _seekRateCheck = null;
                _lastReadChunk = -1;
                _stopStale = stopOldDownloads;
            }
        }

        // The reopened decoder can read both the header and the restored position.
        // While paused no further reads arrive to age the header out of the window.
        internal void RestorePausedWindow(long previous)
        {
            List<CancellationTokenSource> stale;
            lock (_lock)
            {
                if (_disposed || previous < 0 || previous >= _chunkCount) return;
                var target = previous;
                if (!_stopStale)
                {
                    // Only drop the trailing cursor when the latest read is on the
                    // leading side of a split window and closer to the saved position.
                    if (_leadChunk <= _playheadChunk || _lastReadChunk <= _playheadChunk ||
                        Math.Abs(previous - _lastReadChunk) >= Math.Abs(previous - _playheadChunk)) return;
                    target = _lastReadChunk;
                }
                if (target == _playheadChunk) return;

                _recentReads.Clear();
                if (!_stopStale) _recentReads[target] = Environment.TickCount;
                _playheadChunk = _frontChunk = _leadChunk = _pressureStart = target;
                stale = TakeStaleDownloadsLocked();
            }
            CancelDownloads(stale);
            Wake();
        }

        private List<CancellationTokenSource> MovePlayheadLocked(long index)
        {
            // Media Foundation can finish reading the old MP4 position after a seek.
            // Serve those bytes without anchoring the new three-second read window
            // there. A nearby seek still gets normal scheduling after one second.
            var now = Environment.TickCount;
            if (_stopStale && _seekOrigin >= 0 && Math.Abs(index - _seekOrigin) <= 4 &&
                unchecked((uint)(now - _seekTick)) < 1000)
            {
                return null;
            }

            if (index >= _chunkCount - PinnedTailChunks && _chunkCount > PinnedTailChunks + 1)
            {
                // Follow continuous playback across the tail boundary. After an explicit
                // seek, require three consecutive chunks before leaving the old window.
                var continuing = _lastReadChunk >= 0 && Math.Abs(index - _lastReadChunk) <= 1;
                if (index != _tailProbe)
                {
                    _tailRun = index == _tailProbe + 1 ? _tailRun + 1 : 1;
                    _tailProbe = index;
                }
                if (!continuing && (!_stopStale || _tailRun < 3))
                {
                    return null;
                }
            }

            if (index == 0 && _playheadChunk > 1)
            {
                return null;
            }

            _recentReads[index] = now;
            _expiredReads.Clear();
            var trailing = index;
            var leading = index;
            foreach (var read in _recentReads)
            {
                if (unchecked((uint)(now - read.Value)) > 3000)
                {
                    _expiredReads.Add(read.Key);
                    continue;
                }

                trailing = Math.Min(trailing, read.Key);
                leading = Math.Max(leading, read.Key);
            }

            foreach (var expired in _expiredReads)
            {
                _recentReads.Remove(expired);
            }

            _frontChunk = leading;
            if (index != _lastReadChunk || _expiredReads.Count > 0)
            {
                _lastReadChunk = index;
                UpdateCursorsLocked(trailing, leading);
            }

            // At high bitrates three seconds of sequential reads can span more than
            // the pressure window. Keep most of that window ahead of the decoder.
            if (TightWindow)
            {
                trailing = _pressureStart;
            }

            var jumped = Math.Abs(trailing - _playheadChunk) > 4;
            if (jumped && ++_moveLogs <= LoggedWaits)
            {
                _log("info", "Read-ahead window moved: chunk " + _playheadChunk + " -> " + trailing);
            }

            if (TightWindow && _connectionCeiling == 2 && trailing != _playheadChunk) Wake();
            _playheadChunk = trailing;
            if (_holdReadAhead && jumped && trailing > 16)
            {
                // The resume point is reached: the hold only kept read-ahead off the start of the file. Held
                // on, the player's reads around the resume point waited on single downloads (a 10 s seek).
                _holdReadAhead = false;
            }

            // Only the first read after a requested seek may stop downloads: the window also drifts when the
            // player's reads move on their own, and the chunks it would drop then are ones playback needs.
            var stop = jumped && _stopStale;
            _stopStale = false;
            return stop ? TakeStaleDownloadsLocked() : null;
        }

        // After a jump (a seek), downloads still running for the old position would keep every connection
        // busy until they finish, so the new position's chunks queued behind them, each then waiting for
        // the server's first byte in turn. Stop them, so all connections request the new position at once.
        // Chunks a read is waiting for, the pinned header/tail and the first chunks of the new window stay.
        private List<CancellationTokenSource> TakeStaleDownloadsLocked(bool trimming = false)
        {
            var keepTo = trimming ? ReadAheadEnd : _playheadChunk + Math.Max(16, _connections * 3);
            // A range request can span several chunks. Cancelling a speculative sibling
            // must not interrupt the chunk a decoder is already reading.
            var active = new HashSet<CancellationTokenSource>();
            foreach (var chunk in _chunks.Values)
            {
                if (chunk.Cancel != null && chunk.Waiters > 0)
                {
                    active.Add(chunk.Cancel);
                }
            }

            List<CancellationTokenSource> stale = null;
            List<Chunk> dropped = null;
            foreach (var chunk in _chunks.Values)
            {
                var pinned = !trimming && (chunk.Index == 0 || chunk.Index >= _chunkCount - PinnedTailChunks);
                if (chunk.Downloading && chunk.Cancel != null && !active.Contains(chunk.Cancel) && !pinned &&
                    (chunk.Index < _playheadChunk || chunk.Index > keepTo))
                {
                    (stale = stale ?? new List<CancellationTokenSource>()).Add(chunk.Cancel);
                    (dropped = dropped ?? new List<Chunk>()).Add(chunk);
                }
            }

            if (dropped != null)
            {
                _lastRangeCancellation = DateTime.UtcNow;
                // Out of the map now, so a later read starts a fresh download instead of waiting on this one.
                foreach (var chunk in dropped)
                {
                    _chunks.Remove(chunk.Index);
                    chunk.Cancel = null;
                }

                _log("info", (trimming ? "Memory pressure" : "Seek") + ": stopped " + dropped.Count + " stale chunk(s)");
            }

            return stale;
        }

        // Outside the lock: cancelling may run the download's continuation inline.
        private void CancelDownloads(List<CancellationTokenSource> stale)
        {
            if (stale == null)
            {
                return;
            }

            foreach (var cancel in stale)
            {
                try
                {
                    cancel.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            Wake();
        }

        // Keeps chunks outside the read-ahead window while memory allows (0.1.3.3 dropped them at once, so
        // a brief read elsewhere, e.g. the container index, threw away the prefetched data). Over budget,
        // the least recently used chunks outside the window go first.
        private void EvictLocked()
        {
            var budget = _trimBudget != 0 ? _trimBudget : _aheadChunks + _behindChunks + PinnedTailChunks + 1 + 128;
            var held = 0;
            foreach (var chunk in _chunks.Values)
            {
                if (chunk.Data != null)
                {
                    held++;
                }
            }

            if (held <= budget)
            {
                return;
            }

            var low = _trimBudget != 0 ? _playheadChunk : _playheadChunk - _behindChunks;
            var high = ReadAheadEnd;
            // A completed download usually needs just one slot. Find the oldest
            // eligible chunk directly and reserve sorting for bulk trims.
            var candidates = held - budget > 1 ? new List<Chunk>() : null;
            Chunk oldest = null;
            foreach (var chunk in _chunks.Values)
            {
                var pinned = _trimBudget == 0 && (chunk.Index == 0 || chunk.Index >= _chunkCount - PinnedTailChunks);
                if (TightWindow && chunk.Index == _secondaryNext && _recentReads.ContainsKey(chunk.Index - 1))
                {
                    continue;
                }
                if (chunk.Data != null && chunk.Waiters == 0 && !pinned && (chunk.Index < low || chunk.Index > high))
                {
                    if (candidates != null) candidates.Add(chunk);
                    else if (oldest == null || chunk.LastUsed < oldest.LastUsed) oldest = chunk;
                }
            }

            if (candidates == null)
            {
                if (oldest != null) EvictChunkLocked(oldest);
                return;
            }

            candidates.Sort((x, y) => x.LastUsed.CompareTo(y.LastUsed));
            foreach (var chunk in candidates)
            {
                if (held <= budget)
                {
                    break;
                }

                EvictChunkLocked(chunk);
                held--;
            }
        }

        private void EvictChunkLocked(Chunk chunk)
        {
            if (_trimBudget == 0) _pool.Push(chunk.Data);
            chunk.Data = null;
            _chunks.Remove(chunk.Index);
        }

        internal double ResolveFrameRate(double reported)
        {
            lock (_lock)
            {
                if (!_chunks.TryGetValue(0, out var first)) return reported;
                return first.Data != null
                    ? MatroskaTiming.Resolve(reported, first.Data, first.Length)
                    : MatroskaTiming.Resolve(reported, first.Partial, first.Received);
            }
        }

        /// <summary>Gets a value indicating whether the byte at <paramref name="position"/> is already in memory.</summary>
        public bool IsAvailable(long position)
        {
            lock (_lock)
            {
                return position < Size && _chunks.TryGetValue(position / ChunkSize, out var chunk) && chunk.Data != null;
            }
        }

        // First: chunks a reader is waiting for (a seek target, the MKV cues). Then: read-ahead from the playhead.
        private Chunk PickNextLocked(bool urgentOnly)
        {
            Chunk best = null;
            foreach (var chunk in _chunks.Values)
            {
                if (chunk.Data == null && !chunk.Downloading && chunk.Waiters > 0 &&
                    (best == null || Math.Abs(chunk.Index - _playheadChunk) < Math.Abs(best.Index - _playheadChunk)))
                {
                    best = chunk;
                }
            }

            if (best != null || urgentOnly)
            {
                return best;
            }

            // The Xbox player can read a file in two places at once: on a 4K remux one cursor crept along
            // ~1 MB every few seconds while the other (the video) ran 50-300 MB ahead of it. Read-ahead from
            // the slow one only reached the fast one's area last, so the video kept waiting on single
            // downloads and stuttered with 40 s "buffered". Each cursor gets the next missing chunk after it,
            // whichever has less in memory ahead of it first.
            var last = Math.Min(_chunkCount - 1, _holdReadAhead ? _playheadChunk + 2 : ReadAheadEnd);
            var near = FirstMissingLocked(_playheadChunk, last);
            var lead = _leadChunk;
            if (!_holdReadAhead && lead > _playheadChunk + 4 && lead <= last)
            {
                var far = FirstMissingLocked(lead, last);
                if (far >= 0 && (near < 0 || near >= lead || far - lead < near - _playheadChunk))
                {
                    near = far;
                }
            }

            if (TightWindow && !_holdReadAhead && _secondaryNext >= 0 &&
                _recentReads.ContainsKey(_secondaryNext - 1) &&
                FirstMissingLocked(_secondaryNext, _secondaryNext) >= 0)
            {
                near = _secondaryNext;
            }

            // Leave a small gap at the far edge until one useful range fits.
            // Decoder waits, secondary reads and the final range bypass this rule.
            if (TightWindow && _connectionCeiling == 2 && near != _secondaryNext &&
                near >= _playheadChunk + 20 && last < _chunkCount - 1 && last - near + 1 < 7 &&
                _recentReads.TryGetValue(_lastReadChunk, out var readAt) &&
                unchecked((uint)(Environment.TickCount - readAt)) < 1000)
            {
                return null;
            }

            if (near < 0)
            {
                return null;
            }

            if (!_chunks.TryGetValue(near, out var picked))
            {
                picked = new Chunk(near);
                _chunks[near] = picked;
            }

            return picked;
        }

        // A gap over 8 MiB marks two readers for normal prefetch. Under pressure,
        // follow the longest contiguous run so an isolated read cannot pull the
        // small window away from the decoder as the two positions converge.
        private void UpdateCursorsLocked(long trailing, long leading)
        {
            _leadChunk = trailing;
            _pressureStart = trailing;
            if (leading - trailing <= 3)
            {
                return;
            }

            _cursorChunks.Clear();
            _cursorChunks.AddRange(_recentReads.Keys);
            _cursorChunks.Sort();
            var best = 1;
            var start = 0;
            for (var i = 1; i < _cursorChunks.Count; i++)
            {
                var gap = _cursorChunks[i] - _cursorChunks[i - 1];
                if (gap > 8)
                {
                    _leadChunk = leading;
                }

                if (gap > 1)
                {
                    start = i;
                }

                if (i - start + 1 > best)
                {
                    best = i - start + 1;
                    _pressureStart = Math.Max(_cursorChunks[start], _cursorChunks[i] - 3);
                }
            }
        }

        // The first chunk from..last that is neither in memory nor downloading, or -1.
        private long FirstMissingLocked(long from, long last)
        {
            for (var i = from; i <= last; i++)
            {
                if (!_chunks.TryGetValue(i, out var chunk) || (chunk.Data == null && !chunk.Downloading))
                {
                    return i;
                }
            }

            return -1;
        }

        private void Wake()
        {
            if (_wake.CurrentCount < _connections + 1)
            {
                _wake.Release();
            }
        }

        // How many chunks one read-ahead request may cover. TorBox's CDN servers block the address for about
        // an hour after a few hundred requests in a minute or so: with one 1 MB request per chunk that came
        // about 50 s into a 4K film (three servers in one afternoon). Near the playhead each chunk still gets
        // its own request, so they arrive in parallel and playback starts quickly; further ahead one request
        // fetches up to 16 MB in a row (8 MB still got a server to stop after 18 minutes of a 49 Mbps film).
        private const int MaxRunChunks = 16;

        private async Task WorkerAsync(bool urgentOnly)
        {
            var token = _cts.Token;
            while (!token.IsCancellationRequested)
            {
                if (!urgentOnly && TryRetire())
                {
                    return; // One connection fewer.
                }

                TimeSpan wait;
                lock (_lock)
                {
                    var now = DateTime.UtcNow;
                    wait = _throttledUntil - now;
                    // Let cancelled sockets drain before resuming speculative reads.
                    if (!urgentOnly && _connectionCeiling < MaxConnections)
                    {
                        var drain = _lastRangeCancellation.AddMilliseconds(300) - now;
                        if (drain > wait) wait = drain;
                    }
                }
                if (wait.TotalMilliseconds >= 1)
                {
                    try
                    {
                        await Task.Delay(wait, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    continue;
                }

                List<Chunk> run = null;
                lock (_lock)
                {
                    // With few prefetch workers left, lend the spare connection
                    // to sequential playback unless the server refused that pair.
                    if (urgentOnly && _singleConnection) return;
                    var spare = urgentOnly && (_connectionCeiling > 2 || _holdReadAhead ||
                        _recentReads.Count < 3 || FirstMissingLocked(_pressureStart,
                            Math.Min(_chunkCount - 1, _pressureStart + 24)) < 0);
                    var chunk = _disposed ? null : PickNextLocked(spare);
                    if (chunk != null)
                    {
                        chunk.Downloading = true;
                        run = new List<Chunk> { chunk };
                        // Distance from the read the chunk is for, not from the playhead (which trails the reads
                        // by up to 3 s): runs right in front of a fast reader came from one 5-8 Mbps connection,
                        // and a 49 Mbps remux's resume seek took 10 s waiting on them. Next to a read: single requests.
                        var anchor = chunk.Index >= _frontChunk ? _frontChunk : chunk.Index >= _leadChunk ? _leadChunk : _playheadChunk;
                        var ahead = chunk.Index - anchor;
                        var most = urgentOnly || chunk.Waiters > 0 || ahead < 12 ? 1 : (int)Math.Min(MaxRunChunks, ahead / 8 + 1);
                        // With few connections left after throttling, a round trip per MiB
                        // can cost more than the transfer. Keep urgent reads independent.
                        if (!spare && _connectionCeiling <= 3 && !_holdReadAhead && chunk.Index >= _playheadChunk)
                        {
                            most = _connectionCeiling == 1 && !_singleConnection ? 12 : 8;
                        }
                        var last = Math.Min(_chunkCount - 1, ReadAheadEnd);
                        for (var i = chunk.Index + 1; run.Count < most && i <= last; i++)
                        {
                            if (!_chunks.TryGetValue(i, out var next))
                            {
                                next = new Chunk(i);
                                _chunks[i] = next;
                            }
                            else if (next.Data != null || next.Downloading || next.Waiters > 0)
                            {
                                break;
                            }

                            next.Downloading = true;
                            run.Add(next);
                        }
                    }
                }

                if (run == null)
                {
                    try
                    {
                        await _wake.WaitAsync(500, token);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }

                    continue;
                }

                await DownloadRunAsync(run, token, urgentOnly);
            }
        }

        // Downloads consecutive chunks with one range request, handing each one over as soon as its bytes are
        // in. A retry continues from the first chunk not finished yet.
        private async Task DownloadRunAsync(List<Chunk> run, CancellationToken token, bool urgentOnly)
        {
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var mine = cancel.Token; // Also cancelled when a seek leaves these chunks behind.
            lock (_lock)
            {
                for (var i = 0; i < run.Count; i++)
                {
                    run[i].Received = 0;
                    run[i].Cancel = cancel;
                }
            }

            var done = 0; // Chunks of the run handed over.
            var throttleWaits = 0;
            try
            {
                Exception last = null;
                for (var attempt = 1; attempt <= MaxAttempts && !mine.IsCancellationRequested && done < run.Count; attempt++)
                {
                    // A different connection can extend Retry-After while this range
                    // is waiting to retry. Check again before each network attempt.
                    try
                    {
                        while (true)
                        {
                            TimeSpan remaining;
                            lock (_lock) remaining = _throttledUntil - DateTime.UtcNow;
                            if (remaining.TotalMilliseconds < 1) break;
                            await Task.Delay(remaining, mine);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }

                    var started = DateTime.UtcNow;
                    var first = run[done];
                    lock (_lock)
                    {
                        first.Received = 0; // A retry writes the same bytes again from the start of this chunk.
                    }

                    var start = first.Index * ChunkSize;
                    var end = Math.Min(Size, (run[run.Count - 1].Index + 1) * ChunkSize) - 1;
                    // Cancelling WinRT while headers arrive can leave a socket open after
                    // both workers exit. Let the response reach its using block first.
                    // The grace period only covers in-flight headers, never player reads.
                    using (var stall = new CancellationTokenSource(StallTimeout))
                    using (mine.Register(() => stall.CancelAfter(60)))
                    try
                    {
                        mine.ThrowIfCancellationRequested();
                        using (var request = new HttpRequestMessage(HttpMethod.Get, _url))
                        {
                            request.Headers.TryAppendWithoutValidation("Range", "bytes=" + start + "-" + end);
                            using (var response = await _client.SendRequestAsync(request, HttpCompletionOption.ResponseHeadersRead).AsTask(stall.Token))
                            {
                                var code = (int)response.StatusCode;
                                // Some CDNs reject a previously working range URL with 400 mid-stream.
                                if (code == 400 || code == 401 || code == 403 || code == 404 || code == 410)
                                {
                                    throw new LinkExpiredException("HTTP " + code);
                                }

                                if (code == 429 || code == 503)
                                {
                                    throw new ThrottledException(code, HttpRetry.Delay(response));
                                }

                                if (code != 206)
                                {
                                    throw new InvalidOperationException("HTTP " + code + " (expected 206)");
                                }

                                // Partial bytes become visible to the decoder immediately. Check the
                                // response before publishing even the first block of a stale CDN range.
                                var range = response.Content.Headers.ContentRange;
                                if (range == null || !string.Equals(range.Unit, "bytes", StringComparison.OrdinalIgnoreCase) ||
                                    range.FirstBytePosition != (ulong)start || range.LastBytePosition != (ulong)end ||
                                    (range.Length.HasValue && range.Length.Value != (ulong)Size))
                                {
                                    throw new InvalidOperationException("Unexpected Content-Range for bytes " + start + "-" + end);
                                }

                                using (var input = await response.Content.ReadAsInputStreamAsync().AsTask(stall.Token))
                                // A seek can race a WinRT partial read and strand its worker.
                                // Let that block return normally, with a short deadline if it
                                // stops arriving. Closing playback still cancels immediately.
                                using (var body = CancellationTokenSource.CreateLinkedTokenSource(token))
                                using (mine.Register(() => body.CancelAfter(150)))
                                {
                                    stall.CancelAfter(Timeout.Infinite);
                                    while (done < run.Count)
                                    {
                                        var chunk = run[done];
                                        // A range can span 16 MiB, but its body arrives in order.
                                        // Keep one unfinished buffer per worker, including retries.
                                        byte[] buffer;
                                        lock (_lock)
                                        {
                                            mine.ThrowIfCancellationRequested();
                                            if (chunk.Partial == null)
                                            {
                                                chunk.Partial = _pool.Count > 0 ? _pool.Pop() : new byte[ChunkSize];
                                            }
                                            buffer = chunk.Partial;
                                        }
                                        var length = (int)Math.Min(ChunkSize, Size - (chunk.Index * ChunkSize));
                                        var offset = 0;
                                        while (offset < length)
                                        {
                                            body.CancelAfter(StallTimeout);
                                            mine.ThrowIfCancellationRequested();
                                            var target = buffer.AsBuffer(offset, 0, length - offset);
                                            var result = await input.ReadAsync(target, (uint)(length - offset), InputStreamOptions.Partial).AsTask(body.Token);
                                            mine.ThrowIfCancellationRequested();
                                            if (result.Length == 0)
                                            {
                                                throw new InvalidOperationException("connection closed after " + offset + " bytes of chunk " + chunk.Index);
                                            }

                                            if (!ReferenceEquals(result, target))
                                            {
                                                result.CopyTo(0, buffer, offset, (int)result.Length);
                                            }

                                            offset += (int)result.Length;
                                            Interlocked.Add(ref _downloadedBytes, result.Length);
                                            Progressed(chunk, offset);
                                        }

                                        if (!Complete(chunk, buffer, length))
                                        {
                                            return; // Closing.
                                        }

                                        done++;
                                        var elapsed = (DateTime.UtcNow - started).TotalMilliseconds;
                                        var slow = elapsed > 3000 * run.Count;
                                        if (chunk.Index < 2 || (done == run.Count && slow))
                                        {
                                            _log(slow ? "warn" : "info", string.Format(
                                                "Chunk {0}: {1:0.0} MB in {2:0} ms ({3:0} Mbps), {4} chunk(s) per request, attempt {5}",
                                                chunk.Index, (end - start + 1) / 1048576.0, elapsed, (end - start + 1) * 8 / elapsed / 1000, run.Count, attempt));
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception) when (mine.IsCancellationRequested)
                    {
                        break; // Closing, or a seek made these chunks stale.
                    }
                    catch (Exception ex) when (stall.IsCancellationRequested || ex is OperationCanceledException)
                    {
                        last = new TimeoutException("no data for " + StallTimeout.TotalSeconds + " s");
                        _log("warn", "Chunk " + run[done].Index + " attempt " + attempt + ": no data for " + StallTimeout.TotalSeconds + " s; retrying");
                        if (attempt >= 2)
                        {
                            await ReResolveAfterStallAsync(mine);
                        }
                    }
                    catch (LinkExpiredException ex)
                    {
                        last = ex;
                        _log("warn", "Chunk " + run[done].Index + ": " + ex.Message + "; resolving the link again");
                        await ReResolveAsync(mine);
                    }
                    catch (ThrottledException ex)
                    {
                        // Not a failed attempt: the server only asks to slow down. Waiting (and one connection
                        // fewer) keeps the address from being blocked; asking again at once is what gets it blocked.
                        last = ex;
                        if (throttleWaits++ < 12)
                        {
                            attempt--;
                        }

                        Throttled(ex);
                        // Return the rejected range to the queue so a retiring worker
                        // can exit before the next wave of requests.
                        if (Volatile.Read(ref _retiring) > 0 || (urgentOnly && Volatile.Read(ref _singleConnection)))
                        {
                            cancel.Cancel();
                            break;
                        }
                    }
                    catch (Exception ex)
                    {
                        last = ex;
                        _log("warn", "Chunk " + run[done].Index + " attempt " + attempt + " failed: " + ex.GetType().Name + " " + ex.Message);
                        try
                        {
                            await Task.Delay(500 * attempt, mine);
                        }
                        catch (OperationCanceledException)
                        {
                            break;
                        }
                    }
                }

                if (done >= run.Count)
                {
                    return;
                }

                // The rest of the run: the first unfinished chunk failed (or all were cancelled by a seek or
                // closing); the chunks after it go back to the queue untouched.
                var failed = mine.IsCancellationRequested ? null : run[done];
                lock (_lock)
                {
                    for (var i = done; i < run.Count; i++)
                    {
                        var chunk = run[i];
                        chunk.Downloading = false;
                        chunk.Cancel = null;
                        if (chunk.Partial != null && _trimBudget == 0 && !_disposed)
                        {
                            _pool.Push(chunk.Partial);
                        }
                        chunk.Partial = null;

                        // Drop the failed one so the next read creates a fresh chunk and tries again, and the
                        // untouched ones nobody waits for, which read-ahead creates again.
                        if ((chunk == failed || chunk.Waiters == 0) && _chunks.TryGetValue(chunk.Index, out var current) && current == chunk)
                        {
                            _chunks.Remove(chunk.Index);
                        }
                    }
                }

                if (failed != null)
                {
                    NetworkFailure = last?.Message ?? "download failed";
                    _log("error", "Chunk " + failed.Index + " failed after " + MaxAttempts + " attempts: " + last?.Message);
                    failed.Ready.TrySetException(new System.IO.IOException("Download failed: " + last?.Message, last));
                }

                Wake();
            }
            finally
            {
                cancel.Dispose();
            }
        }

        // Hands a downloaded chunk to readers. False when the cache is closing.
        private bool Complete(Chunk chunk, byte[] buffer, int length)
        {
            TaskCompletionSource<bool> progress;
            lock (_lock)
            {
                chunk.Downloading = false;
                chunk.Partial = null;
                chunk.Cancel = null;
                if (_disposed)
                {
                    return false;
                }

                chunk.Data = buffer;
                chunk.Length = length;
                chunk.LastUsed = ++_useCounter;
                progress = chunk.Progress;
                EvictLocked();
            }

            chunk.Ready.TrySetResult(true);
            progress.TrySetResult(true);
            return true;
        }

        // Publishes newly arrived bytes to reads waiting inside this chunk.
        private void Progressed(Chunk chunk, int received)
        {
            TaskCompletionSource<bool> progress = null;
            lock (_lock)
            {
                chunk.Received = received;
                if (chunk.Waiters > 0)
                {
                    progress = chunk.Progress;
                    chunk.Progress = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            progress?.TrySetResult(true);
        }

        // Debrid CDN links expire; resolve the addon URL again (at most every 10 s).
        private async Task ReResolveAsync(CancellationToken token)
        {
            try
            {
                await _resolving.WaitAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (DateTime.UtcNow - _resolvedAt < TimeSpan.FromSeconds(10))
                {
                    return;
                }

                var probe = await ResolveAsync(_sourceUrl, _log, token);
                if (token.IsCancellationRequested) return;
                _resolvedAt = DateTime.UtcNow;
                if (probe?.FinalUrl != null && probe.AcceptsRanges && probe.Size == Size)
                {
                    _url = probe.FinalUrl;
                }
            }
            finally
            {
                _resolving.Release();
            }
        }

        /// <summary>
        /// Gets why a chunk could not be downloaded at all (null while every download works): the page tells
        /// the viewer the server stopped responding instead of reporting the player's decoding error.
        /// </summary>
        public string NetworkFailure
        {
            get
            {
                var failure = _networkFailure;
                return failure != null && unchecked(Environment.TickCount - _networkFailedAt) < 60000 ? failure : null;
            }

            private set
            {
                _networkFailedAt = Environment.TickCount;
                _networkFailure = value;
            }
        }

        private volatile string _networkFailure;
        private int _networkFailedAt;

        // A debrid CDN server can stop answering in the middle of a film (TorBox servers refused every
        // connection for about an hour). Asking the debrid service for the link again may hand out another
        // server. Once a minute at most: each try is a call against the service's API limits, and every
        // connection stalls at the same moment.
        private async Task ReResolveAfterStallAsync(CancellationToken token)
        {
            try
            {
                await _resolving.WaitAsync(token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (DateTime.UtcNow - _stallResolvedAt < TimeSpan.FromSeconds(60))
                {
                    return;
                }

                _stallResolvedAt = DateTime.UtcNow;
                var oldHost = _url?.Host;
                var probe = await ResolveAsync(_sourceUrl, _log, token);
                if (token.IsCancellationRequested) return;
                _resolvedAt = DateTime.UtcNow;
                if (probe?.FinalUrl != null && probe.AcceptsRanges && probe.Size == Size)
                {
                    _url = probe.FinalUrl;
                    _log(probe.FinalUrl.Host == oldHost ? "warn" : "info", probe.FinalUrl.Host == oldHost
                        ? "Server " + oldHost + " stopped sending; the debrid service still points to it"
                        : "Server " + oldHost + " stopped sending; switched to " + probe.FinalUrl.Host);
                }
                else
                {
                    _log("warn", "Server " + oldHost + " stopped sending; asking for the link again failed");
                }
            }
            finally
            {
                _resolving.Release();
            }
        }

        private DateTime _stallResolvedAt = DateTime.MinValue;

        // The server said too many requests or connections: every connection pauses (Retry-After, else 3 s,
        // at most 30 s). Reduce concurrency once per backoff window, never once per failing worker.
        private void Throttled(ThrottledException ex)
        {
            var pause = ex.RetryAfter ?? TimeSpan.FromSeconds(3);
            if (pause < TimeSpan.FromSeconds(1))
            {
                pause = TimeSpan.FromSeconds(1);
            }
            else if (pause > TimeSpan.FromSeconds(30))
            {
                pause = TimeSpan.FromSeconds(30);
            }

            string note = null;
            lock (_lock)
            {
                var until = DateTime.UtcNow + pause;
                if (until > _throttledUntil)
                {
                    _throttledUntil = until;
                }

                if (DateTime.UtcNow - _lastThrottleCut >= pause)
                {
                    _lastThrottleCut = DateTime.UtcNow;
                    var draining = DateTime.UtcNow - _lastRangeCancellation < TimeSpan.FromSeconds(1);
                    if (_connections == MinConnections && !draining)
                    {
                        _singleConnection = true;
                        _connectionCeiling = MinConnections;
                    }
                    var fewer = string.Empty;
                    // The server may still count a recently cancelled range. Observe
                    // Retry-After, but don't permanently lower an already small pool
                    // on a transient overlap immediately after a seek.
                    if (_connections > MinConnections && (_connections > 3 || !draining))
                    {
                        // For small pools include the urgent worker in the limit.
                        // It can also refill the buffer when the decoder is catching up.
                        var retire = _connections == 4 ? 2 : 1;
                        _connections -= retire;
                        _connectionCeiling = _connections;
                        Interlocked.Add(ref _retiring, retire);
                        fewer = "; connections down to " + _connections;
                    }

                    note = "Server said too many connections (HTTP " + ex.Code + "): pausing " + pause.TotalSeconds.ToString("0") + " s" + fewer;
                }
            }

            if (note != null)
            {
                _log("warn", note);
            }

        }

        private bool TryRetire()
        {
            int retiring;
            while ((retiring = Volatile.Read(ref _retiring)) > 0)
            {
                if (Interlocked.CompareExchange(ref _retiring, retiring - 1, retiring) == retiring)
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class ThrottledException : Exception
        {
            public ThrottledException(int code, TimeSpan? retryAfter)
                : base("HTTP " + code + " (too many connections)")
            {
                Code = code;
                RetryAfter = retryAfter;
            }

            public int Code { get; }

            public TimeSpan? RetryAfter { get; }
        }

        private sealed class LinkExpiredException : Exception
        {
            public LinkExpiredException(string message)
                : base(message)
            {
            }
        }

        private sealed class Chunk
        {
            public Chunk(long index)
            {
                Index = index;
            }

            public long Index { get; }

            public byte[] Data { get; set; }

            public int Length { get; set; }

            public bool Downloading { get; set; }

            public int Waiters { get; set; }

            public long LastUsed { get; set; }

            /// <summary>Gets or sets the buffer being filled while downloading (null otherwise).</summary>
            public byte[] Partial { get; set; }

            /// <summary>Gets or sets how many bytes of <see cref="Partial"/> are filled, from the start.</summary>
            public int Received { get; set; }

            /// <summary>Gets or sets the download's own cancellation (stopped when a seek leaves it behind).</summary>
            public CancellationTokenSource Cancel { get; set; }

            /// <summary>Gets or sets a task completed (and replaced) whenever more bytes arrive.</summary>
            public TaskCompletionSource<bool> Progress { get; set; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource<bool> Ready { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    /// <summary>A read-only random-access view of an <see cref="HttpChunkCache"/>, handed to MediaSource.CreateFromStream.</summary>
    public sealed class BufferedHttpStream : IRandomAccessStream
    {
        private readonly HttpChunkCache _cache;
        private readonly int _id;
        private ulong _position;

        public BufferedHttpStream(HttpChunkCache cache, ulong position, string origin = "page", int parent = 0)
        {
            _cache = cache;
            _position = position;
            _id = cache.RegisterView(origin, position, parent);
        }

        public bool CanRead => true;

        public bool CanWrite => false;

        public ulong Position => _position;

        public ulong Size
        {
            get => (ulong)_cache.Size;
            set => throw new NotSupportedException();
        }

        public IInputStream GetInputStreamAt(ulong position) => new BufferedHttpStream(_cache, position, "GetInputStreamAt", _id);

        public IOutputStream GetOutputStreamAt(ulong position) => throw new NotSupportedException();

        public void Seek(ulong position)
        {
            var distance = (long)position - (long)_position;
            if (Math.Abs(distance) > 16L << 20)
            {
                _cache.LogViewEvent(string.Format("View {0} seek {1} MB -> {2} MB", _id, _position >> 20, position >> 20));
            }

            _position = position;
        }

        public IRandomAccessStream CloneStream() => new BufferedHttpStream(_cache, 0, "CloneStream", _id);

        public IAsyncOperationWithProgress<IBuffer, uint> ReadAsync(IBuffer buffer, uint count, InputStreamOptions options)
        {
            return AsyncInfo.Run<IBuffer, uint>(async (token, progress) =>
            {
                count = Math.Min(count, buffer.Capacity);
                uint total = 0;
                var start = (long)_position;
                var watch = Stopwatch.StartNew();
                var seq = _cache.ReadStarted(_id, start);
                try
                {
                    while (total < count)
                    {
                        var read = await _cache.ReadAsync((long)_position, buffer, total, (int)(count - total), token, _id);
                        if (read <= 0)
                        {
                            break;
                        }

                        total += (uint)read;
                        _position += (ulong)read;

                        // Return what is already in memory rather than holding the player on a later chunk
                        // (a byte stream may return fewer bytes than asked; only 0 means end of file). Only at
                        // a chunk boundary: inside a chunk that is still arriving, keep waiting for the bytes
                        // asked for. A few KB handed back mid-chunk made Media Foundation reject the file
                        // (MF_E_UNSUPPORTED_BYTESTREAM_TYPE) on its first header reads, and fail playback
                        // (MF_E_UNEXPECTED, "couldn't be decoded") on a read right after the file opened.
                        var atChunkEnd = _position % (ulong)HttpChunkCache.ChunkSize == 0;
                        if (options == InputStreamOptions.Partial || (atChunkEnd && !_cache.IsAvailable((long)_position)))
                        {
                            break;
                        }
                    }
                }
                finally
                {
                    _cache.ReadFinished(seq, _id, start, (int)total, (int)watch.ElapsedMilliseconds);
                }

                buffer.Length = total;
                return buffer;
            });
        }

        public IAsyncOperationWithProgress<uint, uint> WriteAsync(IBuffer buffer) => throw new NotSupportedException();

        public IAsyncOperation<bool> FlushAsync() => AsyncInfo.Run(token => Task.FromResult(true));

        // The cache is owned and disposed by the page, not by the views the player creates.
        public void Dispose()
        {
            _cache.LogViewEvent(string.Format("View {0} disposed at {1} MB", _id, _position >> 20));
        }
    }
}
