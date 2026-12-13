# Rendering (M2)

Pictures only. Nothing here makes or changes a collider; stock's colliders stay on until M3.

## Design

- **Module.** `ModuleVolumetricAsteroid` is added to `PotatoRoid` by a ModuleManager patch. Once stock's asteroid exists, it copies
  stock's mesh, then in the background bakes the heights, picks and builds the recipe, and finds its extent. Stock's renderer is
  switched off when the first complete set of meshes is shown. Any error, early or late, brings stock's renderer back and logs
  one line. The resolved recipe, voxel size and radius are saved; heights and edits are M4.
- **Detail levels.** An octree of nodes with 16 x 16 x 16 cells. Level 0 is the field's own voxels and gives exactly the collision
  surface; each level above doubles the cell. A node splits nearer than `detailDistance` (3) times its own size. Touching nodes
  then differ by one level at most (proved for 2 or more, tested). The coarsest level has at least 24 cells from centre to
  edge. Cost follows the surface nearby and the logarithm of the size.
- **No seams.** The finer of two touching nodes connects to its coarser neighbour's vertices and makes all triangles on the
  border (dual octree stitching, no skirts). Where a coarser neighbour touches, the finer node blends the samples between the
  coarser grid's from them, so both sides see the same rock there. Without that, a bump smaller than a coarse cell showed on the
  fine side only and left a hole that came and went with the camera (in game: 1 of 66 sets on class E, 6 of 78 on a 600 m rock;
  now 0, `render seams`). Unit tests find 0 open edges on rough and stock-like rocks from many viewpoints.
- **Little popping.** Coarse vertices are moved onto the true surface, with normals measured there, so levels differ only by how
  triangles cut corners. Each new set is uploaded hidden, then swapped in one frame.
- **Threads.** Up to 8 background threads (half of the processors); meshes are uploaded within 2 ms per frame for all asteroids
  together.
- **Around craft.** `detailAroundAllCraft` in `Settings.cfg`, off by default, adds every loaded craft as a viewpoint.

## Material

Shaders that both games have were tried in game:

| Shader | Result |
|---|---|
| `Comet` (stock's asteroid) | Textures are placed by *direction from the mesh origin*, so they match stock exactly outside but stretch along tunnels. Needs uv = (1 - cosine of the slope, relative height); relative height 0 is black; vertex colours multiply |
| `Comet Triplanar` | World-space: moving the world changes the picture by 14 to 20 of 255, so textures would swim. Not usable |
| `Terrain/PQS/PQS Triplanar Zoom Rotation`, `... Main Shader - Triplanar ...` | White or nothing on a non-planet mesh |
| `KSP/Bumped` | Works with ordinary texture coordinates |

So, until shader bundles exist:

- Outside: the asteroid's own stock material (also the glowing one, with its seeded colour). Mesh origins are the centre, so far-off
  vertices have float precision (0.1 mm at 2 km). Rocks over 100 m get a copy with the tilings scaled to their size.
- Dug surfaces (again since the outside material stretched along tunnels): a second submesh with `KSP/Bumped`, where digging changed the density.
  Its picture is the outside's own rock texture; its colour per relative height is measured once per material by drawing a row of
  patches off-screen with both materials under one light, and goes in the vertex colours. Not brightened for lamps any more, so
  walls under the game's lamps read 16 to 19 (the old limit of 20 was set for the brightened grey). Where the projection axis
  changes, straight texture seams show. Texture coordinates by each triangle's
  dominant axis (from its vertex normals), split vertices, 8 m per repeat, so they are the same in every chunk and level. The
  picture is made once from stock's texture, whose channels are masks, and is brighter than the outside so that the game's
  weak lamps show it. No darkening by depth: these shaders multiply lamps by it too. Shadows are the game's own.
- Reused meshes are cleared with `Clear(false)`. A left-over tangent channel, all zero, makes stock's shader draw pure black.
- Stock's shader has no rim colour; highlighting is the game's outline effect, which covers our meshes as it does stock's.

`unity/` holds shader source and a bundle build script. **Never compiled**: there is no Unity editor here. The plugin loads
`Shaders/volasteroids-6000` or `-2019.4`, whichever this game can read, else logs one warning and uses the above. The bundle
path is untested.

## Deviations from PLAN

- No shader bundles, and no real triplanar (above); no depth-based ambient.
- Beyond 2 radii our own low-detail mesh is drawn, not stock's: switching between two meshes of different origin can't be
  guaranteed seamless, and ours has about the same triangle count there.
- Recipe caves that nobody dug keep the outside material, so it stretches in them (only dug rock is told apart).
- Every rock, giants too, uses the centre as mesh origin (stock's material places textures by direction from it; origins every 1000 m gave stripes). Vertex placement at the surface is then float-limited: 1.3 mm at 20 km, 10.5 mm at 180 km.

## Results

Full runs: stock 20261130-070545 (62 of 64), Retooled 20261130-071339 (59 of 60). Then far tiling and the dug material were changed and
E and the 2 km recipe run again: stock 20261130-072108 and Retooled 20261130-072647, all passed. The full runs were not
repeated with that last change. 1024 x 640 pictures rendered to a texture; frame rate uncapped.

| | Stock | Retooled |
|---|---|---|
| Our vertices to stock's mesh, worst (A, C, E) | 0.08, 0.11, 0.04 m | 0.05, 0.11, 0.05 m (first Retooled run) |
| Outline against stock's at 2.2 / 8 / 30 radii | at most 2 / 1 / 1 px | same |
| Colour against stock's, mean | 1.5 to 7 of 255 | 1.5 to 8 (glowing: to 10) |
| Approach 2500 to 1.5 m, A and E, worst change at a swap | 1 px, colour 0.3 | 1 px, colour 0.2 |
| Same, 2 km recipe | 2 px, **colour 17** | 2 px, **colour 17** |
| Frame median, drawn / not drawn: A | 1.29 / 1.24 ms | 1.26 / 1.08 |
| E | 1.35 / 1.20 | 1.38 / 1.06 |
| 2 km | 2.6 / 1.2 | 2.2 / 1.1 |
| Worst frame on the 2 km approach, drawn / not | 17.3 / 10.1 ms | 18.6 / 8.2 |
| Worst upload in a frame (budget 2 ms; the check allows 3) | 0.5 to 1.0; once 3.55 (E) | 0.3 to 1.2; once 2.53 (2 km) |
| Longest set swap | 3.3 ms | 1.9 |
| Time to a complete set, 2 km approach | up to 3 s | up to 1.8 s |
| Full detail around craft, 2 km | 76,000 to 616,000 triangles, frame 1.3 to 3.4 ms | 76,000 to 593,000, 2.4 to 2.6 |
| Highlight outline, green pixels, ours / stock's | 6472 / 6328 | stock's mesh shows none: not measurable |
| Faulty recipe; early and late background failure | stock drawn again | same |
| Save and load | same recipe, voxel, density | same |
| Background build: A, C, E; 2 km | 0.25, 0.47, 0.95; 1.8 s | same |
| Dug material, made once on the main thread | 27 ms | not read |

How it looks: from outside the stock classes can't be told from stock's. The 2 km rock looks like rock, a little blurred near the
surface. The test instances run quarter-size textures. Dug tunnels: see below.

## Black patches, dim walls, colour pops (M3 leftovers)

Cause of the black patches: `Mesh.Clear()` keeps the vertex channels. A pooled mesh that once held dug rock was reused for a piece
without any, and its tangents stayed, all zero. Old code, stock 20261130-095840 and again 100317, class F, the game's own sun: a
piece of 424 vertices with "zero tangents 424 of 424" is 0 of 255; the same 424 vertices undug, without the channel, are lit.
10 of 200 pieces had such a channel. Toggles: tangents (1,0,0,1) and channel removed give 0 -> 33.83; plain material 0 -> 189; shadows, sun, pixel lights, normals,
colours, uv, no normal map and a copy of the mesh change nothing. The old checks never dug, left and looked at the outside.

Cause of the colour pop on huge rocks: very likely the same. With `Clear(false)` alone the worst swap fell from 17.8 to 1.9, and no
part of the material had mattered before (17.76 with each of 8 variants). Dug material without a dig supplied the tangents: coarse vertices
ended a little below the surface and counted as dug (16 pieces, Retooled 20261130-101209). Now 0. So huge rocks could go black in play without digging.

Cause of the dim walls: vertex colours fell to 0.25 with depth, and `KSP/Bumped` multiplies by them, on top of a dark tint.

| | Stock | Retooled |
|---|---|---|
| Each piece's outside against stock's picture, dug, sun and lamp | 0 off (old code: 2 to 3 off, darkest 0) | 0.89 to 1.20 of stock's, 0 off |
| Dug walls, mean: Illuminator `spotLight1` / `spotLight2` / helmet (sun off) | 27.5 / 20.7 / 32.1 | 27.6 / 20.7 / 32.2 |
| Without a lamp (sun off) | 10.9 | 10.9 |
| Same with the first, half-done brightening (sun on) | 7.6 / 6.0 / not read | not run |
| Worst colour at a swap, 2 km: approach, in motion, `pop` | 0.94, 1.52, 1.84 | 2.25, 1.33, 2.31 |

Final code, RenderTest: Retooled 20261130-102917 76 of 76; stock 20261130-101542 79 of 80, the one being class A's cavity unlit at 30.3
against 30, with the sun shining in. The cavity test now turns the sun off (unlit limit 20) and A, E, secondary were run again:
stock 20261130-104058 passed (unlit 10.6 to 11, with lamp 51 to 107), Retooled 20261130-104609 passed (unlit 10.1 to 10.8, with lamp 55 to 100). Tunnel arm T: stock 20261130-102458 and
Retooled 20261130-103732, 25 of 25 each. The black-patch check was shown to fail on old code in stock only; Retooled's old picture
(20261130-093035) has the patches, the fixed build has none.

Checks added: `patches` (each piece's brightness within 0.75 to 1.5 of stock's; whole rocks gave up to 1.415, so the first upper limit of 1.33 failed an undug rock and was raised), walls under the stock lamps
(at least 20, 1.5 times the unlit value, unlit 2 to 20), `pop`; a limit of 4/255 on colour in every approach. The limit that had
passed 5 to 6/255 as "inside" is now 15. The first wall limits (25, and unlit under 14, sun on) were guesses; these were set after
turning the sun off and looking at the pictures. The helmet's lamp object is switched on directly: `ToggleLamp` didn't switch it on in the test.

How dug rock looks now: no black patches. A spotlight shows every wall and the far end; the floodlight and the helmet show the
near walls clearly and the tunnel beyond 10 m stays dark. Without a lamp, dark grey. Fresh rock is paler than the outside, and the
jagged rim of a mouth is close to white under a strong lamp. Straight texture seams aren't obvious in the pictures; they are still
there. Texture is soft and the walls look scaly.

## Camera moves reuse work (efficiency review item 1)

- **Projection cache** (`ProjectionCache` in `LodMesher.cs`): each piece's projected vertices (start position, normal and cell size
  mapped to the end position and normal) are kept per level and coordinate. When a piece comes back with other neighbour masks,
  its interior vertices are looked up and only the rest (the border strip) is projected again. An entry is valid only for the
  same field, edit tree, volume and edit flag, so a dig or an undo never reads a stale one. Capped at 400,000 vertices, oldest
  pieces dropped first. Colliders don't use it. A unit test (`LodReuseTests`) checks that cached rebuilds under random masks
  match a build from scratch exactly, on a rough rock and a planet, after a dig and after an undo.
- **Hysteresis** (`LodTree.Previous`/`SplitNodes`): a node split last time stays split until a viewpoint is a quarter of its
  size beyond the split distance. A quarter is under 2 - √3, so touching nodes still differ by one level at most.
- Planet shell test (Vall), same camera route, moves after full detail was up:
  - Retooled: before, 6 moves made 12,864 pieces with 374 s of worker time (29 ms each, 3.7 to 11 s wall per move). After,
    4 moves made 8,681 pieces with 190 s (22 ms each, 3.8 to 8.1 s wall per move).
  - Stock: before, 12,817 pieces, 379 s (30 ms each). After, 8,675 pieces, 204 s (23 ms each).
  - About a quarter less work per piece, and fewer moves. The number of pieces per move barely changed: these moves are bigger
    than a quarter of a piece, so the hysteresis rarely applies. A piece that comes back is still sampled and meshed again;
    caching samples would be the next step.

## Open bugs

- Texture seams on dug walls: no shader in the games was found that blends projections by vertex. Axes from vertex normals make the
  borders less ragged, no more. A bundle would fix it.
- Recipe caves and the seams beyond 8 km: not looked at in the game this time, not fixed. Stock's shader places textures by direction from the mesh's origin, and
  beyond 8 km origins must differ; caves would need to know the outer shape.
- Uploads can pass 2 ms now and then (3.55 and 2.53 seen): one mesh is the smallest unit.
- The shared dug material costs one 27 ms frame per session.
- Dug rims look pale under strong light.
- On fast approaches to huge rocks detail lags by up to 3 s.

## Profiling and the shell's projection cost (2026-12-13)

The "surface profile" log line times each step of building pieces (worker ms and calls, summed over threads), plus the work
inside them (terrain heights, 3D densities, cave chunks, point evaluations), and counts why vertices were projected through
the 3D field. On Vall with a subsurface shell, more than half the meshed vertices around a surface camera lie on the shell's
ceiling and floor, and each goes through the field. Of that, most time was `PointCaveState`, a per-point bound of the whole
shape that depends only on the point's chunk: it is now cached per thread, and coarse batches without digs skip the box
tests whose answer every point's own chunk gives anyway. Output is unchanged (mesh hash of 3,290 pieces equal to before).

| planetshell, Vall | Before | After |
|---|---|---|
| Retooled, full detail | 28.5 s | 13.3 s |
| Retooled, camera moves | 5.7-7.7 s | 3.3-3.6 s |
| Stock, full detail | 32.7 s | 15.3 s |
| Stock, camera moves | 6.4-8.6 s | 3.2-4.0 s |

Runs 20261213-121453-retooled (before), 20261213-130945-retooled and 20261213-131231-stock (after), against
20261213-112457-stock.
