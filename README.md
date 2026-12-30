<div align="center">

# Stremio-XBOX

### Stremio on Xbox, the way your TV and soundbar were meant to play it.

**4K · HDR10 · Dolby Vision · Dolby Atmos · Adaptive buffering for large remuxes**

[![Xbox Series X|S](https://img.shields.io/badge/Xbox-Series%20X%7CS-107C10?style=for-the-badge&logo=xbox&logoColor=white)](#-install)
[![Dev Mode](https://img.shields.io/badge/Dev%20Mode-UWP-5C2D91?style=for-the-badge)](#-install)
[![Dolby Vision](https://img.shields.io/badge/Dolby%20Vision-P5-000000?style=for-the-badge&logo=dolby&logoColor=white)](#-features)
[![Dolby Atmos](https://img.shields.io/badge/Dolby-Atmos-000000?style=for-the-badge&logo=dolby&logoColor=white)](#-features)
[![License](https://img.shields.io/badge/License-GPL--2.0-blue?style=for-the-badge)](LICENSE)

[Features](#-features) · [Controls](#-controls) · [Install](#-install) · [Limitations](#%EF%B8%8F-known-limitations)

**No streaming server. No PC. Just the XBOX.**

</div>

---

Stremio Web in a controller-first Xbox app. Direct streams (debrid links like TorBox via AIOStreams)
use the Xbox media player. Available video and audio modes depend on the file, the console settings and the connected display or receiver.

> Unofficial. Not affiliated with or endorsed by Stremio.

<div align="center">

## ✨ Features

</div>

<table>
<tr>
<td width="50%" valign="top">

**🎬 Native player**<br>
Hardware decoding with automatic display mode selection for compatible TVs, including 4K and refresh rate matching.

</td>
<td width="50%" valign="top">

**🌈 HDR10 & Dolby Vision (Profile 5)**<br>
The app requests a compatible HDR mode when the source and display support it. Profile 7 or 8 files can fall back to HDR10 when they include a compatible base layer.

</td>
</tr>
<tr>
<td width="50%" valign="top">

**🔊 Dolby Atmos, DD+, AC3**<br>
Select a compatible audio track during playback. The Xbox and receiver determine the final output format.

</td>
<td width="50%" valign="top">

**🚀 Custom read buffer**<br>
Up to 768 MiB of read-ahead for large remuxes. The app adjusts its connection count to server limits and trims the cache when memory runs low.

</td>
</tr>
<tr>
<td width="50%" valign="top">

**💬 Subtitles & audio tracks**<br>
Embedded and addon subtitles. Switch language or track mid-play.

</td>
<td width="50%" valign="top">

**🎮 Made for the controller**<br>
Full D-pad navigation, B to go back, a built-in cursor for the hard-to-reach bits, and the Xbox keyboard for sign-in and search.

</td>
</tr>
<tr>
<td width="50%" valign="top">

**⏯️ Continue Watching & resume**<br>
The native player reports to Stremio like its own player: picks up where you left off, updates Continue Watching and watched marks, and syncs them to your Stremio account.

</td>
<td width="50%" valign="top">

**⏭️ Next episode**<br>
An Up Next card near the end of an episode. With Stremio's binge watching on, the next episode starts by itself on the same addon's stream.

</td>
</tr>
<tr>
<td width="50%" valign="top">

**📺 Feels like an app**<br>
Show and episode titles over the title's backdrop, a loading screen the moment you pick a stream, audio and subtitle menus, the best audio track in English (or the original language with English subtitles for foreign titles), subtitles in your Stremio language, and the Xbox media remote. Browsing glides: the page eases along with the highlight and keeps the current row at the same height, and the highlighted poster grows slightly. The player fades its bar, Skip Intro / Up Next cards and Audio & Subtitles overlay in and out.

</td>
<td width="50%" valign="top">

**🛟 Recovers by itself**<br>
A friendly screen with retry when the Xbox is offline, an automatic reload if the page crashes, and a message (not a debug log) when a stream won't play.

</td>
</tr>
</table>

**Formats:** MKV, MP4 · HEVC, H.264 · E-AC3 (Atmos), AC3, AAC and more.

**🔥 How the read buffer works**

The player may read two parts of a video at once, for example when fetching an index or a subtitle during playback. For compatible HTTP range sources, the app buffers data in memory and verifies the returned byte range before sending it to the decoder.

- The app starts with six read-ahead connections by default and can increase to eight. A separate worker handles urgent reads. When the server limits concurrency, the app counts that worker toward the small connection pool and lets it help refill a low buffer.
- Requests cover up to 16 MiB. After a seek, the cache prioritizes the new position and cancels obsolete downloads.
- When the server returns HTTP 429, the player pauses requests and reduces concurrency. It also limits how often it refreshes a stalled link.
- The read-ahead budget depends on available memory. At 80% app memory usage, large caches shrink to 160 MiB when at least 512 MiB remains available. A system warning, background playback state or tighter memory budget reduces the cache to 32 MiB. The full window returns below 60% usage.

File size alone doesn't predict smooth playback. Peak bitrate, network latency and server limits all matter. Turn on **Playback statistics** in the Xbox app settings to check the buffer during playback. When the decoder reads two positions, the gauge shows the smaller reserve of data available ahead of those reads. The seek bar estimates time using the file's average bitrate, so it can change quickly in demanding scenes.

## ⚠️ Known limitations

- **Dolby Vision output depends on the stream and display.** For Dolby Vision, try a Profile 5 source on a compatible setup. The app does not convert other profiles to Profile 5.
- **Dolby TrueHD can be silent on Xbox, and DTS-HD has no sound at all.** Both come from Blu-ray remuxes.
  When a file also has another track in the same language, the player starts on that one instead (Y still
  offers them). When one of them is the only track, it tells you, so you can pick another stream.
- **Which audio track plays first.** English when the file has it. A foreign title (judged by its main
  country of production on Cinemeta, such as Japan or South Korea) plays in its original language with
  English subtitles when the file has that language, so you get the sub, not the dub. Within the language
  the best track wins: Atmos, then more channels, then Dolby Digital Plus, DTS, Dolby Digital, AAC.
  Commentary and audio description are never picked first. Subtitles in the language already spoken (English
  audio with English subtitles set in Stremio) stay off until you turn them on with X. A co-production listed under the wrong
  country can pick the other language; Y and X change it.
- **Subtitles inside the video file can stutter playback.** With one on, the Xbox player reads ahead
  through the whole file for the next line, faster than it downloads, and the picture can't keep up. So the
  player turns on a downloaded subtitle (from a subtitle addon) first, and switches to the one inside the
  file (a "Full" track first) once the rest of the file is in memory, which happens for episodes but not
  for big remuxes. The one inside the file goes on right away only when no downloaded one in that language
  arrives. If a video stutters with subtitles on, pick a downloaded one with X.
  Each external caption download is limited to 2 MiB. Closing the video cancels pending downloads and retries.
- **Big remuxes need a fast link.** Debrid servers give each connection only 5-8 Mbps, so the player starts
  with 6 and adds more (up to 8) while the download is slower than the file's bitrate. TorBox refuses more
  than about 10 connections per server for one account and can block an address that keeps asking, so
  that is the ceiling, about 50-60 Mbps. A stream's average bitrate is about its size in GB x 143 / runtime
  in minutes; well above that, it buffers, and close to it (a 30 GB, 90-minute remux) it takes 30 s or more
  to start.
- **A debrid server can stop answering mid-film.** The player asks for a fresh link once a minute; when the
  service keeps pointing to the same server it says so, and another stream (often on another server) plays.
- Built for direct / debrid links. Torrent streams need a streaming server.

## 🎮 Controls

<table>
<tr>
<td valign="top">

**Browsing**

| Button | Action |
| --- | --- |
| D-pad / Left stick | Move |
| A | Select |
| B | Back |
| Menu (☰) on a poster | Options: play / resume, play from beginning (when there is saved progress), details, add to or remove from Library, mark as watched, remove from Continue Watching |
| Left stick click | Cursor mode |
| View | Debug log |
| Y | Xbox settings · use ▲ ▼ to choose, ◀ ▶ to adjust and B to close |

<sub>Cursor mode: stick moves, A clicks, right stick scrolls.</sub>

Press **Y** while browsing to adjust interface size (60–125%), D-pad seek distance, how long playback controls stay on screen, external subtitles and playback statistics. Settings are saved on this Xbox. With statistics enabled, press ▲ during playback to see the video format, average bitrate and buffered data when available.

The native settings and track menus send screen-reader notifications when you move the highlight. Use X for subtitles and Y for audio while a video is playing.

Under **Motion**, choose **System** to follow the console animation setting or **Reduced** for instant scrolling without poster zoom, menu transitions or player overlay fades. This preference only affects Stremio.

**Match frame rate** is on by default. The app prefers full-rate output over upscaling a 1080p60 video to 4K30. Turn matching off to prefer the current refresh rate if your TV takes a long time to switch. HDR and resolution changes can still cause a brief blank screen.

Turning **External subtitles** off skips subtitle add-on requests and external files on the next video. Embedded subtitles remain available.

With subtitles enabled, the playback controls move to the top so you can read the lower caption lines while paused or seeking.

Any connected controller can take over. Press a button on the other controller to switch.

</td>
<td valign="top">

**Player**

| Button | Action |
| --- | --- |
| A / Menu | Play / Pause |
| ◀ / ▶ | Seek by 5, 10, 15 or 30 seconds (default 10, hold to go faster) |
| LT / RT | Rewind / fast-forward (hold to go faster) |
| LB / RB | Jump −10 s / +10 s |
| Y / X | Audio & Subtitles (opens on audio / on subtitles) |
| ▲ / ▼ | Show the progress bar |
| A on Skip intro | Skip the intro |
| A on Up Next | Play the next episode |
| X on the loading screen | Start from the beginning instead of resuming |
| B | Close panel / cancel pending seek / hide card / stop |

<sub>Same layout as the big console streaming apps. D-pad and trigger presses add up and apply once you stop, so one jump instead of many downloads. Opening Audio & Subtitles or leaving the app cancels a pending seek. In the panel ◀ ▶ switch columns.</sub>

<sub>Testing on a Windows PC without a controller: arrows move, Enter selects (play/pause in the player), Esc or Backspace goes back, Home/End = LT/RT, PageUp/PageDown = LB/RB, Y and X open Audio & Subtitles, F1 shows the debug log, F4 plays a public sample video in the native player (with a pretend intro at 0:05–0:40) to try the player without a streaming server.</sub>

</td>
</tr>
</table>

## 📦 Install

1. Put your Xbox in Dev Mode and learn the Device Portal install:
   **[How to activate Dev Mode and install UWP apps](https://www.reddit.com/r/XboxRetailHomebrew/comments/1ktgw97/guide_how_to_activate_dev_mode_and_install_uwp/)**
2. Download the latest zip from **[Releases](../../releases)**.
3. Device Portal → **Add** → pick the `.msix`, add every file from `Dependencies`, install.
4. Launch **Stremio-XBOX**, sign in, add your addons as usual.

<details>
<summary><b>Build it yourself (Windows)</b></summary>

<br>

Visual Studio 2022 with the UWP workload and Windows SDK 10.0.22621.

1. `powershell -ExecutionPolicy Bypass -File scripts\New-DevCert.ps1` (once, creates the signing cert)
2. Open `StremioXbox.sln`, **Release | x64**.
3. Deploy to the Xbox as a Remote Machine, or Publish → Create App Packages → Sideloading and install
   through Device Portal.

Or from a terminal, once this PC trusts the console's Device Portal certificate (download
`https://<xbox>:11443/config/rootcertificate`, then `certutil -user -addstore Root <file>`):

- `powershell -ExecutionPolicy Bypass -File scripts\Deploy-Xbox.ps1 -Xbox <ip>` installs the newest built
  package with its dependencies and starts it (asks for the Device Portal login if one is set).
- `powershell -ExecutionPolicy Bypass -File scripts\Get-XboxDiagnostics.ps1 -Xbox <ip>` saves a screenshot of the
  console and the app's log into `diagnostics\`, to capture a problem while it is on screen.
- `powershell -ExecutionPolicy Bypass -File scripts\Save-XboxLogin.ps1 -Xbox <ip>` saves the Device Portal login
  (encrypted by Windows, outside the repository), so the other scripts stop asking for it.
- `powershell -ExecutionPolicy Bypass -File scripts\Xbox-Remote.ps1 -Xbox <ip> state | press down,a | navigate '#/library' | log`
  drives the running app for testing: controller buttons, pages, what is on screen and the log. Only a Developer
  Mode (sideloaded) install answers, on port 8765, with a key it hands over through the Device Portal login.

Local checks run without an Xbox.

- `node tests/shell-session.test.js` (Node 18+): the shell script's Stremio session logic.
- `dotnet run -c Release --project tests/SeekBenchmark` (Windows, .NET SDK): the read buffer against a
  simulated debrid server, timing seeks and checking every byte. Set `MBPS` and `COLD_MS` to change the
  server's speed and first-byte delay. Set `LIMIT` to simulate a connection cap.
- Append `-- --recovery` or `-- --memory` to the benchmark command to test interrupted and mismatched responses or memory trimming and refill.
- Append `-- --throttle` to check overlapping HTTP 429 delays, `-- --cancel` to test shutdown with stalled connections, `-- --handoff` to verify read-ahead survives seeks during active and stalled transfers, or `-- --large --edges` to check reads near the end of a large file. Set `TRACE_RANGES=1` to print request offsets and timing.
- Append `-- --subtitles` to check caption size limits, stalled transfers, cancellation and retry dates when the server clock differs from the device.
- Append `-- --timeline` to check playback times and seek targets when the decoder clock passes the end, the duration is unknown or a clip is under one second.
- Append `-- --views` to exercise 10,000 stream clones and check reporting across sample boundaries. Use `-- --allocations` to measure unfinished buffers during read-ahead.
- Append `-- --small-reads` to time 8,192 cached 4 KiB reads, including byte verification.
- Append `-- --large` to cross 2, 4, 32, 100 and 128 GiB offsets in a generated stream, then read at 16 MiB/s for `PLAY_SECONDS` (default 60). Add `--pressure` for a 32 MiB cache and `--dual` for a slower reader 150 MiB behind the video. Add `--reverse` to put that reader ahead so the positions cross. The benchmark generates only requested ranges.
- Use `--parallel` in place of `--dual` to schedule the second reader independently at 64 KiB every 500 ms. The benchmark reports video completion separately from the time both readers finish. A late block means the read missed its 16 MiB/s deadline. This is a network simulation and does not measure frames dropped on Xbox.
- `dotnet run -c Release --project tests/AudioChoiceTests` checks track and language selection.
- `dotnet run -c Release --project tests/GamepadInputTests` simulates held buttons, stick input and controller handoff.
- `dotnet run -c Release --project tests/DisplayModeTests` simulates refresh-rate matching, HDR fallback and overlapping HDMI requests.
  It also checks Matroska frame timing. Append `-- path/to/fixture.mkv` to verify the header of a 23.976 fps MKV with a default video frame duration.

</details>

## Credits

- [Jellyfin for Xbox](https://github.com/jellyfin/jellyfin-xbox): display mode switching and the
  WebView2 hosting approach.
- [Stremio](https://www.stremio.com): the app this wraps.

<div align="center">
<sub>GPL-2.0 · see <a href="LICENSE">LICENSE</a> and <a href="NOTICE.md">NOTICE.md</a></sub>
</div>
