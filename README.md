# Volumetric Asteroids

A Kerbal Space Program mod that replaces the stock asteroids with volumetric ones you can dig into: tunnels, caverns
and mined-out hollows that stay where you made them.

**Public alpha.** It's playable, but expect rough edges. Please report problems on the
[issue tracker](https://github.com/Robert-Hoffman04/VolumetricAsteroids/issues), with your KSP.log if you can.

## What it does

- **Solid rock:** asteroids become solid rock that keeps the stock shape and look. Craft and parts collide with
  the surface you see, including inside tunnels.
- **Digging:** the **RC-125 Rock Cutter** (Utility; Advanced Science Tech) cuts a 2 m tunnel at 0.2 m/s for 6
  electric charge a second. Rock it cuts is gone. Ore stays stock: the rock you remove takes its share of the
  asteroid's mass and ore with it, and the centre of mass follows. Stock drills work as before. Kerbals on EVA can
  dig with the **RC-15 EVA Hand Drill**, and the **BC-400 Shaped Demolition Charge** blasts holes in rock.
- **Volumetric planets:** rocky planets and moons (stock, OPM, MPE and Kopernicus bodies) become diggable rock
  that looks and collides like their stock terrain. Turn it off with `planets = False`, or skip bodies with
  `planetBlacklist`, in `Settings.cfg`. Works with Parallax Continued, Scatterer and Deferred; with Kerbalism, rock
  around a habitat shields it from radiation.
- **Saving:** digs are saved with your game, in small files in the save's folder.
- **Shape recipes:** other mods and players can give asteroids other shapes, per size class, per Kopernicus
  asteroid group or per body. Planets can be reshaped the same way, by body name: new height detail, caves
  and overhangs, a hollow shell for a hidden subsurface ocean (at depths under the ground, or at fixed altitudes for a full ocean under an exact crust), and an ocean at a chosen sea level. See [docs/SHAPES.md](docs/SHAPES.md).
- **Giants around Dres:** a few asteroids of new classes L (about 900 m radius) and M (about 1500 m) orbit Dres, with
  shapes of their own. Track them in the Tracking Station like any asteroid. See [docs/DRES_GIANTS.md](docs/DRES_GIANTS.md).

## Install

1. Install ModuleManager (required; on CKAN or the KSP forum).
2. Install KSPBurst (required; on CKAN as `KSPBurst`, the version with the compiler). Planet terrain is built with it.
3. Copy the `GameData/VolumetricAsteroids` folder from the release zip into your KSP `GameData` folder.

The mod is built for KSP 1.12. TweakScale is supported for the Rock Cutter but not required.

KSP Retooled (Unity 6) works too; this release was tested in both.

## Settings

Edit `GameData/VolumetricAsteroids/Settings.cfg`:

| Setting | Default | What it does |
|---|---|---|
| `detailDistance` | 3 | Detail on big rocks: higher is sharper and slower (2 to 20). |
| `fullDetailTriangles` | 300000 | Rocks up to this size are drawn at full detail everywhere. That covers every stock-sized rock. |
| `detailAroundAllCraft` | False | Full detail around every loaded craft, not only the camera. Can cost a lot of performance. |
| `uploadBudget` | 2 | Milliseconds per frame spent on new surface pieces. |
| `workers` | 0 | Background threads (0 = automatic). |
| `dresGiants` | True | Spawn class L and M asteroids around Dres. |
| `dresGiantsMax` | 3 | At most this many at a time, tracked or not. |
| `dresGiantsInterval`, `dresGiantsOdds` | 60, 0.25 | Real seconds between tries, and the chance of a new one at each. |
| `dresGiantsMChance` | 0.3 | Share of class M; the others are L. |
| `dresGiantsMinOrbit`, `dresGiantsMaxOrbit` | 1500, 12000 | Orbit size around Dres, km. |
| `dresGiantsMinDays`, `dresGiantsMaxDays` | 5, 20 | Days an untracked one stays. |

Collision is always at full detail, whatever these settings are.

## Known issues

- **Holes:** holes have been reported in the surface of some rocks while the camera moves. They haven't been
  reproduced in testing yet ([notes](docs/HOLES_INVESTIGATION.md)).
- **Lamps:** dug tunnel walls are somewhat dim under the game's lamps.
- **Seams:** dug walls can show straight seams where the texture direction changes.
- **Cave mouths:** recipe cave mouths on planets have a slightly jagged rim and can leave a small loose sliver at the
  lip (dug holes don't).
- **Cave mouth rocks (minor):** with Parallax Continued, a few scatter rocks can still sit just inside a recipe cave
  mouth's rim.

## License

MIT, see [LICENSE](LICENSE).
