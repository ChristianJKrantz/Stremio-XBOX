# Xbox development log

## Baseline · v0.2.47

The signed x64 package ran on Xbox in Developer Mode. The 45 shell checks, audio selection suite and local byte verification passed. Live checks covered menu focus, series navigation, caption selection, paused seeks, cancellation and playback ending.

With LIMIT=2, MBPS=5 and COLD_MS=2500 the simulated CDN refused 12 requests after adaptive backoff, down from 156. The first 32 MB at the two seek points took 10.6 and 9.1 seconds. These are local benchmark measurements.

## v0.2.52

The native Y menu saves interface size, seek distance, control timeout, external subtitles and playback statistics. Xbox screenshots verified full-screen layout at 60% and 125%. A paused seek moved from 0:01 to 0:16 with the 15-second option. The original settings were restored after the persistence check.

The controller simulator passed 19 checks and HDMI simulation passed seven. All 51 shell checks and the audio selection suite passed. Session checks include immediate replay, stale menu requests, missing stream links, hung metadata reads and late cancellation.

The cache rejected wrong ranges and recovered from an interrupted transfer. Cached data fell from 76 to 32 MiB during simulated pressure and refilled to 69 MiB. The regular benchmark verified bytes across 231 requests and fetched 32 MiB after each seek in 1.62 and 1.61 seconds.

On Xbox, a 9:56 sample finished with memory at 638–640 MB for the last three and a half minutes on the settings build. Five cancellation checks covered preparation through visible playback. On the small MP4 sample, skipping the restart seek when enough data was available gave starts of 6.59 and 4.53 seconds versus 8.12 and 7.87 seconds in the preceding build. Network speed varied between runs.

## v0.2.55

On Xbox, switching from AAC to Dolby Digital restored the first English caption instead of the selected second one. A private test build played a four-minute MKV fixture with two silent AAC tracks, silent AC-3 5.1 and two identically named SRT tracks. The corrected player preserved the second caption across six alternating codec switches while paused at 0:02. X, Y, B and Menu each restored paused controls when dismissing the panel. Separate checks covered live AAC selection and retaining Off on a paused return to AAC. These tests verify selection and position only. The production package excludes the fixture and passed launch and settings navigation on Xbox.

The audio choice suite also checks duplicate caption identity and reversed download order. Test builds used versions 0.2.53 and 0.2.54.

## v0.2.58

The caption downloader now streams up to 2 MiB per file and cancels requests and retry delays on stop or source replacement. The loopback test accepted the exact limit, rejected one byte over with chunked encoding, and skipped an oversized declared body. With cancellation scheduled at 500 ms, a stalled response stopped at 505 ms and a 10-second retry wait at 518 ms. Video cache pressure testing verified all bytes as the cache moved from 73 to 32 to 68 MiB.

On Xbox, two downloaded English tracks resolved in different orders across sessions. The menu now uses provider order. Four consecutive starts passed order, focus and selection checks. A separate test restored the second downloaded caption after a codec change and confirmed visible text after a seek. The synthetic caption spanned the whole clip, so frame-level timing still needs a timed reference. The signed release passed launch and settings navigation on Xbox.

## v0.2.59

Rapid Y, B, Y, B input with a 105 ms delay left settings open on Xbox. Opening a new native panel now clears the previous Back guard. The same sequence closed settings on the signed build. Four more batches of ten Y/B pairs at 85 ms returned to Home. The controller suite simulated 30, 60 and 120 polls per second and measured 1,500 logical pixels of full-stick travel in one second at each rate. It also covered diagonal limits, long frames and system timer rollover. Physical stick feel still needs a hands-on check.

## v0.2.61

Recent reads are tracked once per chunk. The reduced memory window follows the longest contiguous group, keeping space ahead of the decoder even when another reader is far away. The Windows benchmark now varies data across high offsets and checks crossing 2, 4, 32, 100 and 128 GiB plus the final partial chunk.

- Median time for 8,192 verified cached 4 KiB reads fell from 539 to 80 ms across three runs per build.
- With 100 ms cold latency and a 32 MiB cache, 192 MiB of video at a target 16 MiB/s took 21.0 seconds before adjusting the pressure window and 12.0 seconds afterwards. With a slow cursor 150 MiB behind, the same test improved from 40.1 to 12.0 seconds. Reversing the cursors also completed in 12.0 seconds.
- At default cold latency, 960 MiB with both readers took 60.013 seconds. One 1 MiB video read exceeded 125 ms, peaking at 170 ms. Peak cached data was 32 MiB. The ordinary benchmark verified 238 requests. The signed Xbox build played a short buffered MP4 to completion.

These throughput measurements use generated data on a Windows loopback server. They do not measure Xbox decoding or a remote provider.

## v0.2.65

Xbox reported 11.988 fps for a 23.976 fps HEVC Main 10 MKV. For a single HEVC video track, the player now checks the cached Matroska DefaultDuration before correcting this specific mismatch. It reads at most the first 64 KiB and keeps the reported value if the header is absent, incomplete or inconclusive. Tests cover audio-first metadata, truncation, an unrelated low frame rate and a malformed entry.

An isolated Xbox build played a locally generated 12-second 3840×2160 SDR clip at 104 Mbps with silent AC-3 5.1. The test supplied file ranges from local storage through the cache. The player and HDMI mode both reported 23.976 after correction. All eight paused seeks landed at the requested second. Another run completed 24 backward seeks and finished normally. Memory samples over three minutes ranged from 1,384 to 1,495 MB. Local file playback does not verify network throughput or audible channel mapping.

The public build shows the buffered portion on the timeline and labels the face buttons. A console screenshot confirmed the title was shown once and all controls fit. The player reported three seconds buffered at 0:02 of a five-second sample, then one second near 0:04. Pause and seek intervals are excluded from stall warnings and connection tuning. A malformed seek was rejected before a valid seek succeeded.

## v0.2.66

When two fields asked for focus in quick succession, Xbox restored the first one. The native focus pass now uses the newest request and invalidates pending work on page replacement, playback or backgrounding. The page discards superseded requests and releases the field reference after a reply or timeout. All 56 shell checks passed. On Xbox two temporary search fields changed from one callback on the first field and zero on the second to zero on the first and one on the second. A separate input received all seven test characters via the remote typing bridge and was removed without submitting a form.

## v0.2.68

The player model load and metadata checks share a 3.5-second deadline. A missing poll preserves known episode controls, and manual Next can use the last episode link if state is unavailable. The shell suite reproduced an indefinitely pending load and controls disappearing after a failed lookup. All 65 checks now pass, including stale episode and mid-scroll motion tests.

Motion follows the system by default. The Reduced option persisted after restarting the Xbox app. Verified the browsing interface received the new value after relaunch and restored System. The previous session build also completed buffered sample playback. Episode tests used simulated state to keep personal data unchanged.

## v0.2.69

The seek bar overlapped platform subtitles and the gradient made them hard to read. With a subtitle track selected, the controls now appear at the top and episode cards move above the lower caption area. Xbox screenshots of one-second reference cues showed the expected line at 1.9 and 2.1 seconds. Turning subtitles off restored the bottom controls. This verifies the sampled positions and layout, not frame-level timing across codecs.

## v0.2.70

With simulated 4K30 and 1080p60 modes, a 1080p60 source used to select 4K30. The display manager now prefers 1080p60 in that case and preserves 4K when the source needs it or a suitable rate is available. Tests include a refused 4K60 HDR request, a wide 3840×1080 source, and disabled matching. Xbox retained the Off setting after relaunch. Both Off and On completed a 29.97 fps sample at 2160p59.94. The default On setting was restored.

## v0.2.71

With a 32 MiB cache, a seek into the final 24 MiB of a simulated 128 GiB file left read-ahead at chunk 600. With COLD_MS=100 the read took 5,007 ms before the fix and 1,490–1,666 ms afterward. Run SeekBenchmark with --large --edges to check a footer split across two chunks, a seek into the ending, restart and continuous playback across the tail boundary. The 192 MiB dual-cursor run peaked at 32 MiB cached with no reads over 125 ms. These are local HTTP tests. The signed Xbox build played a separate five-second MP4 to completion.

## v0.2.72

Stream lookup, startup backoff and link refreshes now observe cancellation. SeekBenchmark --cancel alternates stalled headers and stalled bodies, checks that cancelling one reader leaves other readers active, verifies socket closure on disposal and opens a fresh source after cancelling a probe. Three local runs covered 1,152 reads in 48 sessions. Worst shutdown was 31 ms and stalled probes disconnected within 1 ms. On Xbox, Back during a delayed lookup returned an inactive player in 167 ms including remote control and state polling. The next five-second MP4 played to completion without a late error from the cancelled stream.

## v0.2.73

Each playback item now owns its subtitle fallback timer. Only unresolved downloads in the requested language can defer embedded captions. AudioChoiceTests covers duplicate results, mixed languages and a replacement player with the same track labels. Xbox loaded an English SRT while a second language was delayed and completed a five-second MP4. The embedded fallback and timer isolation were checked in desktop tests, not with this MP4.

## v0.2.74

After HTTP 429, workers group consecutive ranges and share the urgent connection when the buffer is low. SeekBenchmark --throttle exercises a two-second Retry-After, the connection ceiling and a subsequent seek. TRACE_RANGES=1 records request offsets and timing on the local server.

Local comparison with PLAY_SECONDS=300, COLD_MS=300, LIMIT=3, MBPS=9 and --large --pressure --dual --reverse. Both builds verified 4,800 MiB against a synthetic 128 GiB file. The paced portion targets 300 seconds. Request totals include the initial boundary seeks.

| Metric | v0.2.73 | v0.2.74 |
| --- | ---: | ---: |
| Elapsed seconds | 1,277.024 | 305.677 |
| Reads above 125 ms | 4,515 | 72 |
| Worst read in ms | 824 | 280 |
| Requests | 4,880 | 481 |
| Refused | 10 | 9 |
| Peak cached MiB | 32 | 32 |

Xbox checks used a separate five-second MP4. Back cancelled a delayed startup, four alternating seeks reached their targets after playback began, and repeated sessions returned to Home. Sampled playback memory varied from 923 to 1,150 MB. This short test cannot rule out long-session leaks. The simulation still missed the playback target by 5.7 seconds.

## v0.2.76

The native menus send UI Automation notifications for highlighted rows. Background caption arrivals and repeated presses at a list boundary stay quiet. Xbox testing covered all seven settings, repeated 48-press sequences, switching between AAC Stereo and English captions, and returning to Off. The internal v0.2.75 build rebuilt all settings rows. Updating only the affected rows changed median remote command time from 1,098 to 1,074 ms over three sequences each. These measurements include transport and cannot establish a perceptible speedup. No audible Narrator check was performed.

The cache now reserves one extra MiB for a secondary reader after consecutive reads reach halfway through a chunk outside the primary window. The memory test checks that an isolated probe does not trigger this behavior while the primary reader is active.

The v0.2.74 five-minute simulation was repeated with separate timing for each reader. Every byte was verified and both runs peaked at 32 MiB of completed chunks. The shorter secondary waits came at the cost of more primary reads above 125 ms. The benchmark reads the two positions serially, so these figures do not measure actual video stalls.

| Metric | v0.2.74 rerun | v0.2.76 |
| --- | ---: | ---: |
| Elapsed seconds | 305.907 | 305.884 |
| Secondary read time in seconds | 23.417 | 1.374 |
| Primary reads above 125 ms | 69 | 103 |
| Worst primary read in ms | 283 | 282 |
| Maximum lag in ms | 6,656 | 6,103 |
| Requests / refusals | 481 / 9 | 482 / 9 |

## v0.2.79

The cache counts the urgent worker toward a small connection pool, waits for the latest Retry-After deadline and groups reads near the end of a full pressure window. The benchmark now supports independently paced readers with --parallel. Versions 0.2.77 and 0.2.78 were internal test builds.

During rapid seeks, traces showed a worker could stop taking work during cancellation of an active range. A seek now allows the current partial read up to 150 ms to return, discarding its data if obsolete. Closing playback still cancels immediately. In six instrumented 256 MiB runs, two earlier runs took 17.238 and 34.463 seconds against a 16-second target. All six revised runs finished within 26 ms of target. The --handoff test interrupts 16 alternating active and stalled transfers with one regular worker, then checks that speculative data arrives and verifies its contents.

Xbox checks used a five-second MP4 and a delayed startup request. Back returned to idle in 132 ms including remote polling. Eight alternating seeks reached one and three seconds. The paused track menu retained focus across audio and subtitle columns. Throttling and worker recovery were exercised on the local HTTP server.

With LIMIT=3, MBPS=9, COLD_MS=300 and PLAY_SECONDS=300, run SeekBenchmark with --large --pressure --parallel --reverse. Both local runs verified 4,800 MiB of video and 600 independent secondary blocks. The revised build used more requests to keep pace. Eight blocks still missed their nominal deadlines. These are reader timings, not dropped-frame measurements.

| Metric | v0.2.76 | v0.2.79 |
| --- | ---: | ---: |
| Elapsed seconds | 305.344 | 300.003 |
| Video reads above 125 ms | 101 | 0 |
| Worst video read in ms | 295 | 110 |
| Maximum lag in ms | 5,656 | 187 |
| Requests / refusals | 471 / 9 | 756 / 8 |
| Peak cached MiB | 32 | 32 |

### Xbox Series X endurance check

The signed v0.2.79 build played a five-minute synthetic 104 Mbps HEVC Main10 MKV over LAN at 3840×2160 and 23.976 Hz. The server delivered 3,901,838,536 bytes in 314 GET requests. Playback reached the end with no logged stalls or rebuffer events. Memory settled around 2,280–2,296 MiB of 3,328 MiB. Prebuffering took 7.0 seconds, followed by 1.1 seconds of muted playback and a 3.5-second restart seek. The SDR clip has a silent six-channel AC3 track. This run cannot establish HDR, audible output or dropped frames.

Disabling the restart seek on the same build reduced initial buffering to 1.5 seconds on a faster transfer, but memory reached 2,995 MiB shortly after one minute. Playback advanced only 2.3 seconds in one five-second interval. Seeks to 180, 35 and 250 seconds each failed to advance within 20 seconds. Four High notifications were followed by allocation failures and process exit. Keep automatic restart enabled.

## v0.2.80

The cache checks memory every five seconds during playback and on system memory notifications. It trims at 80% usage or a system warning and waits until usage falls below 60% before expanding again. A regression test replays the pressure and partial recovery readings, verifies forced background trimming, then checks recovery and data integrity.

The muted startup seek returns to the requested position and skips the forward jump near the end. Cache diagnostics show transferred MiB including repeated ranges, resident chunks, estimated contiguous buffer time and cumulative read waits. The OS download percentage applies only to direct playback.

On Series X with automatic restart, the same synthetic clip advanced one second past targets of 180, 35 and 250 seconds after 4.74, 2.97 and 4.27 seconds respectively, including remote polling. This is a different startup mode from the failing diagnostic run above. At 4:31 the cache held 32 chunks at 2,810 MiB app usage. At 4:57 it still held 32 at 2,520 MiB. Playback paused near the end for about 19 seconds before completing. A repeat with only the seek to 250 seconds advanced past the target in 3.79 seconds and finished normally. Transfer rates around 93–102 Mbps were below the clip average during parts of both runs.

## v0.2.81–82

The buffer gauge and pace log now account for the leading reader. With restart disabled on v0.2.80 a decoder read could wait 170–250 MiB beyond the trailing position while statistics showed over ten seconds buffered. The local benchmark checks two reads 50 MiB apart and clears the second position on seek. Prebuffering and connection scheduling still use the original window.

Trusted pointer input releases controller focus and cancels pending keyboard replies. The next navigation action returns control to the gamepad. Four new shell checks cover synthetic presses, delayed keyboard replies, focus styling and activating the clicked button. All 69 checks passed.

An open subtitle menu refreshes its checkmark after the initial audio decision, the downloaded caption timeout and the automatic switch to embedded captions. The focused track stays selected for navigation.

On Series X the v0.2.81 candidate completed the five-minute synthetic 104 Mbps 4K clip in five minutes from the end of startup. There were no logged pace stalls, rebuffer starts or errors. Memory stayed between 2,305 and 2,321 MiB in the second half. The server delivered 3,901,838,536 bytes in 310 requests.

With a 40-second synthetic MKV and an external English SRT, v0.2.81 left the checkmark on the external track after switching to embedded captions. The signed v0.2.82 package moved the checkmark to Embedded while focus stayed on Off. A second playback with Off chosen manually stayed off after all 498 chunks were cached.

## v0.2.83

Each worker now allocates a partial chunk only when its response body reaches that chunk. The remaining range stays reserved for scheduling and cancellation without holding a byte array per chunk. Retries reuse the unfinished array. The status log reports partial and completed chunks separately.

With six read-ahead workers, COLD_MS=100 and the default 25 MiB/s per connection, the new `--allocations` check sampled every 10 ms until 160 MiB was available. Peak unfinished buffers fell from 78 MiB in the baseline to 6 MiB in four runs. Elapsed time was 2,428 ms before and 2,376–2,478 ms after. These figures exclude complete chunks, pooled buffers and decoder allocations.

A separate 128 GiB simulation at LIMIT=3, COLD_MS=300 and MBPS=9 verified 960 MiB and 120 independent secondary reads in 60 seconds. Peak completed cache size was 32 MiB. One primary read took 128 ms and peak lag was 189 ms. The cancellation, throttling, interrupted transfer, seek handoff, memory, tail, subtitle, small-read, audio, display, gamepad and 69 shell checks passed.

The signed Series X build advanced one second beyond 180, 35 and 250 seconds in 4.04, 2.84 and 3.66 seconds including remote polling. Status samples showed 8, 8 and 5 partial chunks. App memory was 2,381 MiB at 4:30. One five-second interval advanced 4.4 seconds. Playback ended normally with no rebuffer event or error. Throughput exceeded the earlier run, so this does not isolate the cause of the intermittent end delay.

## v0.2.84

To reproduce the end delay, cap the aggregate HTTP body rate at 12,000,000 bytes/s across all connections. Start the five-minute 104 Mbps fixture with normal settings. At 45 seconds seek to 180, 35 and 250 seconds, waiting for the position to advance by a second and then six more seconds between jumps. Keep the final segment playing until MediaEnded.

The v0.2.83 baseline advanced past those targets in 3.89, 2.06 and 3.89 seconds. Memory pressure near 4:36 cut the cache to 32 MiB while reads were about 65 MiB apart. The read-ahead position jumped repeatedly between the two readers. The final 50 seconds took about 86 seconds including a hold at 4:58 for at least 15 seconds. Eleven five-second intervals triggered pace warnings. No buffering event fired.

Large caches now shrink in stages. A regression test keeps both readers buffered through an early trim, applies a tighter budget and checks full recovery. The 32 MiB limit still applies in the background, on a system warning or when trimming with less than 512 MiB free.

Read statistics now retain only views with completed reads in the current reporting interval. The new `--views` check failed on v0.2.83 and passed on the candidate with 10,000 independent stream clones and a read crossing the interval boundary.

The v0.2.84 repeat reached the same targets in 3.90, 2.05 and 3.86 seconds. Both builds reported 909 MiB transferred after the second jump and 1,251 MiB at 4:32. The candidate kept 160 completed chunks at 4:59. The final segment took about 72 seconds with six pace warnings. Server bytes fell from 1,807,919,503 to 1,667,410,319, while requests increased from 799 to 873. The final hold lasted about 16 seconds with all remaining bytes cached and no downloads pending. The staged trim helped the preceding slowdown in this comparison. It did not resolve the final hold.

On a separate 40-second 4K fixture, the LAN server stopped sending video bytes for 13 seconds after 256 MiB. Six workers reported 10-second timeouts. Playback slowed, recovered without manual input and reached MediaEnded after 47 seconds of wall time.

## v0.2.85

Remuxing the five-minute clip to fast-start MP4 with stream copy preserved the last decoded video and audio timestamps (300.067 and 299.968 seconds). With the same 96 Mbps cap, v0.2.84 finished MP4 playback without the final hold seen on MKV. Its first seek still took 15.97 seconds to advance one second past 180. The next two took 2.00 and 6.27 seconds. The decoder requested bytes near the previous position immediately after the first seek. The cache anchored read-ahead there for three seconds before following the new read.

For up to one second after an explicit seek, reads within four chunks of the old decoder position are served without consuming the pending jump. The large-file edge test reproduces two such reads followed by a jump to 600 MiB. It failed before this change. The loading screen also shows an estimate of buffered video once per second during longer starts.

Under the same MP4 cap, v0.2.85 moved the read window directly from chunk 594 to 2220. It reached the three targets plus one second in 7.21, 1.92 and 6.39 seconds. This is a single comparison. Playback buffered briefly near 4:34 and finished normally. Xbox loading-state samples showed about 3, 5, 6, 8, 10 and 11 seconds ready during startup. Local checks also cover nearby seeks after the grace period and immediate handling of internal startup probes.

The capped MKV comparison took 3.89, 1.81 and 3.71 seconds for the same seeks. Playback again held near 4:59 for about 15 seconds with no downloads pending. MediaEnded fired without intervention. The two containers differ in buffering behavior even with identical encoded streams.

## v0.2.86

When automatic playback was disabled at startup, losing the settings response at the end of the episode incorrectly opened the next episode's stream list. The shell now keeps that choice for the session and still sends Ended and Unload. Manual Next reads the next episode without waiting for the autoplay preference. The missing-settings test reproduced the original failure. All 77 shell checks passed after the fix.

On Series X the signed package returned to Home in four consecutive sessions with a 12-second synthetic MP4. Two played through, one stopped with Back, and one used Right and A to seek to 0:11 before ending. The profile and next-episode checks ran in the isolated shell harness.

In a separate v0.2.85 capped MKV test, Pause at 4:59 blocked the command response for about 14 seconds. Resuming then reached MediaEnded. Do not automate a pause cycle as a workaround.

## v0.2.87

With the 96 Mbps cap and the same three seeks, a five-minute MKV with the original HEVC video and silent six-channel AAC in place of AC3 also delayed MediaEnded. The v0.2.86 clock advanced to 5:16 while the duration remained 5:00. The player now bounds displayed and saved times to the known duration and calculates rewind from there. Raw pace logs still show decoder time. The timeline test covers a ten-second rewind from this overrun, short videos, negative positions and unknown durations.

Video and subtitle downloads now read both numeric and dated Retry-After values within their existing wait limits. A simulated server ten minutes behind the device requested three seconds. The subtitle request previously retried after 1.51 seconds and now waited 3.02 seconds. The local connection test also checks a dated four-second HTTP 429. On Series X the test server received a subtitle retry after 4.017 seconds and the external track loaded before playback ended.

On the signed v0.2.87 package the AAC test reached one second past the three seek targets in 3.84, 2.00 and 3.14 seconds. Five consecutive remote samples showed 5:00 of 5:00 as the raw decoder clock reached 5:11. MediaEnded fired without intervention. The hold remains reproducible with either audio format. Library writes were not tested against a personal account.

## v0.2.88

The shell rechecks whether a field can still receive text and whether it belongs to the current dialog before handling a native keyboard reply. A separate suggestions dropdown can still use its search field. The 80 shell checks include a dialog opening after the focus request, an input inside that dialog and a text field changed to a checkbox.

An Xbox WebView probe used a temporary search input with an instrumented focus method and added a dialog before the native reply arrived. The focus method ran behind the dialog on v0.2.87 and stayed untouched on the signed v0.2.88 package. This checks the focus callback without entering text or interacting with a personal account.

The capped AAC test also compared pausing before the last seek, waiting 12 seconds at 4:10 and resuming. The cache had about six seconds ready before resuming. Playback then kept pace and ended without the previous hold. This is a diagnostic experiment only. The app does not insert a pause during seeks.

Two further capped runs on v0.2.88 paused before seeking to 4:10. With five seconds of additional waiting after the seek, 37 MiB was ready shortly before resuming and playback ended normally. With no additional wait, the buffer was empty shortly after resuming and decoder time reached 5:15 before MediaEnded. The former run held 993 completed chunks near the end and the latter held 160. These single runs do not isolate memory trimming from the effect of extra buffering.

## v0.2.90

Subtitle changes now validate the target, skip unchanged modes and attempt to restore the previous presentation modes if a platform write fails. Automatic selection and restoration only record success after the switch succeeds. Desktop checks include a setter throwing after mutation, invalid targets and unrelated metadata. The Xbox menu followed downloaded captions through Off, embedded, downloaded and embedded again. All 80 shell checks passed.

The private 0.2.89 trial limited read-ahead to 384 MiB on a 96 Mbps link with a 104 Mbps 4K MKV. Playback advanced one second past the 180, 35 and 250 second targets in 4.0, 1.9 and 3.2 seconds. Memory pressure still reduced 609 completed chunks to 160 at 4:49. Playback ended about 16 seconds late. Keep the 768 MiB ceiling and log budget transitions. This trial did not isolate memory pressure from network starvation.

## v0.2.91

The audio panel now refreshes when the audio list changes during playback. Audio and subtitle menu actions resolve the selected track by identity and report failure if it disappears. Desktop tests cover reordered tracks with identical labels and removal of the chosen track.

On Xbox, a silent three-track MKV remained paused at 0:12 through AAC to Dolby Digital, a live change between two Dolby Digital tracks and a return to AAC. The first reopen preserved embedded captions and the last preserved downloaded captions. This checks selection and position, not receiver output.

On v0.2.90 the five-minute MKV trial at 96 Mbps with the final seek region served at 116 Mbps resumed one second past the targets in 4.1, 2.3 and 3.3 seconds. Waited reads stopped increasing around 4:24. The cache retained 993 completed chunks at 4:34 and playback ended on time without a recorded trim. Both bandwidth and memory behavior changed.

With no seeks at 96 Mbps, the same clip finished normally on v0.2.91 despite 6,800 waited reads. At 4:54, the cache held 993 completed chunks and memory use was 2,236 of 3,328 MiB. A slower link alone did not reproduce the end delay in this trial.

## v0.2.92

When a download fills the cache and only one chunk must go, find the least recently used eligible chunk in one pass. Bulk trims retain the sorted path. The pinned tail, active window, secondary cursor and waiting reader protections remain unchanged.

A desktop microbenchmark filled 994 entries with a playhead at chunk 1024, restored the oldest entry after each eviction and checked which key was removed. Four runs of 5,000 single-slot evictions took 388, 324, 285 and 320 ms before the change and 99, 76, 107 and 94 ms afterward. Generation 0 collections fell from 13–14 per run to zero. Separate checks covered a waiting reader and a six-entry trim with protected window entries. These timings include test overhead and do not measure Xbox frame rate.

The 75-second local concurrent read test verified 1,200 MiB under a 32 MiB cache limit. The primary reader peaked at 116 ms. The secondary reader completed 150 blocks with nine late blocks and a maximum lag of 178 ms. The server refused seven requests before backoff. All 80 shell checks passed.

On Xbox at 96 Mbps, the three MKV seeks resumed one second beyond the targets in 3.94, 1.85 and 3.33 seconds. At 4:33 the cache reduced to 160 chunks. At 4:55 playback stopped advancing for about 16 seconds with 36 MiB buffered and no more downloads. Playback then advanced to the end. Preserve the last frames and wait for MediaEnded.

Raising the final region to 116 Mbps on the same build gave 4.01, 1.86 and 2.99 seconds to advance beyond the seek targets. Waited reads held at 3,551 from 4:18, the cache held 993 chunks at 4:33 and the clip finished on time.

## v0.2.93

B cancels a pending D-pad or trigger seek while the preview is on screen. The controller hint changes to Cancel. Progress sent to the page uses the player position during preview. A committed seek still requests a prompt progress update.

On Xbox v0.2.92, Right then B after 220 ms exited a paused clip at 0:01. With v0.2.93 the same input stayed paused at 0:01. Repeated forward and backward cancellations also preserved position. A normal seek committed to 0:11, a cancelled rewind stayed there and B stopped playback. During playback, Right twice then B left the clip playing at 0:03. Right then A committed the jump and playback ended normally. Only the two committed seeks appeared in the logs. These tests used an unlinked synthetic clip.

In another v0.2.92 trial at 96 Mbps, pausing before the final long seek and waiting three seconds plus remote command overhead took 5.02 seconds through resume and 6.18 seconds to advance a second past the target. The clip ended normally with 993 cached chunks and 5,562 waited reads. No fixed seek delay was added.

## v0.2.94

Opening Audio & Subtitles cancels an unconfirmed seek. The same cancellation runs on background entry, audio reopen and teardown. Reopening uses the actual playback position. Background entry still needs a physical Home-button check.

With a paused, unlinked 12-second clip, Right then X after 220 ms moved the player from 0:01 to 0:11 behind the subtitle panel on v0.2.93. It stayed at 0:01 on v0.2.94. All six Xbox sequences in tests/SeekPreview.ps1 passed using remote controller input. A subsequent deliberate seek landed at 0:11 and a cancelled rewind stayed there. All 80 shell tests passed.

To repeat the panel checks, pause an unlinked, seekable test clip with audio between its start and end. Close any panels and run `./tests/SeekPreview.ps1 -Xbox <console> -TestTitle '<exact test clip title>'`. The script requires the configured remote connection.

## v0.2.96

The private 0.2.95 trial showed that the Xbox player can report Playing while its position stays at 0:29 and range reads retry. The app now shows Buffering when a decoder read is waiting and the sampled position has stayed unchanged for at least two seconds during playback. Progress, pause and loss of the wait clear the indicator. The explicit platform Buffering state uses the last playback choice for controls and audio reopen.

On Xbox, two interrupted seeks into a 40-second synthetic MKV showed Buffering at 0:29 while the platform reported Playing. In one run Menu paused playback and the indicator cleared. After the data arrived, the clip stayed paused until resumed and then reached 0:31. In the other run playback recovered automatically to 0:31 with no indicator. The explicit platform Buffering state was covered by desktop tests. The Xbox did not report it during these interruptions.

Tests covered clock movement, timer wrap, paused and playing seeks, and clearing waiting readers across 384 cancelled reads in 16 sessions. All 80 shell checks passed.

## v0.2.97

After Ended or Next, the current session stays alive briefly while the shell checks the next episode. Queued progress and stop events no longer overwrite the final position during this lookup. Stop still cancels navigation. The delayed history fallback now checks its owning session before leaving a player URL, so it cannot redirect a retry of the same stream.

The isolated shell tests reproduced a late TimeChanged after Ended, a stale stop position after Next, and an old history callback interrupting the next subtitle request before it started. All 83 checks passed twice after the fix. On Xbox the same unlinked 12-second clip returned to Home four times after cancellation while opening, stop at 0:01, seek to 0:11 and end, and uninterrupted playback. These checks did not write to a signed-in library.

## v0.2.98

External subtitles Off now skips provider lookups and bundled external files before the native player starts. The title country lookup remains available for audio selection. Each playback session owns its active subtitle and title requests. Closing the session aborts both pending headers and response bodies without affecting a newer session.

Two isolated regressions reproduced unnecessary provider requests while disabled and three outstanding requests after cancellation. All 87 shell checks passed after the fixes. On Xbox a synthetic MKV showed only Off and its embedded track with external subtitles disabled. Restoring On added the stream caption and produced one external SRT request across both playbacks. The provider and country lookups were tested with simulated endpoints.

## v0.2.99

Subtitle ranking uses the current player settings once the parallel lookups finish. Regional preferences take priority over base-language fallbacks. Equivalent language tags share the three-track allowance before the 20-track limit. Invalid manifest filters are skipped, and malformed language fields cannot discard other results from a working add-on.

The isolated tests reproduced three failures on v0.2.98, including a preparation screen stranded by an invalid manifest. All 91 shell checks passed after the changes, including a Brazilian Portuguese preference and a stale local profile. On Xbox an unlinked clip with eight local SRT files requested three English and three French variants. The menu showed six tracks and retained the selected French track after reopening.

## v0.2.100

Automatic selection now compares external captions in request order. During startup an earlier pending match may take priority, but playback never waits on a new caption timer. Once startup finishes, the best available track can be used immediately.

On Xbox a French-audio MKV with three English SRT files and a two-second delay on the first file selected track 2 on v0.2.99 and track 1 on v0.2.100. A short clip with an 11-second delay started with a ready fallback. Selecting another caption before the delayed file arrived preserved selection and focus as the menu reordered. Desktop checks cover earlier matching languages, unrelated downloads and completed requests. All 91 shell checks passed.

## v0.2.101

When an audio format change reopens the player, cached caption files go to the front of the attachment queue. Menu order and track identities remain unchanged. Fully cached files skip the muted playback step used to reposition network reads during resume. A desktop test covers a short final chunk and the large-file edge test rejects a cached tail as evidence of a complete file.

On Xbox, two failed providers delayed their second responses by 12 seconds. On v0.2.100 the selected cached subtitle was missing at 3.7 and 6.3 seconds and present at 16.8 seconds. The paused clock moved from 0:01 to 0:03. On v0.2.101 the caption was active by the first check at 1.1 seconds in both directions between AAC and Dolby Digital. The reverse switch stayed paused at 0:06 through the 14.2-second check, then resumed and finished normally. The server received one request for the working caption across all three playback items. The silent fixture verifies player state only.

## v0.2.105

Switching audio formats while paused no longer briefly plays muted video to reposition read-ahead. When the reopened decoder reads both the file header and the restored position, the cache follows the newer read closer to the saved window. If the decoder has not read the seek target yet, the cache uses its previous window.

On v0.2.101 a partially cached 40-second 4K MKV moved from 0:03 to 0:04 during a paused switch. Private builds 102–104 eliminated the drift and exposed stale header reads. On a five-minute 3.91 GB 4K MKV at 120 Mbps, reopening at 4:56 left read-ahead near chunk 10 despite a decoder read at 3684. On v0.2.105 the same switches buffered at chunks 3684 and 3682. Both retained 4:56. A switch at 2:30 buffered at chunk 1870 and resumed to 2:40 after ten seconds. A subsequent switch during playback returned to English AAC and continued playing. At 4:54 the app used 2,250 of 3,328 MiB and the player ended on time. The synthetic audio was silent.

Run `./tests/PausedAudioSwitch.ps1 -Xbox <console> -TestTitle '<exact title>' -Direction down` on a paused unlinked clip with a distinct next audio row. Use `up` for the previous row. The test checks audio, pause and the displayed time twice. Desktop coverage in `--large --edges` includes missing, stale and newer decoder reads. All 91 shell checks passed.

## v0.2.106

Remote state returns native playback details when the WebView takes longer than one second. A second poll reports the pending request without sending another script. On idle Xbox Home, tests/RemoteState.ps1 delayed one response by 2.4 seconds. Native status returned in 1,029 ms and the next poll took 35 ms. The next request after recovery returned the current route. All 91 shell checks passed.

A 96 Mbps run of the five-minute 4K MKV on v0.2.105 reached the end normally after jumps to 180, 35 and 250 seconds. With a manual pause around the last jump, resume was requested at 4.03 seconds and playback reached 251 seconds after 5.16 seconds. There were 5,343 delayed reads. No automatic pause was added.

SeekBenchmark --cancel-stress passed 24,000 reads over 1,000 cache lifetimes with a worst shutdown of 32 ms. Separate fresh processes intermittently missed the three-second socket deadline after a partial response. In two traced failures both workers exited but the server observed only one of two disconnects. Keep the original deadline and run both cold and repeated tests.

## v0.2.107

Cancelling a range request while its headers arrived could leave a WinRT connection open after the workers exited. In a controlled local run five sockets stayed open past 12 seconds. Pending headers now have up to 60 ms to finish so the response can be disposed. Player reads still cancel immediately.

SeekBenchmark --cancel-headers releases partial responses at varying offsets around disposal. The previous code missed the three-second deadline on round six. Four runs of 300 sessions passed with the change (28,800 cancelled reads, 32 ms worst shutdown). The separate --cancel-stress run passed 24,000 cancellations including withheld headers with a 105 ms worst shutdown. Ten fresh --cancel runs, the full regression suite and 91 shell checks passed.

On Xbox, three starts against a stalled server followed by Back closed all 22 stalled transfers within 179 ms of sending the command. Early exit, exit during playback, controller seek and natural completion returned to Home on an unlinked MP4.

At 96 Mbps with the 4K MKV, playback passed the 180, 35 and 250 second targets in 3.82, 1.81 and 3.11 seconds respectively. Cache trims to 160 and 32 MiB preceded a hold near 4:57 with 12,260 waited reads. The decoder resumed and ended naturally. The cause of the hold is still open.

## v0.2.110

Large forward seeks into the last minute of high-bitrate MKV playback can briefly build a reserve on a slower connection. The player estimates the shortfall using a recent throughput sample and caps the reserve at 40 MiB or about 3.4 seconds. It skips paused, short, cached and backward seeks. Cancellation and the existing memory pressure limits remain active. Controller and diagnostic seeks use the same decision. Versions 108 and 109 were private test builds.

On the five-minute 4K fixture at a 96 Mbps cap, the first controlled trial built 24 MiB in 3.40 seconds. Time to pass 4:10 increased from 3.11 to 4.99 seconds. The previous 16-second hold near the end did not recur. Waited reads at 4:55 fell from 11,532 to 4,283 and HTTP requests from 891 to 343. On the release candidate, seven simulated right-trigger presses landed near 4:12 and built 24 MiB in 3.41 seconds. The clip again finished naturally with 4,918 waited reads at 4:55 and 334 requests. Playback still ran below real time in some intervals. These are synthetic measurements and do not establish performance on every stream.

A faster run measured 113–127 Mbps before seeking. It skipped the reserve, advanced past 4:10 in 3.57 seconds and finished naturally.

SeekBenchmark --reserve covers threshold decisions, stale samples, a cold reserve, a cached read, the wait indicator and cancellation. One desktop stress run failed to reach the simulated server stall before cancellation. Two subsequent 1,000-session runs passed with the original timeout. Added round and reader diagnostics for recurrence. Header races, recovery, throttling, handoffs, subtitles, audio, controller, display and 91 shell checks passed.

## v0.2.111

The player now calculates the late seek reserve at the first eligible decoder read. It uses the bytes remaining at that offset and the recent network sample. The limits on time, memory, seek distance and sample age are unchanged.

Two silent five-minute 4K HEVC fixtures varied the frame timing to change bytes per second. On Xbox at 96 Mbps, the first clip averaged 87.2 Mbps but rose to 103.5 Mbps in its final minute. With a jump from about 0:25 to 4:10, v0.2.110 skipped the reserve and took 72 seconds from seek to end. The new build buffered 24 MiB in 3.40 seconds. Time to advance past 4:10 rose from 3.27 to 5.05 seconds, but time to finish fell to 61 seconds. Waited reads fell from 10,567 to 3,504 and requests from 733 to 207. A brief slowdown remained near 4:54.

The second clip averaged 96.9 Mbps with a lighter ending near 69 Mbps. It skipped the reserve and advanced past 4:10 in 2.98 seconds. The decoder completed naturally and the waited read count stayed at 1,087 from 4:12 onward. The local reserve tests, network and cancellation suites, audio, gamepad, display tests and all 91 shell checks passed.

## v0.2.113

When a recent sample suggests the connection can keep up with a high-bitrate MKV ending, the first cold forward jump can now trigger one follow-up check. After a second of data, both a measured shortfall and at least 32 delayed reads are required. Any reserve uses the time left in the original 3.4-second allowance. The check expires on subsequent seeks or a late sample. Tests cover timer wrap, unrelated reads, invalid targets, insufficient samples, an adequate connection and a sudden drop.

On the Xbox 4K ramp fixture, the server reduced bandwidth to 96 Mbps at the jump to 4:10. Version 111 took 3.73 seconds to pass the target and 75 seconds to finish, including a hold at 4:57. Private build 112 and the release candidate finished in 58 and 57 seconds respectively. On 113, the player built 18 MiB in 2.19 seconds after detecting the drop. Advancing past the target took 5.28 seconds. A steady fast connection skipped the reserve, passed the target in 3.32 seconds and finished in 52 seconds. Timing comes from player telemetry, without frame capture.

One launch of private build 112 timed out after installation. Relaunch succeeded and 113 started normally. The full desktop suite passed, including 1,000 shutdown sessions, 300 header race sessions and 91 shell checks.

## v0.2.115

Downloaded subtitles are identified by the track resolved for the current playback item. Embedded tracks with the same title keep their own language and source. Audio switches use separate restoration keys for embedded and downloaded captions. Version 114 was a private test build.

On Xbox, a Spanish track titled "en (stream)" and an English download both appeared as English downloads on 113. Version 115 showed English from the stream and Spanish in the file. A French download arriving five seconds late left the English selection intact. tests/CaptionIdentity.ps1 passed at 0:00 and 0:05, switching AAC to Dolby Digital with the English download selected and back with Spanish selected. Captures at 0:03 showed the distinct expected text for each source. The local audio and caption tests, network regressions, gamepad and display tests and 91 shell checks passed.

## Remaining work

- Check audio reopen during a platform-reported Buffering state on Xbox when reproducible.

- Compare the constrained final seek with and without a trim under controlled memory conditions. Preserve the emergency trim and avoid adding a fixed delay to routine seeks.

- Check the late seek reserve with long keyframe intervals and repeated bandwidth changes. Avoid forcing completion while the decoder may still have frames to present.

- Test longer high-bitrate playback and audible multi-track transitions with suitable media.
- Exercise the on-screen keyboard, physical controller handoff and background recovery on hardware.
- Evaluate timing adjustments for external text captions and confirm cue timing after seeks and audio changes.
- Continue testing connection recovery with constrained and interrupted sources.
- Check native menu announcements with Narrator enabled and compare simulated reader delays with video stalls on hardware.

## Hardware checks

Verify HDR10, Dolby Vision Profile 5, surround output, physical controller feel and sleep recovery with a compatible display, receiver and console. Keep account changes and personal playback outside automated tests.
