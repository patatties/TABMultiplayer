# Test programme (release gate)

User, 2026-12-05: "a test programme in which we test all the new features together again in a network setting, and a way
to add a single-player save before we run big test programmes, so we know when single-player saves are affected."

`tools\test-programme.ps1` starts game windows: never while the user plays (see CLAUDE.md). It runs one batch at a time
through `tools\run-tests.ps1` (never two at once), so run-tests' ini/options restore, dialog answering, stall detection and
log keeping all apply. Every session step uses two windows on this PC with a real LAN lobby (`AutoSessionAddress=lan`:
window 1 hosts on all interfaces, window 2 finds it with the LAN search and joins).

User, 2026-12-05 (later): "te intensief en te lang. Versimpel!" The default round is now three batches of a few minutes
each; the old 9-batch `-Quick` (~30 min) is folded into them.

```powershell
.\tools\test-programme.ps1                              # release gate: coop, replay-verify, features (~11 min)
.\tools\test-programme.ps1 -Full                        # + the extra steps (~35 min), only after big simulation/network changes
.\tools\test-programme.ps1 -Only coop,replay-verify
.\tools\test-programme.ps1 -List                        # steps and checks, starts nothing
.\tools\test-programme.ps1 -CheckLogs <dir> -Only features   # judge existing logs (TABMultiplayer.log, .i2.log) offline
.\tools\test-programme.ps1 -CampaignCanaryFrom auto     # also a campaign canary (newest *.zxcampaign of the real Saves, read only)
```

`-Quick` is still accepted and means the default round.

Results: `<game>\Mods\TABMultiplayer\runs\_programme\<time>\summary.txt` (one line per step), and per step `checks.txt`
(every check), `run-tests.txt` and both mod logs. The last lines of the summary: `ALL PASS`, `N STEP(S) FAILED`, or
`PROGRAMME ABORTED` (Ctrl+C or an error: not a gate result).

## Steps

Default round (release gate):

| Step | What it checks |
|---|---|
| coop | Co-op new map, 900 ticks, bots every 500 ms, 50 ms latency, slow window 2, camera follows the selection: both windows record to the end, no `DESYNC`, `in sync` lines, `RenderSmoothness` measured and no JITTER, bots gave orders, the host recorded a replay. The save guard rides along (`TestDocumentsFolder` = a fake Documents folder in the programme's output; it only affects the guard): it recovers `zz-canary-lost` from `Saves.i2` into `Saves` (exact copy with its .zxcheck), the source stays, a campaign canary is mirrored to the fake Saved Games. |
| replay-verify | One window plays coop's host replay (or the newest host replay) with `FastForwardSpeed=10`: `REPLAY VERIFIED: 0 DESYNCS`, no `REPLAY DESYNC` / `ENDED EARLY`. |
| features | alphabeta12 session: QueueTest and UiTest in both windows, ChatTest in both, PingTest both ways, the pause vote (request, agree, resume), EscTest (>= 150 ticks in 10 s with the menu open), host SaveTest (client told; the file is in `Saves.tests\Multiplayer`, nothing new in the single-player folder). At the end the client leaves with Exit (no save) (ExitTest): its menu lists its own saves at once and after the session ended; the host sees it leave and records to the end. |

Extra steps (`-Full`, or by name with `-Only`):

| Step | What it checks |
|---|---|
| one-fuzz | One settlement (shared colony) on alphabeta12, 900 ticks, bots, latency, slow window 2: in sync, smoothness. |
| versus-smoke | Versus new map with bots: in sync; both windows send a team chat line. |
| energy-buildmenu | Co-op new map: `EnergyAreaTest` and `BuildMenuTest` in both windows (cursor A/B, tick refusal, the own building stands, refunds, real per-frame cursor probes, build categories and placement). |
| desync-livefix | Window 2 turns 5 zombies at tick 300: the DESYNC is found at 300, `LIVE FIX VERIFIED`, no reload, in sync afterwards. |
| desync-reload | +1 gold at tick 300 with `LiveDesyncFix=false`: automatic resync 1 of 3, the client reloads, in sync after it. |
| rejoin | `TestRejoinAtTick=300`: window 2 drops its link and joins again, the host reloads (`RESYNC (reconnect)`), in sync afterwards. |
| back-to-back-one | One settlement, `AutoSessionGames=2` in the same processes: game 2 starts on both and stays in sync. |

Dropped on 2026-12-05: `reload-budget` (the 3-per-10-minutes budget is a counter; seen working), `back-to-back-coop`
(same code path as back-to-back-one; the bug it guards showed only over Steam, which no step here covers), `exit-host`
(the mirror of the client's exit). `coop-fuzz`, `ui-tests`, `exit-client` and `save-guard` live on inside `coop` and
`features`. Old step names given to `-Only` are refused with the list of current names.

After every step, for every step: the canary checks below, and run-tests reported no timeout, dialog or exception.
At the end: `final-saves` (full SHA256 of the real folders) and `ini-restored` (the mod ini byte-identical to before).

## Canary single-player saves

- **Made by the game itself, once.** A save can't be renamed (its password derives from its file name; `.zxcheck` is a
  checksum of the bytes), so step `canary-generate` (only when the canary store is empty, or with `-RegenerateCanary`) runs a single-player AutoRun of
  `-CanarySourceSave` (default alphabeta12) and the test action `CanarySave-<name>` (UI/CanaryCheck.cs) makes the game save
  itself as `zz-canary-sp` and `zz-canary-lost`. They are kept in `<game>\Mods\TABMultiplayer\canary`; copying them to
  other folders under the same name keeps them valid.
- **Put in place before the first step:** `zz-canary-sp` (+ the campaign canary) in `Saves.tests`, `Saves.tests.i2` and the
  fake Documents `Saves`; `zz-canary-lost` in the fake `Saves.i2` (the guard's recovery case). SHA256, size and time are
  recorded in `canary-before.txt`; `Mods\TABMultiplayer\canary-names.txt` tells the mod which names to look for.
- **After every step:** each canary file unchanged (SHA256, size, last write time); no top-level save, check or campaign
  file deleted from those folders (other changes are listed as info); every window's main menu listed the canary with the
  game's own list (`ZXSystem_StartScreen._SaveInfos`, log `Canary: main menu lists zz-canary-sp: yes (...)`) and the
  game's check calls it valid; the real `Documents\My Games\They Are Billions\Saves` and `Saved Games\...\Saves` unchanged
  (read-only listing of size and time; full SHA256 at the start and at the end). Any difference fails that step with the diff.
- The real save folders are only ever read. run-tests no longer backs up a same-named save into the real `Saves` while the
  test windows use their own folders (`TestSaveFolder`, the default).

## Not covered (needs real PCs or a person)

- Steam P2P (two Steam accounts on two PCs): every step here is LAN/TCP on one PC.
- A second physical PC on the LAN (latency and slow PC are simulated).
- The campaign itself (campaign dashboard, a campaign mission): only a campaign file canary, opt-in.
- Visual judgement: steps check log lines only; take screenshots (`Shot` action) when a look is needed.
