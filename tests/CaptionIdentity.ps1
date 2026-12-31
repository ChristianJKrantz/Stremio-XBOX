# Use a paused test clip with English AAC followed by Spanish AC3, a Spanish
# embedded track titled "en (stream)" and bundled English and French downloads.
# Open the subtitle column with Off selected. French can still be downloading.
param(
    [Parameter(Mandatory)][string]$Xbox,
    [Parameter(Mandatory)][string]$TestTitle
)
$ErrorActionPreference = 'Stop'
$remote = Join-Path $PSScriptRoot '..\scripts\Xbox-Remote.ps1'

function Read-TestClip {
    $s = & $remote -Xbox $Xbox state | ConvertFrom-Json
    if (!$s.player -or $s.playback.title -cne $TestTitle -or $s.settings -or $s.debugLog) {
        throw 'Test clip unavailable. Stopping controller input.'
    }
    return $s
}
function Send-TestButtons([string]$Buttons) {
    $s = Read-TestClip
    if ($s.loading -or $s.playback.state -ne 'Paused') { throw 'Expected paused clip' }
    & $remote -Xbox $Xbox press $Buttons -Delay 280 | Out-Null
    Start-Sleep -Milliseconds 400
}
function Confirm-Track([string]$Audio, [string]$Caption, [string]$Summary) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 350
        $s = Read-TestClip
        if ($timer.Elapsed.TotalSeconds -gt 25) { throw 'Track restoration timed out' }
    } while ($s.loading -or $s.playback.audio -notmatch $Audio -or $s.playback.subtitles -cne $Summary)
    if ($s.tracksPanel -or $s.playback.position -ne $before.playback.position) { throw 'Playback changed' }
    Send-TestButtons 'x'
    $s = Read-TestClip
    if (!$s.tracksPanel -or @($s.tracks.subtitles -match '^. \*').Count -ne 1 -or
        !($s.tracks.subtitles -match "^> \* $Caption")) { throw 'Wrong caption selected' }
}

$before = Read-TestClip
if (!$before.tracksPanel -or $before.tracks.subtitles[0] -notmatch '^> \* Off' -or
    $before.tracks.subtitles[1] -notmatch 'English.*stream' -or
    !($before.tracks.subtitles -match 'Spanish.*In the file') -or
    $before.tracks.audio[0] -notmatch '\* English.*AAC' -or $before.tracks.audio[1] -notmatch 'Spanish.*Dolby') {
    throw 'Unexpected fixture or panel state'
}
Send-TestButtons 'down,a'
Start-Sleep -Seconds 6
Confirm-Track 'English' 'English.*stream' 'en (stream)'
$s = Read-TestClip
if ($s.tracks.subtitles[2] -notmatch 'French.*stream' -or $s.tracks.subtitles[3] -notmatch 'Spanish.*In the file') {
    throw 'Delayed French track unavailable or subtitle order changed'
}
Send-TestButtons 'y,down,a'
Confirm-Track 'Spanish' 'English.*stream' 'en (stream)'
Send-TestButtons 'down,down,a,y,up,a'
Confirm-Track 'English' 'Spanish.*In the file' 'Spanish (embedded)'
"PASS distinct caption sources retained through both audio changes"
