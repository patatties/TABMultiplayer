# Steam test with a friend

Goal: two (up to four) different Steam accounts on different PCs play together over Steam, through the
multiplayer screen, and stay in sync. Steam connects the players (relayed by Steam when needed): no port forwarding.

Checked on one PC (one Steam account): the Steam lobby is created, "Invite Steam friends" opens Steam's
"Choose Friend to Invite" dialog, and a second window finds the lobby in the list. Joining over Steam needs two
different accounts, so that part is what this test is for.

## What every player needs

- They Are Billions 1.0.14.29 on Steam, with TABModLoader v1.1.9 and the mod installed:
  step by step in [install.md](install.md).
- **Exactly the same TABMultiplayer build**: the host publishes it with `tools\release.ps1`, and every game installs
  it by itself at the next start.
  The game checks this itself: the first line of each log shows the build (for example `build C21B4A102820`), and a
  guest with a different build can't join.
- Steam friends with the host, and the Steam overlay enabled (Steam > Settings > In Game).

## Host (player 1)

1. Start the game from Steam. In the main menu: **Multiplayer** > **Host game**.
2. **Steam lobby: Friends only** (or Public). Optional: a password. Leave "Who can join" on LAN / internet.
3. **Create lobby**. Then choose what to play:
   - **A new map**: click **New map**, then the buttons next to it to pick the theme, the duration (80–150 days) and
     how many infected. Every player builds the same map from the same seed; nothing has to be sent.
   - **A save game**: pick it under "Or continue a save game". The save is sent to everyone before the start.
4. **Invite Steam friends** and pick your friend.
5. When everyone shows **ready**: **Start game**.

### Saving and continuing later

- A co-op game on a new map is called **"Co-op <date> <time>"** (for example `Co-op 2026-11-30 1530`).
- The host ends the game with **Save and Exit** (Esc menu), as in a normal game. The guests then see
  "The host saved as '…' and left" and can play on alone, but only the host's save counts.
- To continue together: the host chooses **Host game** again and picks that save under "Or continue a save game".
  The guests get the host's save, so it does not matter what they saved themselves.

## Guest (player 2, 3, 4)

1. Accept the invite in Steam chat, or right-click the host in the friends list > **Join Game**.
   The game opens the multiplayer screen and joins by itself (also when Steam has to start the game first).
   Or: Multiplayer > Find game > the line marked **Steam (friend)** > Join.
2. If the lobby has a password: type it under Find game first, then use Join in the list.
3. Click **Ready**. When the host starts, the save arrives and loads. It is stored separately, in
   `Documents\My Games\They Are Billions\Saves\TABMultiplayer-session`, so your own saves stay untouched.

## What to test

| # | Do | Expect |
|---|---|---|
| 1 | Guest: join, chat, change colour/team, Ready | The host sees it at once |
| 2 | Everyone: play for a few minutes, everyone giving orders (move, attack, build, research, Chase, repair) | Everyone sees the same thing. Log: `Lockstep: in sync with player ...`, no `DESYNC` |
| 3 | One player: press Space; the others press Space within 20 s | The game pauses once everyone agreed; Space again resumes |
| 4 | Esc menu | Opens, but the game keeps running (no free pause) |
| 5 | Alt-tab out of the game for 30 s | The others keep playing normally (the window keeps running in the background) |
| 6 | A guest closes the game | The others see "Player N left the game" and keep playing |
| 7 | (Optional) A guest with an older or newer zip joins | Refused with a message naming both builds |

## Afterwards: send these files to the host

- `<game>\Mods\TABMultiplayer\TABMultiplayer.log`
- `<game>\Mods\TABMultiplayer\runs\` (the newest folder: the recording of the game, for desync analysis)

Look for: `SteamNet:` lines (lobby, P2P), `Session:` lines (join, save transfer), `Lockstep:` lines
(in sync / DESYNC / left), `PauseVote:` lines, and any `[ERROR]`.
