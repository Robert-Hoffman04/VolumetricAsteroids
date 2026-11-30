# The digging drill (M6)

Part `VADrill`, title "RC-125 Rock Cutter" (`GameData/VolumetricAsteroids/Parts/Drill`), module `ModuleAsteroidDigger`
(`src/VolumetricAsteroids/Module/ModuleAsteroidDigger.cs`). Texts are in `Localization/en-us.cfg`.

## What it does

- While switched on (part menu, also from 5 m on EVA, or an action group), every 0.25 s it looks for rock of any loaded
  asteroid on its axis, from 0.1 m behind its tip to `reach` beyond it, and at half its cutting radius around the axis.
- If it finds rock at distance `d` and gets `ecRate x dt` electric charge, it removes a capsule of radius `digRadius` whose front
  is `d + digSpeed x dt` beyond the tip; the back lies in the tunnel already cut. So it advances at most `digSpeed` and only as
  far as the craft pushes it: it has no thrust of its own.
- No rock in reach: no charge used. Not enough charge: no cut. It digs through `ModuleVolumetricAsteroid.DigCapsule`, so rock
  held by a claw stays and mass, ore and centre of mass follow as in `MASS.md`. Attached or not makes no difference.
- The removed rock vanishes. Nothing is collected. Stock drills (`ModuleResourceHarvester`, `ModuleAsteroidDrill`) are not touched.

## Balance

| | RC-125 | stock Drill-O-Matic Junior, for comparison |
|---|---|---|
| Size, mass, cost | 1.25 m, 0.6 t, 1500 | radial, 0.25 t, 1000 |
| Electric charge | 6/s while cutting | 3/s, more with the converter |
| Effect | 2 m tunnel at 0.2 m/s (0.63 m^3/s) | ore only |

Speed and tunnel width are meant to grow with part size: a larger variant would set `digRadius` to about 0.8 of its diameter and
`digSpeed` and `ecRate` in proportion to its cross-section. Only the 1.25 m part exists. Tech: Advanced Science Tech, as the stock drills.

## Model

`tools/model/drill_model.py` builds the geometry (housing, hazard band, stepped bit), a convex mesh collider and the `DrillHead`
transform at the tip (identity rotation; the module cuts along the part's down axis), and draws the texture. It writes the `.mu`
with `mu.py` from taniwha's io_object_mu (GPL v2), which is not part of this repository: clone it into `tools/vendor/io_object_mu`
(ignored by git) and run the script with any Python 3. Blender is not needed. Nodes: top stack node and surface attach, both at the top.

## Tests

Driver candidate `G` (`devdriver/DrillTest.cs`): a probe with the drill is placed outside a class F rock pointing in, switched
on from its event and pushed in at 0.17 m/s; then a kerbal on EVA flies into the tunnel. Run: `tools/launch-test.sh stock spike G`.

## Results

One run per game, `spike GRM mass`: G (drill), R (shape operations) and M (mass, stock drill, centre).

| | Stock 20261130-160333-stock | Retooled 20261130-161023-retooled |
|---|---|---|
| Part loads (texture, model, config), no loader errors | yes | yes |
| Cut in, 70 s limit | 8.0 m, 231 digs, 62 s | 8.0 m, 230 digs |
| Tunnel open 3 m in | field -0.85 m | -0.85 m |
| Kerbal on EVA flies 4 m into the tunnel, never in rock | yes, deepest field -0.79 m | the same |

- The screenshots are taken from far: the tunnel mouth and the kerbal in it are small. No close view.
- Not tested in game: the part in the editor (it loads and compiles, the run never opens the VAB), power running out,
  the action group, the EVA menu.
