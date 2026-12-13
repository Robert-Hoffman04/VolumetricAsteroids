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
- **Lengths** are multiples of the asteroid's radius unless they end in `m` (metres) or `km`: `0.1` or `4m` or `2-6m`.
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
| `shell` | hollow | A hollow layer under the surface made so far, between a ceiling `top` and a floor `bottom` (depths below that surface along each direction). Both are roughened by noise with their own seeds: `amplitude` (0), `floorAmplitude` (as `amplitude`), `wavelength`, `kind`, `octaves`, `lacunarity`, `gain`. The ceiling stays at least `crust` under the surface (1 km, or half of `top` if less); where the floor would rise above the ceiling they meet as rock. On a planet its depths follow the height stage's ground. Absolute mode: `ceilingAltitude` and `floorAltitude` (altitudes over the body's radius, given together, instead of `top`/`bottom`) place the shell at fixed altitudes; the ceiling's bumps (`amplitude`) only go down from `ceilingAltitude`, so the thinnest crust is exactly the lowest ground minus `ceilingAltitude`, and `crust` is not used |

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

## Planets

Planets can be shaped with recipes too. A `VOLUMETRIC_PLANET_SHAPE` node uses the same `OP` syntax and operations as an
asteroid recipe, plus a `pqs` source and an optional `OCEAN` block. A body without a recipe keeps its stock terrain
exactly as the mod renders it now (the same as a recipe with only `OP { type = pqs }`).

| Key | Meaning |
|---|---|
| `name` | Required. |
| `bodies` | Required: the bodies it is for, by name, such as `Mun` or `Mun, Minmus`. Case is ignored. |

Bodies are matched by name only. If several recipes name the same body, the first by name is used and the log says so.
Recipes on a body that the mod leaves alone (planets turned off, blacklisted or exempt bodies) are not used.

```
VOLUMETRIC_PLANET_SHAPE             // the Mun's stock ground, roughened, with extra craters and tunnels
{
    name = munCaves
    bodies = Mun
    OP { type = pqs }
    OP { type = noise  amplitude = 60m  wavelength = 0.02 }
    OP { type = crater  count = 300  radius = 5-15km  blend = 200m }
    OP { type = tunnels  count = 100  radius = 20-40m }
}
```

### Sources

- `pqs` is the body's own stock terrain, unchanged. It is for planet recipes only (`stock` stays asteroid-only). It takes
  `combine` and `blend` like other sources.
- A recipe doesn't have to use `pqs`: it may start from `sphere`, `ellipsoid` or `heightmap` and ignore the stock terrain.
- The first operation must be a centred source that adds rock (`pqs`, `sphere`, `ellipsoid`, `heightmap`).

### Height stage and volume stage

A planet recipe has two stages, in this order:

1. **Height stage:** centred sources that add rock (`pqs`, `sphere`, `ellipsoid`, `heightmap`) and `noise`, `crater`,
   `terrace`. Together they give one ground height in every direction. That height replaces the stock one everywhere the
   game asks for the ground: altitude readouts, landing, scatter and city placement, so these follow the new ground.
2. **Volume stage:** `caves`, `tunnels`, `voids`, `warp`, and sources that are moved off the centre or use
   `combine = subtract`. These make caves and overhangs. They change the rock only; the ground height the game reports
   stays the height-stage surface, as it does above a dug hole.

A height operation can't come after a volume operation; such a recipe is rejected with a message in the log. A source
that adds rock in the volume stage must have a known size. Below sea level counts as ocean everywhere, caves included,
the same as for digging.

### Lengths

As for asteroids, plain lengths are multiples of the body's radius, and `m` gives metres. `km` is also
accepted: `radius = 5-15km` is the same as `radius = 5000-15000m`. Counts ending in `r` are multiplied by the radius in
metres. Random values are drawn from a seed made from the body's name, so a recipe always builds the same on the same body.

### Oceans

A recipe may hold one `OCEAN` block:

| Key | Meaning |
|---|---|
| `altitude` | Required. Sea level in metres above the body's radius; may be negative. A plain number or one ending in `m`. |
| `material` | Required. The body whose ocean look to use, such as `Kerbin`. |

Without an `OCEAN` block the body keeps its stock ocean, if it has one. With one, a body without an ocean gets one at that
altitude, with splashdown, buoyancy and underwater fog; on a body that already has an ocean, sea level moves.

```
VOLUMETRIC_PLANET_SHAPE             // floods the Mun's lowlands
{
    name = munSea
    bodies = Mun
    OP { type = pqs }
    OCEAN { altitude = 2000  material = Kerbin }
}
```

### Subsurface ocean

A `shell` with an `OCEAN` whose sea level lies inside it makes a hidden ocean under an ice or rock crust. The sea level is
one altitude for the whole body while a depth-mode shell follows the ground, so the water is inside the shell only where the
ground is at the right height (elsewhere it is buried in rock, or floods low ground). Tunnels make shafts down to it.
Rock under the body's lowest ground (shell walls, deep caves) gets no sunlight more than about 1 km from the camera, where
the sun's shadows no longer reach; nearer, its own shadows keep it dark and craft lamps light it.

```
VOLUMETRIC_PLANET_SHAPE
{
    name = vall-subsurface-ocean
    bodies = Vall
    OP { type = pqs }
    OP { type = tunnels  count = 12  radius = 60-90m }
    OP { type = shell  top = 1km  bottom = 4km  amplitude = 200m  floorAmplitude = 400m  wavelength = 3km  octaves = 3  crust = 300m }
    OCEAN { altitude = 1000  material = Kerbin }
}
```

For a full ocean under a crust of known thickness, use the absolute mode and put sea level at `ceilingAltitude`: the ceiling
never rises above it, so the shell is full of water everywhere and no water shows on the surface. Vall's lowest ground is
at -1078 m, so this crust is 1 km at its thinnest:

```
VOLUMETRIC_PLANET_SHAPE
{
    name = vall-full-ocean
    bodies = Vall
    OP { type = pqs }
    OP { type = tunnels  count = 12  radius = 60-90m }
    OP { type = shell  ceilingAltitude = -2078m  floorAltitude = -5000m  amplitude = 200m  floorAmplitude = 400m  wavelength = 3km  octaves = 3 }
    OCEAN { altitude = -2078  material = Kerbin }
}
```

### Saves

The current config is always used. Each body's digs are saved with a hash of the body's built recipe (its operations and
ocean, not its name). If a recipe has changed since the digs were saved, that body's digs are dropped when the game loads
and the log says so (`shape changed since its digs were saved ... digs dropped`). Don't change a planet recipe under a save
you care about. Renaming a recipe keeps the digs.

### Limits

- No atmospheres: a recipe can't add or change one (Kopernicus does that).
- The stock terrain's own settings (the PQS mods' parameters) can't be edited; `pqs` takes the terrain as it is.
- Terrain colour and textures still come from the stock terrain in each direction, so raised or lowered ground keeps the
  stock look. Exposed cave walls look like dug walls.

An inactive example ships in `GameData/VolumetricAsteroids/Shapes/PlanetExample.cfg.off`; rename it to end in `.cfg` to
use it.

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
