# TABMultiplayer

Experimental co-op multiplayer mod for *They Are Billions* (up to 4 players in one colony), loaded by
[TABModLoader](https://codeberg.org/JKstring/TABModLoader). Play over Steam (invite your friends), on your LAN, or by
IP address. Lockstep design: only player commands are exchanged; the simulation is made deterministic.

## Install (for players)

You need *They Are Billions* from Steam (version 1.0.14.29). Close the game, then:

1. Press the **Windows key**, type **PowerShell** and press **Enter**.
2. Copy this line, paste it into the blue window (right-click pastes) and press **Enter**:

   ```powershell
   irm https://raw.githubusercontent.com/patatties/TABMultiplayer/master/install.ps1 | iex
   ```

3. Wait for **All done!**, then start They Are Billions from Steam as usual. The main menu now has **Multiplayer**.

The installer finds the game through Steam, installs the mod loader (TABModLoader 1.1.9, checked with its SHA256;
your original game program is kept as `TheyAreBillions.original.exe`) and the latest version of this mod. After that
the mod **updates itself** at every game start. Run the same line again any time to repair the installation.

If it says Windows does not allow changes: right-click PowerShell > **Run as administrator** and try again.
If your game is not in Steam's library: [install.ps1](install.ps1) takes `-GameDir "<game folder>"`.

**Uninstall** (puts the original game back):

```powershell
& ([scriptblock]::Create((irm https://raw.githubusercontent.com/patatties/TABMultiplayer/master/install.ps1))) -Uninstall
```

Installing by hand instead: [docs/install.md](docs/install.md).

**Playing:** Multiplayer > Host game > Create lobby, choose a **new map** (theme, duration, infected) or a **save game**,
invite your Steam friends and start. End with **Save and Exit**; to continue together, the host picks that
"Co-op <date> <time>" save next time. Step by step: [docs/steam-test.md](docs/steam-test.md).

**Game mode** (the host's **Mode** button in the lobby):
- **One settlement** (default): everyone commands the same colony.
- **Co-op**: every player has an own settlement (own Command Center, resources, research, mayors and army) on a
  bigger map, spread around the middle; players with the same **Settlement** number share one. Zombie swarms are spread over all settlements.
  A settlement whose Command Center falls is out; the others play on. In a shared settlement the players vote on the mayor.
- **Versus**: like co-op, but the settlements start in the corners and fight each other as well; the last one standing wins.

Host options (lobby):
- **Resources** x1 / x1.5 / x2 / x3: income (wood, stone, iron, oil, gold), capacity (food, energy, workers, storage) and a new map's start stock, the same for everyone. Gets a game, versus above all, going faster.

In the game:
- **Enter** opens the chat line, Enter sends it, Esc closes it. In versus, start a line with **/t** to send it to your own settlement only.
- Hold **Tab** for the player overview (settlement, ping, status, colonists, army).
- **Alt + click** on the map pings that spot for everyone.
- **Space** asks the others to pause. The game pauses once everyone has agreed.
- The host's Esc menu has **Save (keep playing)** and **Save and Exit**. Multiplayer games are saved in their own folder (`Saves\Multiplayer`), apart from single-player saves. To play on later, the host opens a lobby and picks the save under **Or continue a multiplayer save**; the mode comes from the save and everyone who joins under the same name gets their own settlement back. A settlement without its player stays and defends itself.
- If the game gets **OUT OF SYNC** (a bug: please send the logs), the host reloads everyone automatically a few seconds later (at most 3 times in 10 minutes): everyone gets the game as it is on the host's PC and plays on. The host can also type **/resync** in the chat.
- Lost the connection? Join the host again the same way (Steam: **Join game** in the friends list). A moment later everyone reloads the game and you have your colony back.
- At the end, the GAME WON / GAME LOST window shows a row per player (result, zombies killed, most colonists, losses).
- The line at the top shows everyone's ping. With a high ping the input delay goes up by itself ("delay … ms").

Replays: every multiplayer game is recorded in `Mods\TABMultiplayer\replays` (the last 30). To watch one, put
`PlayReplay=<folder name>` in `Mods\TABMultiplayer\TABMultiplayer.ini` and start the game: from the main menu it plays
that game again with the whole map visible (your own clicks do nothing). Remove the line afterwards. It needs the same
mod version as the game was played with.

**Options > Multiplayer** (main menu, and the **Options** tab of the Multiplayer window) has two columns. Every choice
says what it buys: **[MORE TICKS]** (the simulation runs faster) or **[MORE FPS]** (smoother picture, often at the cost of ticks); **[STABLE]** is the tested choice. For the most ticks: Drawing tied to the tick, Debug logs off, Far zombies every 2nd tick. They apply from the next game.
- **This PC**: Drawing (tied to the tick, or apart from it: more frames on busy maps, experimental), Physics thread,
  Off-screen units and Extra frames (these three only with drawing apart from the tick), Smooth units, Auto update, Game zip.
- **Game (host's choice)**: Debug logs (every PC records every tick, to find a desync) and Far zombies (idle zombies
  far from every colony think every 2nd tick). When you host, yours go to every player.

**Game zip**: after every multiplayer game (won, lost or left) the mod writes one zip into
`ModsTABMultiplayergame-zips` (the last 20): the replay, your log of that game, the game's own log, and on the host
the logs the other players sent. Send that one file when something went wrong. To play such a game again, put
`PlayReplay=<zip name>` in the ini (the zip in `game-zips`, or a full path to it).

## Performance

The game simulates every zombie on the map, also the ones you do not see, and in multiplayer every PC computes the
same simulation. So the number of zombies (map size and infected level) sets the speed, more than your graphics card.
A tick is one simulation step; the game runs at full speed at 30 ticks per second. The top line in a game shows
"N fps, M ticks/s". The slowest PC in a game sets the ticks for everyone.

Measured with the mod builds of 2026-12-02 (one player in a multiplayer lobby unless noted; empty = not measured):

| PC | Map | Drawing | Frames/s | Ticks/s |
|---|---|---|---|---|
| Intel i5-13600K (desktop) | 512, nightmare | tied to the tick | 22 | 22 |
| Intel i5-13600K (desktop) | big, nightmare, 1 Command Center | apart from the tick | ~60 | |
| Intel i5-13600K (desktop) | big, high | apart from the tick | ~150 | |
| AMD Ryzen 9 8945H (laptop) | 512, nightmare | tied to the tick | 11 | 11 |
| AMD Ryzen 9 8945H (laptop) | 512, nightmare | apart from the tick | 30-35 | 9.5 |
| AMD Ryzen 9 8945H (laptop) | 512, medium, 2 players (both windows on this laptop) | tied to the tick | 22 | 22 |

The numbers are from the start of a game (day 1); later in a game, with more buildings and units, they can be lower.
Performance mode (lobby) lets far-away zombies think every other tick, which gives a few more ticks per second on
the biggest maps. Work on more speed is ongoing ([to-do.md](to-do.md)).

---

## For developers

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
