# Handoff: planets finish (2026-12-09)

## Done
- Gap list + with-mod mod list (94 mods, grouped by how they touch planets): docs/investigation.md, section "Planets finish".
- First KSP Retooled planets run: `runs/20261209-174806-retooled` (`tools/launch-test.sh retooled planets`). Kerbin, Mun, Minmus
  and Duna were all replaced. No stock quads were drawn, and the surface is within 1 m of PQS. The KSC sites are in place
  (Kerbin-low shot) and the Mun surface looks right. The FAILs: OPM/MPM bodies are absent, which is expected because that instance
  doesn't have them, and scatter is missing, which is a real gap.

## Done (item 1, 2026-12-09)
- Parallax's PQSMod_Parallax and PQSMod_MapDecalVertexRemoveScatter are ported as honoured no-ops (decompiled: neither changes
  height; colour only with the decal's debugShowDecal, which stays unported). The survey line now uses the real port verdict.
- FULLMODS run `runs/20261209-181610-stock`: `sphere Kerbin: ours`. Kerbin and Mun are replaced, 23 of 24 checks pass, and the only
  FAIL is "Kerbin: scatter spawns near the vessel" (the known scatter gap). The Kerbin-low/high shots show the KSC and terrain correct,
  but a ClickThroughBlocker first-run dialog covers the middle of the screen.
- with-mod bodies that still keep stock terrain (they were hidden by the old survey): Ovok (PQSMod_VertexHeightOblateAdvanced);
  Slate, Tekto, Polta, Priax, Wal, Tal, Thatmo, Nissee, Plock, Karen (PQSMod_VertexMitchellNetravaliHeightMap);
  LintMikey and KiKi (no usable height bound).
- Note: tools/build.sh alone does not reach the instance. Run tools/deploy.sh before launch-test.

## Done (custom PQS mods, 2026-12-09)
- Ported in Core (src/VolumetricAsteroids.Core/Shape/Pqs/PqsMods.cs): PqsOblate (VertexHeightOblateAdvanced: Point/Uniform/Blend/
  CustomEllipsoid; ContactBinary throws) and PqsMitchellHeightMap (VertexMitchellNetravaliHeightMap: 4x4 Mitchell-Netravali filter,
  thread-safe). Bounds: oblate by interval trig on the cone's u/v box; Mitchell by pixel range widened by the filter's negative
  weight mass, tightened for small cones by a proven slope (Lipschitz) bound from the box centre. PlanetPort wires both by type name.
- LintMikey (R 550 m, map deformity 1800 m) and KiKi were real shapes reaching 4.5 R, not loose bounds: the usable-bound check now
  also accepts a bound that is within ~3x of the extent sampled from the ported heights (4096 directions).
- planetexact FULLMODS `runs/20261209-182932-stock`: 27 of 27 OPM/MPM bodies ported; all heights within 1 mm of the stock stack,
  colour within 1e-5, 0 cone/ball bound violations, 0 open edges everywhere meshed. Retry `runs/20261209-184513-stock` same.
## Open (custom PQS mods)
- FIXED: LintMikey dig test (dig placed 120 m along the real surface) passes 10/10 in runs/20261209-190632-stock (run exits 1 on the FULLMODS "load error" check only).
  test's 120 m dig placement on a 550 m elongated body. Fix attempt (uncommitted, devdriver/PlanetExactTest.cs Meshes): the dig is
  placed 120 m from the ground spot along the real surface (step rescaled until the distance is 120 +- 10 m). Not yet run:
  next `FULLMODS=1 QUIET=600 LIMIT=900 timeout 1200 tools/launch-test.sh stock planetexact LintMikey`.
- Slate, Tekto, Polta, Wal (and Zore, unrelated) skip the grid-mesh check: selection passes 50000 nodes. Mitchell's small-cone
  tightness went 4200x -> ~13x after the slope bound; the rest is the other mods' bounds on these big bodies (VertexHeightNoiseVertHeightCurve2
  adds most width at 1e-4 rad). Not fixed.
- FULLMODS planets `runs/20261209-185653-stock` (Ovok Kerbin): 23 of 24 pass, the only FAIL is the known Kerbin scatter gap. Ovok
  high shot looks right (smooth ellipsoid surface). Ovok-low-oursonly shows white striated/moire bands across the limb: check whether
  that is broken meshing/normals or just the far limb lit at grazing angle. ClickThroughBlocker dialog still covers screen centre.

## Open
- **Root cause for with-mod: Parallax bodies fall back to stock.** The FULLMODS log says `planet Kerbin keeps its terrain: unported: PQSMod_MapDecalVertexRemoveScatter, PQSMod_Parallax`, but the survey line still lists Kerbin as "replaced", so the two disagree. Port both mods (Parallax's PQSMod most likely only marks or adjusts quads for its shader, and the decal mod is a stock-style remove-scatter decal), and make the survey report the port verdict.
- **FULLMODS: Kerbin surface never became ready** (`runs/20261209-175728-stock`: "timed out waiting for Kerbin surface ready" at 18:04:26, then LIMIT killed the run during Mun). Find out why from that KSP.log (the mod's hold reasons) before anything else.
- **Scatter is not ported** (PqsStack AllowScatter=false). This fails in both games.
- **Parallax Continued** (terrain shader + GPU scatter on PQS quads) has not been seen on a replaced body yet.
- FULLMODS planet run did not finish: `runs/20261209-175022-stock` stalled at 120 s of log silence during loading (default QUIET).
  `runs/20261209-175728-stock` with QUIET=400 reached the Space Center at ~7 min and was killed at LIMIT 560 before the test ran.
  It needs a longer limit than the 600 s wrapper allows: run it under a 900 s timeout or cut the mod set.

## Next exact command
FULLMODS=1 QUIET=600 LIMIT=1100 timeout 1200 tools/launch-test.sh stock planets Kerbin Mun
Then look at volasteroids-planet-Kerbin-low-oursonly.png to see whether the Parallax look and scatter are there. If they are
missing, port PQSLandControl scatter (stock), then add a Parallax hook (feed Parallax our pieces as quads).

## Ovok visual + CTB (agent 2026-12-09 ~19:30, not fixed)
- Ovok VISUAL FAIL (runs/20261209-185653-stock/volasteroids-planet-Ovok-low-oursonly.png): far limb is jagged/spiky with white
  striations; the near (-high) shot is smooth. Heights match the stock stack (planetexact), so suspect the meshing of coarse levels,
  not PqsOblate. Leads not yet checked: (a) DensityField.GridStep uses HeightRadius = Sphere.Radius, but Ovok's surface reaches 1.45 R
  (CustomEllipsoid), so coarse grid cells are ~1.45x wider than intended; (b) LodMesher.Project moves coarse vertices radially onto
  height(dir) but keeps the cell-gradient normal (line ~276), which is wrong on a surface this oblique to the radial and may give the
  striations. Next: render Ovok far with normals recomputed after radial projection, and/or GridStep from the max height.
- ClickThroughBlocker popup: the dev instance's CTB overlay already has PluginData/PopUpShown.cfg (popupshown = true) and Global.cfg,
  yet the popup still shows: tests create a new game each run and CTB 2.1.10 has a per-game `showPopup` parameter. Not fixed
  (no decompiler: ilspycmd needs .NET, not installed on host or sandbox). Next: decompile OneTimePopup, or set CTB's showPopup=false
  in the devdriver's new-game parameters.

## Ovok visual + CTB (agent 2026-12-09 ~19:40)
- CTB popup FIXED (dev only): devdriver/PlanetTest.cs NoPopups() sets ClickThroughFix.CTB.showPopup=false on the new game
  (log: "devdriver: ClickThroughFix.CTB.showPopup = false"); runs/20261209-191535-stock shots have no dialog. Other devdriver tests
  that create games (PlanetExactTest, PlanetGroundTest, DevTest, PlaySave) don't call it yet.
- Ovok: tried HeightRadius = max(R, Stack.Max) for GridStep (lead a). Run 20261209-191535-stock PASS 17/17 but the low shot looks
  the same; reverted (not committed). KEY CLUE: in -low-tinted.png the grey jagged striated band is NOT tinted, while our pieces
  should be, so that band is probably not our mesh (stock scaled-space / another body / PQS leftover seen from the low camera; the
  pink smooth body at the bottom is also untinted). Next: log which renderers/bodies lie along the camera ray at the band (or hide
  scaled space / other bodies for the shot) before touching LodMesher.

## Ovok band probe (agent 2026-12-09 ~19:45, not fixed, nothing committed)
- Added (uncommitted) devdriver/PlanetTest.cs BandProbe: in the low shot logs every non-ours Renderer whose bounds each camera's
  viewport ray (4 points in the band) hits, then shots with groups disabled: -noscaled (layers 9/10), -nolocal (15/4), -noothers.
- Run runs/20261209-192238-stock (FULLMODS Ovok, PASS 17/17). Hits: only GalaxyCube, scaledSpace/Ovok (Custom/ParallaxScaled,
  Kopernicus, camera inside its bounds), Sarnus + atmosphere (the pink dome = Sarnus scaled, not ours), Scatterer/EVE helpers.
  No local-space Renderer other than ours lies on the band rays.
- BUT all three hide shots look identical to -tinted, including Sarnus still showing in -noscaled: disabling Renderer.enabled for
  one frame did not take (Kopernicus/Parallax re-enable scaled renderers, or capture lag). So hiding is inconclusive.
- Also odd: the probe cube at screen centre is magenta in the hide shots (tinted) but grey in -tinted: tint/hide timing is off by
  frames. Next: hold each hide for ~10 frames + WaitForSecondsRealtime(1) before capture, hide via gameObject.SetActive(false)
  / layer move; and consider non-Renderer draws (Graphics.DrawMesh*: Parallax Continued terrain/scatter, EVE) which this probe
  cannot see -> run once with Parallax removed from the FULLMODS set to split ours vs Parallax.

## Scaled-space handover (agent 2026-12-09 ~19:45, uncommitted)
- Cause found: stock ScaledSpaceFader and Kopernicus SharedScaledSpaceFader decide whether to hide the scaled body from
  `pqsController.visibleAltitude`. Only a live PQS updates that value (PQS.UpdateQuads: the higher of the target and secondary-target
  altitudes, minus the radius). Our sphere is shut, so the value went stale and the scaled body stayed drawn. Fix (uncommitted):
  PlanetTerrain.Visible() sets pqs.visibleAltitude and targetAltitude every frame from the vessel and camera, and logs the scaled
  renderer's state every 5 s.
- Run runs/20261209-193737-stock (FULLMODS Ovok Kerbin): 23/24 pass; the only FAIL is the known Kerbin scatter gap. Log shows
  "scaled Ovok: visibleAltitude 5578 m, renderer off" (on only in the first sample); Kerbin's is off too.
  Ovok-low-tinted/-oursonly: the grey band is GONE, but the frame now shows only stars, with Sarnus at the bottom and no Ovok ground.
  Not committed because of that. Either the low camera looks away from Ovok (so the band was the scaled body beyond our pieces' reach),
  or our pieces leave a hole that the scaled body used to cover. Ovok-high and Kerbin-low look right.
- Next: log the low camera's angle to Ovok's centre and to its horizon (is Ovok in the view at all?). If it is, extend the coarse LOD
  to cover the whole visible disc, as stock PQS covers out to the horizon.

## Ovok low shot = camera inside the rock (agent 2026-12-09 ~19:50)
- Not a coverage hole: LodTree.Select lists every surface node of the whole body (no horizon/distance cull), so our pieces cover
  everything stock PQS would. Logged (uncommitted, devdriver/PlanetTest.cs Shots "shot camera"): run runs/20261209-194421-stock,
  Ovok low camera is 31573.7 m from the centre where the surface is 31584.3 m: 10.6 m UNDER the ground (Ovok's slope is steep
  relative to the radial up the FlightCamera pitches by). Backfaces cull, so only stars + Sarnus show; before the Visible() fix the
  scaled Ovok drew there. Kerbin low camera is 11 m above ground (fine). Same run 23/24 (only Kerbin scatter FAIL).
- Committed the Visible() scaled-space handover fix.
- Next: stock FlightCamera keeps itself above terrain (it reads the PQS surface height / raycasts terrain). Find what it uses
  (likely pqsController.GetSurfaceHeight or a layer-15 raycast) and make it see our surface, so the camera can't go under the
  ground on Ovok; then rerun the Ovok low shot.

## Done (Ovok camera under ground, 2026-12-09)
- Cause: the dev test set camPitch 0.08 directly. Stock FlightCamera (UpdateCameraTransform) only keeps the camera minHeight above the
  layer-15 ground straight below the pivot (SRF_* frames), so on a slope the camera sits inside the hill with any terrain. Our colliders
  are found (log: "stock ground ray under pivot hits planet chunk", mode AUTO/SRF_NORTH). Test fix (devdriver/PlanetTest.cs Shots): lift
  pitch until the camera is 3 m above our surface where it is. runs/20261209-195050-stock: camera 3.4 m above ground, Ovok low/high
  shots show ground, no band; checks 17/17 (exit 1 = FULLMODS load-error check only). Low and high now both end at pitch 0.41 on Ovok.

## Stock scatter (agent 2026-12-09 ~20:05)
- DONE: src/VolumetricAsteroids/Planet/PlanetScatter.cs. Rebuilds the max-level PQ quads within 3 km of the vessel the way PQS
  does (same names, plane maths, quadArea, verts) as inactive PQ objects, runs stock PQSLandControl's OnQuadPreBuild/OnVertexBuild
  (after pqs.GetSurfaceHeight)/OnQuadBuilt, then fires onVisible/onUpdate. Stock places the scatter itself (same seed, density,
  colliders). Quads leaving range fire onDestroy. Stock run runs/20261209-200049-stock: scatter check ok (39 quads, lowest points
  match PQS: median 0.19 m). Remaining FAILs are unrelated: Sarnus/Urlum/Neidon absent in stock, plus the load error from KSPCF/KSPBurst.
- Limits: leaves only at maxLevel inside 3 km (stock also scatters coarser leaves farther away); the 0.5 s refresh builds
  synchronously. The KSC low shot shows little scatter (the KSC area is mostly grass).
- Next: Parallax (FULLMODS). Ovok's ground renders flat untextured grey (runs/20261209-195050-stock), part of the Parallax-look work.

## Parallax look (agent 2026-12-09 ~20:20, NOT committed, code left uncommitted)
- Decompiled ParallaxContinued.dll (ilspycmd, read only). Terrain: PQSMod_Parallax.OnQuadBuilt -> TerrainShaderQuadData sets the quad's
  MeshRenderer.sharedMaterial to ConfigLoader.parallaxTerrainBodies[name].parallaxMaterials.{parallaxLow..parallaxFull} chosen by
  quad.meshVertMin/Max vs _LowMidBlend*/_MidHighBlend*, keyword PARALLAX_FULL etc; max-level quads near camera get JobifiedSubdivision
  (reads mesh verts/normals/colors). Globals _PlanetOrigin/_TerrainShaderOffset/_PlanetRadius come from RuntimeOperations.Update;
  _PlanetOpacity is read from pqs.surfaceMaterial. Bodies load via EventHandler.RequestLoad(name) on main-body change (async).
  Scatter: Harmony prefix on PQ.SetVisible/SetInvisible + PQS.DestroyQuad call ScatterComponent.OnQuadVisibleBuilt(quad) ->
  ScatterSystemQuadData(body, quad), which reads quad.mesh verts/normals/triangles, PQSMod_Parallax.quadPlanetUVs[quad] (u,v,allowScatter
  per vert, filled by its OnVertexBuild+OnQuadBuilt), quad.plane/positionPlanePosition/quadRoot/quadScaleFactor, meshRenderer matrix,
  quad.subdivision >= minimumSubdivisionLevel.
- Change (uncommitted): AsteroidSurface.SetPlanetMaterial + PlanetTerrain.ParallaxLook (reflection; requests load; swaps our pieces to
  parallaxFull with PARALLAX_FULL). Run runs/20261209-201359-stock: log "planet Kerbin/Ovok drawn with Parallax terrain material
  Custom/Parallax(Clone)", checks 23/24 (known Kerbin scatter FAIL + load error). Ovok-low-oursonly: the FAR band is white Parallax-textured
  with Parallax rocks, but the NEAR ground is still flat grey. Not verified as working, so not committed.
- Next: (1) find why near pieces stay grey: likely Parallax shader inputs our mesh lacks (vertex colour alpha / uv layout, or the
  near pieces are the ones whose Unshare/tint swaps material back) - log near piece sharedMaterial + mesh.colors, compare with a stock
  Parallax quad (planets toggle off run). Also pick Low/Mid/High material per piece like DetermineMaterial instead of Full.
  (2) Scatter: in PlanetScatter's stand-in quads also run PQSMod_Parallax.OnVertexBuild/OnQuadBuilt, give them meshRenderer + mesh,
  then call ScatterComponent.OnQuadVisibleBuilt(quad) / OnQuadDestroyed on removal (reflection).

## Parallax per-piece material (agent 2026-12-09 ~20:30, committed)
- PlanetTerrain.ParallaxLook now picks per piece like TerrainShaderQuadData.DetermineMaterial (piece min/max altitude vs the body's
  _LowMidBlend*/_MidHighBlend*, keyword per material) via AsteroidSurface.SetPlanetPicker/PickPlanet (Fill computes each piece's range).
- runs/20261209-202300-stock (Kerbin Ovok Mun Duna, FULLMODS): Ovok near AND far ground now Parallax-textured (grey near patch gone;
  it was inside Parallax's 30 m tessellation range, with the single Full material). 35/36 checks, only the known Kerbin scatter FAIL.
  Kerbin KSC low shot: grass/KSC look plausible but no obvious Parallax detail in that shot - not confirmed.
- Stock reference shot (planets off, same camera) NOT obtained: tried hiding ours and re-enabling stock PQ renderers under the pqs
  transform in-place -> 0 stock quads found (our mod keeps none built). Needs a separate run with Settings.Planets=false and the same
  camera script. Comparing Ovok relief against stock is still open.
- Next: that reference run; Parallax scatter (step (2) above).
