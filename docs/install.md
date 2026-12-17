# Installing TAB Multiplayer (for a player with only the Steam game)

This is for a friend who has *They Are Billions* from Steam and nothing else. It takes about 10 minutes.
You need two things: the **mod loader** and the **mod**, both free downloads. After that the mod keeps itself
up to date: at every game start it installs a newer version by itself.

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

1. Download `TABMultiplayer.zip` from the latest release: <https://github.com/patatties/they-are-billions-online/releases/latest>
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
3. Open the log. Near the top it should say `TABMultiplayer ... build ... loaded`, then `Updater: up to date`
   (or that it installed a newer build and restarted the game), and a bit later `SteamNet: ready as <your Steam name>`.
4. The main menu has a new entry: **Multiplayer**.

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

## Updates

Installed mods update themselves: at every start the game checks the latest release on GitHub. If there is a
newer build, it downloads it, replaces `TABMultiplayer.dll` (your settings, logs and recordings stay) and restarts
the game once. To switch this off, set `AutoUpdate = false` in `Mods\TABMultiplayer\TABMultiplayer.ini`.

All players need **exactly the same build**; the game checks it and refuses a guest with another build. So when
someone could not join with "Different mod version", restarting the game usually fixes it.

## For the host: publishing a new version

```powershell
powershell -ExecutionPolicy Bypass -File .	ools
powershell -ExecutionPolicy Bypass -File .\tools\release.ps1 -Notes "what changed"
```

This builds the mod, installs it into your own game, and publishes it as a GitHub release (`build-<date>`, with
`TABMultiplayer.zip`). Everyone else gets it at their next game start. Commit and push first; the script refuses
otherwise. (`tools\package.ps1` still makes a zip without publishing, for testing.)
