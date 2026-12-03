# Holes in the asteroid surface: investigation notes (2026-12-01)

Status: **not reproduced.** Screenshot 4 (2026-12-01 14:55) shows whole pieces missing with the camera outside the rock
(confirmed by you). The deep-bore test below doesn't reproduce it. These notes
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

## Screenshot 4 (14:55): pieces missing after boring in, camera outside

### What the screenshot shows

- **The scene:** Ast. QUM-482 (stock size class I, so drawn at full detail everywhere), with the RC-500 craft bored in.
  The target marker puts the rock's centre 16.9 m from the craft.
- **Black areas:** stars show through them when the image is brightened. Nothing is drawn there.
- **White marbled areas:** the dug-rock material (the tunnel walls), lit by the sun, seen through the black areas.

### What the test does

- **Test:** candidate Q (`spike Q`, `devdriver/DeepBoreTest.cs`). The RC-500 bores 20 m into a class F rock at full
  detail (336 pieces, 330 digs).
- **Every 5 m:** the shown set is compared with a fresh build of every piece. Every set while cutting is also checked for
  pieces not drawn.
- **Result:** 0 missing, 0 stale, 0 undrawn. This held in stock alone (runs `20261201-172931-stock`, `174256-stock`) and
  with your whole with-mod mod set (`20261201-173427-stock`). From outside, the rock is whole.
- **The camera on the craft, as a player has it:**
  - The game's camera on the bored-in craft, at 12, 25 and 45 m.
  - At 12 and 25 m the camera was inside solid rock in all 8 shots. The whole outside of the rock vanished, leaving the
    craft and the tunnel hanging in space with stars all round.
  - At 45 m the camera was outside and the rock was whole.
  - Pictures: `runs/20261201-174256-stock/volasteroids-Q-craft-*.png`. Names ending in `-inside` had the camera in rock.

### Camera inside the rock: ruled out as the cause of screenshot 4

- With the camera inside rock, the outside vanishes in the same way, because faces are drawn from one side only.
- You confirmed that your camera was outside, so this isn't the cause of screenshot 4.

### Also not reproduced with

- Your whole mod set and your `settings.cfg` (run `20261201-181316-stock`). Texture quality was set to half because full
  trips the 7 GB guard while loading (run `20261201-180947-stock`).
- The camera on the bored-in craft from 60 and 80 m, outside the rock: the rock was whole.

### Ruled out

- **KSP's highlighter:** it never restores the material copies we destroy.
- **Camera cull distances:** no mod and nothing in KSP sets them.
- **The reflection probe:** it only draws water and scenery layers.
- **The dig's whole-cube emptying:** it only empties cubes that lie entirely inside the cut.

### Your answers (2026-12-01)

- **Camera:** the holes and the mis-textured areas moved and changed with camera distance.
- **Before:** you had used Set Orbit/Rendezvous.
- **Timing:** they were already there before any cutting; it has always looked like that.
- **So:** digging isn't the cause. At 14:55 with-mod ran the 14:13 build, which draws a rock this size at full detail
  everywhere, so our code changed nothing as the camera moved. The change happened in Unity's drawing.

### Also ruled out after that

- **Dynamic batching** (`render batch`, `devdriver/BatchTest.cs`, run `20261201-184105-stock`):
  - Each view was drawn as it is, then with every piece unbatchable.
  - Class I (149 pieces, 70 under 300 vertices) and XEU-043 (334 pieces, 153 under 300), at 1.3 to 8 radii, 8
    directions each: 0 pixels differ.
- **Running out of video memory:** your card has 8 GB (RTX 4060). OnDemandPartTextures logged peaks of 5.2 GB
  (16:37 session) and 4.0 GB (17:12), with no allocation errors. The 14:55 session's log is gone.

### Your F8 reports (2026-12-01, 19:08 to 19:10, Ast. QUM-482)

- **The rock:** full detail, reaches 41.4 m, 0.5 m voxels, 223 to 230 pieces.
- **In all 23 reports:** 0 missing, 0 stale, 0 switched off, 0 bad materials, 0 property blocks, and 0 pieces in view
  that Unity didn't draw.
- **The screenshots:**
  - Reports 14, 18 and 23, taken while cutting after dozens of swaps with pieces reused from the pool, show square
    holes in a checkerboard.
  - Brightened, the holes show stars and the sky's glow: nothing is drawn there at all.
- **So:** Unity has every piece and says it drew it, but it doesn't reach the screen. Either something on the main camera
  loses it, or the graphics card draws stale or broken data for reused meshes.

### Report key, second version

- **Main camera hooks:** the report lists the main camera's command buffers and components.
- **Off-screen comparison:** the view is drawn off-screen with the game's own camera and with a plain copy of it, and
  the pixels the game's camera loses are counted.
- **Reuse counts:** it counts pieces reused from the pool and pieces with dug rock.
- **Shift+F8:** gives every shown piece a brand-new mesh, then reports. If the holes vanish, mesh reuse is the cause.
- **Tested** (`render report`, stock): the plain and game cameras agree to 0 of 135,647 px on a whole rock, and
  renewing all 149 meshes keeps it whole.

### Your second set of reports (19:34 to 19:36, 24 reports, F8 only)

- **Unity's side:** still 0 missing, stale, off or undrawn pieces. From report 6, cutting reused 26 to 59 pieces from
  the pool.
- **The screenshots:** holes show (report 24 most clearly).
- **Off-screen comparison:** the plain camera and the game's camera agree within 4 px on the rock. The holes don't
  belong to the game's camera or its mods.
  - Both off-screen pictures could lack the same pieces, so this doesn't show the pieces are drawn.
  - The game's camera has 58,000 to 79,000 px more than the plain one while the engines fire, likely the engine
    plumes, which only that camera draws.

### Report key, third version: per-piece draw check

- **The check:** each shown piece in view is drawn alone off-screen, with no back-face culling and no depth test, using
  its mesh as the graphics card has it, and its pixels are counted.
- **Ignored:** pieces whose triangles cover under 20 px on screen (slivers).
- **If a piece draws nothing:** it gets a brand-new mesh and is drawn again. The report says whether such pieces were
  reused from the pool, and whether a new mesh fixed them.
- **Tested** (`render report`, stock): 146 pieces in view all drew.

### Third set of reports (19:53 to 19:55, with the per-piece draw check)

- **Before cutting:** no piece failed at 257 to 110 m (reports 1 to 7).
- **Closer in:** from 96 m (report 8), 5 to 23 pieces in view drew nothing even alone off-screen. They are neighbouring
  pieces, probably the ones facing the camera. This was before any reuse or digging.
- **New meshes don't help:** renewing them, or all of them with Shift+F8, didn't fix them. Most failing pieces had never
  been reused.
- **So:** not mesh reuse, and not the main camera or its mods. The same pieces drew from 257 m. It depends on the piece
  data together with where the camera is.
- **Camera 00 in your game:** deferred shading (Deferred), Scatterer TAA and SMAA, EVE clouds and shadows, Kopernicus
  shadow cascades, Celestial Shadows. None of these touch the per-piece check.

### Report key, fourth version

- **For each piece that draws nothing, it logs:**
  - its screen area and invalid vertex values;
  - its local coordinate range and origin;
  - pixels when drawn from three times as far in the same direction;
  - pixels for the same piece rebuilt from the rock;
  - how many vertices differ from the rebuild.
- **Tested** with a test-only switch (`render report`, 9 of 9).

### Reproduced in the test instance (2026-12-01 evening)

- **Test `render closer`** (`devdriver/BatchTest.cs`): your full mod set and settings, half textures. The game's camera
  steps in on stock-shaped rocks from 250 m to 40 m.
  - **Seen:** untextured dark or grey patches with stepped edges, at 40 to 60 m (runs `20261201-204059-stock`,
    `205314-stock`).
- **The per-piece draw check was wrong,** and so were the "draws nothing" lists in your reports. It counted pieces just
  off the edge of the screen. Every flagged piece was above, below or right of the view. Fixed: only triangles whose
  middle is on screen count now.
- **Mods, `render holescan shotsonly`, class I at 40 m and class E at 60 m:**

| Added to stock | Patches |
|---|---|
| Deferred + Shabby | none (222 / 0 px) |
| Scatterer | none (0 / 1 px) |
| Deferred + Shabby + Scatterer | yes (E: 14,855 px; picture shows the patches) |

- **Camera scripts off one at a time** (Deferred + Shabby + Scatterer, class E at 60 m; run `20261201-210535-stock`):
  - baseline 18,506 px painted over; Deferred's `DeferredPQSFade` off: 4 px; the ScaledSpace camera off: 618 px.
  - **WRONG LEAD, see below.** The pixel count compares the screen with a plain redraw, so it measures the fade's overall
    colour change, not the patches. Screenshots with the fade off still show the same patches (run
    `20261201-214445-stock`).
- **What `DeferredPQSFade` does:**
  - It runs only while the current body's terrain is fading between scaled space and terrain (`_PlanetOpacity`
    between 0 and 1), which is a band of altitude. A low Kerbin orbit is in it.
  - It copies the scaled-space background before the G-buffer and blends it back over the frame after the deferred
    final pass.
  - Our pieces use stock's asteroid shader (`Comet`), which Deferred doesn't replace.
- **Draw order doesn't help:** render queues 1000 to 3000 for our pieces gave the same count (27,000 px).
- **Not settled:**
  - It comes and goes between runs with the same view: one run gave 10 px.
  - Whether stock's own asteroid is hit too: the one valid comparison run had no patches on ours either.

### Cause found: dynamic batching under deferred shading (2026-12-01, late)

**What isn't the cause** (each checked by eye in screenshots, not by pixel counts):
- **The fade (`DeferredPQSFade`):** patches unchanged with it off. Stencil marker views show no pixel carries the
  terrain stencil at the test altitude.
- **Shadows:** patches unchanged with casting or receiving off.
- **Reflection and light probes, probe anchor, motion vectors:** unchanged.
- **Scatterer's TAA, Deferred's SSR:** unchanged.
- **Tangents:** giving all pieces tangents seemed to help with Deferred alone. That was only because the extra channel
  lowers Unity's batching limit; reverted.
- **Bad mesh data:** every piece checked, with no invalid or non-unit normals, no out-of-range texture coordinates and
  no degenerate triangles (43,893 and 98,396 vertices).
- **Other renderers over the rock:** only Deferred's full-screen placeholder quads.

**What is:**
- **Plain stock:** the same views are clean.
- **Deferred:** the stock asteroid shader (`Comet`) has a DEFERRED pass, so the pieces are drawn in the G-buffer.
- **A copy of stock's own asteroid** at the same views, mods and lighting: clean. Ours: patches (run
  `20261201-222327-stock`).
- **Every piece given its own property block,** which stops Unity batching it: patches gone at all three views (run
  `20261201-222649-stock`). 104 of 334 pieces are small enough to be batched.
- **Mechanism:**
  - Unity merges small meshes that share a material into one world-space draw.
  - The stock shader places its texture by direction from the mesh's origin, so merged pieces come out untextured,
    flat or wrong.
  - In forward rendering (no Deferred), KSP's per-pixel lights largely stop batching, which is why plain stock
    looked fine.
  - The old "flat grey patches" guess further up was right about batching. It was only tested in forward rendering.

**Fix (in the working tree, not committed, not in with-mod yet):**
- `AsteroidSurface.Create` adds a dummy float `_VolumetricAsteroidPiece` to the rock's property block, which every
  piece gets.
- Whether a glowing rock's dug material is its own is now decided before that (`_ownCut`). Before, an empty block meant
  "shared".

**Result with the fix** (full mod set, your settings at half textures, `render closer`; run `20261201-223251-stock`):
- The rock looks much better.
- A few faint flat areas may remain (for example class E at 60 m, upper left). Not checked further.

**Not done yet:**
- **Not tested with the fix:** your exact see-through holes with stars. My runs reproduced the untextured or flat
  patches, never stars, so it isn't proven that batching also makes your holes.
- **Regression tests:** RenderTest suites (patches, glowing material) and drill and hole tests, not rerun with the fix.
- **Your build:** with-mod still has the build without this fix.
- **Deep space:** not tested (you thought you saw holes there too).

**Test tools added this round** (`devdriver/BatchTest.cs`):
- **`render closer`:** steps the camera in, runs the report at each step and takes screenshots.
- **`render holescan`:** pixel comparison and screenshots; `shotsonly` skips the script toggles.
- **`render toggleshots`:** a screenshot with each camera script off; `dataonly` checks mesh data and names the piece
  under a spot instead.
- **`render stencil`:** planet behind the rock, a reliable view; screenshots of fix variants.
- **`render stencilview`:** marks pixels carrying Deferred's terrain stencil.
- **`render fade`:** a copy of stock's asteroid in place of ours, and draw-order variants.
- **`render report`:** tests the report key.
- **Caution:** the "px painted over" counts in these tests compare against a plain redraw and are dominated by overall
  colour changes. Judge by the screenshots.

**The report key's per-piece draw check:**
- The first version counted pieces just off screen as "draws nothing", so the lists in your F8 reports were false
  alarms.
- It now counts only on-screen triangles.
- It never found a truly undrawn piece in any test.

### Open

- What in your session differs: camera moves, warp, vessel switches, Set Orbit, cutter restarts, a spinning rock.
- A dump of every piece's renderer state while holes are on screen would settle it.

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

- **Report key** (`reportKey` in `Settings.cfg`, off by default; F8 in your with-mod copy):
  - writes to the log the state of every loaded rock's pieces: missing or stale against a fresh build, switched off, bad
    material, in view but not drawn, property blocks, bounds;
  - also logs every camera, and takes a numbered screenshot.
  - Test `render report`: a whole rock reports nothing wrong, and 3 pieces switched off by hand are named (run
    `20261201-185551-stock`).
- **`spike Q`** (`devdriver/DeepBoreTest.cs`) and **`render batch`** (`devdriver/BatchTest.cs`): see above.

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
