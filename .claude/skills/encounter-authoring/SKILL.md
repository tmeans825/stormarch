---
name: encounter-authoring
description: How to build or fix multi-wave fights, ambushes, and anything that happens "once the enemies are dead" (rescue, dialogue, door, quest step) in this Unity project, so they survive escape, death, resting and reload. Use when adding waves, wiring enemies to beat triggers, gating something on a cleared fight, or debugging enemies that spawn at the wrong time, never spawn, or a fight that can't be completed. Pair with scene-barks-and-beats.
---

# Encounters (waves, ambushes, "after the fight" moments)

Worked example: the Kipling fight in `Act1_Zephyr`. Wave 1 is five Wolvolins, wave 2 a Burrower + Sentinel, then a conversation.
Code: the "Kipling rescue" section of `ZephyrAct1BeatManager.cs`, and `beatTrigger.cs`.

## The rule: "combat ended" is not "enemies dead"
`GameEvents.onUnaggro` fires whenever `enemiesInCombat` reaches 0. That also happens when:
- the player escapes (`canUnaggro` enemies give up)
- the player dies (reviving engaged enemies releases them from combat)
- an unrelated fight elsewhere in the scene ends
- the enemies noticed so far are dead, but others in the wave haven't noticed the player yet

So check the enemies themselves with `enemy.isDead`, and use the event only as the moment to check.
`isDead` is already true when a dying enemy fires `onUnaggro`. Sentinels set it late, after their ~2s detonation.

## Starting the next wave
Beat Trigger, `type = 1` (combat ends), usually `delayForInvoke = 3`:
- **Fill in `enemiesThatMustBeDead`** with every enemy of the previous wave. Empty means any combat ending fires it.
- Keep it inactive until the previous wave starts, and have that wave's trigger activate it.
- Calls: `Enemy.aggro()` for enemies already active (e.g. a Burrower waiting off-map), `SetActive(true)` for hidden ones. Activating doesn't aggro; add an `aggro()` call if it must attack at once.

## What death, rest and reload do
| | Reload / travel back | Rest at camp | Player death (saves, then reloads) |
|---|---|---|---|
| Dead enemies | stay dead | **revive** at spawn | **revive** at spawn |
| Living active enemies | restored as saved | sent back to spawn | sent back to spawn |
| Living inactive enemies | stay hidden | stay hidden | stay hidden |
| Triggers already used | stay used | **stay used** | **stay used** |
| Triggers armed, not fired | stay armed | **stay armed** | **stay armed** |
| Beats | saved | saved | saved |

`noRespawn = true` on an enemy skips the reviving (bosses, story enemies).

## Checklist for a gated encounter
1. **Save "cleared" as a beat the moment it's true.** Enemies revive, so "are they all dead?" can't be answered later. Give it its own beat line: 0 not cleared, 1 cleared but follow-up unfinished, 2 done.
2. **Check in the beat manager**: every enemy `isDead` and `enemiesInCombat == 0`. Treat a missing reference as "not cleared", never as cleared.
3. **Give every later wave a way back.** Its trigger is one-shot, but the player can escape or die mid-wave. When the earlier wave is dead, the trigger is used, and the player is near and out of combat, call the wave again (`recallWaveTwoIfStranded`).
4. **Put later waves away when earlier ones revive.** Otherwise wave 2 enemies stand beside wave 1 (`stowWaveTwo`).
5. **Decide what later visits look like** and tell the user: after a rest, a cleared encounter comes back as one mixed fight unless you handle it.
6. **Check for dead ends.** If the follow-up is the only way forward, it must restart after a reload.
7. **Don't save while the player is in combat or bleeding** (same rule as `DialogueAutosaver`).
8. Don't act before `LevelLoader.sceneDataReady`: fresh-scene state isn't the saved state yet.

## Debugging "it spawned at the wrong time"
1. `python .claude/skills/new-scene-toolkit/scripts/scene_wiring.py <scene> "<name>"` lists what fires each trigger and what it calls.
2. For `combat ends` triggers, look for an empty "needs dead" list.
3. Per-scene saves are readable JSON: `%USERPROFILE%/AppData/LocalLow/Taylor Means/Stormarch/<slot>_<scene>.es3`. Read only. Match enemies by `originalSpawnPosition`, then check `active` and `isDead`.

## Playtest list to give the user
- Clear normally, with each enemy of the final wave dying last
- Die in each wave, then try again
- Escape mid-wave, then return
- Leave the trigger armed, reload, and finish an **unrelated** fight: nothing should happen
- Rest at a camp after wave 1, and after clearing
- Quit between the clear and the follow-up, then reload
- Finish the last enemy while bleeding, and while sliding
