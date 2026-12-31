# Use an unlinked clip with distinct audio tracks. Start paused with the panels closed.
param(
    [Parameter(Mandatory)][string]$Xbox,
    [Parameter(Mandatory)][string]$TestTitle,
    [Parameter(Mandatory)][ValidateSet('up','down')][string]$Direction
)
$ErrorActionPreference = 'Stop'
$remote = Join-Path $PSScriptRoot '..\scripts\Xbox-Remote.ps1'

function Get-ClipState {
    $state = & $remote -Xbox $Xbox state | ConvertFrom-Json
    if (!$state.player -or $state.playback.title -cne $TestTitle -or $state.debugLog -or $state.settings) {
        throw 'Test clip unavailable. Stopping controller input.'
    }
    return $state
}

$before = Get-ClipState
if ($before.loading -or $before.tracksPanel -or $before.playback.state -ne 'Paused' -or
    !$before.playback.audio -or $before.playback.position -match '^0+:00(:00)?$') {
    throw 'Pause after the beginning with an audio track selected and panels closed.'
}
& $remote -Xbox $Xbox press y | Out-Null
Start-Sleep -Milliseconds 350
$panel = Get-ClipState
$rows = @($panel.tracks.audio)
$selected = [array]::FindIndex([string[]]$rows, [Predicate[string]]{ param($row) $row -match '^> \*' })
$target = if ($Direction -eq 'up') { $selected - 1 } else { $selected + 1 }
if (!$panel.tracksPanel -or $panel.playback.state -ne 'Paused' -or
    $selected -lt 0 -or $target -lt 0 -or $target -ge $rows.Count) {
    throw 'Expected a selected audio row with an adjacent track in the requested direction.'
}
$watch = [Diagnostics.Stopwatch]::StartNew()
& $remote -Xbox $Xbox press "$Direction,a" -Delay 250 | Out-Null
do {
    Start-Sleep -Milliseconds 350
    $after = Get-ClipState
    if ($watch.Elapsed.TotalSeconds -gt 40) { throw 'Audio switch timed out' }
} while ($after.loading -or $after.tracksPanel)
foreach ($delay in @(0,1500)) {
    if ($delay) { Start-Sleep -Milliseconds $delay; $after = Get-ClipState }
    if ($after.loading -or $after.playback.state -ne 'Paused' -or
        $after.playback.position -ne $before.playback.position -or
        $after.playback.audio -ne $rows[$target].Trim()) {
        throw "Paused audio switch failed at $($before.playback.position), now $($after.playback.position)"
    }
}
"PASS paused audio switch at $($before.playback.position)"
