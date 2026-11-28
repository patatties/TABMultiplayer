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

    Write-Host "== Batch $i/${Runs}: starting $Parallel instance(s)"
    for ($k = 1; $k -le $Parallel; $k++) {
        Start-GameInstance $k
        Write-Host "   instance $k started"
        if ($k -lt $Parallel) { Start-Sleep -Seconds 10 } # stagger: loader start-up writes shared files
    }

    $deadline = (Get-Date).AddSeconds($RunTimeoutSec)
    while ((Get-GameProcesses).Count -gt 0) {
        if ((Get-Date) -gt $deadline) {
            Write-Warning "Batch $i did not finish within $RunTimeoutSec s; closing the windows"
            foreach ($p in Get-GameProcesses) { $p.CloseMainWindow() | Out-Null }
            Start-Sleep -Seconds 30
            foreach ($p in Get-GameProcesses) { $p.Kill() }
            break
        }
        Start-Sleep -Seconds 4
        Send-Nudge
    }
    $elapsed = [int]((Get-Date) - $deadline.AddSeconds(-$RunTimeoutSec)).TotalSeconds
    Write-Host "   batch took $elapsed s ($($script:nudges) watchdog nudges so far)"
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
