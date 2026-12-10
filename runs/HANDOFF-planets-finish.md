# Handoff: planets finish (2026-12-09)

## Done
- Gap list + with-mod mod list (94 mods, grouped by how they touch planets): docs/investigation.md, section "Planets finish".
- First KSP Retooled planets run: `runs/20261209-174806-retooled` (`tools/launch-test.sh retooled planets`). Kerbin, Mun, Minmus
  and Duna were all replaced. No stock quads were drawn, and the surface is within 1 m of PQS. The KSC sites are in place
  (Kerbin-low shot) and the Mun surface looks right. The FAILs: OPM/MPM bodies are absent, which is expected because that instance
  doesn't have them, and scatter is missing, which is a real gap.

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
