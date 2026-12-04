# Shape recipes

Every asteroid's shape comes from a **recipe**: a `VOLUMETRIC_ASTEROID_SHAPE` config node holding an ordered list of `OP`
nodes. Each operation changes the density made by the ones before it. Without any recipe, asteroids use `stock` alone,
which is the game's own shape. The only other recipes the mod ships are for its class L and M rocks around Dres
(`Shapes/DresGiants.cfg`, `docs/DRES_GIANTS.md`); they fit no other rock.

## Choosing a recipe

| Key | Meaning |
|---|---|
| `name` | Required, unique. |
| `classes` | Size classes it is for, such as `A,B,C`, or the mod's `L` and `M`; `giant` means every class after E. Empty means all. |
| `types` | `primary`, `secondary` or both. Empty means both. |
| `groups` | Spawn groups it is for: Kopernicus asteroid groups (`Asteroids { Asteroid { name = ... } }`), by name. Empty means any rock, from a group or not. |
| `bodies` | Bodies it is for: the body the rock orbited when it appeared, such as `Dres` or `Sun`. Empty means all. |
| `weight` | Chance against the other fitting recipes (default 1; 0 turns it off). |

A recipe that names groups or bodies fits only those rocks; one that names neither fits rocks everywhere, so it shares them by weight.
Names are matched without regard to case. The body is recorded with the vessel when the rock appears, so a rock that later drifts into
another body's sphere of influence keeps it; a rock already in a save before this mod records the body it orbits when the game first
loads it. Stock spawns its asteroids on Sun orbits that pass Kerbin, around Dres, and on Sun orbits between planets for Sentinel
contracts; none of them has a group. The game's log names each new rock's class, group, body and recipe.

```
VOLUMETRIC_ASTEROID_SHAPE           // long, thin rocks in the Dres belt
{
    name = dresSplinter
    bodies = Dres
    OP { type = ellipsoid  size = 1.6-2.2, 0.5-0.7, 0.5-0.8 }
    OP { type = noise  kind = ridged  amplitude = 0.05-0.1  wavelength = 0.4 }
}
VOLUMETRIC_ASTEROID_SHAPE           // for a planet pack's asteroid group named "Kuiper Belt"
{
    name = kuiperIce
    groups = Kuiper Belt
    classes = D,E,F
    OP { type = sphere }
    OP { type = crater  count = 4-10  radius = 0.1-0.3 }
}
```

The asteroid's seed decides between fitting recipes. The order of the configs doesn't matter, so ModuleManager patches
can add, change or remove recipes freely.

**Stable once seen:** the recipe as it was built, with every random value fixed, is saved with the asteroid. Changing or
removing a recipe later affects only asteroids that haven't been loaded yet.

**Note:** KSP's config reader takes only one key per line. The one-line `OP { ... }` examples here are short for
writing each key on its own line inside the `OP` node, as `Shapes/DresGiants.cfg` does.

## Values

- A number such as `0.5`, or a random range such as `0.8-1.2`, drawn from the asteroid's seed.
- **Lengths** are multiples of the asteroid's radius unless they end in `m` (metres): `0.1` or `4m` or `2-6m`.
- Counts and plain numbers can end in `r` to be multiplied by the radius in metres: `count = 0.02r` gives 2 on a 100 m rock.
- Three values separated by commas for `size`, `offset` and `rotation` (degrees about X, then Y, then Z).
- Every source, `noise` and `warp` also takes `scale`, `rotation` and `offset`. Sources also take `combine`
  (`union`, `subtract`, `intersect`) and `blend` (a length; rounds the join).

## Operations

| Type | Kind | Parameters (defaults) |
|---|---|---|
| `stock` | source | The game's own shape. |
| `sphere` | source | `radius` (1) |
| `ellipsoid` | source | `size` (1,1,1) |
| `capsule` | source | `radius` (0.5), `length` (1), along Y |
| `heightmap` | source | `map` (registered name), `low` (0.8), `high` (1.2): height of black and white |
| `noise` | detail | `amplitude`, `wavelength`, `kind` (`simplex`, `ridged`, `cellular`), `octaves` (1), `lacunarity` (2), `gain` (0.5) |
| `warp` | detail | Bends everything before it. `amplitude`, `wavelength` and the noise keys above. |
| `crater` | detail | `count`, `radius`, `depth` (0.4 of the radius), `blend` (0) |
| `terrace` | detail | Steps around the centre. `step`, `sharpness` (0.8, at most 0.95), `offset` |
| `caves` | hollow | Winding caves where noise is high. `wavelength`, `threshold` (0.4; higher means fewer), noise keys |
| `tunnels` | hollow | From one place on the surface to another. `count`, `radius`, `segments` (6), `bend` (0.2) |
| `voids` | hollow | Closed chambers under the surface. `count`, `radius`, `depth` (0.1, rock above them) |

The first operation must be a source that adds rock. Hollows subtract unless `combine` says otherwise. `count` is at most
1000 for tunnels and voids, 10000 for craters. A mistake in a recipe is written to the log with the recipe's name and the
operation's number, and that recipe is left out; asteroids then use another recipe or `stock`.

## Examples (not active)

```
VOLUMETRIC_ASTEROID_SHAPE
{
    name = lumpyRock
    classes = C,D,E
    OP { type = ellipsoid  size = 0.8-1.2, 0.7-1.0, 1.0 }
    OP { type = noise  kind = ridged  amplitude = 0.05-0.15  wavelength = 0.5 }
    OP { type = crater  count = 3-8  radius = 0.1-0.3  blend = 0.05 }
}

VOLUMETRIC_ASTEROID_SHAPE
{
    name = hollowPeanut
    classes = E
    weight = 0.2
    OP { type = sphere  radius = 0.8  offset = -0.4, 0, 0 }
    OP { type = sphere  radius = 0.7  offset = 0.5, 0, 0  blend = 0.3 }
    OP { type = warp  amplitude = 0.05  wavelength = 0.6 }
    OP { type = caves  wavelength = 0.4  threshold = 0.55 }
    OP { type = voids  count = 1-3  radius = 4-8m }
}
```

## For mod authors

- `ShapeOperations.Register("myType", args => new MyOperation(args))` adds an operation; do it before asteroids load.
  Read parameters through `OperationArgs` (`Number`, `Length`, `Integer`, `Count`, `LengthEach`, `Vector`, `Lengths`,
  `Text`): they draw ranges and record the fixed values for the save. Use `args.Random(key)` for any other randomness.
- An operation must give the same value for a position whichever block it is computed in, use only basic arithmetic and
  square roots (or `DeterministicMath`), and its `Bound` must contain every value in the sphere. The unit tests check
  this for the built-in operations; `Bound` decides which parts are skipped, so a wrong one leaves holes.
- `HeightMaps.Register(name, new HeightMap(width, height, greyBytes))` registers a map for `heightmap`: longitude across,
  latitude from south to north.

In game (candidate R): renders and digs in both games (runs 20261130-160333-stock, 20261130-161023-retooled). The collider check failed in stock
because the test left no craft near the checked chunks (colliders exist only around craft), and in Retooled the corrected test placed the craft
inside the recipe's outer lobe. Fixed in the test, not run again: **collision of a non-stock recipe is untested in game.**
