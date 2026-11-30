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
  border (dual octree stitching, no skirts). The unit test finds 0 open edges on mixed levels of a stock-like shape. A feature smaller
  than a coarse cell can leave a hole on a border: under 0.2 % of edges on a rough test rock.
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
- Dug surfaces: a second submesh with `KSP/Bumped`. Texture coordinates by each triangle's dominant axis, split vertices,
  8 m per repeat, so they are the same in every chunk and level. The picture is made once from stock's texture, whose channels
  are masks. It is tinted darker: the only "darker ambient" this shader allows, so lamps look dimmer too. Shadows are the
  game's own.
- Stock's shader has no rim colour; highlighting is the game's outline effect, which covers our meshes as it does stock's.

`unity/` holds shader source and a bundle build script. **Never compiled**: there is no Unity editor here. The plugin loads
`Shaders/volasteroids-6000` or `-2019.4`, whichever this game can read, else logs one warning and uses the above. The bundle
path is untested.

## Deviations from PLAN

- No shader bundles, and no real triplanar (above); no depth-based ambient, a constant tint instead.
- Beyond 2 radii our own low-detail mesh is drawn, not stock's: switching between two meshes of different origin can't be
  guaranteed seamless, and ours has about the same triangle count there.
- Recipe caves that nobody dug keep the outside material, so it stretches in them (only dug rock is told apart).
- Rocks beyond 8 km use mesh origins every 1000 m for precision, and stock's material shows seams there. Needs the bundle.
