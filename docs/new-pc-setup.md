# New PC setup (instructions for Claude)

Follow this when development of TABMultiplayer moves to a PC that has never been used for it.

**What the PC already has:** VS Code with Claude Code, and *They Are Billions* from Steam.
**The goal:** at the end, this PC can build, deploy, test and release the mod, and you know the open work.

Work through the steps in order. Use PowerShell. Report to the user in Dutch after each step: one line on what you did, and any problem.

## Ground rules while setting up

- **Don't start the game, and don't start any game window** (run-tests, ui-check, play-two) until step 9. Even then, only after the user says they are not playing.
- **Ask before you change the game folder.** Installing the mod loader (step 5) replaces `TheyAreBillions.exe`, so ask once before you do it.
- **Nothing from `C:\Mods` goes into the repo or into OneDrive.** That includes decompiled code, game DLLs and saves. The repo is public.

## 1. Tools

Check each tool and install it only if it is missing:

| Check | Install |
|---|---|
| `git --version` | `winget install --id Git.Git -e` |
| `gh --version` | `winget install --id GitHub.cli -e` |
| `dotnet --list-sdks` (any SDK of version 8 or newer) | `winget install --id Microsoft.DotNet.SDK.9 -e` |
| `ilspycmd --version` | `dotnet tool install -g ilspycmd` |

- After installing, open a new terminal so PATH is updated.
- `gh auth status` must be logged in as the repo owner. If it is not, ask the user to run `gh auth login` themselves, because it is interactive.
- The build targets net472. A NuGet package provides the reference assemblies for it, so no Visual Studio is needed.

## 2. Repo

1. **Check for an existing copy first.** The old PC kept the repo in OneDrive under `VSCode\MP-MOD-TAB`, so it may already be on this PC.
   - If it is there, run `git status` and `git pull` in it.
   - If not, clone it: `gh repo clone patatties/they-are-billions-online "$env:USERPROFILE\OneDrive\VSCode\MP-MOD-TAB"`. If there is no OneDrive, use another folder you choose.
2. Tell the user to open this folder in VS Code as the workspace. The old sessions had it only as an extra folder.
3. **Warning about OneDrive:** don't work on this repo on both PCs at the same time. OneDrive syncs the `.git` folder too.

## 3. Find the game

1. Read the Steam libraries from `C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf`, and find `steamapps\common\They Are Billions`. `install.ps1 -FindOnly` does this too.
2. Check that the version is **1.0.14.29**: `(Get-Item "<game>\TheyAreBillions.exe").VersionInfo.FileVersion`.
   - If the exe is already the mod loader, check the backup `TheyAreBillions.original.exe` instead.
   - If it is another version, stop and tell the user. The loader only works with 1.0.14.29.
3. Set the folder for this PC. The build (`-p:DeployToGame=true`), run-tests, ui-check and play-two all use it:
   ```powershell
   [Environment]::SetEnvironmentVariable("TAB_GAMEDIR", "<game folder>", "User")
   $env:TAB_GAMEDIR = "<game folder>"
   ```

## 4. Local working folders in `C:\Mods`

```powershell
New-Item -ItemType Directory -Force C:\Mods\_downloads\TABModLoader-v1.1.9, C:\Mods\_backup\game-1.0.14.29, C:\Mods\TAB-refs, C:\Mods\TAB-decompiled | Out-Null
```

1. **Back up the original game exe.** Do this only if `TheyAreBillions.exe` is still the vanilla exe:
   ```powershell
   Copy-Item "$env:TAB_GAMEDIR\TheyAreBillions.exe" C:\Mods\_backup\game-1.0.14.29\
   Copy-Item "$env:TAB_GAMEDIR\ZXGame.dxgal" C:\Mods\_backup\game-1.0.14.29\
   ```
   `ZXGame.dxgal` is only copied if it exists.
2. **Get the loader:**
   ```powershell
   $d = "C:\Mods\_downloads\TABModLoader-v1.1.9"
   Invoke-WebRequest https://codeberg.org/JKstring/TABModLoader/releases/download/v1.1.9/ModLoaderUpdate.zip -OutFile "$d\ModLoaderUpdate.zip"
   (Get-FileHash "$d\ModLoaderUpdate.zip").Hash   # must be 3B4A08605163AE4E5FEBB4726F98761A09CD05EB3148CF5ABFD56F7F2405C12B
   Expand-Archive "$d\ModLoaderUpdate.zip" "$d\unzipped" -Force
   ```
   - If Codeberg is down, use the private backup instead: `gh release download v1.1.9-backup -R patatties/TABModLoader-backup -D $d`. **That repo must stay private.**
   - Optionally, get the loader source for reference: `git clone https://codeberg.org/JKstring/TABModLoader C:\Mods\_downloads\TABModLoader-src`.
3. **Reference assemblies.** The build needs them:
   ```powershell
   $exe = Get-ChildItem C:\Mods\_downloads\TABModLoader-v1.1.9\unzipped -Recurse -Filter TheyAreBillions_ModLoaderUpdate.exe | Select-Object -First 1
   .\tools\extract-refs.ps1 -LoaderExe $exe.FullName
   ```
   `C:\Mods\TAB-refs` must now contain `dxvision.dll`, `dxplatform_desktop.dll`, `0harmony.dll`, `steamworks.net.dll` and `TheyAreBillions.exe`.
4. **Decompile, for research only:**
   ```powershell
   ilspycmd -p -o C:\Mods\TAB-decompiled\TheyAreBillions_ModLoader C:\Mods\TAB-refs\TheyAreBillions.exe
   ilspycmd -p -o C:\Mods\TAB-decompiled\DXVision            C:\Mods\TAB-refs\dxvision.dll
   ilspycmd -p -o C:\Mods\TAB-decompiled\DXPlatform_Desktop  C:\Mods\TAB-refs\dxplatform_desktop.dll
   ```
   - When researching game behaviour, use these. Don't use the obfuscated vanilla exe, whose engine DLLs are encrypted.
   - The old PC also had small hand-made decompiles of `AX.ModLoader.Mod` and `AX.ModLoader.ModManager`. Those classes are in the `TheyAreBillions_ModLoader` output too.

## 5. Install loader + mod in the game (ask the user first)

Run the repo's own installer with the game folder:

```powershell
.\install.ps1 -GameDir $env:TAB_GAMEDIR
```

The installer does the following:
- it checks the loader's SHA256;
- it keeps the original exe as `TheyAreBillions.original.exe`;
- it installs the latest released mod.

Note: a Steam update or "verify integrity" undoes the loader. Then run `install.ps1` again.

## 6. Build and deploy the development version

```powershell
dotnet build src/TABMultiplayer -c Release -p:DeployToGame=true
```

The output must end with `Mod deployed to <game>\Mods\TABMultiplayer`.

The mod's auto-updater does **not** overwrite a local build that is newer than the latest release (see `Updater.cs`), so a development build stays in place.

## 7. Ini, logs and saves on this PC

- `<game>\Mods\TABMultiplayer\TABMultiplayer.ini` is the **player's** ini. Keep it on play settings: `AutoRun` empty, `NetMode=off`, `RecordTicks=0`.
  - run-tests sets its own test settings and restores the player's ini afterwards.
  - The old PC's test-settings backup ini did not move over. You don't need it, because run-tests passes its settings itself (`-Extra`).
- `<game>\Mods\TABMultiplayer\pinned-saves` is empty on a new PC. Tests with `-Save "<name>"` need a save copied there first. New-map tests (`AutoSessionSave=newmap:...`) don't need one.
- Logs:
  - `<game>\Mods\TABMultiplayer\TABMultiplayer.log`
  - `Documents\My Games\They Are Billions\ZXLog.txt`

## 8. Steam Cloud

Steam Cloud syncs the saves between both PCs.

1. Check `C:\Program Files (x86)\Steam\logs\console_log.txt` for `cloudconflict`. The old PC had an open conflict dialog, caused by test saves.
2. If you find one, the user must resolve it in Steam. The advice is to keep the local files.
3. Old test saves named `Co-op 2026-11-29 22xx` may arrive through the cloud. Delete them only with the user's OK. That item is in to-do.md.

## 9. Smoke test (only with the user's OK)

1. Ask whether the user is playing. Only start once they say it's fine.
2. Run one short two-window new-map test:
   ```powershell
   .\tools\run-tests.ps1 -Runs 1 -Parallel 2 -Extra "AutoSession=auto;AutoSessionPlayers=2;AutoSessionSave=newmap:1,0,2;NetMode=off;ReplayInputs=;RecordTicks=900"
   ```
3. Check that the windows are in sync and that the `RenderSmoothness` lines in the log are below 30%.

## 10. Wrap up

1. Write a short memory for this PC with:
   - the game folder;
   - that `C:\Mods` is ready;
   - that the working rules are in CLAUDE.md.
2. Add a row to changelog-decisions.md ("development PC set up").
3. Commit and push only the repo files you changed. Nothing from `C:\Mods`.
4. Give the user a short summary in Dutch: what works, what is missing, and what the next item in to-do.md is.
5. Ask whether to continue with it.
