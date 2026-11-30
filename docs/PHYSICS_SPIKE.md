# Physics spike (M1)

**Chosen: candidate A, the kinematic shell** (owner's decision). Everything below was measured in game unless marked *assumed*.
Run folders are in the ignored `runs/`.

## Why B (convex slabs) was dropped

On stock, class F, 30 m range: 89 chunks, loading not even complete, already made 17,397 colliders and 1049 ms frames (8.2 ms
with them off), 1.74 ms to attach and 12.6 ms to rebuild a chunk on the main thread, 10.4 ms of streaming per step. The
game's own collision bookkeeping is quadratic in colliders. B was not measured on Retooled.

## Method

A class F rock (3848 t) with a tunnel into a chamber 22 m down. Stock colliders off and counted in every check (always 0),
the carved field drawn, stock renderers off. Vessels spawn outside and fly in by engine or push. Contact checks start from a
whole craft measured at rest, and count only unpacked, dynamic steps. The driver is `devdriver/PhysicsSpike.cs`.

**Reading of PLAN section 6 "time warp":** physics warp, and warp with the claw attached. Stock has no collision on rails,
so an uncoupled craft on rails is not tested.

**Spawn audit.** Earlier layouts looked as if vessels were spawned in rock. By the field they were not: every placement had
-0.32 m or lower at the fullest collider point. The stock mesh was drawn over the sealed chamber. Spawns after the rock had
turned can't be reconstructed, so no older contact result is used. Now every spawn and placement is checked over 27 points
of each collider's box, and is refused if in rock; a deliberate bad spawn is reported and a bad placement refused in each run.

## What the shell needs (causes found)

1. **Sync before moving it.** The shell is a child of the part (raycasts and claw look up parents). After a floating-origin
   shift the part's own pending transform move overwrote the shell's kinematic target, so the wall was in the right place
   but without velocity, and dragged a resting craft along with the world instead of the rock. Isolated (a run of its own,
   word `slide`): exact pose instead of prediction gives the same slide with no shift; with a shift the shell's velocity is
   wrong in 150 of 150 steps, with impulse transfer on or off alike; with `Physics.SyncTransforms()` first, 0 of 150 steps
   and 0.0001 m of movement. Impulse transfer was not the cause.
2. **Keep the rock's inertia yourself.** The game rewrites the mass, which resets the inertia tensor to that of the real
   colliders. At 2 km from the centre the 47 m rock's inertia let 2 kN and the passed-on impulses spin it to 0.02 rad/s
   (40 m/s at the surface): the craft fell over and its tank exploded. The inertia must be set each step *before* it is used.
   M2 must compute it from the shape.
3. **Keep the shell's own pose near the craft.** At 2 km the rock's float pose moves in 0.1 mm steps, which as wall velocity
   is centimetres per second; the craft crept 0.9 m a minute. The shell's origin is now within 64 m of the vessel nearest a
   wall, integrates the rock's velocity, follows `onFloatingOriginShift` (positions lose the offset) and is drawn to the
   rock's pose at 2 % a step, with a resync over 1 cm. Vessels must not take turns as origin. The spike has one shell; M3
   needs one per group of vessels.
4. Use transforms, not `Rigidbody.position`, in FixedUpdate: after a frame shift the latter is stale.
5. New chunk colliders need `IgnoreCollision` with docked parts.
6. Stock unpacks at 200 m: rocks larger than that need larger vessel ranges.

## Results (class F, and the same tests on r = 2000 m)

Final DLL, full runs: stock 20261130-044507 (74 of 75, one FAIL), Retooled 20261130-042934 (75 of 75). Earlier full stock run
040054 had 3 FAILs, all in the 2 km hold, shift and control; their causes (3 above) were then worked on.

| | Stock | Retooled |
|---|---|---|
| Raycasts, parent and claw lookup | 297/297; 298/298 at 2 km | same |
| Hold 300 s | moved 0.051 m, max step dv 0.0045 m/s, contact 15000/15000; craft turned 13.5 deg on the wall | 0.095 m (limit 0.1, so marginal), 0.0140, 15000/15000; 9.6 deg |
| Origin shift 374 m, rebuild, unload, switch, camera, physics warp 4x | ok | ok |
| Impact 10 m/s, 1 / 4 parts | no tunnelling, 4/4 parts, out at 3.19 m/s (4 parts) | 4/4, 3.17 m/s |
| Kerbal 300 s, rock turned 1031 deg | ok, max 0.73 m/s | ok, max 0.71 m/s |
| Claw (thrust, pitch, turning, physics warp, rails, release) | ok | ok |
| 2 km: hold 60 s | **FAIL** once in two runs of near-final code: one step dv 0.24, speed 0.24 m/s, yet moved 0.013 m, contact 3000/3000 | ok, 0.010 m, dv 0.028 |
| 2 km: shift, switch, impacts, controls | ok; 4-part impact out at 3.23 m/s: the 185-437 m/s fling did not repeat | ok; 3.35 m/s |

The held craft is an inverted pendulum, locked gimbals and SAS off, so it slowly leans on the wall in long holds.
Hold limits are 0.1 m and 0.1 m/s.

Deterministic: the golden shape and all 11 silhouette mesh hashes are the same in both games. The deviation from the stock
mesh is at most 0.24 m at half-metre voxels.

Baking off-thread works through `int` on stock and `EntityId` on Retooled (assign 0.003 ms against 0.14 unbaked). The int
overload on Retooled bakes nothing the collider uses.

Cost, A: 199 chunks, 110k triangles, 1.34 MB. Stock / Retooled: sample and mesh 0.95 / 1.26 ms off-thread, bake 0.19 / 0.34,
attach 0.02 / 0.03 on the main thread, rebuild on the main thread 0.87 / 0.80, streaming 0.68 / 0.51 ms a step. Frame cost is
below the 120 Hz display limit in both (8.2 against 8.3 ms), so not measurable here.
At 2 km: 2.7 to 4.4 ms per chunk off-thread, 1.9 to 2.4 ms synchronous.

## Negative controls (all detected in both games)

Colliders disabled (hold, impact, kerbal): goes through. Half-resolution collider swapped in: detected. Deliberate bad
spawn: reported and refused. Hold with the wall's velocity missing: slides.

## Momentum and its limits

A kinematic wall takes no momentum, so the impulse is given to the rock by hand (reduced mass, remainder back to the vessel).

- On a 5 t rock (6 times the craft): ratio 0.99 to 1.00, total error 7 to 10 %, energy never rises. Pressing: ratio 0.998 to
  1.007 (older run).
- **Off for rocks under five times the vessel's mass.** There the wall cannot be made safe: the engine solves against an
  immovable wall, which turns motion into spin with more energy than the pair has. An energy limiter (scale about the common
  centre of mass) still left peaks of +21 % before it acted. Off, the rock gets nothing and the vessel never goes faster
  against the wall than at the start, but the pair's total energy (in its centre-of-mass frame) still peaked at +17 to +19 %
  on a rock a third of the craft's mass, because the rock does not recoil. The check does not test that, so its "ok" is not
  an energy result. Before the limits the same kind of case gave 1840 m/s.
- The limiter runs for vessels above 2 % of the rock; it acted 0 times in the 5 t case.
- Glancing hits are wrong (44 % measured): only normal impulses are passed on (*assumed*: no friction in `collision.impulse`).

## Voxel sizes

0.25 m for A and B (0.12 m deviation on a 5.6 m rock against 0.23 at 0.5), 0.5 m for C to F (0.13 to 0.19 m), 0.5 to 1 m for
larger ones (*assumed*; 1 m gives 0.28 to 0.37). Powers of two, so chunk offsets are exact floats. The silhouette's height
bake takes up to 1 s: M2 must do it off-thread.

## Open bugs

- **2 km hold, stock: a kick of 0.24 m/s** (044507; 042047 with nearly the same code passed at 0.031). 18 shell resyncs in that
  hold against 10 in the passing run and 17 on Retooled, which passed. *Assumed*: at 2 km the rock's float pose loses
  velocities under 6 mm/s, so the shell's own pose runs ahead until the 1 cm resync jumps it back under the craft. Next
  to try: keep the rock's position in doubles (the mod could own it) instead of resyncing.
- Light rocks and glancing hits: see momentum.
- The shell has one origin: two vessels on walls more than 64 m apart are precise only for one.
- At 2 km contact noise is 0.02 to 0.04 m/s a step, against 0.002 near the centre. Not visible in position (1 cm a minute).
  *Assumed* from the rock's own coarse rotation and pose; resyncs 10 (stock) and 17 (Retooled) during the 2 km hold.
