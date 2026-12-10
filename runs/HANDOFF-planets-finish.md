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

## Stock reference run (agent 2026-12-09 ~20:35, dev test change uncommitted)
- devdriver/PlanetTest.cs: dev-only mode when Settings.Planets is false: Visit skips our surface checks and StockShots takes
  `-stockpqs.png` from the same vessel spot/camera (pitch lifted above pqs.GetSurfaceHeight + 3 m). Run with deploy Settings.cfg
  planets=False (restored to True after): runs/20261209-202918-stock (14/14 checks; exit 1 = known FULLMODS load-error line).
- Side-by-side vs 202300: runs/20261209-202918-stock/compare-{Ovok,Mun,Duna}.png (left stock, right ours, top high, bottom low).
- Findings: (1) biggest gap on all three: Parallax scatter (rocks/slabs/boulders) missing in ours -> step (2) of the Parallax plan.
  (2) Ovok: ours is greyer/darker and smoother; stock is bright white with crisp tessellated (displaced) relief up close -> Parallax
  tessellation/displacement not active on our pieces (JobifiedSubdivision/vertex inputs) and likely lighting/colour input (vertex colour
  or _PlanetOpacity/normals). Large-scale shape matches (same horizon line). (3) Duna/Mun: ours horizon bulges (convex dome) vs stock
  flat-ish horizon line, and Duna shows white stock-scatter rocks on our horizon; near-ground fine relief is flat in ours.

## Parallax shader inputs (agent 2026-12-09 ~20:45, NOT committed, reverted)
- Decompile (ilspycmd of ParallaxContinued.dll, kept in scratchpad plx/): the terrain shader's per-quad inputs are only: the material
  (DetermineMaterial pick + keywords), mesh pos/normal/COLOR (JobifiedSubdivision layout: pos, normal, color float4 - no uv/tangent),
  and globals _PlanetOrigin/_TerrainShaderOffset/_PlanetRadius/_PlanetOpacity from RuntimeOperations.Update (already set for the
  current main body, so ours get them). PQSMod_Parallax.OnVertexBuild only fills quadPlanetUVs (u,v,allowScatter) for scatter, not
  the shader. TerrainShaderQuadData.Initialize also enables EMISSION (body.emissive), ADVANCED_BLENDING, AMBIENT_OCCLUSION
  (parallaxGlobalSettings.terrainGlobalSettings) on the material, and for maxLevel quads within one quad width of the camera swaps
  the mesh for a JobifiedSubdivision mesh (subdivisionLevel, default 1, radius 100) = the extra close-range density stock has.
- Tried: enabling those keywords on our materials (patch in scratchpad plx-keywords.patch). Run runs/20261209-203718-stock 29/29,
  log "keywords ADVANCED_BLENDING AMBIENT_OCCLUSION INFLUENCE_MAPPING PARALLAX_FULL". compare-{Ovok,Mun,Duna}.png there: Ovok shows a
  big flat grey stepped patch with orange edges in front of the camera (worse), still greyer than stock -> reverted, not committed.
  Note: in this run Parallax/stock rocks appear on the horizon in ours too.
- Next: (1) find what the grey stepped patch is (pieces near camera, likely Parallax's 30 m tessellation range pieces again, or the
  shader variant with AO/ADVANCED_BLENDING missing an input) - log near-piece material + keywords. (2) brightness: compare our
  vertex colours (PlanetPaint, stack channels 0-3) with a stock Ovok quad's mesh.colors in a planets-off run; Parallax uses COLOR.
  (3) relief: subdivide our pieces within one max-level quad width of the camera like JobifiedSubdivision.

## Parallax vertex colour (agent 2026-12-09 ~21:00, nothing committed, probe reverted)
- Decompile: Parallax never writes vertex colour itself; its shader reads the stock PQS vertColor (StructureGroundTerrain.GetTerrainColor
  rebuilds it by running the mods' OnVertexBuildHeight/OnVertexBuild). So "same as stock" = the mod stack's vertColor.
- Dev probe (patch: scratchpad colour-probe.patch) logged our PqsStack colour vs the stock mods' vertColor (with lat/lon/u/v set like
  PQS) at 4 spots near the vessel, FULLMODS Ovok Mun Duna (both runs passed 29/29):
  Ovok ours == stock exactly (0.785,0.783,0.774,a 0.696). Duna RGB exact, alpha 0.115 vs 0.120. Mun RGB exact, ALPHA 0.525 vs 1.000.
  -> vertex colour is NOT why Ovok is greyer/smoother; the grey stepped patch with keywords on is not a colour-input problem either.
  Mun alpha mismatch is real (some mod's alpha, probably a blend/height-colour mod's alpha handling, differs in our port) - fix in the port.
  (probe skips OnMeshBuild/OnQuadBuilt hooks; a mod setting alpha there would also show as this mismatch.)
- Not done: keyword reapply (no colour fix to justify it), close-range JobifiedSubdivision port. No comparison shots made this round.
- Next: (1) Mun alpha: find which ported mod's alpha diverges (PaintSteps per mod vs stock per-mod vertColor). (2) Ovok grey/smooth:
  remaining candidates are geometry density (JobifiedSubdivision, level 1 radius 100 on maxLevel quads) and normals (Parallax
  displaces along the mesh normal; check our normals vs PQS's); log near-piece material keywords for the stepped patch.

## Mun alpha + normals triage (agent 2026-12-09 ~21:15, nothing committed, no KSP run)
- Mun alpha 0.525 vs probe "stock" 1.000 is a PROBE ARTEFACT, not a port bug. Mun has PQSMod_VertexColorMap@999999999 and
  PQSMod_AltitudeAlpha@999999999 (same order). Stock PQS.SetupMods sorts with List.Sort (unstable) and keeps that array in PQS.mods;
  PlanetStack.Mods reads that field, so our stack runs VertexColorMap then AltitudeAlpha (alpha = AltitudeAlpha's 0.525) exactly like
  the stock runtime. The probe used a stable OrderBy over GetComponentsInChildren -> AltitudeAlpha first, then VertexColorMap overwrote
  the whole colour (a=1). Stock decompiles (ilspycmd needs DOTNET_ROOT=~/.dotnet DOTNET_ROLL_FORWARD=Major; out in scratchpad ac/)
  confirm both mods match our port. If a hard oracle is wanted: log a stock Mun quad's mesh.colors alpha in a planets-off run.
- Normals: ours = central-difference density gradient, step h = VoxelSize/2 (Core/Lod/LodMesher.cs ~line 335-349). PQS = quad-grid
  normals at its vertex spacing. Not compared in game yet (budget). Next: in a run, log at 4 spots our mesh normal vs PQS's
  (finite difference of pqs.GetSurfaceHeight at the max-level quad vertex spacing) and the voxel size there; if ours are smoother
  (h larger than PQS spacing) shrink h / use the surface-height grid difference for planet pieces.
- Subdivision (Parallax JobifiedSubdivision, level 1, radius 100) not started.

## Normals vs PQS spacing (agent 2026-12-09 ~21:30, nothing committed, no KSP run)
- Hypothesis "our normals are smoother than PQS" is REFUTED by spacing alone. Planet pieces never use the Project() gradient
  (Height != null -> radial projection, normals untouched); their normals come from Cell(): density gradient over the cell corners,
  i.e. spacing = level voxel = Planets.Voxel(1 m) * 2^level, density = RadialGrid height grid at GridStep(level) (1-2 cells).
  PQS max-level vertex spacing (maxLevel 9 from the log, ~14 segments per quad edge, face edge ~pi*R/2):
  Mun ~44 m, Duna ~70 m, Ovok (R~26 km) ~6 m. Ours near camera (levels 0-3) = 1-8 m: equal or FINER than PQS. Ours only gets
  coarser than PQS beyond level ~5-6 (far field), irrelevant to close-up smoothness. So no normal change was made (it would only
  sharpen/alter something that already out-resolves stock).
- Same arithmetic says Parallax JobifiedSubdivision (level 1 on max-level quads -> ~22 m Mun, ~3 m Ovok) adds less density than our
  near pieces already have, so porting it is unlikely to fix the look; not started.
- Remaining candidates for Ovok grey/smooth: Parallax tessellation/displacement depending on something other than density
  (e.g. per-quad material properties set in TerrainShaderQuadData: _MaxTessellation/_TessellationEdgeLength/_PlanetOpacity, or the
  material instance per quad with distance-based props), or lighting (our normals in which space? check mesh normals are object-space
  of the piece transform, same as PQS quads). Suggest: dump one stock Ovok quad's material float/vector props vs ours in a run.

## Renderer-state diff (agent 2026-12-09 ~21:20, dev dump committed, no fix)
- devdriver/PlanetTest.cs DumpNearest: at the low shot logs the nearest ground renderer (planets off: nearest PQ under pqs; on: nearest
  piece) - layer/shadow/probe flags, transform, mesh layout, normal.radial, colours, MaterialPropertyBlock, every shader property, keywords.
- Runs (FULLMODS, `planets Ovok`, both PASS): off = runs/20261209-211046-stock (210533 dumped a scatter rock - ignore), on =
  runs/20261209-211438-stock. Dumps: runs/20261209-211438-stock/dump-{stock,ours}.txt.
- Diff: material Custom/Parallax(Clone), all 33 shader props + textures IDENTICAL; globals identical; layer 15, shadows on/receive
  identical. Differences: (1) keywords stock [ADVANCED_BLENDING AMBIENT_OCCLUSION INFLUENCE_MAPPING PARALLAX_SINGLE_MID] vs ours
  [INFLUENCE_MAPPING PARALLAX_SINGLE_MID] (already tried at 20:37 -> grey stepped patch; not retried). (2) reflectionProbeUsage stock
  BlendProbesAndSkybox vs ours BlendProbes (env-map term, _EnvironmentMapFactor 0.15 -> could darken ours slightly). (3) stock quad
  normals exactly radial (normal.radial mean=min=1.0000 over 225 verts) vs ours 0.936 on a slope piece - BUT the stock pick was a quad
  843 m from the camera (Parallax's near subdivided meshes likely have no PQ component so the filter skipped them): normals NOT conclusive.
  (4) colour stream UNorm8 (ours) vs Float32 (stock), values equal. (5) ours has a property block holding only our NoBatch float.
- Next: set reflectionProbeUsage = BlendProbesAndSkybox on planet pieces (cheap, ours to supply) + compare; widen the stock filter to
  any MeshRenderer with the Parallax material under pqs (incl. subdivision children) to get the true near-quad normals.

## Float colours + keywords + probe usage (agent 2026-12-09 ~21:35, NOT committed, reverted)
- Tried all three together: Paint -> float Color, mesh.colors (layout now Color:Float32x4 like stock), Parallax keywords
  (patch plx-keywords: ADVANCED_BLENDING AMBIENT_OCCLUSION per global settings, EMISSION if emissive), reflectionProbeUsage
  BlendProbesAndSkybox on planet pieces. Patch: scratchpad plx-float-keywords-probe.patch.
- NOTE: build.sh alone does NOT update the instance; tools/deploy.sh is required (first run 212055 used old DLLs - ignore it).
- Run runs/20261209-212701-stock (FULLMODS planets Ovok Mun Duna) PASS 29/29, log keywords on all three bodies:
  ADVANCED_BLENDING AMBIENT_OCCLUSION INFLUENCE_MAPPING PARALLAX_FULL (no EMISSION; none emissive).
- Side-by-sides runs/20261209-212701-stock/sbs-{Ovok,Mun,Duna}-low.png (stock 202918 left, ours oursonly right):
  Ovok: near field a flat GREY patch with a lit gradient (artefact back); Mun: near ground darker, blocky/pixel-stepped with a
  hard edge to the lighter far band; Duna: OK-ish, flat. => 8-bit colour quantisation hypothesis REFUTED (float colours, still stepped).
- The patch covers the near pieces only (far band normal) -> suspect ADVANCED_BLENDING/AO need an input our near pieces lack or
  differ in: e.g. TexCoord/tangent semantics, or a per-quad property Parallax sets in TerrainShaderQuadData for near quads.
  Next: dump a near piece with keywords on vs stock's NEAR quad (widen stock filter) and diff uv/uv1/tangent ranges.

## Near-piece dump, widened stock filter (agent 2026-12-09 ~21:50, nothing committed; keyword patch applied for the runs then reverted)
- Decompile (scratchpad plx/): JobifiedSubdivision REPLACES the PQ's own sharedMesh (same GameObject, same shared material
  body.parallaxMaterials.*, keywords set on that shared material); subdivided mesh carries only position/normal/colour (no uv/tangent).
  Material choice = DetermineMaterial by quad.meshVertMin/Max vs blend heights.
- DumpNearest (devdriver/PlanetTest.cs, uncommitted change) now: stock = any renderer with a Custom/Parallax (non-scatter) material under a PQS;
  logs local vertex range, parent, uv0-3 ranges, tangents, colour alpha.
- Off run runs/20261209-213533-stock (PASS): nearest Parallax renderer is still PQ "Zn3301000" 843 m away, keywords
  ADVANCED_BLENDING AMBIENT_OCCLUSION INFLUENCE_MAPPING PARALLAX_SINGLE_MID; uv0 = planet-relative x,y, uv1.x = z, uv1.y = 1.000 everywhere,
  normals exactly radial (so stock vertNormals likely zero at OnQuadBuilt -> 1 - dot = 1).
- On run runs/20261209-214148-stock (PASS, keywords patch on): **nearest piece (dist 0, parent VolumetricPlanetSurface) is drawn with
  material NewMunLocalSpace, shader "Terrain/PQS/PQS Main - Extras", NO Parallax material** -> the grey flat near patch is our near pieces
  falling back to the stock PQS material, not a Parallax keyword/input issue. Also our uv1.y = 0.064 (1 - cos slope, matches stock's
  formula) vs stock's effective 1.0.
- Next: find why the near (finest) pieces keep the PQS fallback material in PlanetTerrain (material assignment per piece/LOD level,
  timing before Parallax materials load, or a separate near-piece path); then reapply plx-float-keywords-probe.patch and redo sbs shots.
  Secondary: try uv2.y = 1 like stock actually renders.

## Cut-piece material fix tried (agent 2026-12-09 ~21:55, NOT committed, left applied in working tree)
- Found: AsteroidSurface.Build picked `m.Cut != null ? _both : PickPlanet(...)`; for planets _both == _outside (stock PQS material),
  so every piece with a cut submesh kept NewMunLocalSpace. Changed to `m.Cut != null && _both != _outside ? _both : ...`;
  plx-float-keywords-probe.patch also applied (uncommitted).
- FULLMODS run runs/20261209-214855-stock PASS 29/29, but sbs-{Ovok,Mun,Duna}.png (stock left, ours right) still show the flat
  grey/dark near patch (Ovok worst: whole near ground flat dark grey). Probe still reports NewMunLocalSpace on Ovok's near piece.
  So cut pieces were not (or not the only) cause. Next: log per-piece material in Build for the nearest piece; check whether near
  pieces are drawn by another AsteroidSurface instance (e.g. ground/collider patch, PlanetGroundTest path, ocean) not given SetPlanetPicker,
  or whether ParallaxLook's `tb == _parallax` early-out skips a re-created Surface after a swap.
- DUMP confirms the nearest Ovok piece has sub 1 (no cut) and still NewMunLocalSpace -> the picker never reached it: suspect pieces built/reused while PickPlanet==null and never revisited (SetPlanetPicker iterates only _shown), or a pooled piece reset at line ~746 (sharedMaterials=_outside) with p.Materials left equal to the picked array so the 'p.Materials != materials' check skips reassigning. That last one looks most likely: NewPiece/reset sets Renderer but not p.Materials.

## Near-piece material path FOUND + fixed (agent 2026-12-09 ~22:15, committed)
- Instrumented run runs/20261209-215654-stock: the first pieces were filled while PickPlanet was null (log "picker False"); SetPlanetPicker
  then ran with shown 0 (the set was still pending in a Request), so those pieces were swapped in later with _outside (NewMunLocalSpace)
  and Low/High never computed. Probe confirmed the dumped renderer is our piece (path .../VolumetricPlanetSurface/piece, in _shown).
- Fix: Fill always computes Low/High on planets; Swap re-picks any planet piece still on _outside once the picker exists; PlanetTerrain
  resets _parallax on teardown; RenewPiece copies float colours/uv2-4/tangents; probe usage BlendProbesAndSkybox; keywords patch kept.
- Run runs/20261209-220327-stock (FULLMODS planets Ovok Mun Duna) PASS 29/29; nearest piece on all three = Custom/Parallax.
  Ovok/Mun oursonly shots textured like stock, no grey patch (Ovok slightly greyer than stock's whiter snow). Core test
  PlanetTests.NoiseNearHolds fails (pre-existing, Core untouched) so build ran with tests skipped.

## NoiseNearHolds fixed + FULLMODS 4-body run (agent 2026-12-09 ~22:40)
- Commit c4d0f62: real bound bug. KSP's simplex kernels reach r^2 0.6 (past the simplex's corners), so the noise jumps by small
  amounts where a ball leaves its simplex; Taylor/Lipschitz bounds fail there. PqsSimplex.Octave now adds the far corners'
  kernel bound (6 kernels at r >= sqrt0.5 - d) when the ball reaches a simplex face. Test was flaky because
  string.GetHashCode is randomised per process; now a stable seed. 300-seed sweep passes; deploy.sh passes.
- Run runs/20261209-221701-stock (FULLMODS planets Kerbin Ovok Mun Duna): 35/36 + known load-error line;
  FAIL "Kerbin: scatter spawns near the vessel with our surface drawn".
  Kerbin low oursonly: flat stock-like green, NO Parallax grass/trees/rocks near KSC. Ovok low oursonly: white wavy Parallax
  texture, no rocks visible. No Kerbin stock reference taken (out of time budget) -> next: planets-off Kerbin reference, then
  Parallax scatter on Kerbin (scatter check failing) and Ovok rocks.

## Parallax scatter fed from stand-in quads (agent 2026-12-09 ~22:35)
- Ovok inconsistency explained: the green horizon rocks in 220327 AND 221701 are STOCK PQSLandControl scatter (Ovok has a land
  control; PlanetScatter feeds it; 221701 trace/shots just framed them less) - not Parallax. Parallax scatter was never hooked before.
- PlanetScatter now also handles Parallax scatter bodies (ConfigLoader.parallaxScatterBodies, reflection): each stand-in max-level
  quad gets a mesh from our heights (225 verts, cacheIndices[0]), a disabled MeshRenderer (matrix only), meshVertMin/Max,
  quadScaleFactor, planeRotation, plane; quadPlanetUVs[quad] = (lon/2pi, lat/pi+0.5, 1) written directly (OnQuadBuilt NOT called:
  it would build TerrainShaderQuadData on the stand-in), then ScatterComponent.OnQuadVisibleBuilt; Drop calls OnQuadDestroyed.
  PlanetTest scatter check also accepts Parallax quads (traces "Parallax scatter quads: N").
- Run runs/20261209-222945-stock (FULLMODS planets Kerbin Ovok) RESULT PASS 24/24 (exit 1 = known load-error line); 39 Parallax quads
  on each body. Ovok low oursonly: new WHITE Parallax ice rocks near the vessel, plus stock green rocks; no artefacts.
  Kerbin low oursonly (on the pad): still no grass/trees visible -> open. Next: planets-off Kerbin reference at the same spot
  (Parallax may blacklist the KSC biome), else check uv convention (u/v vs stock vbData) and biome corners via a Parallax debug dump.

## Parallax scatter: stock reference vs ours (agent 2026-12-09 ~22:50, NOT committed, left in working tree)
- devdriver/PlanetTest.cs: PlxDump(b) traces "PLX <body>" = ScatterComponent.scatterQuadData totals per scatter + 6 nearest quads
  (name, sub, meshVertMin/Max, quadPlanetUVs[0/112/224], allowScatter count, mesh colour 112, quad rotation, corner biomes, blockMap, scatters).
  Runs in planets-off mode (after StockShots) and in the scatter check.
- Off reference runs/20261209-223943-stock (planets=False, restored to True): Kerbin 337 Parallax quads (grass/trees/flowers/kelp...),
  Duna 428 (slabs/rocks), **Ovok 0** -> stock+Parallax has NO Parallax scatter on Ovok at that spot; our Ovok "ice rocks" from 9f2157a
  may be spawning where stock does not (Ovok 0 again in the on run, so recheck at the 222945 spot/timing). Nearest stock Kerbin quad
  Zn1232223323 sub 10: uv (0.45694,0.50000,1), allow 225, colour RGBA(0.353,0.366,0.252,0.016), rot (0,140,0), biomes Shores,
  blocked True (KSC PQSMod_MapDecalVertexRemoveScatter mask), scatters grass/tallgrass/fern/daisy/roses/shrub.
- Found UV bug: stock u is NOT atan2(z,x): PQS.BuildVertexMapCoords uses lon = asin(x/|xz|) (z>=0) or pi - asin(..), u = lon/2pi.
  PlanetScatter now sets vb.vertIndex/directionFromCenter/lat/lon/u/v exactly like stock before PQSLandControl.OnVertexBuild and
  writes quadPlanetUVs from vb (allowScatter from the land controls).
- On run runs/20261209-224553-stock PASS 30/30: same quad Zn1232223323 now has IDENTICAL uvs to stock, but: quadScatters EMPTY on the
  nearest quad (totals over 39 quads: grass 28, fern 25, trees 1), colour white alpha 1 (stock: terrain colour, alpha ~0.016),
  rotation identity (stock y 140), blocked False (our quads are not in maskedScattersPerQuad -> KSC mask not applied).
  Duna: 0 Parallax quads in ours (vs 428 stock) -> Duna scatter not fed at all. Screenshots not compared (out of budget).
- Next: (1) why the nearest quads get no quadScatters (ScatterEligible range-vs-threshold uses quad.subdivideThresholdFactor - set it
  like stock; check sub vs maxLevel); (2) feed real terrain colours (PlanetPaint) so colour-driven distribution matches;
  (3) register stand-ins with PQSMod_MapDecalVertexRemoveScatter.maskedScattersPerQuad like stock (KSC mask);
  (4) Duna not fed; (5) Ovok: stock has no Parallax scatter there -> do not spawn it. Then sbs shots vs 223943 *-stockpqs.png.

## Parallax feed, step 2 (agent 2026-12-09 ~23:05, NOT committed, working tree)
- PlanetScatter: SetParent(pqs,false) -> quad world rotation now = stock (140); vertex colours from PqsStack.Sample (passed via
  PlanetScatter.For(pqs, Stack)) -> col112 IDENTICAL to stock (0.353,0.366,0.252,0.016); Parallax KSC decal mod
  (PQSMod_MapDecalVertexRemoveScatter) now gets OnQuadPreBuild/OnVertexBuild/OnQuadBuilt/OnQuadDestroy -> blocked True like stock.
- Run runs/20261209-225539-stock PASS 30/30, but: Kerbin still 39 quads (stock 337) and no trees on the horizon in Kerbin-low
  (stock shows tree lines); Duna still 0 quads with ~2830 NREs in Parallax.ScatterData.InitializeDistribute (0 in stock run 223943,
  2833 in 224553, so pre-existing, not from this change). Not committed (visuals don't match).
- Next: coverage = Parallax feeds quads far beyond our 3000 m Range at lower subdivision levels (stock nearest Duna quads are sub 9,
  Kerbin sub 10; 337 quads) -> feed every level Parallax's scatter range covers, not only maxLevel within 3 km. Duna NRE: needs
  Parallax source; ilspycmd here lacks a .NET runtime (installing one was refused by the permission classifier) - ask the user for
  a decompile or runtime. subdivideThresholdFactor not touched (couldn't verify Parallax reads it).

## Update 2026-12-09 (agent: planet digging finish), NOT passing, nothing installed or committed

Runs: runs/20261209-233152-stock (stale DLL, ignore), runs/20261209-234435-stock (latest).
IMPORTANT: tools/launch-test.sh does NOT build. Run tools/deploy.sh first; earlier "results" may have come from stale DLLs.

Changes this round (uncommitted):
- PlanetDigs.DigCapsule now applies the dig to the field at once (lock(t.Field)) and calls Collision.Redo right away at full
  detail, so collision does not wait for the 4-7 s visual rebuild. The picture's swap triggers one more redo (Pending Left=1).
- AsteroidSurface worker dig loop now also takes lock(surface.Field) (shared with asteroids; small change).
- PlanetDigTest: bore head (VABoreHead) on probeCoreOcto2_v2 + 2x batteryBankMini, CheatOptions.InfiniteElectricity before
  cutting, gravity only (no extra force), checks "craft sank > 1.5 m" and "tilt < 15 deg", reload waits for non-empty
  edits (not Busy), reload collider ray waits up to 20 s.

Latest result (8 ok, 2 FAIL): drill 44 cuts, craft upright (3.3 deg), height query 1.5 m lower, collider under hole 1.37 m
lower, save file written, reload restores height. FAIL: craft sank only 0.41 m (probe still shows ~2 m air under the drill
and 1 m below it, so the craft is held by something else: likely the bore head body/batteries resting on the rim, or an
old collider not dropped; bore digRadius 4.0, bodyRadius 2.67 in the part cfg: check which collider the craft touches via
Part.currentCollisions). FAIL: after reload no collider under the hole within 20 s (raycast "none").
Screenshot volasteroids-dig-hole.png: the craft EXPLODED when the test lifts it 30 m with v.SetPosition (remove that lift;
raycast past the craft by layer instead), no hole visible from 40 m, and a long thin dark crack line across the ground
(this is the "column of dark marks": a seam between surface pieces, not dig related).
Rebuilds repeating every ~5 s while drilling are the dig-driven surface rebuilds (listing ~2 s of a 3156-node sphere each),
not a loop; only ~27 pieces are made each time.

## Update 2026-12-10 (agent: planet digging, 3 runs), still NOT passing, nothing installed or committed
Runs: runs/20261209-235508-stock, runs/20261209-235927-stock, runs/20261210-000504-stock (9/10 each; only "craft sank" fails).
- FIXED (test): the 30 m SetPosition lift is gone (ray on layer 15 only, craft stays). Reload now PASSES: collider under the hole
  1.37 m lower after reload, height restored. dig-hole shot is now pitch 1.0 / 15 m.
- New diagnostics in devdriver/PlanetDigTest.cs: every 5 s Part.currentCollisions per part; after drilling a radial profile
  (collider ray vs field first-rock, metres below the drill's origin, r = 0..4.5 m, 4 directions).
- Findings: the ONLY contact is VABoreHead with a "planet chunk" MeshCollider, and its instance id changes every 5 s (Redo
  replaces it: no stale collider, no PQS/other collider). Collider profile matches the field within ~0.1 m everywhere
  (r0 2.14/2.2, r2 1.56/1.65, r2.7 1.1/1.1, r3.2 0.87/0.85, r>=3.8 0.8 = untouched ground). So collision is correct: the
  dug HOLE ITSELF is a bowl too shallow at the head's rim. Part colliders reach 2.666 m off axis (= bodyRadius 2.67, so a
  "wider housing" theory is ruled out; that change was tried and reverted).
- Craft sinks 0.36-0.41 m in the first ~5 s, then stops while status stays 'Cutting'; only ~40 cuts in 45 s real
  (Interval 0.25 s -> 180 expected). Next: trace each FixedUpdate of the drill (depth from FirstRock, front/back, whether
  DigCapsule ran, game time vs real time: synchronous Redo of 8 chunks per cut may slow game time) to see why the rim stops
  deepening. Likely the FirstRock scan / lag geometry for the ground (rim at r=2.67 should go adv below the housing per cut).
