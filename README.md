# TABMultiplayer

Experimental co-op multiplayer mod for *They Are Billions*, loaded by
[TABModLoader](https://codeberg.org/JKstring/TABModLoader). Lockstep design: only player
commands are exchanged; the simulation must be made deterministic.

**This repo contains only our own code.** Decompiled game code, game/engine DLLs and
savegames never go in here (see `.gitignore`). This folder is in OneDrive, so keep all
of that in local, non-synced folders (`C:\Mods\...`).

## Layout

| Path | What |
|---|---|
| `src/TABMultiplayer/` | Mod DLL (net472, Harmony 2.4.2 from the loader) |
| `mod/ModInfos.json` | Mod manifest for TABModLoader |
| `tools/extract-refs.ps1` | Extracts reference assemblies from the loader exe |
| `docs/` | Research notes (no game code, names only), design, install guide, Steam test |
| `changelog-decisions.md` | Decisions and bigger changes, by the user or Claude (keep it up to date) |
| `build/Mods/TABMultiplayer/` | Packaged mod after a build (git-ignored) |

## Reference assemblies (once)

The game exe encrypts its engine DLLs (Eazfuscator). The TABModLoader exe embeds them
unencrypted (Costura), so we extract them from there into `C:\Mods\TAB-refs`:

```powershell
.\tools\extract-refs.ps1 -LoaderExe "C:\Mods\_downloads\TABModLoader-v1.1.9\unzipped\TheyAreBillions_ModLoaderUpdate.exe"
```

## Build

```powershell
dotnet build src/TABMultiplayer -c Release                      # -> build\Mods\TABMultiplayer
dotnet build src/TABMultiplayer -c Release -p:DeployToGame=true # also copies to <game>\Mods\TABMultiplayer
```

Override paths with `-p:TabRefs=...` and `-p:GameDir=...`.

## Install (test PC)

1. Back up `TheyAreBillions.exe`. TABModLoader **replaces** it (v1.1.9 is built on game 1.0.14.29).
2. Rename `TheyAreBillions_ModLoaderUpdate.exe` to `TheyAreBillions.exe` in the game folder,
   then start the game once so it creates `Mods\`.
3. Copy `build\Mods\TABMultiplayer` to `<game>\Mods\`.
4. Check `<game>\Mods\TABMultiplayer\TABMultiplayer.log` and
   `Documents\My Games\They Are Billions\ZXLog.txt` (lines starting with `[TABMultiplayer]`).

Uninstall: restore the backup exe, or use Steam's "Verify integrity of game files".
