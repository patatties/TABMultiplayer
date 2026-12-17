# Publishes a new version of the mod as a GitHub release of the public repo. Every player's game picks it up at its
# next start (Updater.cs: checks the latest release, verifies TABMultiplayer.zip against checksums.txt, restarts the game).
#
#   powershell -ExecutionPolicy Bypass -File .\tools\release.ps1 -Notes "Lobby password, Steam invites"
#   powershell -ExecutionPolicy Bypass -File .\tools\release.ps1 -StageOnly   # build + stage work\release-<tag>, no upload
#
# Builds (and installs into your own game too, so you run exactly the released build), packs TABMultiplayer.zip
# (folder TABMultiplayer with TABMultiplayer.dll + ModInfos.json), writes checksums.txt with the SHA256 of every
# asset plus the DLL, and creates release "build-<yyyyMMdd-HHmm>" whose text starts with "build <id>" (the first 12
# hex digits of the DLL's SHA256, the same as BuildInfo.Id in the game).
# Refuses to run with uncommitted or unpushed changes: a release always matches a commit on GitHub.
param(
    [string]$Notes = "",
    [string]$Repo = "patatties/they-are-billions-online",
    [string]$TabRefs = "",
    [switch]$StageOnly
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    if (-not $StageOnly) {
        if (git status --porcelain) { throw "There are uncommitted changes. Commit (and push) first." }
        git fetch -q origin
        $branch = git rev-parse --abbrev-ref HEAD
        if ((git rev-parse HEAD) -ne (git rev-parse "origin/$branch")) { throw "HEAD is not pushed to origin/$branch. Push first." }
    }

    if ($StageOnly) {
        # Local staging/build verification: no deploy into the game folder and no release.
        $buildArgs = @((Join-Path $root "src\TABMultiplayer"), "-c", "Release", "-v", "q", "-nologo")
        if ($TabRefs) { $buildArgs += "-p:TabRefs=$TabRefs" }
        dotnet build @buildArgs | Out-Host
        if ($LASTEXITCODE -ne 0) { throw "Build failed" }
    }
    else {
        # Builds, installs into your game, and rebuilds (other BuildNonce) until Smart App Control accepts the DLL: a
        # blocked DLL would not load for friends with Smart App Control on either.
        & (Join-Path $PSScriptRoot "deploy.ps1")
    }

    $tag = "build-" + (Get-Date -Format "yyyyMMdd-HHmm")
    $built = Join-Path $root "build\Mods\TABMultiplayer"
    $stage = Join-Path $root "build\release\TABMultiplayer"
    if (Test-Path (Split-Path $stage -Parent)) { Remove-Item (Split-Path $stage -Parent) -Recurse -Force }
    New-Item -ItemType Directory -Force $stage | Out-Null
    foreach ($f in "TABMultiplayer.dll", "ModInfos.json") { Copy-Item (Join-Path $built $f) $stage }
    # The DLL embeds our physics library (Chipmunk2D, musl): MIT requires their notices in every copy.
    foreach ($f in "LICENSE", "THIRD-PARTY-NOTICES.md") { Copy-Item (Join-Path $root $f) $stage }
    foreach ($f in "native\chipmunk\LICENSE.txt|LICENSE-chipmunk.txt", "native\mathf\COPYRIGHT|LICENSE-musl.txt") {
        $src, $dst = $f -split '\|'; Copy-Item (Join-Path $root $src) (Join-Path $stage $dst)
    }
    $releaseDir = Join-Path $root "work\release-$tag"
    if (Test-Path $releaseDir) { Remove-Item $releaseDir -Recurse -Force }
    New-Item -ItemType Directory -Force $releaseDir | Out-Null
    $zip = Join-Path $releaseDir "TABMultiplayer.zip"
    Compress-Archive -Path $stage -DestinationPath $zip

    $checksums = Join-Path $releaseDir "checksums.txt"
    $lines = @()
    foreach ($file in (Get-ChildItem $releaseDir -File | Where-Object { $_.Name -ne "checksums.txt" } | Sort-Object Name)) {
        $lines += ((Get-FileHash $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + "  " + $file.Name)
    }
    $dllHash = (Get-FileHash (Join-Path $stage "TABMultiplayer.dll") -Algorithm SHA256).Hash.ToLowerInvariant()
    $lines += ($dllHash + "  TABMultiplayer.dll")
    Set-Content $checksums $lines -Encoding ascii

    $id = $dllHash.Substring(0, 12).ToUpperInvariant()
    $commit = git rev-parse --short HEAD
    $text = "build $id`n`nCommit $commit." + $(if ($Notes) { "`n`n$Notes" } else { "" }) +
        "`n`nInstall: unzip into <game>\Mods (see docs/install.md). Installed mods update themselves at game start."
    if ($StageOnly) {
        Write-Host "Staged $tag (build $id) in $releaseDir"
        return
    }
    gh release create $tag $zip $checksums --repo $Repo --target $branch --title "TAB Multiplayer build $id" --notes $text
    if ($LASTEXITCODE -ne 0) { throw "gh release create failed" }
    # Your own game runs this build: name the release next to it (BuildInfo.Release, shown in the multiplayer screen).
    $gameMod = Join-Path $(if ($env:TAB_GAMEDIR) { $env:TAB_GAMEDIR } else { "F:\SteamLibrary\steamapps\common\They Are Billions" }) "Mods\TABMultiplayer"
    if (Test-Path $gameMod) { Set-Content (Join-Path $gameMod "release.txt") "$tag $id" -Encoding ascii }
    Write-Host "Released $tag (build $id). Your own game has this build installed too."
}
finally {
    Pop-Location
}
