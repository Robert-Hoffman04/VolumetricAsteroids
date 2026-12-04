# Giant asteroids around Dres (classes L and M)

The mod spawns asteroids much larger than stock's around Dres, in two new size classes on stock's size ladder.

## Sizes

Stock's prefab radii grow by 5/3 per class (A 3.24, B 5.4, C 9, D 15, E 25 m). Carried on:

| Class | F | G | H | I | J | K | **L** | **M** |
|---|---|---|---|---|---|---|---|---|
| Radius (m) | 41.7 | 69.4 | 116 | 193 | 322 | 536 | **893** | **1488** |

Only L and M are spawned. As in stock, a rock's radius is the class radius times a factor from 0.75 to 1.25 drawn from its
seed (stock's own `minRadiusMultiplier`/`maxRadiusMultiplier` and random sequence). Mass follows stock's rule, volume x 0.03,
for the rock as its shape is built, so an M rock weighs a few hundred million tonnes. The ore share is stock's.

## How the game sees them

The game has no class beyond E (`UntrackedObjectClass`), and its classes F to I are E-sized prefabs. So a giant is a stock
class E asteroid to the game: its prefab, drag cube, contracts and ore code are all stock's and see nothing new. The mod
keeps the real class with the vessel (`sizeClass` in the `AsteroidSpawn` vessel module) and builds the rock at the giant's
radius. Without the mod such a vessel would be an ordinary class E rock.

In the Tracking Station they are found and tracked like stock asteroids: they start as unknown objects, and their name
carries the class, such as `Ast. HSJ-227 (Class L)`. The size the game itself shows is class E's.

## Spawning

Every `dresGiantsInterval` real seconds (in flight, the Tracking Station and the Space Center), if fewer than `dresGiantsMax`
giants exist, tracked or not, one is spawned with chance `dresGiantsOdds`: class M with chance `dresGiantsMChance`, otherwise L.
Orbits are around Dres, semi-major axis between `dresGiantsMinOrbit` and `dresGiantsMaxOrbit` km (kept above twice Dres's
radius and inside its sphere of influence), eccentricity up to 0.1, inclination up to 10 degrees. Like stock's untracked
asteroids, the game removes one when its time runs out (`dresGiantsMinDays` to `dresGiantsMaxDays`) unless it is tracked.
All in `Settings.cfg`; `dresGiants = False` turns spawning off and leaves existing giants alone.

## Shapes

`Shapes/DresGiants.cfg` holds five recipes for every giant class at Dres (`classes = giant`: L, M, R, V and on) (see `SHAPES.md`), chosen by weight:

| Recipe | Weight | Shape |
|---|---|---|
| `dresGiantRidged` | 3 | Squashed lump, warped, ridged noise, craters |
| `dresGiantContactBinary` | 2 | Two lobes blended together |
| `dresGiantElongated` | 2 | Long bent capsule |
| `dresGiantCratered` | 2 | Round, cellular surface, many craters |
| `dresGiantHollow` | 0.5 | Lump with closed chambers and one or two tunnels |

Every other asteroid keeps the default shape.

## Size in memory and on disk

Rocks of 500 m and more use a 1 m voxel. Memory and dig files follow the dug walls, not the volume, and rocks with more
triangles than `fullDetailTriangles` are drawn with detail levels; collision is always full resolution, streamed around loaded
craft. The 2 km rocks of the earlier tests already used this path.
