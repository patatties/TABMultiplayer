<img width="662" height="601" alt="image" src="https://github.com/user-attachments/assets/ecba2aa8-f5db-473a-9aa3-1c3a5778fa77" />

# TAB Multiplayer

**They Are Billions, together.** Build one colony with up to 3 friends, or each defend your own settlement on a
shared map, or race each other to be the last one standing, while tens of thousands of zombies close in on all of you.

*They Are Billions* never had multiplayer. This mod adds it: invite your Steam friends with one click, play on your
LAN, or connect by IP address. Every PC runs the full game in perfect step with the others, so a horde that breaks
through your wall breaks through it for everyone at exactly the same moment.

> A free, unofficial fan mod. Not made or supported by Numantian Games. Use it at your own risk and keep backups of
> saves you care about.

## What you get

**Three ways to play** (the host picks the **Mode** in the lobby)
- **One settlement**: everyone commands the same colony. One builds the economy, another holds the walls, a third
  scouts with rangers. Every order from every player counts.
- **Co-op**: everyone gets their own Command Center, resources, research and army on a bigger map, side by side.
  The swarms come for all of you; help a neighbour or watch them fall. Friends with the same settlement number share
  one, and vote on the mayors together. Each settlement has its own energy area: nobody can build inside another
  player's area or let their own area overlap it. A building that is refused gives its resources back.
- **Versus**: like co-op, but you start in the corners and may attack each other too. Last colony standing wins.

**Start any game you like**
- A **new map**: choose theme, size, duration and how many infected (up to giant 512 x 512 on nightmare).
- One of your **own saves**, or continue an earlier **multiplayer game**: everyone who joins under the same name gets
  their own settlement back.
- **Resources x1 / x1.5 / x2 / x3** for a faster, more relaxed or more chaotic game.
- **Expert veterancy** (optional): five ranks instead of one, each harder to earn and with bigger bonuses, also for
  big units like the Titan. The top ranks give units special abilities.
- **Find open games**: *Multiplayer > Find game* lists the games of your Steam friends, your network and, if the host
  made the lobby public, players all over the world.

**Made for playing together**
- **Chat** (Enter). In versus, start a line with `/t` to talk to your own team only.
- **Ping the map** with Alt + click: "zombies HERE!".
- **See what your teammates are building:** their placements show at once as ghosts in their colour, also while paused.
- **See what your teammates selected:** a circle in their colour around their units and buildings; your own
  selection shows in your colour.
- **Veterans wear chevrons** above their heads, so you can spot your best troops at a glance.
- **Tab** shows every player: settlement, ping, colonists and army.
- **Pause together**: Space asks the others; the game pauses once everyone agrees.
- **Save and play on later.** The host saves from the Esc menu; multiplayer saves are kept apart from your own.
- **Dropped out?** Just join again. A moment later you are back in your colony.
- **End screen** with a row per player: zombies killed, most colonists, losses.

**It looks after itself**
- **Updates itself** every time you start the game. Everybody plays the same version without thinking about it.
- **Runs smoothly on big maps.** Zombies far from every
  colony think a little less often until they come closer. On a giant nightmare map with ~50,000 zombies a modern laptop keeps the full **30 game steps per second**.
- **Out of sync?** In the rare case the PCs disagree, the host corrects the difference while the game runs. If that
  is not enough, the host reloads everyone onto the same game automatically within seconds, and you play on.
- **Play again and again.** Leave a game and host or join the next one, without restarting They Are Billions.
- **Your own saves stay safe.** A multiplayer game never deletes your single-player saves or campaigns, and
  multiplayer saves are kept in their own folder. See *Lost a save or campaign progress?* below.
- **Replays**: every game is recorded, so you can watch it again with the whole map visible.

## What's new

- **Co-op: your own energy area.** Players can no longer build in each other's powered area or overlap it. A refused
  building gives its resources back.
- **Fixed:** in co-op the host could get "no energy" when building in his own powered area.
- **Desyncs are corrected while you play**, mostly without a reload.
- **Fixed:** a second Steam game without restarting They Are Billions could stand still at the start. Games one after
  another (Steam and LAN) now work.
- **Fixed:** after leaving a friend's game, your own saves could be missing from the main menu until you restarted.
- **Save guard:** saves and campaigns that an older version of the mod left in another folder are put back once,
  your save folder is backed up, and campaigns are copied to where Steam Cloud backs them up.

## Installing (5 minutes)

You need *They Are Billions* from Steam. Close the game, then:

1. Press the **Windows key**, type **PowerShell** and press **Enter**. A blue (or black) window opens.
2. Copy this line, paste it into that window (right-click pastes) and press **Enter**:

   ```powershell
   irm https://raw.githubusercontent.com/patatties/they-are-billions-online/master/install.ps1 | iex
   ```

3. Wait until it says **All done!**
4. Start They Are Billions from Steam as usual. The main menu now has a **Multiplayer** button. That's it.

The installer finds your game, installs the mod loader
([TABModLoader](https://codeberg.org/JKstring/TABModLoader), which loads mods into the game) and this mod. Your
original game program is kept as `TheyAreBillions.original.exe`, so you can always go back.

**"Windows does not allow changes"?** Right-click PowerShell and choose **Run as administrator**, then try again.

### "Windows protected your PC"

The first time you start the game after installing, Windows may show a blue **Windows protected your PC**
(SmartScreen) window. That happens because the mod loader is made by hobbyists and is not signed with a paid
certificate, so Windows does not know it yet. It is not a virus warning.

Click **More info**, then **Run anyway**. Windows remembers this, so you only do it once.

Do you get no Multiplayer button at all and no warning? Then Windows' **Smart App Control** may have blocked the mod
silently. Go to *Windows Security > App & browser control > Smart App Control* to check whether it is on. We are
working on signing the mod so this is no longer needed.

### Repairing, updating and removing

- **Something broken?** Run the same line from step 2 again. It repairs the installation.
- **Updates** come by themselves at game start (you can switch that off in *Options > Multiplayer*).
- **Steam updated or verified the game** and Multiplayer is gone? Run the line from step 2 again.
- **Uninstall** (puts the original game back):

  ```powershell
  & ([scriptblock]::Create((irm https://raw.githubusercontent.com/patatties/they-are-billions-online/master/install.ps1))) -Uninstall
  ```

Rather do it by hand, or is your game not in Steam's library? See [docs/install.md](docs/install.md).

## Playing

**Hosting:** *Multiplayer > Host game > Create lobby*. Pick a new map or a save, choose the mode, and invite your
friends from the Steam friends list (or give them your IP address). Press start when everyone is in.

**Joining:** accept the Steam invite, or right-click the host in your friends list and choose **Join game**.

**Stopping:** the host chooses **Save and Exit** in the Esc menu. Next time, the host opens a lobby and picks that
save under **Or continue a multiplayer save**.

Everyone needs the same version of the game (1.0.14.29, the current Steam version) and the mod; the auto-update takes
care of the mod.

### Tips

- **The slowest PC sets the speed for everyone.** The top line shows "fps" and "ticks/s". 30 ticks/s is full
  speed. Giant maps with many infected ask the most of a PC.
- **For the most speed** the host keeps *Options > Multiplayer > Debug logs* off. The speed-ups are always on;
  there is nothing else to set.
- **High ping?** The game adds a small input delay by itself, so it stays smooth. The ping of every player is at the
  top of the screen.

### Something went wrong?

After every game the mod writes one zip file into `Mods\TABMultiplayer\game-zips` in the game folder: the replay and
all logs of that game (on the host also the logs of the other players). Send us that one file with a short
description of what happened, or [open an issue](https://github.com/patatties/they-are-billions-online/issues).

**Lost a save or campaign progress?** Older versions of the mod could make the game save into another folder for a
while, so a save seemed gone. The mod now looks there once and puts such saves and campaigns back into your save
folder (`Documents\My Games\They Are Billions\Saves`) by itself. It never overwrites a file: a newer copy of a save you
still have goes to `Saves\TABMultiplayer-recovered`, and a save you deleted yourself stays deleted. At every start
the mod also keeps a copy of your save folder in `Documents\My Games\They Are Billions\TABMultiplayer\save-backups`
(the last 10 versions; campaign files it was about to touch also in `...\TABMultiplayer\campaign-backups`). Save files can't be renamed (the game ties them to their name): copy one back under
its own name while the game is closed.
TAB Multiplayer also keeps a copy of your campaign in Saved Games so Steam Cloud backs it up (the game itself never
uploads campaigns).

**Watching a replay:** put `PlayReplay=<folder name>` (a folder in `Mods\TABMultiplayer\replays`) or
`PlayReplay=<zip name>` in `Mods\TABMultiplayer\TABMultiplayer.ini` and start the game. Remove the line afterwards.

## License and credits

MIT licensed: see [LICENSE](LICENSE). The mod is loaded by [TABModLoader](https://codeberg.org/JKstring/TABModLoader)
(JKstring) and patches the game with [Harmony](https://github.com/pardeike/Harmony). Our physics library builds on
[Chipmunk2D](https://chipmunk-physics.net/) and musl's math functions. We also learned from
[TABMP](https://github.com/Tanaille/TABMultiplayer), Tanaille's independent multiplayer mod for the same game.
Details and license texts: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

---

## For developers

**This repo contains only our own code** (plus the open-source physics and math sources in `native/`, see
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)). Decompiled game code, game/engine DLLs and
savegames never go in here (see `.gitignore`). This folder is in OneDrive, so keep all
of that in local, non-synced folders (`C:\Mods\...`).

## Layout

| Path | What |
|---|---|
| `src/TABMultiplayer/` | Mod DLL (net472, Harmony 2.4.2 from the loader) |
| `mod/ModInfos.json` | Mod manifest for TABModLoader |
| `tools/extract-refs.ps1` | Extracts reference assemblies from the loader exe |
| `docs/` | Performance notes ([performance.md](docs/performance.md)), research notes (no game code, names only), design, install guide, Steam test |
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
