# Volumetric Asteroids: plan

**Status: approved.** This file is read-only; any change needs the project owner's explicit permission. §9 records the decisions made.

## 1. Goal

Replace stock asteroids with ones whose inside is real. Each asteroid is a 3D density field. Digging lowers the density,
the surface is rebuilt from the field, and craft and EVA kerbals can fly inside the result.

Version 1 is finished when a player can, in **both stock KSP and KSP Retooled**:

1. Rendezvous with any asteroid, new or already in their save, and see a close match to its stock size and shape.
2. Dig a tunnel with the mod's own digging drill.
3. Fly a craft or an EVA kerbal into the tunnel and collide with its walls correctly.
4. Mine ore exactly as in stock. The only change: digging rock away also removes the ore that rock contained.
5. Save, quickload, revert, dock, grab with the claw, leave, come back, and find everything as they left it.

Asteroid shape must also be extremely configurable (§4); the default configuration is the close match in point 1.

Not in version 1: comets, an EVA digging tool, asteroids breaking apart, loose debris, cave-ins, digging planets, new
asteroid orbits.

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
  Field     configurable shape, sparse edited chunks
  Meshing   chunk of density -> vertices and triangles
  Edits     dig shapes, removed volume
  Save      versioned binary format
        |
VolumetricAsteroids        KSP plugin
  Module    ModuleVolumetricAsteroid: lifecycle, persistence, mass
  Render    chunk meshes, material, level of detail
  Physics   collider streaming
  Tools     digging drill
  Compat    stock / Retooled differences
```

A ModuleManager patch adds `ModuleVolumetricAsteroid` to `PotatoRoid`. Once stock has generated its asteroid, the module
reads the shape, builds the field, shows its own surface and switches the stock renderer and colliders off. **If anything
fails, stock's asteroid stays on.** Harmony is added only if this can't work without it; the likely case is stopping the
stock collider coroutine.

## 4. Density field and shape

### Storage

- **Value:** signed distance to the surface in asteroid-local metres (positive is rock), stored as one byte per sample,
  clamped to ±2 voxels. Digging only lowers it.
- **Chunks:** 16³ cells. Untouched chunks are computed from the shape and never stored; only edited chunks are.
- **Size:** there is no maximum. Stock asteroids measured in M0 reach 5 m (class A) to 47 m (class F) from the centre, but
  far larger ones are a future goal, and the implementation must handle both, up to several kilometres and beyond without
  redesign. Cost must therefore follow the surface near the player and the dug volume, never the asteroid's total volume:
  no dense whole-asteroid arrays, no fixed-size grids, and positions far from the centre must not lose precision.
- **Voxel size:** configurable and not tied to a size class; by default finer for small asteroids and coarser for large
  ones. Fixed per asteroid at first load and saved. Final defaults come from M1 measurements.

### Shape configuration

A shape is a **recipe**: an ordered list of density operations in a config node, so it can be changed or added to with
plain configs and ModuleManager, without code. The mesher, physics, digging and saving see only the resulting density, so
any recipe works, including ones with caves or overhangs.

| Kind | Planned operations |
|---|---|
| Source | `stock` (heights sampled from the asteroid's stock mesh), `sphere`, `ellipsoid`, `capsule`, `heightmap` |
| Detail | noise layers (simplex, ridged, cellular), domain warp, craters, terracing |
| Hollow | caves, tunnels, voids |
| Combine | union, subtract, intersect, each with a smooth-blend radius; per-operation scale, rotation and offset |

- **Every parameter** accepts a fixed value or a seeded random range, and can scale with the asteroid's radius.
- **Selection:** recipes are chosen by size class, primary or secondary type, weight, and seed.
- **Extensible:** other mods can register new operations.
- **Default recipe:** `stock` alone, the close approximation of the standard shape. Undamaged asteroids have no caves by
  default. The `stock` source bakes the stock mesh into a cube map of heights on first load, so it doesn't depend on prefab
  internals.
- **Stable once seen:** the resolved recipe is saved with the asteroid, so later config
  changes affect only asteroids not yet visited.

```
VOLUMETRIC_ASTEROID_SHAPE          // illustrative; the final schema is an M1 task
{
    name = lumpyRock
    classes = C,D,E
    weight = 1
    OP { type = ellipsoid  size = 0.8-1.2, 0.7-1.0, 1.0 }
    OP { type = noise  kind = ridged  amplitude = 0.05-0.15  wavelength = 0.5 }
    OP { type = crater  count = 3-8  radius = 0.1-0.3  combine = subtract  blend = 0.05 }
}
```

## 5. Meshing and rendering

- **Surface nets** on worker threads, with normals from the density gradient. Compared with marching cubes it produces
  fewer, better-shaped triangles, which helps colliders. One-sample overlap between chunks avoids seams.
- **Scheduling:** re-mesh only edited chunks, nearest first, with a main-thread upload budget of 2 ms per frame.
- **Distance:** beyond about 2 asteroid radii, draw one low-detail mesh. Undamaged asteroids use stock's mesh there.
- **Detail never affects collision** (§6). Because a distant craft on low-detail terrain can look sunk in or floating, full
  visual detail can also be drawn around every loaded craft. This may cost a lot of performance, so it is a toggle.
- **Material:** triplanar rock, so cave walls need no UVs, with a darker interior. Must also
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

- an EVA kerbal drifts into walls and floats inside for 5 minutes, with the asteroid rotating, without being stuck, shaken
  or thrown;
- a craft held against a wall by thrust for 5 minutes stays put, without shaking;
- a 10 m/s impact inside neither tunnels through nor launches anything;
- a claw-attached ship thrusts, rotates and time-warps without self-collision (same-vessel collisions must be ignored or
  handled);
- floating-origin shifts, time warp and vessel switching leave contacts intact;
- raycasts still resolve to the asteroid's part.

**Collision is independent of visual detail.** Colliders are always built from the full-resolution field at the asteroid's
fixed voxel size, never from a lower-detail mesh, and never change resolution with distance or asteroid size. The same chunk
with the same edits always gives an identical collider, in both games. Streaming decides only whether a collider exists, and
follows every loaded rigidbody, not the camera or the active vessel. A collider is never swapped or removed under something
touching it, except by digging. Otherwise parts would break or bounce.

Either way, colliders exist only near loaded rigidbodies (about 30 m, predicted by velocity). Physics baking runs off the
main thread where the game allows it (`COMPATIBILITY.md`). A craft with an unbaked wall ahead is a hard bug: the nearest
chunks bake synchronously if needed.

## 7. Gameplay and game state

- **Digging drill:** a new part made for carving. It removes rock at its tip in a configurable shape and size, at a
  configurable rate, and uses electric charge. It works on an asteroid it touches, whether or not it is attached to it.
  The removed rock vanishes; the drill collects nothing.
- **Stock drills and all ore mechanics are unchanged.** They never carve. Their code, rates, abundance and ore limits stay
  stock.
- **Digging and ore:** dug rock takes its share of mass and contained ore with it. If digging removes fraction `f` of the
  remaining volume, both `currentMassVal` and `massThresholdVal` are multiplied by `1 - f`. The remaining ore, which is the
  difference between them, falls by the same fraction, and abundance is untouched. This also holds for asteroids already
  partly mined.
- **Starting mass:** stock's own value with the default shape. Other recipes scale it by their volume relative to the stock
  shape, with ore kept at stock's share of the mass.
- **Balance of the part:** centre of mass and inertia follow the remaining rock, updated gradually, never while on rails.
- **Parts attached to removed rock:** digging is blocked within a small radius of a claw's grip point.
- **Saving:** each dug asteroid's terrain is stored in its own file, in a folder of this mod inside that game's save folder.
  The `.sfs` holds only a pointer to it (plus the voxel size and resolved shape), and an undug asteroid has no file.
  - **Contents:** deltas against the original rock. Only samples that digging lowered are stored, in one compressed binary
    stream. Undug rock and the height map are never stored: both are rebuilt from the asteroid's shape, and a check value
    detects a shape that no longer matches. Size depends on the dug surface, not on how many digs made it.
  - **Versions:** a file never changes once written. Digging more makes a new file, so every quicksave, named save and
    revert keeps pointing at its own terrain. Files are written completely before any save points at them.
  - **Cleanup:** when a game is loaded from the main menu, asteroid files that no `.sfs` in that save folder (backups
    included) points at are deleted. If any `.sfs` can't be read, nothing is deleted. Nothing outside the mod's own folder
    is ever touched.
  - **Missing or damaged file:** the asteroid loads undug with one warning, and its pointer is kept.
- **Existing saves:** asteroids convert on first load, keeping their current mass and ore.
- **Kerbalism radiation shielding (added 2026-12-04):** with Kerbalism installed, rock around crew parts lowers their
  habitat radiation. Rays from each crewed part through the density field measure rock thickness; each lets `exp(-k*L)`
  through, averaged over rays and crewed parts, with a minimum floor. A Harmony postfix on `Radiation.Compute` scales
  only the shielded (habitat) radiation, never the environment value. Unloaded vessels keep their last saved value.
  It has its own on/off setting, and it is fully off (no rays) when Kerbalism's radiation feature is off or Kerbalism is
  absent. Thickness per halving, floor, ray count, ray length and interval are configurable.
  Vessel parts hit by the same rays also block: each counts once per ray as Kerbalism's own aluminium-equivalent
  thickness (cube root of part plus resource mass over aluminium density), with its own thickness per halving and its
  own on/off setting under the main switch. The crewed part itself and asteroid parts are not counted as parts.

## 8. Milestones

Each ends with unit tests plus an in-game run in **both** games. No milestone starts before the previous one passes.

| | Work | Done when |
|---|---|---|
| **M0** | Dev instances `volasteroids-dev` (stock) and `volasteroids-retooled`; deploy and launch-test scripts; test driver; record radii, masses and mesh sizes for each class | Both games load the same DLL and log their version; class table written to `docs/` |
| **M1** | Field, shape recipe schema with the basic operations, and mesher in Core; physics spike A and B | One approach passes every check in §6 in both games; voxel sizes chosen. **If neither passes, stop and revisit the plan** |
| **M2** | Replace the visible asteroid; shader bundles; level of detail | Shape matches stock, fallback works, no visible pop from 2.5 km in |
| **M3** | Digging: edits, re-mesh, streaming colliders, debug dig key | A 50 m tunnel dug and flown through, with no frame over 33 ms caused by the mod |
| **M4** | Persistence | Quicksave, revert, docking and scene changes keep the hole; a save made in one game opens in the other |
| **M5** | Mass, ore share, centre of mass; full shape operation set | Mass and ore fall with removed volume to within 1 %; stock drills give the same ore as without the mod; every operation renders, collides and digs |
| **M6** | Digging drill part: model, behaviour, UI, localisation | A craft digs a tunnel with it and an EVA kerbal flies in |
| **M7** | Compatibility with Deferred, Scatterer, Parallax, KSPCommunityFixes, Kerbalism, MechJeb; optimisation; release | Version 1 list in §1 passes in both games |

Baseline budgets, per loaded asteroid, to be confirmed in M1: 2 ms main thread per frame, 100 MB RAM, 150 MB VRAM.

## 9. Decisions made

| Topic | Decision |
|---|---|
| Licence | MIT |
| Comets | Not for now |
| Removed rock | Vanishes for now |
| Shape | Close match to stock by default; extremely configurable in general |
| Digging | A separate drill part made for it; no EVA tool for now |
| Ore | Stock mechanics unchanged; removing rock removes the ore it contained |

## 10. Risks

| Risk | Plan |
|---|---|
| Concave collision in KSP's physics | M1 spike before any other feature; two candidates |
| Retooled is still at release-candidate stage and may change | Use only public, stable API; build check each time; re-run on each Retooled release |
| Collider baking hitches | Small chunks, off-thread baking, radius limit |
| Saves grow | Only deltas stored, in separate files; unreferenced files cleaned up on game load |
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
