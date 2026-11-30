# Digging and collision (M3)

Code: `src/VolumetricAsteroids/Collision`, `src/VolumetricAsteroids.Core/Motion`, `Field/DigShapes.cs`. The causes behind it are in
`PHYSICS_SPIKE.md`. The physics test (`devdriver/PhysicsSpike.cs`) uses this code; arm `A` makes its own field, arm `D` leaves the
asteroid's module untouched and digs through its API.

## What changed from the spike

- **Pose in doubles** (`RockPose`). After each physics step the rock's velocity is added to a double pose. Moves of the game's
  float pose within its own rounding are ignored, larger ones are taken over, floating-origin shifts are followed in doubles.
  When the float pose is behind by more than its rounding (about 0.5 mm at 2 km) it is written back. No resync, no slow drawing
  towards the float pose.
- **One kinematic body per 64 m cell of the asteroid** instead of one per cluster of vessels. Every chunk is within 55 m of its
  body's origin for any number of craft; nothing is re-anchored or moved between bodies. All bodies follow the same pose.
- Last step's acceleration of the rock is added to the predicted wall velocity.
- Inertia from the shape (principal moments and axes), set every step. The centre of mass is still the game's (M6), and
  digging doesn't change the inertia yet.
- The game's colliders go off in the step in which ours have been made around every loaded rigidbody. Any failure brings them
  back, with the picture.
- Momentum transfer is the spike's, unchanged, summed over all bodies of the asteroid.
- Candidate B is gone from the driver.

## Digging

`ModuleVolumetricAsteroid.DigSphere` and `DigCapsule`, in the asteroid's coordinates. They return false while the asteroid isn't
drawn with our colliders. Digs are queued; one request at a time edits the field, then makes the touched pictures and colliders,
all in the background (digs go before other work, nearest first). Uploads of both share 2 ms a frame. When everything is ready,
pictures and colliders are swapped in one frame; each new collider is in place before the old one goes. Digs asked for
meanwhile join the next request.

Rock within 1.5 m of a claw's grip stays (`DigExcept`, unit test; not yet tested with a real claw in game).

Debug key: `debugDig` in the settings (on by default only in Debug builds), backslash, 2 m.

## Results

Runs 20261130-075353-stock (55 of 55) and 20261130-080511-retooled (55 of 55). Thrust 2 kN, 4-part craft of 0.81 t.

| | Stock | Retooled |
|---|---|---|
| 2 km hold 60 s: worst step dv, worst speed, moved, contact | 0.026 m/s, 0.015, 0.022 m, 3000/3000 | 0.018, 0.010, 0.009 m, 3000/3000 |
| 2 km: pose jumps (spike: 18 / 17 resyncs) | 0 | 0 |
| Hold 60 s on the class F rock | 0.0031 m/s, 0.013 m | 0.0029, 0.008 m |
| Impact 10 m/s, 4 parts: out at; at 2 km | 3.25; 3.09 m/s | 3.18; 3.13 |
| Raycasts at 2 km | 298/298 | 298/298 |
| Dig under a pressing craft: falls into it, top speed (limit 3.5) | 2.58 m/s | 2.58 |
| Dig beside the contact: worst step dv, top speed (limit 0.3) | 0.072, 0.25 m/s | 0.018, 0.05 |
| 20 digs of 2 m in 2 s: worst frame against quiet | 14.0 / 8.8 ms | 8.3 / 8.3 ms |
| of it worst upload, worst swap; dig to swap | 0.89, 0.53 ms; 38 ms | 0.67, 1.03 ms; 59 ms |

In the 2 km hold the contact noise of 0.02 m/s a step remains. The check that picture and collider agree compares, at every swap, up to 80
loaded colliders with a fresh mesh of the field the picture was made from. The stock 0.24 m/s kick did not repeat, in one run;
an earlier kick also came in only one of two runs, so repeat the hold.

Arm A (own field, no module), runs 20261130-081753-stock and 20261130-083232-retooled, 64 of 64 each:

| | Stock | Retooled |
|---|---|---|
| 300 s hold on class F: worst step dv, moved, contact | 0.0030 m/s, 0.051 m, 15000/15000 | 0.0045, 0.033 m, 15000/15000 |
| 2 km hold 60 s, three times: worst step dv | 0.031, 0.035, 0.031 m/s | 0.034, 0.032, 0.030 |
| the same: moved | 0.016, 0.006, 0.015 m | 0.006, 0.008, 0.008 m |
| Origin shift, class F; 2 km: worst step dv | 0.0014; 0.023 m/s | 0.0027; 0.023 |
| Kerbal 300 s (contact steps) | stays inside (10110) | stays inside (9653) |
| Momentum short case, 4 parts on 5 t: rock got, total error | 0.994, 9.5 % | 0.999, 8.3 % |

The claw checks passed without digs. The 0.24 m/s kick came in none of the six 2 km holds. This build was the one before the
failure fallback.

## Acceptance (runs 20261130-092015-stock and 20261130-093035-retooled, arms T U X C E)

Stock 76 of 77, Retooled 74 of 77. The RenderTest after the dig change: stock 64 of 64 (20261130-094014), Retooled RESULT PASS (60 checks, 0 bad) (20261130-094808-retooled).

Done-condition met in both games, class F and 2 km: a 50 m tunnel dug in one call, flown through three times (second flight with 10
digs) and flown out of. No frame over 33 ms in any flight. "Mod" adds its worst upload, worst swap and three worst physics steps,
as if all came in one frame.

| | Stock F | Stock 2 km | Retooled F | Retooled 2 km |
|---|---|---|---|---|
| Worst frame, 50 m dig | 10.1 ms | 11.9 | 8.3 | 8.3 |
| Worst frame, flight with 10 digs | 13.1 | 14.7 | 16.0 | 15.7 |
| Worst frame, the two flights without | 16.3, 14.1 | 12.5, 12.3 | 8.3, 8.3 | 8.3, 8.3 |
| Mod, 50 m dig; flight with digs | 4.2; 13.1 | 4.4; 6.2 | 5.7; 8.5 | 3.5; 5.8 |

- Passed in both: digs at a claw and the kept ball of 1.5 m; forced failure both ways, also halfway through a dig; two craft in different
  cells; crossing a cell boundary; digs under the contact at warp 2 to 4; the edge cases; 50 m/s into tunnel end, side wall and from
  120 m; tunnel through the rock.
- **Failed, Retooled:** dig beside the contact at physics warp 2 and 3, 0.327 and 0.318 m/s against a limit of 0.30 (warp 4: 0.268). Stock
  failed the same two in one earlier run (0.334, 0.321) and passed in the last. Contact never breaks and no step is over 0.08 m/s.
- **Not tested:** the debug key's dig with the mouse on rock. The key event arrives, but the mouse stays on the craft. The FAIL line in
  both runs is this; the driver now says NOT TESTED. The same dig along a given ray passes.
- Found and fixed: at 50 m/s a part went through the tunnel's end. Seen at physics warp 2, left on by a failed test. Parts over 15 m/s
  against the rock are now swept (speculative). 50 m/s passes at warp 1; **at physics warp it wasn't run again**.
- Found and fixed: an unfinished dig stayed in the field after a failure. It is taken back.
- The arm A errors (2 and 3) come from the game's own UI closing at quit (KnowledgeBase, KbApp, CrewHatchController), not from the mod.

## Failure

After a failure with a vessel within 30 m of the rock's reach, our colliders and the picture stay, digs are refused and streaming
goes on as far as it works; stock comes back when nothing is near. One warning.

## Open

- Black patches near the mouth: explained and fixed, see `RENDERING.md`.
- A failure in the middle of the swap itself can't be taken back. Colliders attached between edit and failure keep the dug shape.
- The baseline's frames in stock vary as much as the dig's; in Retooled the dig flight has a 16 ms frame the baselines don't have.
- Saving is in `SAVING.md`.
- The old open ones on light rocks and glancing hits.

## What digging costs

Edits are an octree that never changes once made (`EditTree`); a dig makes a new one that shares what it didn't touch. Per chunk only lowered
samples are kept, in blocks of 4 x 4 x 4 that are untouched, gone, or stored (about 1.8 KB for a chunk with a wall; 4.1 KB before). A chunk
with nothing left is a shared mark, and eight of them become one, up to any size. Nothing is stored where there was no rock.

- A dig goes down the tree: cubes outside of it, cubes with nothing left, and cubes where the recipe's bounds exclude rock are skipped;
  cubes that lie deeper than 2 voxels inside are emptied in one step, unless they are at most 2 chunks wide and may never have had rock (those are
  looked at exactly). So the cost follows the dig's surface. A cube emptied that way may include empty space.
- What changed is a set of chunks plus such cubes (`ChangedChunks`), and is asked for what is loaded (colliders, drawn nodes) rather than listed.
- A node has no surface if it and all that touch it are gone.
- Undoing a dig puts the old tree back, so it is exact. A dig that throws changes nothing.
- The tests compare the field sample for sample, and every chunk's mesh, with a plain array, over random digs (`EmptyTests`).
- A recipe's rock holds back physics of craft near it while it loads from the first moment: its size isn't known before it is built.
