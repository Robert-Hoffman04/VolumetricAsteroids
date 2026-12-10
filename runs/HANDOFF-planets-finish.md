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
