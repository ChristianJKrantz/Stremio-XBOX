# Run on idle Home. Simulate a single slow renderer response without changing stored state.
param([Parameter(Mandatory)][string]$Xbox)
$ErrorActionPreference = 'Stop'
$remote = Join-Path $PSScriptRoot '..\scripts\Xbox-Remote.ps1'
function Read-ConsoleState {
    & $remote -Xbox $Xbox state | ConvertFrom-Json
}
$before = Read-ConsoleState
if ($before.player -ne $false -or $before.loading -or $before.settings -or $before.debugLog -or
    $before.page.menu -or $before.page.route -notin @('', '#/', '#')) {
    throw 'Requires idle Home with panels closed.'
}
$slow = @'
(() => {
    const saved = window.__sxState;
    function delayOnce() {
        window.__sxState = saved;
        const end = performance.now() + 2400;
        while (performance.now() < end) {}
        return saved();
    }
    window.__sxState = delayOnce;
    setTimeout(() => {
        if (window.__sxState === delayOnce) window.__sxState = saved;
    }, 5000);
    return true;
})()
'@
& $remote -Xbox $Xbox eval $slow | Out-Null
$timer = [Diagnostics.Stopwatch]::StartNew()
$first = Read-ConsoleState
$elapsed = $timer.ElapsedMilliseconds
$timer.Restart()
$second = Read-ConsoleState
$pending = $timer.ElapsedMilliseconds
Start-Sleep -Seconds 2
$last = Read-ConsoleState
if ($first.player -ne $false -or $first.page.error -ne 'Page state timed out' -or
    $second.player -ne $false -or $second.page.error -ne 'Page state pending' -or
    $last.page.error -or $null -eq $last.page.route -or $last.page.route -ne $before.page.route) {
    throw 'Missing native response, duplicate probe or failed recovery.'
}
"PASS native status in $elapsed ms, pending in $pending ms and fresh page after recovery"
