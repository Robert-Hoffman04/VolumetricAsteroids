# Holes in the asteroid surface: investigation notes (2026-12-01)

Status: **not finished.** The holes you saw have not been reproduced and have no confirmed cause. These notes
record what was tried, what was found and what changed. Nothing here is committed or copied to with-mod yet.

## The report

- Whole sections of the asteroid aren't drawn and leave holes. They come and go at the edges of the quality zones.
- Quality seems to follow physical distance rather than distance from the camera.
- Do the quality increases that the cost test showed to be nearly free.

## The evidence: with-mod screenshots 0 and 1 (23:45)

- **The rock:** Ast. XEU-043, class E, seed -23198575, glowing material (ProceduralAsteroidEmissive), radius 50 m.
- **Not dug:** the log line "takes shape recipe stock" is only written when a rock has no saved digs, and it was
  written at 23:44:13.
- **What's visible:** a straight-sided black slit, and in shot 1 a large black area at the top left with a thin
  lit rim. Glow spots still show inside the black areas, and the rock's outline stays whole around them.
- **Ruled out:** shot 2 (the cyan outline is from another mod) and shot 3 (a hole you dug).
- **Builds:** your game ran detail levels with `detailDistance = 3` and the gap-sealing fix (commit 51729a5).

## What was ruled out, with evidence

1. **Missing or open meshes.**
   - A new test (`render holes`, in `devdriver/HoleTest.cs`) circles the camera around rocks at about 30° a
     second, at 60, 20 and 6 m above the surface.
   - After every swap of detail pieces, it checks the whole shown set for open edges.
   - About 1000 sets across the glowing class E rock (seed 20014), XEU-043 itself and the 1 km test rock:
     0 open edges.
   - The shown meshes are always closed, so no piece is missing from the data.
2. **A wrong viewpoint.**
   - A second phase leaves the game's own FlightCamera in charge, targeting the rock, and only steers its
     heading, pitch and distance, as a player does.
   - Once settled, the surface's eye was within 0.6 to 1.5 m of the real camera at 65 to 200 m. The craft was
     120 m from the rock's centre, so the eye is not the craft.
   - `FlightCamera.mainCamera` is "Camera 00", the same as `Camera.main`.
   - **Conclusion:** detail follows the camera, not the craft. `detailAroundAllCraft` is off in your settings.
3. **Renderers switched off.**
   - After every swap the test checks every shown piece: renderer on, object active, not forced off, our layer,
     and our shader.
   - 0 failures, including under your full mod set.
4. **Mods.**
   - With **Deferred** alone: no holes, and the screenshots look clean.
   - With **your whole with-mod set**:
     - 89 mods from with-mod's `mods.lock.json` plus OnDemandPartTextures, mapped read-only into the test
       instance for that run.
     - Every check passed (25/25).
     - No hole showed up in the screenshots.
   - **OnDemandPartTextures:** only swaps prefab part textures. It never touches our renderers.
   - **Firefly:** only reads part renderers to build its effect envelopes. It doesn't hide anything.
5. **The skip check for empty pieces** (`DensityField.MayHaveSurface`): the stock height-field bound is
   conservative on paper. The closed meshes in (1) confirm no piece with surface was skipped.
6. **Thread safety of background meshing:** all shared scratch state is `[ThreadStatic]`, and the work queue is
   fine.

## Real problems found and fixed (uncommitted)

1. **Material copies from the game's highlighter.**
   - `AsteroidSurface.Swap` calls `part.RefreshHighlighter()`.
   - KSP's `Highlighter.GrabRenderers` reads `renderer.material`, which silently gives every surface piece its
     own copy of the rock's material.
   - A new copy is made whenever a piece's materials are set again, and the old ones are never freed. Pieces
     also stop sharing one material.
   - **Fix:** after each refresh, `Unshare()` puts our shared materials back and destroys the copies.
   - **Checked in game:** all shown pieces share one material.
2. **Full detail for small rocks** (your request).
   - The cost test showed full detail on classes C and E costs nothing measurable (about 3 ms frames either way).
   - New setting `fullDetailTriangles = 300000` in `Settings.cfg`.
   - A rock is drawn at full detail everywhere if its estimated full-detail triangle count (8π·extent²/voxel²)
     is at or below that. It then never rebuilds for camera movement, only for digs.
   - This covers every stock-sized rock. XEU-043 is 174k triangles in 334 pieces. The 1 km rock keeps detail
     levels.
   - **Checked in game:** "full detail everywhere, sets made while the camera moved: 0".

## Something seen last, not settled

- **What:** in the full-mod run's detail-level screenshots of XEU-043, there are a few flat grey patches with
  straight sides where the stock texture pattern is missing.
  - The file is `runs/20261201-020953-stock/volasteroids-holes-XEU-043-player-camera,-detail-levels-1.3-120.png`.
  - One patch is a strip at the upper left; another is a smudge below the middle.
- **My guess:** Unity's dynamic batching.
  - It merges small meshes (300 vertices or fewer) that share a material, and converts their vertices to world
    space.
  - The stock shader places its texture by direction from the mesh's origin, so a batched piece would lose its
    texture.
  - On the glowing material that could show as black with glow spots.
- **Not tested.** You said this is probably how the rock is supposed to look, so I stopped there.
- **If it matters later:** pad small piece meshes past the batching limit with unused vertices, then compare the
  same screenshots.
- Small rocks are now drawn at full detail, so they no longer have changing zones in any case.

## Test tools added

- **`render holes`** (`devdriver/HoleTest.cs`):
  - real-camera phase on XEU-043 and on the glowing class E rock;
  - XEU-043 again with full detail switched off, to check the eye;
  - test-held camera circles on the glowing E, XEU-043 and the 1 km rock;
  - screenshots along the way.
- **`AsteroidSurface.LastEyes`:** the viewpoints of the last set, for tests.
- **`tools/launch-test.sh` options:**
  - `EXTRA="Deferred …"` maps named mods from the launcher's mod store, read-only, for one run.
  - `FULLMODS=1` uses with-mod's enabled mods plus OnDemandPartTextures, read-only, for one run. It leaves out
    mods the test instance already maps.
  - `QUIET=600` sets how long the log may stay quiet before a run counts as stalled. KSP buffers its log, so a
    big mod set looks quiet while it loads.
- **Test instance:** ClickThroughBlocker's "popup shown" settings were copied from with-mod into the test
  instance's writable layer, so its first-run dialog doesn't cover screenshots.

## Runs

| Run | Setup | Result |
|---|---|---|
| `runs/20261201-011…` | plain instance | 0 holes in about 700 sets |
| `runs/20261201-012253-stock` | Deferred | 0 holes; clean screenshots |
| `runs/20261201-012826-stock` | Deferred, XEU-043 seed | 0 holes |
| `runs/20261201-014514-stock` | full mod set | stopped: log quiet during loading |
| `runs/20261201-014935-stock` | full mod set | stopped by the 7 GB GPU watchdog during loading (no OnDemandPartTextures) |
| `runs/20261201-020201-stock` | full mod set | passed; the ClickThroughBlocker dialog covered the screenshots |
| `runs/20261201-020953-stock` | full mod set | PASS 25/25; clean screenshots |

The launch script reports "FAIL load error" for full-mod runs. That's a false match on KSPCommunityFixes' own
`ReflectionTypeLoadExceptionHandler` addon name. The roughly 30k null-reference errors in those logs come from
KSP's transfer-window UI under the planet packs, not from this mod.

## Reported, not looked into: lower texture resolution in places

- **What you saw:** looking at the test run's screenshots, some sections of the rock seemed to be drawn at a lower
  texture resolution than the rest.
- **Holes:** you saw none in that run, but you may have missed them, so that run doesn't prove the holes are gone.
- **Status:** not investigated yet, by request.
- **Possibly related:** the flat patches described above may be the same thing.

## Next steps, if wanted

- Build with these changes, copy it to with-mod, and look at XEU-043 again in your game. Small rocks are now at
  full detail, so any hole that remains isn't about detail zones.
- Commit, after the usual check of the diff for private paths and email.
