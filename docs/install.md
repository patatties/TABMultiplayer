# Installing TAB Multiplayer (for a player with only the Steam game)

This is for a friend who has *They Are Billions* from Steam and nothing else. It takes about 10 minutes.
You need two things: the **mod loader** (free, from the internet) and the **mod zip** (from the host).

> The mod replaces the game's start program. Your game and saves stay intact, and step 6 shows how to
> undo everything.

## 1. Check the game version

The mod loader is built for game version **1.0.14.29** (the current Steam version in November 2026).
If you see a version number on the main menu, check it; if it is different, tell the host first.
If you can't find it, just continue: if the game misbehaves after step 3, step 6 puts everything back.

## 2. Find the game folder

In Steam: **Library** > right-click **They Are Billions** > **Manage** > **Browse local files**.
A folder opens, for example `C:\Program Files (x86)\Steam\steamapps\common\They Are Billions`.
It contains `TheyAreBillions.exe`. Keep this window open; the steps below call it the *game folder*.

## 3. Install the mod loader (TABModLoader 1.1.9)

1. Download `ModLoaderUpdate.zip` of version **1.1.9** from the TABModLoader releases page:
   <https://codeberg.org/JKstring/TABModLoader/releases>
   (or ask the host to send you the same file).
   Check: the zip's SHA256 is `3b4a08605163ae4e5febb4726f98761a09cd05eb3148cf5abfd56f7f2405c12b`
   (PowerShell: `Get-FileHash ModLoaderUpdate.zip`).
2. Unzip it. Inside is `TheyAreBillions_ModLoaderUpdate.exe`.
3. In the game folder, **back up the original**: rename `TheyAreBillions.exe` to `TheyAreBillions.original.exe`.
4. Copy `TheyAreBillions_ModLoaderUpdate.exe` into the game folder and rename it to `TheyAreBillions.exe`.
5. Start the game from Steam as usual. The mod loader starts with it and creates a folder `Mods` in the
   game folder. When you see the main menu, close the game.

If Windows says "Windows protected your PC", click **More info** > **Run anyway**: the loader isn't signed.

## 4. Install the mod

1. The host sends you a file like `TABMultiplayer-20261129-1200.zip`.
2. Unzip it. You get a folder `TABMultiplayer` with `TABMultiplayer.dll` and `ModInfos.json`.
3. Copy that whole folder into `Mods` in the game folder, so you end up with:
   ```
   They Are Billions\Mods\TABMultiplayer\TABMultiplayer.dll
   They Are Billions\Mods\TABMultiplayer\ModInfos.json
   ```

The mod is **active automatically**: the loader loads every mod in the `Mods` folder. There is nothing to
switch on.

## 5. Check that it works

1. Start the game from Steam and wait for the main menu.
2. In `Mods\TABMultiplayer` there is now a file `TABMultiplayer.log` (and a settings file `TABMultiplayer.ini`;
   don't change it, the guest needs no settings).
3. Open the log. Near the top it should say `TABMultiplayer ... loaded` and a bit later
   `Steam: ready as <your Steam name>`.

If the log is missing, the folder is in the wrong place (check step 4.3). If the loader asks
"disable all mods?" after a crash, answer **No**.

Now you're ready: accept the host's invite in Steam (see [steam-test.md](steam-test.md), "Guest").

## 6. Uninstall / back to normal

- Delete the game file `TheyAreBillions.exe` and rename `TheyAreBillions.original.exe` back to `TheyAreBillions.exe`,
  **or** in Steam: right-click the game > **Properties** > **Installed Files** > **Verify integrity of game files**.
- Optionally delete the `Mods` folder.

Note: a Steam update of the game, or "Verify integrity", also removes the mod loader. Repeat step 3 then
(if the game version changed, the loader may not work until it gets an update).

---

## For the host: if Codeberg is gone

A private backup of TABModLoader lives at <https://github.com/patatties/TABModLoader-backup>. It has the
full Codeberg repo, with all tags up to v1.1.9, and the v1.1.9 `ModLoaderUpdate.zip` as a release file
(`v1.1.9-backup`). Download it with
`gh release download v1.1.9-backup --repo patatties/TABModLoader-backup` and send it to the guest yourself.
Keep that repo private: the loader exe contains the game's own engine code.

## For the host: making the zip

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\package.ps1
```

This builds the mod and writes `build\TABMultiplayer-<date>.zip` with only the DLL and `ModInfos.json`.
It also prints the build ID (the start of the DLL's SHA256). You and the guest need **exactly the same build**. The
game checks it: a guest with a different build gets a "Different mod version" window and can't join. After every change to the mod, send a new zip and install it
on your own game as well (`dotnet build src/TABMultiplayer -c Release -p:DeployToGame=true`).
