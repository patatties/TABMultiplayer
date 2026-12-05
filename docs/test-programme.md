# Test programme (release gate)

User, 2026-12-05: "a test programme in which we test all the new features together again in a network setting, and a way
to add a single-player save before we run big test programmes, so we know when single-player saves are affected."

`tools\test-programme.ps1` starts game windows: never while the user plays (see CLAUDE.md). It runs one batch at a time
through `tools\run-tests.ps1` (never two at once), so run-tests' ini/options restore, dialog answering, stall detection and
log keeping all apply. Every session step uses two windows on this PC with a real LAN lobby (`AutoSessionAddress=lan`:
window 1 hosts on all interfaces, window 2 finds it with the LAN search and joins).

```powershell
.\tools\test-programme.ps1 -Quick                       # release smoke (~30 min)
.\tools\test-programme.ps1                              # everything (~60-75 min)
.\tools\test-programme.ps1 -Only coop-fuzz,replay-verify
.\tools\test-programme.ps1 -List                        # steps and checks, starts nothing
.\tools\test-programme.ps1 -CheckLogs <dir> -Only ui-tests   # judge existing logs (TABMultiplayer.log, .i2.log) offline
.\tools\test-programme.ps1 -Quick -CampaignCanaryFrom auto   # also a campaign canary (newest *.zxcampaign of the real Saves, read only)
```

Results: `<game>\Mods\TABMultiplayer\runs\_programme\<time>\summary.txt` (one line per step), and per step `checks.txt`
(every check), `run-tests.txt` and both mod logs. The last lines of the summary: `ALL PASS`, `N STEP(S) FAILED`, or
`PROGRAMME ABORTED` (Ctrl+C or an error: not a gate result).

## Steps

| Step | Quick | What it checks |
|---|---|---|
| coop-fuzz | yes | Co-op new map, bots every 500 ms, 50 ms latency, slow window 2, camera follows the selection: both windows record to the end, no `DESYNC`, `in sync` lines, `RenderSmoothness` measured and no JITTER (worst 10 s and total reported), bots gave orders, the host recorded a replay. |
| replay-verify | yes | One window plays coop-fuzz's host replay (or the newest host replay) with `FastForwardSpeed=10`: `REPLAY VERIFIED: 0 DESYNCS`, no `REPLAY DESYNC` / `ENDED EARLY`. |
| one-fuzz | yes | One settlement (shared colony) on alphabeta12 with bots, latency and a slow window 2: in sync, smoothness. |
| versus-smoke | | Versus new map with bots: in sync; both windows send a team chat line. |
| energy-buildmenu | yes | Co-op new map: `EnergyAreaTest` and `BuildMenuTest` in both windows. Cursor A/B, tick refusal, the own building stands, refunds, the game's real per-frame cursor probes (accept, refuse, own grid and Command Center), build categories and placement; no `UiTest: FAIL`. |
| ui-tests | yes | alphabeta12 session: QueueTest and UiTest in both windows, ChatTest in both (no FAIL), PingTest both ways (the other window logs `pinged cell`), the pause vote (request, agree, resume), EscTest (>= 150 ticks in 10 s with the menu open), host SaveTest (client told; the file is in `Saves.tests\Multiplayer`, nothing new in the single-player folder). |
| desync-livefix | yes | Window 2 turns 5 zombies at tick 300: the DESYNC is found at 300, `LIVE FIX VERIFIED`, no `LIVE FIX FAILED`, no reload, in sync afterwards. |
| desync-reload | | +1 gold at tick 300 with `LiveDesyncFix=false`: automatic resync 1 of 3, the client reloads, both in sync after the reload, no DESYNC after it. |
| reload-budget | | A desync every 150 ticks with `LiveDesyncFix=false`: exactly 3 automatic reloads, then `no automatic resync: already 3`; both windows record to the end. |
| rejoin | | `TestRejoinAtTick=300`: window 2 drops its link and joins again (over LAN: the address the LAN search found), the host reloads (`RESYNC (reconnect)`), in sync afterwards, no DESYNC. |
| back-to-back-one | yes | One settlement, `AutoSessionGames=2` in the same processes (alphabeta12, then a new map), clients leave 10 s after the host: game 2 starts on both, 2 recordings each, in sync in game 2, the canary listed before both games. |
| back-to-back-coop | | The same for co-op (a new map, then alphabeta12), the host leaves 10 s after the client. |
| exit-client | yes | The client leaves with Exit (no save) (ExitTest): its menu lists its own saves at once and after the session ended, nothing gone; the host sees it leave and records to the end. |
| exit-host | | The same with the host leaving; the client plays on. |
| save-guard | yes | `TestDocumentsFolder` = a fake Documents folder in the programme's output: the guard works there, recovers `zz-canary-lost` from `Saves.i2` into `Saves` (exact copy with its .zxcheck), the source stays, a campaign canary is mirrored to the fake Saved Games; plus a co-op session in sync. |

After every step, for every step: the canary checks below, and run-tests reported no timeout, dialog or exception.
At the end: `final-saves` (full SHA256 of the real folders) and `ini-restored` (the mod ini byte-identical to before).

## Canary single-player saves

- **Made by the game itself, once.** A save can't be renamed (its password derives from its file name; `.zxcheck` is a
  checksum of the bytes), so step `canary-generate` (first run, or `-RegenerateCanary`) runs a single-player AutoRun of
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
