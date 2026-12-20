---
name: cutscene-authoring
description: How to build a camera cutscene in this Unity project (ProCamera2DCinematics + a sceneBeatManager method + a Beat Trigger, with the player frozen, HUD/letterbox via CanvasMaster, optional scripted enemy/NPC movement via Enemy.moveOneShot / NonCombatChar.startMoving). Use when asked for a cutscene, cinematic, camera pan/follow, scripted intro, or to turn a beat trigger into a cinematic. Pair with scene-barks-and-beats.
---

# Cutscene authoring

Worked example (copy its shape): **Zephyr Sentinel intro** — `ZephyrAct1BeatManager.cs`, `Prefabs/Game Management/Beat Managers/Zephyr Act 1 Beat Manager.prefab`, and the `Sentinel Intro Cinematic` objects at the end of `Scenes/Act1_Zephyr.unity`. Older example: Oldtown `factoryEscapeCinematic` (`OldtownAct1BeatManager.factoryEscaped`). Read `scene-barks-and-beats` first for beat/trigger rules.

## Pieces
| Piece | Role |
|---|---|
| `ProCamera2DCinematics` (plugin; own GameObject) | `CinematicTargets` list (`TargetTransform`, `EaseInDuration`, `HoldDuration`, `Zoom`, `EaseType`), `EndDuration`, letterbox. `Play()` / `Stop()` / `IsPlaying`. Follows a *moving* target transform live during its hold. `Stop()` runs the end ease, then fires `OnCinematicFinished` |
| Events on it | `OnCinematicStarted` → `CanvasMaster.HandleCinematicStarted` + `shutOffHUD`. `OnCinematicFinished` → `CanvasMaster.HandleCinematicComplete` + `reEnableHUD` + your beat-manager finish method. `OnCinematicTargetReached(int)` fires when the ease finishes (before the hold) — add the listener in code to sync actions to a camera target |
| Beat manager method | Entry point called by a `Beat Trigger`; owns freeze/unfreeze, spawning, save |
| `PlayerController.freezeChar(bool)` | Ref-counted; release exactly once |
| `Enemy.moveOneShot(dest, speedMod, onArrived)` | Scripted one-shot walk for enemies (A* pathing). Enemy ignores the player and other `startMoving` calls until it arrives; callback is dropped if it dies/disables. Hand back with `Enemy.resumePacing(index)` (next pace target is `index+1`). NPCs use `NonCombatChar.startMoving(Vector2)` / `startMovingWaitingForChar` |

## Beat-manager recipe
1. Public scene refs are `[ES3NonSerializable]`: the `ProCamera2DCinematics`, spawn/target `Transform`s, any actor.
2. Entry method guarded `if (beatMatrix[LINE] != N || introRunning) return;`. Freeze the player, `cinematic.Play()`, start actors.
3. **One idempotent `finish()`** (guarded by a running flag): release the freeze once, `setBeat`, `SaveManager.instance.saveSceneData()`. Reached from: cinematic-finished event, actor-arrived callback (finish only when **both** are done so the player isn't released mid-run), a real-time safety timeout (`WaitForSecondsRealtime`; then `cinematic.Stop()`/cancel the actor), and teardown (`OnDestroy`, `onReturnToTitle`: release freeze, `Stop()`, call `CanvasMaster.HandleCinematicComplete()` + `reEnableHUD()` directly, no save).
4. **Commit the beat at the end**, not the start. Quitting mid-cutscene then saves nothing and the cutscene replays cleanly. Set the trigger's `autoDeactivate = 0` (the beat guard prevents re-entry) so a mid-cutscene save can't persist "trigger gone, beat 0".
5. `loadBeats()` restores **end-state only** (no cinematic, no `progressBeat`), null-guard scene refs (manager is `DontDestroyOnLoad`), and don't re-activate dead enemies (`!isDead`).
6. Subscribe `onReturnToTitle` and clear the singleton like `AdamantineAct0BeatManager`.

## Gotchas
- **Enemy activation timing**: `Enemy.Start()` runs the next frame and snaps pacers (`idleType == 1`) to `paceTargets[0]`, then starts walking to `[1]`. To spawn one elsewhere: `SetActive(true)`, `yield return null`, set `transform.position` **and** `Rigidbody2D.position`, then `moveOneShot`. Reveal it from `OnCinematicTargetReached` so it pops in while the camera is already there.
- Don't use `isPassive()` to freeze an enemy: `Enemy.Update` early-returns on it and stops pathing. `moveOneShot`'s `scriptedMove` flag is the supported way.
- `slowAnimAndSpeed` multiplies; reset with `resumeOriginalAnimAndSpeed()` before re-applying (`resumePacing` does this).
- Cinematic target durations are fixed; size the follow-target hold to the actor's run time and let the safety timeout cover the rest. `EaseType`: 0 InOut, 1 Out, 2 In, 3 Linear.
- Placeholder camera markers: put them on known-walkable spots (e.g. existing pace targets) and tell the user to move them; an unreachable A* destination ends via the timeout.

## Scene YAML wiring (hand-edit; scenes are huge LFS files — grep/python, never Read)
Append new root blocks at the end of the scene. Unique fileIDs (use a fresh 19-digit base). Needed:
- **Cinematic GO** (Transform + `ProCamera2DCinematics`, script guid `963e3a12d9d70497eb85dd9797a55987`): `_pc2D` = the scene's ProCamera2D component (stripped MonoBehaviour with script guid `8b8c96e2cdc154e848a3d9fe62464d42`), event calls target the scene's `CanvasMaster` stripped component (script guid `c176672f2f3d51c42a2616bd6670a322`, mode 1 = void). Copy the block shape from `Act1_OldTown.unity` "Factory Escape Cinematic" or the end of `Act1_Zephyr.unity`.
- **Marker GOs** (empty Transforms) for camera targets / spawn points; actor targets reference the actor's **root Transform** (stripped `!u!4` of its prefab instance).
- **Beat manager**: prefab under `Prefabs/Game Management/Beat Managers/` (copy `Wilds Act 1 Beat Manager.prefab`: GameObject, Transform, ES3Prefab `baff8732…` with `localRefs` keys + 40-byte random `_Values`, manager component, ES3AutoSave `9cfcc9ce…` whose `componentsToSave` lists the manager) + `.meta` with a new guid; script `.cs.meta` needs a new guid. Place a `PrefabInstance` in the scene overriding its object refs, plus a stripped GameObject/MonoBehaviour pair so UnityEvents can target it.
- **Beat Trigger rewire**: on the trigger's PrefabInstance add overrides for `eventToTrigger.m_PersistentCalls.m_Calls.Array.data[0].` → `m_Target` (objectReference = stripped manager component), `m_TargetAssemblyTypeName` (`Class, Assembly-CSharp`), `m_MethodName`, `m_Mode` (1) on target `{fileID: 7194682196334299099, guid: 3421c31eb2a85754eb26786eb3dbb87c}`; also `autoDeactivate` = 0.
- If the scene has no beat manager yet, add one (Zephyr had none).

## Verify
`dotnet build` check (new .cs files aren't in the generated csproj; add a temporary `<Compile Include=…>` copy of `Assembly-CSharp.csproj`, build with `MSYS_NO_PATHCONV=1 dotnet build X.csproj --no-restore -p:LangVersion=9.0`), then the `scene-yaml-reviewer` agent on the YAML. Tell the user the marker positions and cinematic holds are placeholders to tune in the Editor.
