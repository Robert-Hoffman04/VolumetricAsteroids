# Asteroid classes

Measured in game by `devdriver/`, on stock 1.12.5 (Unity 2019.4.18f1) and Retooled 1.13.0-rc31 (Unity 6000.7.0b11), with the
same DLL. Every cell is **stock / Retooled**. Each class has one sample, seed 20010 (A) to 20018 (I), primary type.

## Size and mass

| Class | Prefab radius (m) | Generated radius (m) | Highest point (m) | Volume (m3) | Mass (t) | Mass threshold (t) |
|---|---|---|---|---|---|---|
| A | 3.24 / 3.24 | 3.74 / 3.74 | 5.56 / 5.56 | 217.3 / 217.3 | 6.52 / 6.52 | 1.30 / 1.30 |
| B | 5.40 / 5.40 | 5.00 / 5.00 | 6.89 / 6.89 | 521.9 / 521.9 | 15.66 / 15.66 | 3.13 / 3.13 |
| C | 9.00 / 9.00 | 9.91 / 9.91 | 15.44 / 15.44 | 4276.0 / 4276.0 | 128.28 / 128.28 | 25.66 / 25.66 |
| D | 15.00 / 15.00 | 11.65 / 11.65 | 17.35 / 17.35 | 6591.6 / 6591.6 | 197.75 / 197.75 | 39.55 / 39.55 |
| E | 25.00 / 25.00 | 23.75 / 23.75 | 32.31 / 32.31 | 58007.2 / 58007.2 | 1740.21 / 1740.21 | 348.04 / 348.04 |
| F | 25.00 / 25.00 | 30.47 / 30.47 | 47.21 / 47.21 | 128276.7 / 128276.7 | 3848.30 / 3848.30 | 769.66 / 769.66 |
| G | 25.00 / 25.00 | 22.42 / 22.42 | 29.98 / 29.98 | 47297.0 / 47297.0 | 1418.91 / 1418.91 | 283.78 / 283.78 |
| H | 25.00 / 25.00 | 26.82 / 26.82 | 40.17 / 40.17 | 86853.8 / 86853.8 | 2605.61 / 2605.61 | 521.12 / 521.12 |
| I | 25.00 / 25.00 | 21.13 / 21.13 | 29.28 / 29.28 | 40273.3 / 40273.3 | 1208.20 / 1208.20 | 241.64 / 241.64 |

- Generated radius = prefab radius x a seeded factor from 0.75 to 1.25, before terrain mods. It isn't readable from the module
  without reflection; it was recomputed from the seed, and building the shape directly with it gave the vessel's exact
  volume and highest point in every case.
- Mass = volume x 0.03. Stock's volume is that of a sphere with the mean vertex height, not the mesh's volume.
- `currentMassVal` equals the mass for every fresh asteroid. The ore share in these samples is always 80 % (mass
  threshold is 20 % of mass).

## Meshes

| Class | Vertices | Triangles | Readable | `bounds` size (m, cube) | Real extent (m) | Vertex radius min (m) |
|---|---|---|---|---|---|---|
| A | 162 / 162 | 320 / 320 | True / True | 5.56 / 5.56 | 8.67 x 7.70 x 7.69 / 8.67 x 7.70 x 7.69 | 2.36 / 2.36 |
| B | 642 / 642 | 1280 / 1280 | True / True | 6.89 / 6.89 | 10.52 x 10.45 x 11.11 / 10.52 x 10.45 x 11.11 | 3.02 / 3.02 |
| C | 642 / 642 | 1280 / 1280 | True / True | 15.44 / 15.44 | 23.74 x 23.90 x 23.87 / 23.74 x 23.90 x 23.87 | 5.29 / 5.29 |
| D | 2562 / 2562 | 5120 / 5120 | True / True | 17.35 / 17.35 | 25.02 x 25.88 x 25.43 / 25.02 x 25.88 x 25.43 | 6.89 / 6.89 |
| E | 2562 / 2562 | 5120 / 5120 | True / True | 32.31 / 32.31 | 49.96 x 53.24 x 55.03 / 49.96 x 53.24 x 55.03 | 14.34 / 14.34 |
| F | 2562 / 2562 | 5120 / 5120 | True / True | 47.21 / 47.21 | 69.22 x 66.18 x 75.62 / 69.22 x 66.18 x 75.62 | 15.38 / 15.38 |
| G | 2562 / 2562 | 5120 / 5120 | True / True | 29.98 / 29.98 | 47.90 x 50.63 x 49.64 / 47.90 x 50.63 x 49.64 | 12.78 / 12.78 |
| H | 2562 / 2562 | 5120 / 5120 | True / True | 40.17 / 40.17 | 63.36 x 62.15 x 54.62 / 63.36 x 62.15 x 54.62 | 16.83 / 16.83 |
| I | 2562 / 2562 | 5120 / 5120 | True / True | 29.28 / 29.28 | 48.42 x 44.34 x 46.60 / 48.42 x 44.34 x 46.60 | 12.01 / 12.01 |

The largest vertex radius equals the highest point. All bounds are centred on zero. Every mesh has one submesh.

## Colliders

Built from a separate, coarser mesh (also readable) than the visible one. All pieces are convex.

| Class | Source vertices | Pieces | Mesh time (ms) | Collider time (ms) | Collider frames |
|---|---|---|---|---|---|
| A | 42 / 42 | 1 / 1 | 1.5 / 0.9 | 3.9 / 3.6 | 1 / 1 |
| B | 162 / 162 | 27 / 27 | 1.5 / 0.5 | 6.6 / 4.3 | 1 / 1 |
| C | 162 / 162 | 38 / 38 | 1.7 / 0.6 | 9.4 / 4.5 | 1 / 1 |
| D | 162 / 162 | 23 / 23 | 3.3 / 1.5 | 7.7 / 4.7 | 1 / 1 |
| E | 162 / 162 | 22 / 22 | 3.3 / 1.3 | 6.9 / 4.2 | 1 / 1 |
| F | 162 / 162 | 26 / 26 | 3.4 / 1.3 | 6.5 / 5.7 | 1 / 1 |
| G | 162 / 162 | 25 / 25 | 3.3 / 1.4 | 6.5 / 4.1 | 1 / 1 |
| H | 162 / 162 | 28 / 28 | 3.3 / 1.4 | 6.6 / 4.5 | 1 / 1 |
| I | 162 / 162 | 22 / 22 | 3.3 / 1.4 | 8.4 / 5.9 | 1 / 1 |

- Times are for a direct build at zero range: mesh time is the synchronous build of all meshes, collider time runs from then
  to the completion callback. The collider coroutine waits one frame first, so it includes the rest of that frame and is an
  upper bound. One run per game on one machine: compare orders of magnitude only.
- The vessel, 1.5 km away, has the same number of pieces, complete within one frame of the asteroid being seen as loaded. The
  exact start of that run isn't observable, so it is not timed.

## Materials

Same for all classes in both games:

| | Material | Shader |
|---|---|---|
| Primary | `ProceduralAsteroid` (the vessel shows an instance of it) | `Comet` |
| Secondary | `ProceduralAsteroidEmissive` | `Asteroid Emissive` |

Visible meshes are on layer `Default`.

## Differences between the games

**None in the generated asteroids.** Every recorded value except timings is identical for the same seed: radii, volumes,
masses, mesh sizes, extents, collider pieces, materials and shaders. Vessel positions and times vary from run to run.

## Findings that matter later

- **F to I are not bigger than E.** Their prefabs exist but all have E's 25 m radius and mesh size, so the differences
  between them above are only the seed. The game's asteroid spawner stops at E (`maxAsteroidClass`, from code), and
  `UpdateDragCube` gives F to I class C's drag cube (from code). The 270 m drag cube in the part config doesn't describe a
  270 m asteroid; the largest highest point measured here is 47.21 m (F).
- **`Mesh.bounds` is about 0.6 of the real size.** The game sets it to a cube whose *edge* is the highest point. Size the
  field from vertices or `highestPoint`, not from `bounds`.
- Minimum vertex radius is well below the generated radius (as low as half of it): terrain mods cut deep.
