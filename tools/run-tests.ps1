# Unattended determinism test. Starts the game in batches; the mod's AutoRun loads the savegame,
# unpauses, records and closes the game. With -Parallel N each batch runs N instances at the same time
# (each instance claims its own slot, log, savegame copy and run folder).
# Requires in Mods\TABMultiplayer\TABMultiplayer.ini:
#   AutoRun = <savegame>, RestoreSaveOnStart = <savegame>,
#   ModeSequence = one entry per batch (each instance keeps its own progress), e.g. MP,MP
# Resets the ModeSequence state, moves old runs aside, and compares all new runs pairwise.
#
#   .\tools\run-tests.ps1 -Runs 2 -Label round5             # 2 runs, one after the other
#   .\tools\run-tests.ps1 -Runs 1 -Parallel 2 -Label par     # 2 instances at the same time
param(
    [int]$Runs = 2,
    [int]$Parallel = 1,
    [string]$Label = "",
    [string]$GameDir = "F:\SteamLibrary\steamapps\common\They Are Billions",
    [int]$StartTimeoutSec = 180,
    [int]$RunTimeoutSec = 420
)
$ErrorActionPreference = "Stop"
$mod = Join-Path $GameDir "Mods\TABMultiplayer"
$runsDir = Join-Path $mod "runs"
$exe = Join-Path $GameDir "TheyAreBillions.exe"

function Get-GameProcesses { @(Get-Process TheyAreBillions -ErrorAction SilentlyContinue) }

# Watchdog nudge: the game renders only on WM_PAINT and a run can stall without input. Post a synthetic
# mouse move to the game window (does not move the real cursor).
Add-Type -Namespace TabMp -Name Native -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
'@
$script:nudges = 0

# Progress notes also go to a log file, so a monitor can follow the run live.
$progressLog = Join-Path $mod "run-tests.progress.log"
function Write-Note([string]$msg) {
    $line = "{0:HH:mm:ss} {1}" -f (Get-Date), $msg
    Write-Host $line
    # Append with shared access: a monitor may be following the file.
    for ($try = 0; $try -lt 5; $try++) {
        try {
            $fs = [IO.File]::Open($progressLog, [IO.FileMode]::Append, [IO.FileAccess]::Write, [IO.FileShare]::ReadWrite)
            $bytes = [Text.Encoding]::UTF8.GetBytes($line + "`r`n")
            $fs.Write($bytes, 0, $bytes.Length); $fs.Close(); break
        } catch { Start-Sleep -Milliseconds 50 }
    }
}
Write-Note "=== run-tests started: Runs=$Runs Parallel=$Parallel Label=$Label"
function Send-Nudge {
    foreach ($p in Get-GameProcesses) {
        $h = $p.MainWindowHandle
        if ($h -ne [IntPtr]::Zero) {
            $xy = [IntPtr](((20 + ($script:nudges % 2)) -shl 16) -bor 20)
            [TabMp.Native]::PostMessage($h, 0x0200, [IntPtr]::Zero, $xy) | Out-Null # WM_MOUSEMOVE
            $script:nudges++
        }
    }
}

function Wait-ForCount([int]$count, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if ((Get-GameProcesses).Count -ge $count) { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

function Start-GameInstance([int]$expected) {
    if ($expected -eq 1) {
        Start-Process "steam://rungameid/644930"
        if (Wait-ForCount 1 $StartTimeoutSec) { return }
        throw "The game did not start within $StartTimeoutSec s"
    }
    # Steam usually refuses a second launch of a running game, so start further instances directly.
    # Steam itself sets these when it launches a game; with them the Steam API doesn't restart the
    # process through the Steam client (which would drop the second instance).
    $env:SteamAppId = "644930"
    $env:SteamGameId = "644930"
    Start-Process -FilePath $exe -WorkingDirectory $GameDir
    if (Wait-ForCount $expected 60) { return }
    Write-Warning "Direct start did not give instance $expected; trying through Steam"
    Start-Process "steam://rungameid/644930"
    if (Wait-ForCount $expected 60) { return }
    throw "Could not start instance $expected (Steam may block a second instance)"
}

if ((Get-GameProcesses).Count -gt 0) { throw "The game is already running. Close it first." }

# Fresh sequence state (all instances); previous runs go to runs\_previous-<time>
Get-ChildItem $mod -Filter "ModeSequence*.state" -ErrorAction SilentlyContinue | Remove-Item
$old = Get-ChildItem $runsDir -Directory -ErrorAction SilentlyContinue | Where-Object Name -notlike '_*'
if ($old) {
    $dest = Join-Path $runsDir ("_previous-" + (Get-Date -Format "yyyyMMdd-HHmmss"))
    New-Item -ItemType Directory -Force $dest | Out-Null
    $old | Move-Item -Destination $dest
}

for ($i = 1; $i -le $Runs; $i++) {
    # After a crash the mod loader asks "The game did not shut down normally... disable all mods?" and waits.
    # Answering "No" just keeps the mods enabled; skip the question by marking the last exit as normal.
    $loaderConfig = Join-Path $GameDir "Mods\ModLoaderConfig.json"
    if (Test-Path $loaderConfig) {
        $json = Get-Content $loaderConfig -Raw
        if ($json -match '"LastGameExitedNormally"\s*:\s*false') {
            Write-Host "   previous run did not exit normally; suppressing the mod loader's crash prompt"
            [IO.File]::WriteAllText($loaderConfig, ($json -replace '("LastGameExitedNormally"\s*:\s*)false', '${1}true'))
        }
    }

    $batchStart = Get-Date
    Write-Note "== Batch $i/${Runs}: starting $Parallel instance(s)"
    for ($k = 1; $k -le $Parallel; $k++) {
        Start-GameInstance $k
        Write-Host "   instance $k started"
        if ($k -lt $Parallel) { Start-Sleep -Seconds 10 } # stagger: loader start-up writes shared files
    }

    # Watch: every second read each instance's heartbeat ("<state>,<tick>", rewritten every 0.5 s by the mod
    # from the frame). No heartbeat or no tick progress for 2 s -> nudge; for 5 s -> report a STALL.
    $deadline = (Get-Date).AddSeconds($RunTimeoutSec)
    $watch = @{}
    $lastReport = Get-Date
    while ((Get-GameProcesses).Count -gt 0) {
        if ((Get-Date) -gt $deadline) {
            Write-Note "TIMEOUT batch $i did not finish within $RunTimeoutSec s; closing the windows"
            foreach ($p in Get-GameProcesses) { $p.CloseMainWindow() | Out-Null }
            Start-Sleep -Seconds 30
            foreach ($p in Get-GameProcesses) { $p.Kill() }
            break
        }
        Start-Sleep -Seconds 1
        $now = Get-Date
        foreach ($hb in Get-ChildItem $mod -Filter "heartbeat*.txt" -ErrorAction SilentlyContinue) {
            if ($hb.LastWriteTime -lt $batchStart) { continue } # from an earlier batch
            $text = (Get-Content $hb.FullName -ErrorAction SilentlyContinue) -join ""
            $state, $tick = $text -split ","
            $key = $hb.Name
            if (-not $watch.ContainsKey($key)) { $watch[$key] = @{ Tick = $tick; Since = $now; Stalled = $false } }
            $w = $watch[$key]
            $fresh = ($now - $hb.LastWriteTime).TotalSeconds -lt 2
            $progressing = $fresh -and ($state -ne "Running" -or $tick -ne $w.Tick)
            if ($progressing) {
                if ($w.Stalled) { Write-Note ("RECOVERED {0} after {1:N0} s (state {2}, tick {3})" -f $key, ($now - $w.Since).TotalSeconds, $state, $tick) }
                $w.Tick = $tick; $w.Since = $now; $w.Stalled = $false
                continue
            }
            $stuck = ($now - $w.Since).TotalSeconds
            if ($stuck -ge 2) { Send-Nudge }
            if ($stuck -ge 5 -and -not $w.Stalled) {
                $w.Stalled = $true
                Write-Note ("STALL {0}: no progress for {1:N0} s (state {2}, tick {3}, heartbeat age {4:N1} s)" -f $key, $stuck, $state, $tick, ($now - $hb.LastWriteTime).TotalSeconds)
            }
        }
        if (($now - $lastReport).TotalSeconds -ge 10) {
            $lastReport = $now
            $summary = ($watch.Keys | Sort-Object | ForEach-Object { "$_ tick $($watch[$_].Tick)" }) -join "; "
            if ($summary) { Write-Note "progress: $summary" }
        }
    }
    $elapsed = [int]((Get-Date) - $batchStart).TotalSeconds
    Write-Note "batch $i took $elapsed s ($($script:nudges) watchdog nudges so far)"
    Get-ChildItem $mod -Filter "TABMultiplayer*.log" | ForEach-Object {
        $name = $_.Name
        Get-Content $_.FullName | Select-String 'instance|AutoRun|finished|ERROR' | ForEach-Object { "   [$name] " + $_.Line }
    }
    Start-Sleep -Seconds 5 # let Steam register the exit before the next launch
}

$done = Get-ChildItem $runsDir -Directory | Where-Object { $_.Name -notlike '_*' -and (Test-Path (Join-Path $_.FullName "ticks.csv")) } | Sort-Object Name
Write-Host "== $($done.Count) finished runs"
if ($done.Count -ge 2) {
    & (Join-Path $PSScriptRoot "compare-all.ps1") -Dir $runsDir
    & (Join-Path $PSScriptRoot "compare-runs.ps1") -A $done[0].FullName -B $done[1].FullName
}
if ($Label) {
    $dest = Join-Path $runsDir ("_" + $Label)
    New-Item -ItemType Directory -Force $dest | Out-Null
    $done | Move-Item -Destination $dest
    Write-Host "Runs moved to $dest"
}
