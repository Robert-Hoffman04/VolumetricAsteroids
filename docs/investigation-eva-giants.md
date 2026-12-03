# EVA construction can't place parts on a Dres giant (handoff)

## Root cause (reproduced in game, stock, run runs/20261202-164329-stock)

Stock `EVAConstructionModeEditor.CheckAttach`, surface attach, with `GameSettings.VAB_USE_ANGLE_SNAP` on (the user's
settings.cfg has it on): the position is snapped by bearing around the target part's up axis and placed at the distance
`EditorLogicBase.FindPartSurface` returns. That casts at the part's *model* colliders from 100 m out along the bearing
(`origin + fromParent * 100`, length 110). A volumetric rock's stock colliders are disabled, and a giant's surface is
hundreds of metres from its centre, so it returns 0 and the part lands near the rock's axis. `attachmentPossible` then
fails stock's `EVA_CONSTRUCTION_RANGE` (7 m) check. No exception, the part just stays red.

Measured with `evaattach` (devdriver/EvaAttachTest.cs, real cursor via SetCursorPos, stock CheckAttach by reflection,
user's quicksave copy, planet-pack vessels stripped): Class L giant, snap on: attach possible, parent PotatoRoid, position
**597.8 m** from the kerbal -> not placeable. Snap off: **3.8-4.9 m** -> placeable.

## Fix (option b, chosen by the user): src/VolumetricAsteroids/Collision/SnapSurfacePatch.cs

Harmony (dependency `HarmonyKSP` 1.0, 0Harmony referenced from the launcher store, not shipped; the retooled test instance now
maps 000_Harmony too, its base's 000_Harmony is hidden by stock_folders). A pass-through prefix on EditorLogicBase.FindPartSurface
(called only in CheckAttach's snap branch) notes the target part and the cursor hit for EVAConstructionModeEditor. A postfix on
EVAConstructionModeEditor.CheckAttach, only when that target is a ModuleVolumetricAsteroid and is the attachment's parent, puts
the part back on the cursor's hit point (stock's unsnapped formula) and snaps only the orientation: the surface normal's bearing
around the rock's radial line through the hit, in stock's srfAttachAngleSnap / Fine steps. Non-rock parts: untouched.
The earlier field-marching FindPartSurface replacement is gone (dead for b).

## Results (evaattach, eva-giant quicksave)

- stock runs/20261202-171355 and -171717: giant snap on: possible, 4.8-5.0 m from kerbal, 0 m from cursor hit, attach point
  0.002 m into the field surface, normal bearing -15 deg (snapped; free -14.4/-19.8). Snap off passes. Small C: test setup could
  not put the kerbal near the small rock (9.5 m above it) -> no screen point; retry budget used. Test since changed to shift the
  rock repeatedly until its surface is 1.5 m under the kerbal (worked in retooled).
- retooled runs/20261202-172017: RESULT PASS 13/13. Giant snap on 2.75 m from kerbal, 0 m from hit, bearing 45 (free 42.46);
  small C snap on 2.55 m, 0.05 m into surface, bearing 150 (free 145.05). Screenshots dark/unclear (a Vessel Loading Error popup for
  a planet-pack debris vessel covers the centre).

## Left

One stock `evaattach` run to confirm small C with the new test setup, then the with-mod install (not done).

## Previous fix rejected

The EvaAttachSnap addon (turning the player's angle snap off over a rock) was rejected by the user and deleted.

## Current fix: Harmony prefix on EditorLogicBase.FindPartSurface

`src/VolumetricAsteroids/Collision/SnapSurfacePatch.cs`. For a part with a shown `ModuleVolumetricAsteroid` only (anything else
runs stock untouched), the prefix answers stock's question from the rock's density field instead of model colliders: it rebuilds
the snapped bearing exactly as the caller does (`srfAttachAngleSnap`/`Fine` read from the calling EditorLogic or
EVAConstructionModeEditor, fine-tweak key respected, the cursor's height along the axis), marches the field inward along that
line from outside the rock's whole extent (step = clamped distance, at least half a voxel, then bisection), and returns the
radial distance plus the field-gradient normal. Harmony is a new dependency: 0Harmony is referenced (not shipped) from the
launcher's store `mod/Harmony2/2.2.1.0` in the csproj, `[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]` (NOT "0Harmony":
0Harmony isn't a KSPAssembly and KSP then refuses to load the mod), patches applied by `HarmonyPatcher` (Startup.Instantly).
Stock test instance maps 000_Harmony; retooled-test/game ships 000_Harmony 2.2.1; with-mod has Harmony2 in its lock.

## In game (stock, run 2 of the patch, before the bearing-line change)

The patch runs (field lookup 3-4 ms on the 1400 m Dres giant, voxel 1). Snap on: attach possible, parent PotatoRoid, but
**52 m** from the kerbal and the attach point >= 2 m off the field surface. Snap off passed on the giant. Reason for 52 m: this is
stock's snap semantics, not a lookup failure. Stock snaps the *bearing around the target part's up axis* to 15 deg (5 fine);
at 720 m from the giant's axis one 15 deg step is ~190 m of arc, so the snapped spot is up to ~94 m from the cursor whatever the
surface lookup returns. The off-surface depth came from stock measuring the radius along the cursor's bearing but placing at the
snapped one (fine for a round tank, wrong for a lumpy rock); the latest code measures along the snapped line instead (built, not
yet run).

**Decision needed from the user:** with stock's bearing snap, "snap on" and "lands within a few m of the kerbal" can't both hold on
a giant (only on rocks of a few m radius). Options: (a) accept stock semantics (part snaps to 15 deg bearings, on the real surface,
often out of reach on big rocks); (b) for rocks, snap bearing about an axis through the surface point/kerbal rather than the rock
centre, i.e. snap orientation only (a change of stock behaviour for rocks, needs a CheckAttach postfix or transpiler).

Small class C: kerbal ended 17.5 m above the rock (the kerbal's teleport is undone); the test now moves the rock under the kerbal
instead and aims with a `WorldToScreenPoint(surf.point)` fallback. Not run yet.

## Blocked

Further `tools/launch-test.sh` runs were denied by the permission classifier (third stock run, and retooled not run at all).
Nothing installed into deploy-user/with-mod (not verified).
