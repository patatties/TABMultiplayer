# Instructions for Claude (TABMultiplayer)

Co-op multiplayer mod for *They Are Billions*: lockstep design over Steam P2P, LAN or IP, loaded by TABModLoader.
The user talks to you in Dutch. Answer in Dutch.

**This repo is PUBLIC.** Never commit any of these:
- decompiled game code, game or engine DLLs, or savegames (see `.gitignore`);
- personal data, such as Steam IDs or friends' names from logs or screenshots.

## Base rules (user, 2026-12-05; they come first)

These are the user's programming rules for all his projects (also in his general `agent.md`).

- **Claude is the coordinator.** Claude does not develop or research anything itself, except very short, quick things. All bigger work goes to sub-agents. Claude stays available to talk with the user while the sub-agents work.
- **Version number in the main menu.** Every mod build shows its version (release tag or build id) small somewhere in the main menu, for troubleshooting and testing.
- **Auto-update.** Mods and exes kept in public repos update themselves at start (this mod: `Updater.cs`, GitHub releases).
- **Repacked games are stateless.** A game repacked into one .exe stores settings and all stateful data in `Documents\My Games\<game>`, never next to the exe.
- **Modern LAN and Steam play.** Current LAN and Steam networking, with an interface that fits how the game always looked and makes playing over the internet through Steam easy. For games not on Steam (or hard to get there, or not Steam-native), use Spacewar (Steam app 480). A lobby browser, so people can easily find running games.
- **Tests run in the background.** Test runs that do not need the user run on their own in the background: no sound, and no grabbing of mouse or keyboard (no focus stealing, no key or mouse injection into the desktop), so the user can keep working undisturbed on the development machine.

## Start of every session

1. Read [to-do.md](to-do.md). It lists all open work, most urgent first.
2. Read the top of [changelog-decisions.md](changelog-decisions.md). It records what was decided recently, by whom, and why.
3. Check the private tracker `patatties/gamesdev-tracker` for open issues with label `tab` (user, 2026-12-11):
   `gh api "repos/patatties/gamesdev-tracker/issues?labels=tab&state=open"`. Add each to to-do.md and do it
   by the rules here. Release through `tools/release.ps1` only after the user's explicit yes. Then comment on the
   issue with what now works (exact switch names, an example command line, the release it shipped in, anything
   that differs from the request) and close it; partly done: comment what is left and leave it open. Questions
   for the requesting project go in an issue comment. Never paste personal data there (Steam IDs, names).
4. Continue with the first open item in to-do.md. Ask the user first if the item needs them.

## Working rules (agreed with the user)

- **When the user reports something new:** add it to to-do.md and commit, then start sub-agents for the open items at once, with one coordinating testing agent that runs every game test (never two test runs at the same time), and push them through to done (user, 2026-12-04).
- **to-do.md is the single list of open work.**
  - Add every new problem, wish or idea, whether it comes from the user, a test or a log.
  - When an item is done, remove it and record it in changelog-decisions.md.
  - Commit this in the same commit as the change itself.
- **changelog-decisions.md** gets a row under today's date (newest first). Columns: Who (user / Claude), Kind (Decision / Change), What, Why.
  - Include the user's answers to your questions and the defaults you pick for them.
  - Small fixes stay in git history only.
- **Commit and push** after each piece of work. Releasing goes through `tools/release.ps1`. Friends get the mod via auto-update from this repo's GitHub releases, so a release reaches real players: only release tested builds.
- **Test scope (user, 2026-12-05).** Before every release: `tools/test-programme.ps1` (3 batches, ~7 min; user 2026-12-05: "Versimpel!"). `-Full` only after big changes to the simulation or the network. Give the testing agent one candidate at a time; do not keep adding branches to a running test.
- **Validate changes yourself.** Don't rely on the user's eyes.
  - After any change to rendering, the clock or simulation, run `tools/run-tests.ps1` with two instances, with the camera-follow switches `TestKeepLocalSelection` and `TestCameraFollowSelection` in the ini. Then check the sync result and the `RenderSmoothness` log lines: above 30% means jitter, normal is 0.7–16%.
  - For visual things (menus, messages, glitches), take a screenshot of the game window itself and look at it: run-tests `-Actions "..:N:Shot"` (into `runs\shot-N-<s>.png`) or ui-check `shot <name>`. Both use `PrintWindow` with `PW_RENDERFULLCONTENT`, which works while the window is covered. Never `CopyFromScreen` of the desktop: that needs the window on top, and it captures the user's screen.
- **Never start game windows while the user plays.** run-tests, ui-check and play-two all start game windows.
  - Announce before launching, and make sure the user is not playing. Once, the user's real Steam session ran in a test window and desynced.
  - Test scripts must restore the player's ini. The normal play ini has `AutoRun` empty, `NetMode=off` and `RecordTicks=0`.
- **Ask before changing anything in the game folder** other than deploying the mod.
- **Ticks first.** The goal is 30 ticks per second, also on 512 nightmare; frames per second come only after that. Below 30 ticks, extra frames are pointless: the game state only changes once per tick, so they show the same state again and cost ticks. Drawing apart from the tick was explored and removed for this reason (2026-12-02). Only work that makes a tick cheaper counts, and each step is measured.
- Desyncs are fixed at the cause. Since 2026-12-02 the host reloads everyone automatically after a desync (at most 3 per 10 minutes), but the desync stays visible in the log and its diagnostics files are always written.

## Determinism rules (strict)

Every PC must compute exactly the same simulation. Code that runs in the simulation (the logic tick, physics, order application, the frame queues, a level load) must follow these rules. UI, logging, networking and file names may do anything, as long as they never write simulation state.

- **No unseeded or local sources** in simulation paths: no `new System.Random()` without a fixed seed, no `Guid.NewGuid()`, `DateTime.Now/UtcNow`, `Environment.TickCount`, `Stopwatch` or frame time. Use the game's seeded random (SimRandom routes `DXRandom` on the logic tick), `DeterministicClock.Ticks` or `GameTime`. A fixed-seed `System.Random` from simulation data is fine (e.g. ExtraCommandCenters, Mayors).
- **Ordered iteration only.** Never let the iteration order of a `Dictionary` or `HashSet` decide a result (which entity first, which target, the order of effects). Sort by a stable key (entity ID) first, or iterate an ordered list. Sums, counts and per-key assignments are order-free and fine.
- **Threads.** Simulation state is written only on the logic tick, the physics step, or between ticks on the main thread. Parallel work (`ParallelZombies.For`, `Parallel.For`) may only touch the item of its own index, and results that touch shared state are applied afterwards in list order. Never read or write simulation state from UI, network or timer threads. Next to a running tick (`DeterministicClock.LogicOverlapping`, `PendingFrame`): no input, no orders, no frame queues, no economy switch, and no physics (2026-12-02: physics next to drawing desynced).
- **No per-frame simulation.** Anything that runs per drawn frame (render updates, camera, UI) must not change simulation state: frame counts differ per PC. The render's position writes are display-only (RenderPosition).
- **State that survives a level load** (statics of the game or the mod) must be reset at every game start (example: the colonists' round-robin counter, 2026-12-02).
- **Test before committing** any change to the clock, the simulation or the frame order: run-tests with two windows (fuzz with bots, latency and a slow window 2, plus a resync test), and a replay with `VerifyDeterminism`.

## Useful commands

```powershell
.\tools\deploy.ps1                                                  # build + deploy + Smart App Control check (rebuilds if blocked)
dotnet build src/TABMultiplayer -c Release -p:DeployToGame=true   # build + deploy without the check
.\tools\run-tests.ps1 -Runs 1 -Parallel 2 -Extra "AutoSession=auto;AutoSessionPlayers=2;AutoSessionSave=newmap:1,0,2;NetMode=off;ReplayInputs=;RecordTicks=900"
.\tools\run-tests.ps1 ... -Actions "40:1:QueueTest"               # also UiTest, BuildMenuTest, EnergyAreaTest, EnergyOverlayTest, SaveTest, ChatTest, PingTest, Close, Shot, Freeze, Kill, PauseKey
.\tools\test-programme.ps1                                        # release gate (~7 min): co-op fuzz, replay check, features, over LAN (2 windows) + canary saves; -Full; -Only <steps>; -List
.\tools\release.ps1
.\tools\workshop.ps1 [-DryRun] [-Visibility private|friends|public]  # the latest release to the Steam Workshop (ask the user first)
```

- **Test programme (release gate).** `tools\test-programme.ps1` runs one batch at a time through run-tests.ps1 (two windows, a real LAN lobby: `AutoSessionAddress=lan`), each step PASS/FAIL from log lines, summary in `<game>\Mods\TABMultiplayer\runs\_programme\<time>\summary.txt`. Canary single-player saves go into every test save folder first and must stay unchanged and listed after every step; the real `Saves` and Saved Games folders must stay byte-identical. `-CheckLogs <folder> -Only <step>` judges existing logs without starting the game. Steps and checks: [docs/test-programme.md](docs/test-programme.md).

- **Replay verification (fast regression test on one PC).** Every session game records `replays\<date>-<name>\replay.txt` with its orders and, every 30 ticks, its state hash (also with debug logs off). Play it back with the ini keys `PlayReplay=<folder name>`, `FastForwardSpeed=10` (up to 10 ticks per drawn frame) and `VerifyDeterminism=true` (the default). The log then ends with `REPLAY VERIFIED: 0 DESYNCS`, or stops at `REPLAY DESYNC AT TICK …` with the differing entity types, draw counters and stocks, and writes that tick's rows to `runs\desync-…`.

- `-Save "<name>"` needs a copy of that save in `<game>\Mods\TABMultiplayer\pinned-saves`. For new-map tests use `-Save newmap` with `RestoreSaveOnStart=` in `-Extra`.
- Test windows save into `Documents\My Games\They Are Billions\Saves.tests[.iN]` (`TestSaveFolder`), never into the Steam Cloud folder `Saves`.
- Test windows run silently in the background (`TestBackground=true`, set by run-tests and ui-check; `Determinism/BackgroundTest.cs`): windowed 1280x720 (`TestWindowSize`, `0` = the player's resolution), shown without activation at the bottom of the z-order, never focused (so they never read the real mouse or keyboard and never clip the cursor), BASS output muted, and Configuration.txt never written. Drive them only through trigger files and in-process input (UiTest, HoverTest, ChatTest); the watchdog only posts WM_MOUSEMOVE to the window. Posted keys (`Space`) are dropped by a window without focus: use `PauseKey`. Never minimize a test window (a minimized window stops drawing, and lockstep then waits). `-Extra "TestBackground=false"` gives the old visible windows; play-two always runs them visible.
- QueueTest needs a save with a building that trains (`-Save alphabeta12`, `AutoSessionSave=alphabeta12`); on a new map it reports FAIL.
- Logs of every batch are kept in `<game>/Mods/TABMultiplayer/runs/_logs`; a window stuck in Loading gets a stack dump in `runs`.
- Smart App Control can block a fresh mod DLL: the game then runs without the mod and our log stays empty. Deploy with `tools\deploy.ps1`.
- With `TestDifferentSettingsInstance2=true`, the watchdog's key nudges can move window 2's camera, so a black view in window 2 is expected.
- Fuzz test (desync hunting): `-Save alphabeta12` with `TestBotEveryMs=500` (random orders from every window). Add `TestLatencyMs=50` (simulated ping, round trip 2x) and `TestSlowFramesInstance2Ms=30` (window 2 as a slow PC, catch-up). On a lockstep DESYNC both players write `runs/desync-…-tick…-pN.txt`: diff them. In fuzz runs every seeded scene draw is logged ("SceneRandom tick"): diff the two logs to find the first extra draw.
- ui-check.ps1 `uicmds` include `newmap theme,dur,inf` and `maptheme`.
- Logs: `<game>\Mods\TABMultiplayer\TABMultiplayer.log` and `Documents\My Games\They Are Billions\ZXLog.txt`.
- Steam client log (for example the cloud-conflict dialog): `C:\Program Files (x86)\Steam\logs\console_log.txt`.
- **Where the time goes:** `tools/StackSampler/bin/Release/net8.0/StackSampler.exe <pid> 300 30 40` (build it once with `dotnet build -c Release` in that folder) samples the running game's managed stacks per kind of thread (zombie phase workers, logic task, main thread). Use it before optimising. `StackSampler.exe heap <pid> 4 30` counts the young (gen0) objects by type: what allocates right now (run without `Profile=true`, whose finalizers allocate themselves).

## Local folders outside the repo (per PC)

| Folder | What | How to get it on a new PC |
|---|---|---|
| Game folder | They Are Billions **1.0.14.29** with TABModLoader 1.1.9 installed (it replaces `TheyAreBillions.exe`). A Steam update or verify undoes this. | Run `install.ps1` (see README), or follow the "Install (test PC)" steps in the README |
| `C:\Mods\_downloads\TABModLoader-v1.1.9` | The loader zip. SHA256 `3b4a0860…c12b`, full hash in docs/install.md | codeberg.org/JKstring/TABModLoader/releases, or the **private** backup repo `patatties/TABModLoader-backup` (release v1.1.9-backup). That repo must stay private: the loader embeds the game engine. |
| `C:\Mods\TAB-refs` | Reference assemblies the build needs | `tools\extract-refs.ps1 -LoaderExe <...>\TheyAreBillions_ModLoaderUpdate.exe` (see README) |
| `C:\Mods\TAB-decompiled` | Decompiled loader + engine, for research only. Research the loader's decompile (`TheyAreBillions_ModLoader`, `DXVision`), not the obfuscated vanilla exe. | Copy it from the old PC, or decompile the refs again with `ilspycmd -p -o <dir> <dll>` (`dotnet tool install -g ilspycmd`) |
| `C:\Mods\_backup` | Original game exe and save backups | Make a new backup of the original exe before installing the loader |

These folders never go into this repo, and also not into OneDrive.

**The game folder differs per PC.** Set the user environment variable `TAB_GAMEDIR` to it. The build (`-p:DeployToGame=true`), run-tests, ui-check and play-two all use it; without it they fall back to the old PC's `F:\SteamLibrary\...`. The refs folder can be overridden with `-p:TabRefs=...`.

## New PC?

If `C:\Mods\TAB-refs` or `TAB_GAMEDIR` is missing, this PC is not set up yet. Follow [docs/new-pc-setup.md](docs/new-pc-setup.md) step by step before anything else. (Development moved to another PC on 2026-11-30.)

## Every change: goal, test and proof

Applies to every change to this game, big or small (full text: `C:\DEV\GamesDev\AGENTS.md` §8b). Write it down before you start (in the sub-agent brief and `work\notes\<topic>.md` or the commit/PR body) and carry it out afterwards:

1. **Goal** — what observable result must demonstrably get better for the user or player (behaviour and feel, not "improve X"), and which goal of this session and of the game does it serve? State the metric that improves, what existing behaviour must not change, and what is out of scope. Add nothing the user did not ask for that cannot show why the game gets better: a new option, button or screen usually makes the game worse.
2. **Test** — the concrete check(s) with expected result (measurement, log line, screenshot, test command, exe/repack test, self-update proof or a real click sequence on the build), plus the regression test for the core the change can touch (startup, main menu, host/join, saves, updater, existing tests). "Works" or "looks good" without an observation is not a test.
3. **Proof** — run the test on the real product (not just a unit test or mock), record the result (before/after, commands, logs, screenshot paths) and judge honestly whether the game or UI got worse. Test failed or it got busier, slower or needlessly complex: do not ship — revert or redesign, and say so.

**Done = written goal + executed test + delivered proof.** Without those three a change is not done, even if it compiles and the tests are green.
