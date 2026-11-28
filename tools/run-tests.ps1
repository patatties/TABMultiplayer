# Unattended determinism test: starts the game N times through Steam. The mod's AutoRun loads the
# savegame, unpauses, records and closes the game. Requires in Mods\TABMultiplayer\TABMultiplayer.ini:
#   AutoRun = <savegame>, RestoreSaveOnStart = <savegame>, ModeSequence = e.g. MP,MP
# Resets ModeSequence.state and moves old runs aside, then compares the last two runs.
#
#   .\tools\run-tests.ps1 -Runs 2 -Label round5
param(
    [int]$Runs = 2,
    [string]$Label = "",
    [string]$GameDir = "F:\SteamLibrary\steamapps\common\They Are Billions",
    [int]$StartTimeoutSec = 180,
    [int]$RunTimeoutSec = 420
)
$ErrorActionPreference = "Stop"
$mod = Join-Path $GameDir "Mods\TABMultiplayer"
$runsDir = Join-Path $mod "runs"

if (Get-Process TheyAreBillions -ErrorAction SilentlyContinue) { throw "The game is already running. Close it first." }

# Fresh sequence; previous runs go to runs\_previous-<time>
Remove-Item (Join-Path $mod "ModeSequence.state") -ErrorAction SilentlyContinue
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

    Write-Host "== Run $i/${Runs}: starting the game through Steam"
    Start-Process "steam://rungameid/644930"
    $deadline = (Get-Date).AddSeconds($StartTimeoutSec)
    $proc = $null
    while (-not $proc) {
        if ((Get-Date) -gt $deadline) { throw "The game did not start within $StartTimeoutSec s" }
        Start-Sleep -Seconds 2
        $proc = Get-Process TheyAreBillions -ErrorAction SilentlyContinue | Select-Object -First 1
    }
    Write-Host "   running (pid $($proc.Id)), waiting for it to close"
    if (-not $proc.WaitForExit($RunTimeoutSec * 1000)) {
        Write-Warning "Run $i did not finish within $RunTimeoutSec s; closing the window"
        $proc.CloseMainWindow() | Out-Null
        if (-not $proc.WaitForExit(30000)) { $proc.Kill() }
    }
    Get-Content (Join-Path $mod "TABMultiplayer.log") | Select-String 'AutoRun|finished|ERROR' | ForEach-Object { "   " + $_.Line }
    Start-Sleep -Seconds 5 # let Steam register the exit before the next launch
}

$done = Get-ChildItem $runsDir -Directory | Where-Object { $_.Name -notlike '_*' -and (Test-Path (Join-Path $_.FullName "ticks.csv")) } | Sort-Object Name
Write-Host "== $($done.Count) finished runs"
if ($done.Count -ge 2) {
    & (Join-Path $PSScriptRoot "compare-runs.ps1") -A $done[-2].FullName -B $done[-1].FullName
}
if ($Label) {
    $dest = Join-Path $runsDir ("_" + $Label)
    New-Item -ItemType Directory -Force $dest | Out-Null
    $done | Move-Item -Destination $dest
    Write-Host "Runs moved to $dest"
}
