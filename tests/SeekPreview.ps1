# Run against a paused, unlinked test clip with audio, away from either end.
# Supply the exact test title. The test leaves playback paused for inspection.
param(
    [Parameter(Mandatory)][string]$Xbox,
    [Parameter(Mandatory)][string]$TestTitle
)
$ErrorActionPreference = 'Stop'
$remote = Join-Path $PSScriptRoot '..\scripts\Xbox-Remote.ps1'

function Get-TestPlayback {
    $state = & $remote -Xbox $Xbox state | ConvertFrom-Json
    if (!$state.player -or $state.loading -or $state.playback.title -cne $TestTitle -or
        $state.playback.state -ne 'Paused') {
        throw 'Expected the paused test clip. Stopping controller input.'
    }
    return $state
}

$initial = Get-TestPlayback
if ($initial.tracksPanel -or $initial.debugLog -or $initial.settings) {
    throw 'Close the open panel before testing.'
}
$position = $initial.playback.position
if ($position -match '^0+:00(:00)?$' -or $position -eq $initial.playback.duration) {
    throw 'Pause the test clip between the beginning and end.'
}

foreach ($buttons in @('right,x', 'left,y', 'rt,y', 'lt,x', 'right,right,x', 'right,b')) {
    $before = Get-TestPlayback
    if ($before.tracksPanel -or $before.playback.position -ne $position) {
        throw 'Unexpected player state before preview.'
    }
    & $remote -Xbox $Xbox press $buttons -Delay 180 | Out-Null
    # Allow the 700 ms seek timer to fire if the preview was not cleared.
    Start-Sleep -Milliseconds 1200
    $after = Get-TestPlayback
    if ($after.playback.position -ne $position) { throw "Hidden seek after $buttons" }
    if ($buttons.EndsWith(',b')) {
        if ($after.tracksPanel) { throw 'Unexpected panel after cancel' }
    } else {
        if (!$after.tracksPanel) { throw "Panel missing after $buttons" }
        $column = if ($buttons.EndsWith(',x')) { $after.tracks.subtitles } else { $after.tracks.audio }
        if (!($column -match '^>')) { throw "Expected focused track after $buttons" }
        & $remote -Xbox $Xbox press b | Out-Null
        Start-Sleep -Milliseconds 600
    }
    Write-Output "PASS $buttons"
}
