# Steam test with two accounts (phase A)

Goal: two different Steam accounts on two PCs play one shared colony over Steam P2P and stay in sync.
Smoke test on one PC, 2026-11-29: the lobby is created and Steam's "Choose Friend to Invite" dialog opens.

## What both players need

- They Are Billions 1.0.14.29 on Steam, with TABModLoader v1.1.9 and the mod installed:
  step by step in [install.md](install.md).
- **Exactly the same TABMultiplayer build**: the host makes a zip with `tools\package.ps1` and sends it.
  The game checks this itself: the first line of each log shows the build (for example `build C21B4A102820`), and a
  guest with a different build can't join.
- Steam friends with each other, and the Steam overlay enabled (Steam > Settings > In Game).

## Host (player 1)

1. Pick a savegame to play; the tests so far used `alphabeta12`. Campaign saves are untested.
   Note its exact name without extension.
2. In `<game>\Mods\TABMultiplayer\TABMultiplayer.ini`, set:
   ```ini
   SteamHost = alphabeta12
   AutoRun =
   ModeSequence =
   ReplayInputs =
   NetMode = off
   ```
3. Start the game from Steam. Wait on the main menu: after about 2 seconds the invite dialog opens.
4. Invite player 2. Then don't touch the menu: the game loads the save by itself once player 2 joins.

## Guest (player 2)

1. Nothing to set in the ini (a fresh default ini is fine).
2. Accept the invite in Steam chat, or right-click the host in the friends list > "Join Game".
   If the game isn't running, Steam starts it and joins automatically.
3. The save arrives from the host and loads. It is stored separately, in
   `Documents\My Games\They Are Billions\Saves\...\TABMultiplayer-session`, so your own saves stay untouched.

## What to test (both players)

| # | Do | Expect |
|---|---|---|
| 1 | Both: just play for 2 minutes, both giving orders | Both see the same thing. Log: `Lockstep: in sync at tick ...`, no `DESYNC` |
| 2 | Player 1: press Space | Gold text: "Pause requested (2 left)". Player 2 sees "The other player wants to pause" |
| 3 | Player 2: press Space within 20 s | Both pause |
| 4 | Either player: press Space | Both continue |
| 5 | Player 1: press Esc (menu) | The menu opens, but the game keeps running (no free pause) |
| 6 | Player 2: close the game (or pull the network cable) | Player 1 sees "The other player left the game" and keeps playing (after a cable pull: within 30 s) |
| 7 | (Optional) Player 2 installs an older or newer zip and joins | Player 2 gets the window "Different mod version" with both builds and leaves the lobby again. Player 2's log: `host runs mod build ... leaving the lobby`. The host's log: player 2 entered and left the lobby |

## Afterwards: send these files to the host

- `<game>\Mods\TABMultiplayer\TABMultiplayer.log`
- `Documents\My Games\They Are Billions\ZXLog.txt`

Look for: `Steam:` lines (lobby, P2P, save transfer), `Lockstep:` lines (in sync / DESYNC / left),
`PauseVote:` lines, and any `[ERROR]`.

Remove `SteamHost = ...` from the host's ini afterwards, or the game will host a lobby on every start.
