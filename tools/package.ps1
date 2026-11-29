# Builds the mod and packs it into one zip to send to another player (the repo stays private).
# The zip holds the folder "TABMultiplayer" with only TABMultiplayer.dll and ModInfos.json: no ini, runs,
# logs or test state.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\package.ps1
#   -> build\TABMultiplayer-<yyyyMMdd-HHmm>.zip
param(
    [string]$Configuration = "Release"
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
dotnet build (Join-Path $root "src\TABMultiplayer") -c $Configuration -v q -nologo
if ($LASTEXITCODE -ne 0) { throw "Build failed" }

$built = Join-Path $root "build\Mods\TABMultiplayer"
$stage = Join-Path $root "build\package\TABMultiplayer"
if (Test-Path (Split-Path $stage -Parent)) { Remove-Item (Split-Path $stage -Parent) -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($f in "TABMultiplayer.dll", "ModInfos.json") { Copy-Item (Join-Path $built $f) $stage }

$zip = Join-Path $root ("build\TABMultiplayer-" + (Get-Date -Format "yyyyMMdd-HHmm") + ".zip")
Compress-Archive -Path $stage -DestinationPath $zip -Force
$hash = (Get-FileHash (Join-Path $stage "TABMultiplayer.dll") -Algorithm SHA256).Hash.Substring(0, 12)
Write-Host "Package: $zip"
Write-Host "TABMultiplayer.dll SHA256 starts with $hash (both players must have the same)"
