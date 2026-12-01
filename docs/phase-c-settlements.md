# Phase C: settlements (research and plan)

Status: 2026-12-01. Research from the loader's decompile (`TheyAreBillions_ModLoader`, `DXVision`). Only class and
member names appear here, no game code. "Verified" means the code was read; "inferred" means a conclusion.

## What the engine has (verified)

- **One colony object:** `ZXLevelState` (via `ZXLevelState.Current`, one per level).
  - Stored resources `_Wood/_Stone/_Iron/_Oil/_Gold` (under `_LockResources`).
  - Totals (`_TotalFood/Workers/Energy`, storage, colonists, production, gold per colonist, upkeep) are **rebuilt every frame**
    by `UpdateResourcesStats()` (from `OnStartFrame`), which sums every `Building` with `Team == Player`.
  - Bookkeeping that must be per settlement: `Food/Workers/EnergyReserved`, `*ProductionReserved`,
    `CommandCenterExtra*`, `NTurnsWithNegativeGold/Food`, market prices.
  - Research of the level: `_OnlyOneExecutedCommandsFinished` (`SetCommandExecutedForThisLevel` / `IsCommandExecutedInThisLevel`).
  - Mayors: `_MayorStates`, `IDMayor`, `_ChoosingMayor`. Trigger in `ZXSystem_GameLevel` at 30/200/600/1200 colonists;
    `ZXMayor.ActivateOnLevelState` grants techs, bonus entities, resources and **changes the shared default params per template**
    (`ZXDefaultParams.ApplyMods`).
  - Command Center: `_CurrentCommandCenter` (the first one with `Team == Player`); swarms head for `_DefaultCellInfectedDestiny`.
  - End of game: `_EndStatus`; loss through `EndGameIfDestroyed` / `EndGameIfInfected` -> `ZXSystem_GameLevel.EndGame(false)`.
- **No owner per entity.** `ZXEntity._Team` is Player / Zombie / NeutralJoinable / None / Independent, and `Team == Player`
  is hard-coded ~57 times. Hostility uses `Params.Nature` (Zombie vs Empire), not the team, so settlements never fight.
- **Energy:** coverage is one global grid (`SysMiniMapUpdater.LayerEnergy`, `CEnergyTransferer`); a shortage is decided
  globally in `SystemForBuildings.UpdateBuildings` (biggest consumers switched off).
- **Gold:** the Command Center pays the whole colony's tax minus upkeep (`CResourceGenerator`, `GoldGeneratedByCommandCenter`).
  With two CCs each would pay the global sum (inferred).
- **Costs:** `ZXCommand.CanPayResources` / `PayResources` / `AddResources` (refund) / `ReserveSupplies`; training in `Train`.
- **Deterministic mode runs entity logic one by one** (`DXGame.IsIADeterministic` -> `UpdateEntityIsolated`): one place to
  set "the current settlement" per entity.
- **Map generator** (`ZXLevelGenerator.Create`): one CC near the centre, many placements relative to it.
  Size is clamped to **128..512** cells; survival always uses 256. 512 = 4x the area of today's maps.
- **Veterans:** `Human.IsVeteran` = has `CVeteranUnit` (yes/no, no levels). Its `UpdateStyle` sets a colour-replace shader,
  saturation and hue on the sprite every update.

## Approach (Claude's plan)

1. **Owner table in the mod.** Every settlement keeps `Team = Player` (so the 57 engine checks keep working). The mod keeps
   `entity ID -> settlement`, set when an entity is created (by whoever built or trained it, or by position at the start),
   saved in a sidecar file next to the save, and included in the state hash.
2. **A `Settlement` object per settlement** holds its resources, reserved supplies, research set, mayor states and CC.
   The engine's `ZXLevelState` fields hold "the current settlement" only while the simulation works for that settlement:
   - around `UpdateEntityIsolated` (per entity),
   - around executing a player's command from lockstep input,
   - `UpdateResourcesStats` and the energy shortage run once per settlement with an owner filter.
   Outside the simulation (drawing, HUD, tooltips, buttons) the fields hold the **local player's** settlement.
   Swaps happen only on the logic thread between entities, so every PC does the same swaps in the same order.
3. **Selection and commands:** a player can only select and order entities of an own settlement (shared settlement: everyone in it).
4. **Defeat per settlement:** losing its CC ends that settlement (its players become spectators), not the game,
   unless it was the last one.
5. **Start:** after the map is generated, the mod places one extra CC (plus start area) per extra settlement, at a fixed
   deterministic spot; maps for 3–4 settlements use 512 cells.
6. **Colours:** a tint per settlement through the sprite's hue/shader, applied after the game's own style
   (and after `CVeteranUnit.UpdateStyle`). The veteran chevron is a separate marker, so veterans keep the settlement colour.

## Steps (each with an automated multi-window test)

| Step | What | Test |
|---|---|---|
| C1 | Owner table + sidecar + hash; lobby: settlement per slot; extra CC at start | 2 windows, 2 settlements, identical; save/restore keeps owners |
| C2 | Selection and commands limited to own settlement | UiTest/fuzz: orders on other settlement's units are refused, identical |
| C3 | Resources, reserves, totals, production, gold per settlement (the swap) | fuzz with 2 settlements, identical; per-settlement resource bar |
| C4 | Energy and colonists per settlement | |
| C5 | Research per settlement | |
| C6 | Defeat per settlement, spectators | |
| C7 | Colours per settlement, veteran chevron | screenshots |
| C8 | Mayors per settlement; vote in a shared settlement (hardest: mayors change shared template params) | |
| C9 | 512-cell maps | load time, frame rate, sync |

## Risks

- **Mayor bonuses** change the shared params per template. Per settlement this needs separate params per settlement and entities
  pointing at their copy. Planned last (C8).
- **UI reads the globals live:** must always show the local player's settlement (handled by the swap rule above).
- **Global caches** (technology visibility, command availability) must be cleared on a swap or kept per settlement.
- **Wonders** (`MaxInstances`) count globally.
- **Swarms** go to one CC; with several CCs the target must be chosen deterministically (nearest, or per settlement in turn).
- Not yet checked: the mayor window's thread; maps above 512.

## How it is built (C1–C3, 2026-12-01)

- [Settlements.cs](../src/TABMultiplayer/Settlements/Settlements.cs): owner table, context ("the settlement the
  simulation works for"), selection and order limits, sidecar file (`<save>.zxsettle`: starts, owners, economy).
  Context comes from: the ordering player (lockstep), the entity being updated (`UpdateEntityIsolated`), work queued
  with `InvokeOnStartFrame` (keeps the context it was queued with). Unowned Player entities go to the nearest start at
  the next frame start.
- [ExtraCommandCenters.cs](../src/TABMultiplayer/Settlements/ExtraCommandCenters.cs): extra Command Centers + start army,
  placed inside `ZXLevelGenerator.Create` at its first `GetCellNearPoint` call.
- [Economy.cs](../src/TABMultiplayer/Settlements/Economy.cs): a copy of the ~50 economy fields of `ZXLevelState` per
  settlement, swapped in with compiled copy delegates when the context changes. `UpdateResourcesStats` runs once per
  settlement with the other settlements' entities hidden (team None) for that moment.
- **Screen vs. simulation:** in deterministic mode the logic tick never overlaps drawing (physics waits for it inside
  `SetCamera`). UI phases (drawing, input handling at frame start, between frames) load the local player's settlement;
  every simulation phase (frame start orders, `SetCamera` with systems/logic/physics, post-method queues, frame finish)
  loads the simulation's settlement back first. The HUD updates that run inside `SetCamera` (`UpdateResourcesInfo`,
  `UpdateCommands`, `UpdateEntityInfo`) load ours for their duration. The simulation therefore never depends on who the
  local player is.
- Off unless the host's ini has `Settlements = true`.
