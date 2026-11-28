# Extracts the reference assemblies the mod compiles against from the TABModLoader exe
# into a LOCAL folder outside the repo (default C:\Mods\TAB-refs). These are game/engine
# binaries: never commit them and never put them in a cloud-synced folder.
param(
    [Parameter(Mandatory = $true)][string]$LoaderExe,   # TheyAreBillions_ModLoaderUpdate.exe
    [string]$OutDir = "C:\Mods\TAB-refs"
)
$ErrorActionPreference = "Stop"
& (Join-Path $PSScriptRoot "extract-costura.ps1") -Exe $LoaderExe -OutDir $OutDir
Copy-Item $LoaderExe (Join-Path $OutDir "TheyAreBillions.exe") -Force
Write-Host "Reference assemblies ready in $OutDir"
