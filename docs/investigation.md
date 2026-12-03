# Rendering bug: sections vanish, show through, or have the wrong texture near the rock (2026-12-03)

Status: **not fixed. No code changed and no game run this session.** I stopped at the 30-minute limit.

## Ruled out by reading the code (`src/VolumetricAsteroids/Render/AsteroidSurface.cs`)
- **Render queue and depth:** the materials are at queue 2000 (opaque, writes depth). Logs from earlier runs show this.
- **Bounds:** `Fill` sets `mesh.bounds` from each piece's own vertices, relative to the piece's origin, on every upload.
- **Submeshes and materials:** `Clear(false)` resets the submeshes. Outside-only pieces get `_outside` (one material);
  dug pieces get `_both`. The indices match.
- **Swaps:** a new set is uploaded hidden and swapped in one frame. Only one request runs at a time.
- **Pieces move with the rock:** they are children of the stock renderer's transform, so floating-origin shifts move them too.
- **Batching fix:** it is in the code (`_VolumetricAsteroidPiece` in the property block, `HOLES_INVESTIGATION.md`).

## Lead 1, not tested: KSP replaces our property block
I decompiled `Part` and `MaterialColorUpdater` in `Assembly-CSharp`.
- `Part.Highlight(Color)`, `Part.SetOpacity` and the thermal `temperatureRenderer.Update` call `SetPropertyBlock(part.mpb)`
  on every renderer in `highlightRenderer` or `temperatureRenderer.renderers`.
- Those lists are built from the part's model children. Our pieces are under the stock renderer, so pieces that exist
  when a list is built go into it.
- After that, mouse-over, highlight changes or temperature colour changes replace our block on those pieces only. That
  drops the seeded glow colour (glowing rocks) and `_VolumetricAsteroidPiece`.
- Pieces made later keep our block, so only some sections would differ.
- `Part.VesselModified` rebuilds the lists (`rendererlistscreated = false`).
- **To test:** dump `GetPropertyBlock` on the shown pieces before and after `part.Highlight(Color.green)` and after a heat change.
- **Fix, if confirmed:** put our values back after KSP writes. For example, copy `part.mpb` and add our values each
  `LateUpdate` when a piece's block is missing `_VolumetricAsteroidPiece`.

## Lead 2, likely for the "wrong texture" part: smooth untextured patches on an undug rock
- **Evidence:** `runs/20261201-223251-stock/volasteroids-closer-E-60-0.png`, taken after the batching fix, still shows
  irregular smooth dark patches.
- **Where they are:** in hollows, following the surface rather than square piece borders.
- **What they look like:** the `KSP/Bumped` dug-rock submesh, not stock's `Comet` look.
- **Suspected cause:** `Convert` sends a triangle to the dug-rock submesh when any of its vertices has `Open < 0.99`.
  On a rock nobody dug, that would only happen if `Open` falls below 0.99 at concave or coarse places. RENDERING.md says
  this was fixed once ("coarse vertices ... counted as dug ... Now 0").
- **To test:** count pieces with `subMeshCount > 1` on an undug rock while moving the camera in to 40-60 m. The F8 report
  already counts them ("cut").
- **Fix, if confirmed:** look at how `LodMesher` computes `Open`. Rock nobody dug must give exactly 1 (or use the field's
  edit tree), not a threshold.

## Session 2 (2026-12-03): both leads ruled out in game
Runs `runs/20261203-012910-stock` and `runs/20261203-013800-stock`
(`EXTRA="Deferred Shabby Scatterer" tools/launch-test.sh stock render closer`). New checks are in `BatchTest.Closer`.
- **Lead 2 ruled out:** undug class I rock, 149 pieces, **0 with more than one submesh**. `Open` is exactly 1 when there are no edits (`LodMesher`).
- **Lead 1 ruled out:** **0 pieces missing `_VolumetricAsteroidPiece`** before, after `Part.Highlight(green)` and after heating to 90% maxTemp.
- **Slope uv ruled out:** 43893 vertices, 0 with uv.x > 0.5 (none at piece edges either).
- **Still visible:** `volasteroids-closer-I-75-40.png` and `-50-40.png` show smooth grey, texture-less strips forming L/square
  shapes that follow **square piece/cell borders**. Every piece in view draws (draw check 0 drew nothing).
- The smooth, low-detail look plus square outlines suggests **two LOD levels overlapping and z-fighting**: a coarse piece
  (or its skirt) left shown over the finer pieces of the same cell, or a piece mesh duplicated in the pool. This would also
  explain "undoes itself" (the next swap hides it) and "shows the far side".
- Test bug: at 40 m the report has no "draw check" line (now logged, not a crash), and a NullReferenceException in
  `RenderTest.get_Frame` ended the run (the rock or camera target was gone). Not yet looked at.

## Next step
- In `Closer` at 50-75 m, for every pair of enabled pieces, log pieces whose world bounds overlap with different LOD
  levels (piece names are `Name(LodKey)` = `L<level> x,y,z` in the report; give the GameObject that name), and any two
  enabled pieces sharing a mesh. If overlaps exist, fix the swap/hide logic in `AsteroidSurface` so a parent is hidden
  when its children are shown.
- Otherwise test z-fighting: Camera 00 near is 0.21, far 750000 (ratio ~3.5e6); move the camera at 50 m and see whether the
  strips flicker between frames.
- Fix the `get_Frame` NullReferenceException at 40 m.

## Session 3 (2026-12-03): overlap, shared-mesh and z-fighting leads ruled out in game
Runs `runs/20261203-014336-stock`, `runs/20261203-014842-stock` (same command). New `BatchTest.PieceAudit()` runs at 50-75 m.
- **Overlap ruled out:** class I 149 and class E 334 shown keys = enabled piece renderers. **0 overlapping pairs of different levels**,
  **0 shared meshes**, 0 enabled pieces outside the shown set, and **no other enabled renderer under the rock**.
  (Every sampled piece in view is L0 at 50 m.)
- **Geometry ruled out:** 77732 (I) / 174384 (E) triangles, **0 wound against their normals, 0 bad normals, 0 uv.y outside 0..1**.
  Every piece uses one material, `ProceduralAsteroid (Instance)`.
- **Z-fighting ruled out:** `volasteroids-flicker-I-same-0/1/2.png` (consecutive frames at 50 m, 40 deg) are identical, and the strips are in
  exactly the same place as in run 013800's `closer-I-50-40.png`. They are deterministic, not a depth fight.
- **Test bug fixed:** the rock exploded ("PotatoRoid (rock I) Exploded!!") because the heat check left it at 90% maxTemp.
  `Closer` now cools it to 200 K after the check. Class E is reached, and the result is PASS (9 checks).

## Next step
The mesh data is clean and the strips do not move, so the cause is in **how the `Comet` shader shades these pieces**, not in which
pieces are shown. Candidates to test:
- Does `Comet` use **object-space position** (for example, a detail texture or a distance blend)? Each piece's object space is offset by its
  `localPosition` origin. To test, upload one strip piece with origin 0 (vertices in the rock frame) and see whether the strip moves or goes away.
- Does it read **uv.x (slope)** or **vertex colour** in a way that clean-looking values still hit a flat band? Dump `ProceduralAsteroid`'s
  shader properties and the uv.x histogram of the pieces under the strips.
- Is the cause a screen-space mod pass (Deferred SSR / Scatterer)? A run without `EXTRA` mods would show this, but it was not run
  (the run was not permitted this session).

## Session 4 (2026-12-03): cause found, every piece now gets its own property block value
- **Flicker-step shots** (`runs/20261203-014842-stock/volasteroids-flicker-I-step-*.png`): the camera moves, but the strips stay fixed
  on the surface at the same rock spots. So they are not a screen-space effect. They belong to particular pieces.
- **Object-space origin ruled out by reading the code:** `OriginStep` is 0 for rocks under 8 km, so every piece's origin is the rock centre.
  The stock `Comet` direction-from-origin placement is therefore correct for every *unbatched* piece.
- **Cause:** the batching fix from `HOLES_INVESTIGATION.md` gave every piece the **same** block (`_VolumetricAsteroidPiece = 1`). The test
  that proved the fix had given each piece a **different** value (`i + 1`). Unity still dynamically batches renderers whose blocks hold
  equal values. A batch is drawn in world space, so `Comet` loses its texture placement on the small (<300 vertex) pieces. Those are
  slivers along chunk borders, which is why the strips follow square piece borders. Because batching depends on what is in view, they
  can also clear up on their own.
- **Fix** (`src/VolumetricAsteroids/Render/AsteroidSurface.cs`, `NewPiece`): each new piece sets `_VolumetricAsteroidPiece` to its own
  counter value (`++_pieces`) before `SetPropertyBlock`. `BatchTest.Closer`'s block check now also counts pieces that share a value.
- **In game** (run `runs/20261203-020332-stock`, `EXTRA="Deferred Shabby Scatterer" ... render closer`): PASS (9 checks). Class I (149) and
  class E (334) pieces: 0 missing the block and **0 sharing a value**, before and after highlight and heat. No strips in
  `closer-I-50-40`, `I-75-40` or `E-60-0`.
  Caveat: the rock's facing differs from runs 014336/014842, so the earlier strip area may not be in view. This is not a pixel-exact A/B comparison.
- **Not done:** the run without Deferred/Shabby/Scatterer was blocked by the permission system this session. The 40-60 m shots still need
  a look across more angles and seeds.

## Session 5 (2026-12-03): before/after proof of the per-piece block value
- **Fixed view:** `BatchTest.Closer` now turns the rock (`Vessel.SetRotation`, spin zeroed) so the sun and the planet sit at the same
  rock-local directions every run. The view dir is now always (-0.625, -0.005, 0.781) rock-local, and it is traced. At 40, 50 and 75 m it
  shoots at turns 0, ±40, ±90 and 180. E is bigger, so it only gets shots from 60 m out.
- **Revert** (every piece gets `_VolumetricAsteroidPiece = 1`), `runs/20261203-021151-stock` (Deferred Shabby Scatterer): 148/149 (I)
  and 333/334 (E) pieces share a value. **Strips are back**, for example in `closer-I-50-40` (right side and bottom) and `closer-E-75-0`
  (two vertical strips plus small patches).
- **Fix restored** (`++_pieces`), `runs/20261203-021612-stock`, same view and angles: 0 pieces share a value, and **no strips** in
  `closer-I-50-40` or `closer-E-75-0`. The rest of the 40-75 m set looked clean too. RESULT PASS (9 checks).
- That confirms the cause: equal block values let Unity batch the pieces, and the Comet shader loses its texture placement on them.
- Still open: the run without the extra mods (same command without EXTRA). Line 377 (`s._block.SetFloat(NoBatch, 1)`) is only the starting
  value of the shared block. `NewPiece` overwrites it on every piece, so it causes no problem.
