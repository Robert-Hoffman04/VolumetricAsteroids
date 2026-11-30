# Saving (M4)

Code: `src/VolumetricAsteroids.Core/Saving/AsteroidSave.cs`, `ModuleVolumetricAsteroid`, test `devdriver/SaveTest.cs` (`spike S`).

## In the save file

The module's node holds the recipe in plain text, `voxelSize`, `shapeRadius` (as since M2) and:

- `asteroidData`: everything below. It wins over the plain values and over later config changes.
- `unreadableData`: only if an earlier `asteroidData` couldn't be read. Kept for good, never used. A later failure replaces it.

`asteroidData` is base64url without padding, so no `/`, `+` or `=`. Decoded: `V`, `A`, format version (1), CRC-32 of the content,
deflated content. The content:

1. voxel size, radius (doubles, little endian);
2. the resolved recipe;
3. the height map, if the recipe uses `stock`: 6 x 129 x 129 heights in steps of 1/1024 m, each as its difference from a + b - c;
4. edited chunks sorted by z, y, x: place relative to the last one, then 4096 samples, each as its difference from what its
   neighbours suggest, with runs of zeros counted.

Numbers are variable-length. The content depends only on the data. The compressed text may differ between the games' deflate, so
compare `AsteroidSave.Hash()`.

## What is saved, and when

- Only digs whose picture and colliders are in use. Digs in progress, queued ones and those taken back by a failure aren't.
- An asteroid that isn't ready yet, or has failed, writes back what it had.
- The text is made in the background half a second after the last dig. A save before that makes it on the main thread.
- Damaged or newer data: one warning, an undug rock of the recipe in plain text, the text moves to `unreadableData`.
- While an asteroid with saved data isn't ready and craft are near, the game's physics for craft is held back (`HoldVesselUnpack`, at
  most 60 s), because the game's closed colliders would hit a craft in a tunnel.

## Limits

- With damaged or newer data a craft parked in a tunnel is inside solid rock.
- If a recipe's operation type is missing (another mod removed), stock's asteroid stays, and the data is kept.
- Above 1 MB there is one warning; nothing is refused.

## Measured (class F, 0.5 m voxels)

| | Characters | Write | Read |
|---|---|---|---|
| undug (recipe and heights) | 93 027 | | |
| cave of 35 chunks | 114 368 | 12 ms | |
| 200 digs of 3 m, 361 chunks, stock | 618 163 | 68 ms | 32 ms |
| the same, Retooled | 618 163 | 63 ms | 44 ms |
| unit test without heights: 1 / 50 / 500 digs of 3 m | 3 139 / 206 267 / 1 034 484 | 0.4 / 28 / 92 ms | 0.4 / 27 / 76 ms |
| unit test: 200 digs of 10 m, 830 chunks | 656 239 | 109 ms | 108 ms |

500 digs fit in 1 MB only without the height map. A save right after the last dig took 82 ms (stock) and 72 ms (Retooled), later
ones 13 and 8 ms. Worst frame in the 60 after a save: 20.2 and 8.3 ms. Reading is in the background; the frame spike of a load is unmeasured.

## Open

- **Stock: a craft in a tunnel isn't where it was after a load.** It is 11.586 m away, inside the rock, every time. The saved orbits
  are right (3.7085 m between the centres of mass); after the load it is 10.726 m. Retooled puts it back within 2 mm. Cause unknown.
