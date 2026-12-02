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
says what it buys; **[MORE TICKS]** means the simulation runs faster. For the most ticks: Debug logs off and Far zombies
every 2nd tick. They apply from the next game.
- **This PC**: Smooth units, Auto update, Game zip (and the folder to copy game zips to).
- **Game (host's choice)**: Debug logs (every PC records every tick, to find a desync) and Far zombies (idle zombies
  far from every colony think every 2nd tick and leave the physics until they move). When you host, yours go to every player.

Frames are always drawn tied to the tick: a tick comes first, extra frames only when there is time left.

**Game zip**: after every multiplayer game (won, lost or left) the mod writes one zip into
`Mods\TABMultiplayer\game-zips` (the last 20): the replay, your log of that game, the game's own log, and on the host
the logs the other players sent. Send that one file when something went wrong. To play such a game again, put
`PlayReplay=<zip name>` in the ini (the zip in `game-zips`, or a full path to it).

## Performance

The game simulates every zombie on the map, also the ones you do not see, and in multiplayer every PC computes the
same simulation. So the number of zombies (map size and infected level) sets the speed, more than your graphics card.
A tick is one simulation step; the game runs at full speed at 30 ticks per second. The top line in a game shows
"N fps, M ticks/s". The slowest PC in a game sets the ticks for everyone.

**Benchmark map** (used for every measurement below unless noted): a new map, theme **Dark Moorland**, size **Giant
(512 x 512 cells)**, infected **nightmare** (150% of the game's base zombie count; "high" is 100%), duration 150 days,
map seed 0. One player in a multiplayer lobby, one Command Center, measured on day 1 (the first ~900 ticks): about
130,000 entities, of which 48,000-56,000 zombies. Later in a game, with more buildings and units, it gets slower.

| PC | Map | Far zombies | Ticks/s |
|---|---|---|---|
| Intel i5-13600K (desktop) | Giant 512, nightmare (the user's own game) | every tick | ~22 |
| AMD Ryzen 9 8945H (laptop) | benchmark map | every tick | ~11-12 |
| AMD Ryzen 9 8945H (laptop) | benchmark map | every 2nd tick | ~13.4 |
| AMD Ryzen 9 8945H (laptop) | Giant 512, infected medium, 2 players (both windows on this laptop) | every tick | ~22 |

**Where a tick's time goes** (laptop, benchmark map, milliseconds per tick, profiler on; 30 ticks/s needs 33 ms):

| Part | Before the speed work (2026-12-01) | 2026-12-02, far zombies every tick | 2026-12-02, far zombies every 2nd tick |
|---|---|---|---|
| Ticks per second | ~6 | 12.1 | 13.4 |
| Time per tick (1000 / ticks per second) | ~165 | 83 | 75 |
| Physics, native step (Chipmunk, one core) | | 20 | 6 |
| Physics, before the step (speeds and masses, one by one) | | 6 | 12 |
| Physics, after the step (positions back) | | 2 | 2 |
| Zombie AI (all cores) | | 16 | 14 |
| Clock steps (positions, sprites) | | 5 | 5 |
| Frame start, camera, other systems | | 8 | 8 |
| Drawing (runs next to the logic, partly on the critical path) | | ~36 | ~36 |

Not all parts add up: drawing and the logic run at the same time. Before the speed work there was no breakdown; most of a tick
was then the zombies one by one on one core and the physics bookkeeping. Proposed next: our own build of the physics library
(open-source Chipmunk 7) with bulk calls instead of one call per body ([to-do.md](to-do.md)).

"Far zombies: every 2nd tick" (Options > Multiplayer, host) lets far-away idle zombies think every other tick and leave
the physics until they move, which gives more ticks per second on the biggest maps. Work on more speed is ongoing ([to-do.md](to-do.md)).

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
