# Volumetric Asteroids: plan

**Status: draft, awaiting the project owner's approval.** §9 lists the decisions still needed.

## 1. Goal

Replace stock asteroids with ones whose inside is real. Each asteroid is a 3D density field. Digging lowers the density,
the surface is rebuilt from the field, and craft and kerbals can fly, walk and build inside the result.

Version 1 is finished when a player can, in **both stock KSP and KSP Retooled**:

1. Rendezvous with any asteroid, new or already in their save, and see its usual size and shape.
2. Dig a tunnel with a drill, and with a handheld tool on EVA.
3. Enter the tunnel and collide with its walls correctly.
4. Find ore of varying richness at different depths, and have mass and ore fall as they dig.
5. Save, quickload, revert, dock, grab with the claw, leave, come back, and find everything as they left it.
6. Remove the mod and get a normal stock asteroid back.

Not in version 1: comets, asteroids breaking apart, loose rubble, cave-ins, digging planets, new asteroid sizes or orbits.

## 2. What stock does

Read from decompiled 1.12; the facts below also hold for Retooled unless `COMPATIBILITY.md` says otherwise.

- An asteroid is a vessel with one `PotatoRoid` part, carrying `ModuleAsteroid`, `ModuleAsteroidInfo` and
  `ModuleAsteroidResource`.
- `ModuleAsteroid.OnStart` loads a prefab, perturbs a sphere with terrain mods using the saved seed, and gets a `PAsteroid`.
  The shape is a **height per direction**, so stock can't represent caves.
- `SpaceObjectCollider` then spends several frames splitting the convex mesh into many **convex** colliders. The part
  is a dynamic rigidbody, and Unity doesn't support non-convex mesh colliders on those.
- `ModuleAsteroidInfo.Update` copies `currentMassVal` into the part's mass every frame. Drills lower that value; at
  `massThresholdVal` there is no more ore.
- `ModuleAsteroidDrill` finds the asteroid by looking for `ModuleAsteroid` on the vessel, and the drill's raycast checks
  that the hit collider's parents include a `ModuleAsteroid`.

Two consequences shape the design: **keep `ModuleAsteroid` in place**, so drills, the claw, contracts and other mods still
work; and **keep every collider below the asteroid part**, so lookups through parents still work.

## 3. Architecture

```
VolumetricAsteroids.Core   no Unity; unit tested
  Field     base shape, ore field, sparse edited chunks
  Meshing   chunk of density -> vertices and triangles
  Edits     dig shapes, removed volume and ore
  Save      versioned binary format
        |
VolumetricAsteroids        KSP plugin
  Module    ModuleVolumetricAsteroid: lifecycle, persistence, mass, ore
  Render    chunk meshes, material, level of detail
  Physics   collider streaming
  Tools     drill hook, EVA tool
  Compat    stock / Retooled differences
```

A ModuleManager patch adds `ModuleVolumetricAsteroid` to `PotatoRoid`. Once stock has generated its asteroid, the module
reads the shape, builds the field, shows its own surface and switches the stock renderer and colliders off. **If anything
fails, stock's asteroid stays on.** Harmony is added only if this can't work without it; the likely case is stopping the
stock collider coroutine.

## 4. Density field

- **Value:** signed distance to the surface in asteroid-local metres (positive is rock), stored as one byte per sample,
  clamped to ±2 voxels. Digging only lowers it.
- **Base shape:** bake the stock visual mesh into a cube map of heights on first load. Density at a point is the height
  in that direction minus the distance from the centre. This keeps the silhouette and does not depend on prefab internals.
- **Storage:** 16³-cell chunks. Untouched chunks are computed from the base shape and never stored; only edited chunks
  are. This matters: the part config's largest drag-cube size is 270 m, and 270 m at 0.5 m voxels is about 157 million
  samples if stored densely.
- **Voxel size:** 0.25 m for small classes up to 1 m for the largest, fixed per asteroid at first load and saved. A kerbal
  tunnel should be at least four voxels wide. Final values come from M1 measurements.
- **Ore field:** a second deterministic field, coarse (4 m), giving veins. Normalised so the total equals the ore mass
  stock assigned, so balance does not change.

## 5. Meshing and rendering

- **Surface nets** on worker threads, with normals from the density gradient. Compared with marching cubes it produces
  fewer, better-shaped triangles, which helps colliders. One-sample overlap between chunks avoids seams.
- **Scheduling:** re-mesh only edited chunks, nearest first, with a main-thread upload budget of 2 ms per frame.
- **Distance:** beyond about 2 asteroid radii, draw one low-detail mesh. Undamaged asteroids use stock's mesh there.
- **Material:** triplanar rock, so cave walls need no UVs, with a darker interior and visible ore veins. Must also
  support stock's glowing secondary asteroids, part highlighting and Deferred.
- **Darkness:** interiors need real shadows; a depth-based ambient term darkens caves. Lights and helmet lamps must work.

## 6. Physics (the main risk)

Caves need concave collision, but a dynamic rigidbody can't have a concave mesh collider. Two candidates:

| | A. Kinematic shell (try first) | B. Convex pieces |
|---|---|---|
| How | A child object with its own kinematic rigidbody carries non-convex chunk meshes and follows the asteroid | Each surface patch becomes a thin convex slab on the part's own rigidbody, as stock does |
| For | Exact walls, few colliders, cheap rebuilds | Ordinary physics, real momentum exchange |
| Against | Contacts don't push the asteroid unless impulses are passed on; may lag on floating-origin and Krakensbane shifts | Many colliders, bumpy walls, slower rebuilds |

M1 builds both as a spike, in both games, and the numbers decide. The winner must pass:

- an EVA kerbal and a landed craft rest for 5 minutes inside, with the asteroid rotating, without sliding or shaking;
- a 10 m/s impact inside neither tunnels through nor launches anything;
- a claw-attached ship thrusts, rotates and time-warps without self-collision (same-vessel collisions must be ignored or
  handled);
- floating-origin shifts, time warp and vessel switching leave contacts intact;
- raycasts still resolve to the asteroid's part.

Either way, colliders exist only near loaded rigidbodies (about 30 m, predicted by velocity). Physics baking runs off the
main thread where the game allows it (`COMPATIBILITY.md`). A craft with an unbaked wall ahead is a hard bug: the nearest
chunks bake synchronously if needed.

## 7. Gameplay and game state

- **Drills:** a running `ModuleAsteroidDrill` also carves at its impact point, removing the volume its mined mass
  represents. If the drill reaches into empty space it stops with stock's "no impact" status.
- **EVA tool:** a handheld digger that carves a sphere of adjustable size. Rate depends on engineer level.
- **Ore:** local richness comes from the ore field. Waste rock vanishes; ore goes to tanks if connected, else is lost.
- **Mass and ore are one account:** every removed cell lowers `currentMassVal`, and `massThresholdVal` is kept consistent
  so stock and modded drills still see correct values.
- **Balance of the part:** centre of mass and inertia follow the remaining rock, updated gradually, never while on rails.
- **Parts attached to removed rock:** digging is blocked within a small radius of a claw's grip point.
- **Background mining** (Kerbalism and similar): mass drops while unloaded with no known position; on load, carve the
  missing volume at the drill.
- **Saving:** stored in the part module's `ConfigNode`, so quicksave, revert and docking need no special handling. Format:
  version, voxel size, height map, then edited chunks, run-length encoded and deflated, as base64url text. Plain base64 is
  unsafe here, since it can contain `//`, which ConfigNode reads as a comment. Budget: 1 MB per asteroid, with a warning
  above that.
- **Existing saves:** asteroids convert on first load. An asteroid already partly mined starts with its ore account kept
  and no carved holes.

## 8. Milestones

Each ends with unit tests plus an in-game run in **both** games. No milestone starts before the previous one passes.

| | Work | Done when |
|---|---|---|
| **M0** | Dev instances `volasteroids-dev` (stock) and `volasteroids-retooled`; deploy and launch-test scripts; test driver; record radii, masses and mesh sizes for each class | Both games load the same DLL and log their version; class table written to `docs/` |
| **M1** | Field and mesher in Core; physics spike A and B | One approach passes every check in §6 in both games; voxel sizes chosen. **If neither passes, stop and revisit the plan** |
| **M2** | Replace the visible asteroid; shader bundles; level of detail | Shape matches stock, fallback works, no visible pop from 2.5 km in |
| **M3** | Digging: edits, re-mesh, streaming colliders, debug dig key | A 50 m tunnel dug and flown through, with no frame over 33 ms caused by the mod |
| **M4** | Persistence | Quicksave, revert, docking and scene changes keep the hole; a save made in one game opens in the other; uninstalling leaves a stock asteroid |
| **M5** | Drills, ore field, mass, centre of mass | Mass and ore totals match the removed volume to 1 % |
| **M6** | EVA tool, part models, UI, localisation | A kerbal digs a tunnel and walks in |
| **M7** | Compatibility with Deferred, Scatterer, Parallax, KSPCommunityFixes, Kerbalism, MechJeb; optimisation; release | Version 1 list in §1 passes in both games |

Baseline budgets, per loaded asteroid, to be confirmed in M1: 2 ms main thread per frame, 100 MB RAM, 150 MB VRAM.

## 9. Decisions needed

| # | Question | Recommendation |
|---|---|---|
| 1 | Licence | MIT |
| 2 | Comets | After version 1; same technique, but they have tails and stock's own break-up code |
| 3 | Does removed rock disappear, or become loose debris? | Disappears in version 1 |
| 4 | Natural caves in undamaged asteroids? | Later option; off by default, as it changes mass and shape |
| 5 | Should drills carve automatically? | Yes, with a difficulty-settings switch |

## 10. Risks

| Risk | Plan |
|---|---|
| Concave collision in KSP's physics | M1 spike before any other feature; two candidates |
| Retooled is still at release-candidate stage and may change | Use only public, stable API; build check each time; re-run on each Retooled release |
| Collider baking hitches | Small chunks, off-thread baking, radius limit |
| Saves grow | Only edited chunks stored; size budget and warning |
| Other mods touching asteroids | Stock modules stay in place; fall back to stock on any error |
| Reading the stock mesh fails because another mod replaced it | Fall back to stock for that asteroid, with one log line |

## 11. Layout

```
GameData/VolumetricAsteroids/  shipped files: Plugins, Patches, Localization, Shaders
src/VolumetricAsteroids.Core/  engine-free logic (net472 and net8.0)
src/VolumetricAsteroids/       KSP plugin
tests/                         unit tests for Core
devdriver/                     in-game test addon, never shipped (M0)
unity/                         shader projects for 2019.4 and 6000 (M2)
tools/                         build now; deploy, launch test and packaging from M0
docs/                          this plan and the compatibility notes
```
