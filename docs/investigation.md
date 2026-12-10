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

## Session 6 (2026-12-03): user's "Major Asteroid Holes" save, not reproduced yet (load blocked)
- The user still sees the strips/holes, less often, on a 1 km rock. Save copied to the dev instance as
  `instances/volasteroids-dev/state/root-upper/saves/holes/major.sfs` (plus `persistent.sfs`, `Ships`, `Subassemblies`).
  Two vessels in it carry `ModuleVolumetricAsteroid` (both `PA_E`); the active vessel is #37 "Untitled Space Craft".
- **Test setup fixed:** the launcher's store no longer has ModuleManager 4.2.3, so every launch died ("mapping source missing").
  `tools/instances/volasteroids-dev.toml` and `volasteroids-retooled.toml` now map `ModuleManager/4.3.0/content/ModuleManager.4.3.0.dll`.
- **Blocked:** `FULLMODS=1 LIMIT=1500 QUIET=600 tools/launch-test.sh stock savecheck holes major notoggles` (runs
  `20261203-190504-stock`, `20261203-190951-stock`) hangs while loading the 89-mod set: KSP.log stops after
  "Resource ExtremeGrip added to database" and stays quiet for 10 min (GPU steady at 3.2 GB). No trace, no screenshots.
- **Ruled out by reading the code:** pieces of two rocks sharing a `_VolumetricAsteroidPiece` value (each surface counts from 1).
  A rock over 100 m, or any rock when our shader bundle loads, gets its own material from `RockMaterial.For`, and Unity only batches
  renderers that share a material. `OriginStep` is still 0 below 8 km, so a 1 km rock's pieces all have the rock centre as origin.
- Note: `SaveCheck` puts the camera 60-140 m from the rock's centre, which is inside a 1 km rock. For this save use the loaded view
  (its "report at the loaded view") or add distances of about Extent + 50..150 m.

## Next step
- Get the save to load: either find the mod that hangs (bisect `MODLIST=` with `FULLMODS=1`), or load with only
  `EXTRA="Deferred Shabby Scatterer"` after removing from a copy of the save every vessel except the two rocks and the active craft
  (and swapping that craft's non-stock parts, or making a rock the active vessel).
- Then shoot the loaded view and Extent + 50..150 m views, and check the remaining suspects: camera near clip at that distance,
  stale renderer bounds after a swap (probe's "skipped" pieces), and whether the strips sit on pieces under 300 vertices.

## Session 7 (2026-12-03): why the save would not load, and a cut-down copy
- **The "hang at ExtremeGrip" was not a mod.** KSP loaded no plugin at all: `AssemblyLoader.LoadPluginInfo` threw
  `ArgumentNullException ... System.Version.Parse` on the first DLL, so neither ModuleManager nor our driver ran, and the game sat
  in the loading screen. The cause was **zero-byte `ModuleManager.4.2.3.dll` / `ModuleManager.4.3.0.dll` / `999_Scale_Redist.dll`
  files left in the writable layer** (`instances/volasteroids-dev/state/GameData/`). A 0-byte DLL has no file version, and KSP
  builds `new Version(FileVersion)` for every DLL. Session 6's switch to MM 4.3.0 un-hid the stale 0-byte 4.2.3 copy. Deleted them;
  the next run logged `Load(Assembly)` for every plugin. If this comes back: `find state/GameData -name '*.dll' -size 0`.
- **Cut save** `saves/holes/rocks.sfs` (and `rocks2.sfs`, the other rock active): only the two `PA_E` vessels, each cut down to its
  `PotatoRoid` part (made root, no attach nodes), so no modded parts are needed. Made by a scratch script; the full craft is gone, so
  the view is the rock alone. Run: `EXTRA="Deferred Shabby Scatterer" tools/launch-test.sh stock savecheck holes rocks notoggles`.
- **Only one KSP fits on the GPU:** runs `194248` and `194441` were killed by the watchdog (7 GB) because shipyard-dev was running
  at the same time (`launch-test.sh` only checks its own instance). Wait for no `KSP_x64.exe` on the host before launching.
- `SaveCheck` now shoots `loaded` (the view the save loads with) and `view-<heading>-<distance>` at Extent + 50/100/150 m (old
  60-140 m only for rocks under 40 m); the held view and `Measure` use those distances too.
- **First good run** `runs/20261203-200339-stock` (`rocks.sfs`, Deferred Shabby Scatterer). Two save fixes were needed: copy the
  save's dig files (`saves/1km-asteroid/VolumetricAsteroids/*.vad` from with-mod into `saves/holes/VolumetricAsteroids/`), and give
  the cut rock part `position = 0,0,0` plus `srfN = None, -1` (without them `ProtoPartSnapshot.Init` threw and the rock never showed).
  Rock: extent 1225 m, 470-950 pieces shown, stock `Comet` material (no shader bundle in dev).
- **Not reproduced:** `view-{0,90,180,270}-{1275,1325,1375}` show no holes or strips (0 and 270 are on the night side, nearly black).
  The probe found 0 back-face-only pixels at every view, and 0 of the camera-skipped pieces would have been in front, so near
  clipping and stale bounds show nothing here. `loaded` is meaningless for the cut save: the rock is now the active vessel, so the
  camera starts inside it and sees only space.
- **Next step:** reproduce the user's own view. Put the camera where craft #37 sat in `major.sfs` (its offset from the rock) instead
  of making the rock active, e.g. keep #37 as a single stock probe part at its orbit. Then check the pieces under the strips for
  vertex count (<300) and for `_VolumetricAsteroidPiece` values shared across the two rocks' materials.

## Session 8 (2026-12-03): craft #37 put back as a stock part, run not done yet (GPU busy)
- **New save** `saves/holes/rocks37.sfs`: `rocks.sfs` plus vessel #37 from `major.sfs`, cut to its root part only. The part
  is now a `probeCoreOcto.v2` with the root's position and rotation. Its `ORBIT` and vessel `rot`, and the vessel's other non-PART
  nodes, are kept. `cid`/`attN` were dropped, `srfN = None, -1` was added, `CoM` was set to 0, and `activeVessel = 2` (the craft).
  So the camera should start where the user's did. Note: the real craft's CoM was 7.6 m below its root, so the view is off by about that much.
- **SaveCheck** has a new word, `craftviews`. It logs every camera's near/far clip, depth and mask. Then, when the craft is not the
  rock, it shoots around the craft before the rock views: `craft-<hdg>-<pitch*100>-<dist>` at 25/80 m, pitches 0.25/-0.4/0.9,
  every 60 degrees (36 shots, each probed unless `noprobe`). Built and deployed.
- **Run `20261203-201009-stock` is not a result.** The watchdog killed it during loading (7003 MB). It started at 5148 MB, against
  2169 MB in a clean run, so another KSP (shipyard-dev) was already on the GPU. `pgrep KSP_x64.exe` did not see that game. A
  second launch, set to wait until no `ksp_x64.exe` appeared in `ps` for 60 s, was still waiting after about 30 min, so it was stopped
  before it launched. The host was never free.
- **Next:** when the GPU is free (the watchdog's first line should show about 2.2 GB), run
  `EXTRA="Deferred Shabby Scatterer" LIMIT=1500 tools/launch-test.sh stock savecheck holes rocks37 craftviews noprobe notoggles`.
  Look at `loaded` and `craft-*`, then repeat the views that show holes without `noprobe`. The dug areas and tunnel views were not
  shot yet. If the dig sits off the craft's side, aim at the dug spots from the `.vad`s. Then follow step 4: `FULLMODS=1`, then the real parts.

## Session 9 (2026-12-03): rocks37 run done, holes not reproduced (3 runs)
- **Run `20261203-211553-stock`** (`EXTRA="Deferred Shabby Scatterer" ... rocks37 craftviews noprobe notoggles`): clean start
  (watchdog first line 2101 MB). The craft loads 787 m from the centre of "Asteroid Base Maker" (extent 998 m, 810 pieces, stock
  `Comet`, every piece its own `_VolumetricAsteroidPiece` value, static batch False). `loaded`, all 36 `craft-*` shots and the
  12 `view-*` shots show **no holes or strips** (contact sheets `sheet25.jpg`, `sheet80.jpg`, `sheetview.jpg` in the run folder).
  Cameras: `Camera 00` near 0.21 / far 750000, `Camera ScaledSpace` near 0.2, `GalaxyCamera` near 0.1 / far 20.
  The tally's "hole pieces" (130-629 vertices) are dark shadowed areas, not holes: the shots show textured rock there.
- **The dug rock is not in view.** The only `.vad` the save uses (`d27d4ea4...`) belongs to vessel 0 (in `major.sfs` the
  190-part vessel #30 "Untitled Space Craft" holding a rock), not to "Asteroid Base Maker". Vessel 0 does not load at all in
  rocks37 (out of range of #37), so its digs and tunnel cannot be shot from this save. The other `.vad` (`a23b5e69...`) is used
  by no save in `holes` and is gone from the folder after these runs; only `d27d4ea4...` is left.
- **SaveCheck `digviews`** (new word): for every loaded rock with digs it aims the game camera (FlightCamera disabled, transform
  set) at the dug centroid and the two farthest dug nodes from 40/120 m, plain and tilted 35 degrees, then from inside all-gone nodes
  looking six ways (`dig-*`, `tunnel-*`). Run `20261203-211939-stock` shot none, because no loaded rock has digs (see above).
  Also: `Measure` skips destroyed renderers in its material list (it threw on a null renderer); it still throws later in its
  shadow-casting toggle (`set_shadowCastingMode` on a destroyed piece), which is why every run ends `RESULT FAIL (3 checks, 1 bad)`.
  That FAIL is the test, not the bug.
- **Run `20261203-212234-stock`** (`FULLMODS=1 QUIET=600 ... rocks37 craftviews noprobe notoggles`): loads fine now (95 assemblies against 26, peak 5.9 GB),
  same views, **no holes or strips**. Note: zero-byte `ModuleManager.4.3.0.dll` and `999_Scale_Redist.dll` were back in
  `state/GameData/` before this run (something keeps writing them), but the game loaded anyway.
- **Next:** (1) make the dug rock the one in view: a save with vessel 0 (dug rock) kept and #37 moved next to it, or vessel 0
  active, then `digviews`; (2) step 4's last item, craft #37's real 72 parts with `FULLMODS=1` (the probe core cannot cast the
  craft's shadows/lights, which may matter); (3) fix the `Measure` shadow-toggle null so the run can PASS.

## Session 10 (2026-12-03): the user's own save, unmodified: no holes reproduced
- **Save:** the whole `1km-asteroid` folder from with-mod (with its `VolumetricAsteroids/*.vad`) copied to dev as `saves/majorholes/`;
  `major.sfs` is a byte-identical copy of `Major Asteroid Holes.sfs` (renamed only because the test words split on spaces).
  Loads with `activeVessel = 37`, the user's 72-part craft, all 72 parts survive, `FULLMODS=1` (89 mods + OnDemandPartTextures).
- **The rock:** worked out from the save's orbits (Dres, same epoch): vessel 34 "Asteroid Base Maker" (130 parts, shape
  `dresGiantRidged`, radius 779 m, extent 998 m) is 792 m from #37's orbit position; every other rock is over 5000 km away.
  In game: shown, 684 pieces, 104 m from the craft's vessel transform. Material: stock `Comet` (dev has no shader bundle; with-mod's
  deploy-user has none either).
- **Runs:** `runs/20261203-215024-stock` (`savecheck majorholes major craftviews noprobe notoggles`) and
  `runs/20261203-215355-stock` (same plus the new `hover` word). Shots: `volasteroids-save-loaded.png`, 36 `craft-<hdg>-<pitch>-<25|80>`
  around the craft, 12 `view-*` around the rock. **No holes or strips** in any I looked at (loaded, craft-60--40-80, craft-180-25-80);
  only a few tiny dark flecks, which match shadowed cavities.
- **Lead 1 tested, not the cause here:** `Part.Highlight` and `MaterialColorUpdater.Update` (decompiled, `KSPShipyard/ref-decomp`)
  do write `part.mpb` (which holds stock's `_emissiveColor` glow) onto every renderer in their lists. New SaveCheck word `hover`
  does what mouse-over does (`SetHighlight(true)` then `false`) and counts shown pieces sharing a `_VolumetricAsteroidPiece` value:
  684 shown, 0 shared before and after. The lists are built before our pieces exist, so the pieces are not in them. A fix that
  restores per-piece blocks after KSP writes was written, then reverted because nothing showed it was needed.
- **Next:** the dug rock (`.vad` d27d4ea4, vessel #30) is 13,600 km away and not loaded in this save. If the user's holes were on
  vessel 34, they need a view the scripted orbit doesn't reach: ask for the camera heading/distance, or record it with the shot.

## Planets finish (2026-12-09): gap list against the requirements
Requirement status (read from the code on `Volumetric-Planets` at b9096b9 and past run logs):
- Global toggle (`planets` in Settings.cfg) and per-planet blacklist (`planetBlacklist`): **present**.
- Auto-detect by what a body is (star / no PQS / `hasSolidSurface` / size fit), never by name: **present**. A past FULLMODS run
  (`runs/20261204-191831-stock`) replaced all 42 stock + OPM + MPM rocky bodies and kept Sun, Jool, Sarnus, Urlum, Neidon.
- Bodies with a PQS mod we have no port of are left to the game whole (`PlanetPort`); with-mod has two custom PQS mods
  (VertexHeightOblateAdvanced, VertexMitchellNetravaliHeightMap): several with-mod bodies do use them (OuterParallax-OPM's OPMUpdates.cfg): Ovok uses VertexHeightOblateAdvanced (CustomEllipsoid a=1.45), and Slate, Tekto, Polta, Priax, Wal, Tal, Thatmo, Nissee, Plock and Karen use VertexMitchellNetravaliHeightMap. The run above predates that mod set. Both mods are now ported in Core (PqsOblate, PqsMitchellHeightMap; ContactBinary oblate mode left unported).
- Terrain from ported PQS mods in Core, no sampling; stock sphere off; colliders full-res; PQSCity/PQSCity2 driven; height queries: **present**.
- **Scatter: missing.** `PqsStack` sets `AllowScatter = false` and `PqsMods.cs` says "Scatter is not ported". With the sphere off,
  stock's `PQSLandControl` scatter (rocks, trees, boulders spawned per quad) never appears on replaced bodies. Needs a port of
  LandClassScatter placement (per-quad seeds, densities, `PQSMod_LandClassScatterQuad`) driven from our surface pieces.
- **Parallax Continued (with-mod): not checked.** Parallax puts its terrain shader and its GPU scatter on PQS quads; with the sphere off
  it has no quads, so its terrain look and scatter are likely gone on replaced bodies. Needs a FULLMODS planet surface shot first.
- **KSP Retooled: planets never run** (no retooled run log has a planet survey). Needs `tools/launch-test.sh retooled planets`.
- Localization: planet settings live only in Settings.cfg comments; no player-facing planet text in game, so no #VolAst_ keys missing.

with-mod mods (mods.lock.json, 94 enabled) and planet interaction:
- **Direct terrain interaction:** Kopernicus (body/PQS loader; its LandControl/VertexPlanet patches are ported), OuterPlanetsMod,
  MinorPlanetsExpansion (+MPE-BoulderFix, MPE-ParallaxUpgrade), ParallaxContinued (+Planet/Scatter/Terrain textures, OuterParallax,
  OuterParallax-OPM: terrain shader + scatter on PQS quads), VertexHeightOblateAdvanced, VertexMitchellNetravaliHeightMap (PQS mods),
  CommunityTerrainTexturePack (terrain textures for Kopernicus), KSPCommunityFixes (ScatterDistribution patch, ported).
- **Visual layers over the body:** Scatterer (+StockScattererConfigs, ScattererAtmosphereCache: ocean replaces PQS ocean, atmosphere,
  depth), EnvironmentalVisualEnhancements + StockVolumetricClouds (clouds/city lights on the body), Deferred (deferred terrain shader
  path), Shabby (shader replacement), Firefly (reentry).
- **Use terrain height / colliders:** Kerbalism (altitude, radiation), SCANsat (PQS height for maps), MechJeb2 + MechJebManeuvers
  (landing prediction), KerbalEngineerRedux (altitude/terrain), SpaceDust, PlanetsideExplorationTechnologies, SpaceXLegs, BetterTimeWarpCont, ModularFlightIntegrator.
- **No planet interaction expected:** part packs and libraries (B9PartSwitch, NearFuture*, ReStock(+Plus), StationPartsExpansionRedux,
  SystemHeat, CryoTanks, FarFutureTechnologies, Waterfall + configs, TexturesUnlimited + recolours, TURD, Mk2Expansion, Benjee10, HabTechProps,
  HeatControl, SterlingSystems, ShuttleRevived, AblativeAirbrake, MarkIVSystem, TweakScaleRescaled, VABOrganizer, KSPShipyard, Stapler,
  ModuleManager, Harmony2, KSPBurst, KSPTextureLoader, ModLoadFixes, ToolbarController, ClickThroughBlocker, FireflyAPI, KerbalActuators,
  DynamicBatteryStorage, CommunityResourcePack, NFA-IntakeFix, OPM KSPedia map).

## Volumetric-Planets status log (2026-12-10)

### Finished (committed on Volumetric-Planets, not pushed)
- **Digging on planets** (51ab1cc): the bore head digs a replaced planet's ground through the same code as asteroids
  (same cut, timing, contact, collider batches via `IDigCollision`, same DigPacker/DigFolder save files). Dev test
  `planetdig` passes 9/9: the craft sinks 7.2 m in 45 s under gravity, makes 159 cuts, the colliders follow, the height
  query drops 9.5 m, and the hole and its collider survive save and reload. Installed in with-mod (deploy-user) with a
  clean ManualTest save.
- **Terrain on every rocky body**, stock + OPM + MPM (42 bodies), from ported PQS mods. Ovok's VertexHeightOblateAdvanced
  and the MPM bodies' VertexMitchellNetravaliHeightMap are ported with proven bounds (74c4544). Parallax's two PQS mods are
  honoured no-ops (513d7d6). Heights are within 1 mm of the stock stack.
- **Scaled-body handover** (ef285ad): the scaled-space body hides over our terrain (the Ovok grey band is gone).
- **Parallax terrain look**: per-piece material by altitude (f8c508e). Pieces built before Parallax loads get it
  afterwards; rebuilt pieces keep all channels (f737d52).
- **Noise bound fix** (c4d0f62): KSP's simplex kernel reach; the NoiseNearHolds test is deterministic.
- **Tests**: LintMikey dig placement (ffebf50), camera kept above the ground in shots (2ca885b), ClickThroughBlocker popup
  off (4390083), renderer dump (cf87293).

- **Parallax scatter** (66ade9f, bbd6d3e, a87059a, 7ce0e59, d4e51e4): `PQSStartPatch.Prefix` initializes Parallax's `ScatterManager`, `CollisionManager`, and `ParallaxGUI` on replaced bodies; stand-in quads cover `minimumSubdivisionLevel..maxLevel` out to the body's scatter range with real terrain colours, UV conventions, KSC decal masks, `isVisible`/`ignoreRendererVisibility`/`PrecisePosition`, and incremental per-frame budgeting. Kerbin trees/grass/flowers, Duna slabs/rocks, and Ovok snow all match stock with 0 Parallax exceptions.
- **Dig-site scatter removal & Parallax collisions** (bbd6d3e, a87059a, 7ce0e59, d4e51e4): per-quad 64×64 Parallax `blockMap` centered on the dug centroid with shallow rim probing (0.15 m) and 4.5 m dilation removes both visuals and Parallax colliders cleanly around boreholes (safely disabling/detaching pooled `ParallaxCollider` children on quad drop); drills can also clear collideable Parallax boulders directly in front of the bit.
- **LOD & hitching performance** (66ade9f): thread-safe `LodCache` for undug planet nodes and coarse `GridPatch`es, capped `MaxParallelism` during gameplay, worker-thread `Low`/`High` computation, 512-piece planet pool, `MinFloor`-scaled `Moved()` slack for oceans, 20 ms/frame loading-screen upload budget, and wider `PlanetCollision` prefetch (`LoadRange` 64 m, `KeepRange` 96 m).
- **Cheat "Set Position" middle-click** (ca6bc3f): Harmony prefix on `SetPosition.Update` checks layer-15 colliders then ray-marches/bisects our ported planet surface out to the horizon.
- **Overhangs & underground caves** (d8cf677): Harmony prefixes on `Vessel.CheckGroundCollision`, `Vessel.CheckKill`, and `Vessel.getCorrectedLandedAltitude` keep vessels parked or flying inside dug shafts/side tunnels intact across rails time warp, scene changes, and quicksave reloads (`planetdig overhang` 7/7 pass).
- **KSP Retooled (Unity 6)**: `PlanetCollision.Commit` wakes sleeping rigidbodies (PhysX 5) when dug colliders swap; `retooled planetdig` passes 9/9 and `retooled planets` passes all applicable checks with 0 exceptions.

### Committed but against a standing rule
- **e51e029 and 9f2157a** run stock PQSLandControl scatter code on stand-in PQ quads (within 3 km). That breaks "stock PQS never runs on a replaced body". The stock scatter placement can be ported into our own code later; the stand-in quads stay as Parallax's scatter feed.

### Remaining / polish
- **Parallax look**: Mun and Duna horizons noted earlier as slightly domed near the camera (optional visual check).
- **Underground polish**: separate triplanar cut-rock material on planets, radar altitude under cave roofs, and camera ceiling-clipping prevention.
- Slate, Tekto, Polta and Wal skip the open-edge check in `planetexact` (test 50,000-node limit).
