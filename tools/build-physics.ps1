# Builds our own DXPhysicsNative.dll (Chipmunk2D 7.0.0 + native\DXPhysicsNative) with Zig.
# Output: native\bin\DXPhysicsNative.dll (not in git). It does not deploy anything to the game folder.
#
#   powershell -ExecutionPolicy Bypass -File .\tools\build-physics.ps1 [-Math fixed|ucrt] [-Zig <path to zig.exe>]
#
# -Math chooses where cosf/sinf/powf come from (see native\DXPhysicsNative\tabmp_math.c):
#   fixed (default)  musl's portable C code linked into the DLL: the same bits on every PC.
#   ucrt             Microsoft's ucrtbase.dll: bit-identical to the original DLL, but CPU-dependent like it.
#
# Flags chosen for determinism (every PC must compute the same bits):
#   -mcpu=x86_64        baseline x86-64 (SSE2 only): no AVX/FMA instructions, whatever CPU builds it
#   -ffp-contract=off   no fused multiply-add contraction of a*b+c
#   -fno-fast-math      strict IEEE float semantics, no reassociation
#   CP_USE_DOUBLES=0    cpFloat = float, like the original
#   NDEBUG              no soft asserts (hard asserts stay, like the original)
param(
    [switch]$Trace,
    [string]$Opt = "-O2",
    [string[]]$Extra = @(),
    [ValidateSet("fixed", "ucrt")][string]$Math = "fixed",
    [string]$Zig = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent

if (-not $Zig) {
    $cmd = Get-Command zig -ErrorAction SilentlyContinue
    if ($cmd) { $Zig = $cmd.Source }
}
if (-not $Zig) {
    $Zig = Get-ChildItem (Join-Path $env:LOCALAPPDATA "Microsoft\WinGet\Packages") -Filter zig.exe -Recurse -ErrorAction SilentlyContinue |
        Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $Zig -or -not (Test-Path $Zig)) { throw "zig.exe not found (install Zig, put it on PATH, or pass -Zig <path>)" }

$native = Join-Path $root "native"
$outDir = Join-Path $native "bin"
New-Item -ItemType Directory -Force $outDir | Out-Null
$out = Join-Path $outDir "DXPhysicsNative.dll"

# Every Chipmunk source (cpHastySpace.c is not in our tree) and our wrapper, sorted for a stable link order.
$sources = @(Get-ChildItem (Join-Path $native "chipmunk\src") -Filter *.c | Sort-Object Name | ForEach-Object { $_.FullName })
$sources += @(Get-ChildItem (Join-Path $native "DXPhysicsNative") -Filter *.c | Sort-Object Name | ForEach-Object { $_.FullName })
$flags = @(
    "cc", "-target", "x86_64-windows-gnu", "-mcpu=x86_64",
    "-shared", $Opt, "-std=gnu99",
    "-ffp-contract=off", "-fno-fast-math",
    "-DNDEBUG", "-DCP_USE_DOUBLES=0",
    "-I", (Join-Path $native "chipmunk\include"),
    "-Wno-everything",
    "-o", $out
)
if ($Math -eq "fixed") {
    $sources += @(Get-ChildItem (Join-Path $native "mathf") -Filter *.c | Sort-Object Name | ForEach-Object { $_.FullName })
    # -idirafter: musl's sources include <features.h>; our stand-in lives in native\mathf.
    $flags += @("-DTABMP_MATH_UCRT=0", "-idirafter", (Join-Path $native "mathf"))
} else {
    $flags += "-DTABMP_MATH_UCRT=1"
}
if ($Trace) { $flags += "-DTABMP_TRACE=1"; Write-Host "Trace build: every export call goes to C:/Mods/chipmunk-build/trace.txt (diagnostics only, slow)" }
$flags += $Extra
& $Zig @flags @sources
if ($LASTEXITCODE -ne 0) { throw "zig cc failed ($LASTEXITCODE)" }

# Zig also writes an import library and a PDB next to the DLL; they are not needed.
Get-ChildItem $outDir -Include *.lib, *.pdb -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
$hash = (Get-FileHash $out -Algorithm SHA256).Hash.Substring(0, 12)
Write-Host "Built $out (math: $Math, $((Get-Item $out).Length) bytes, SHA256 $hash...)"
