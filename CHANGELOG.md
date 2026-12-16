# Changelog

## Unreleased

- Fix: with Parallax Continued, dug spots and cave walls on replaced planets no longer grow sharp spikes (and the dark patches their shadows made). Parallax displaces its tessellated ground along the vertex normal by a height sampled for even, upward-facing terrain quads; on dug faces facing every way the height jumps between vertices. Pieces reaching caves or digs keep Parallax's texturing without displacement.
- Entering a new body's sphere of influence in flight no longer freezes the game while its terrain is ported: the port runs on a worker thread, ahead of time for the bodies your planned orbit enters and the bodies next to yours (once the ground is ready). If you get there before the port finishes, the body is built once it is done; near its surface, the loading screen stays up until then. Mun exit to Kerbin with Kopernicus and Parallax: the main thread went from ~250 ms for the port plus ~90 ms for the build to ~1 ms plus ~90 ms.
- Faster first flight load: only the body you fly at has its terrain ported when the flight scene loads; other replaced bodies are ported on their first visit (stock terrain still never starts on them). Kerbal X launch: the frame behind the loading screen 3.5 -> 1.3 s, ground ready 7.0 -> 5.6 s.
- Collider streaming plans which ground colliders to load on a worker thread and takes them in a few ms a frame; colliders a part could touch soon are still built at once. Pad launch: no 391 ms collider frame; Mun descent: worst frame 132 -> 42 ms, none over 50 ms.
- Fix: launching or flying to a craft no longer freezes the old scene for about 2 s without the loading screen (the first flight load ported every body's terrain before the loading screen was drawn); that work now runs behind the loading screen.
- Fix: landing on a replaced planet no longer jitters: the collider streaming re-checked the same thousands of chunks for surface each time the craft entered a new chunk (50-110 ms frames); the answers are now kept per chunk. Mun descent: 95th-percentile frame 58 -> 8.7 ms, frames over 50 ms 600 -> 2.
- Fix: with Parallax Continued, lamp-lit cave floors and dug spots on replaced planets no longer show hard-edged dark patches. Parallax's lamp (ForwardAdd) and shadow passes don't have its advanced texture blending, so their displaced ground sat below the main pass's and failed the depth test; pieces reaching caves or digs now use copies of Parallax's materials without advanced blending.
- Parallax Continued scatter on replaced planets: rocks show again on highlands (scatter quads were measured from the datum radius, so none were made kilometres above it), and none sit over recipe cave mouths.
- RC-125 Rock Cutter and RC-500 Bore Head: back to their previous models and textures (the helical auger model and the bolted/weathered Bore Head texture were undone).
- Planet shape recipes: `VOLUMETRIC_PLANET_SHAPE` config nodes reshape replaced planets with a recipe, using the body's own PQS terrain as a `pqs` source and adding caves and overhangs on top. Craft can fly into recipe caves, land on their floors and dig inside them.
- Recipe oceans: an `OCEAN` block in a planet shape recipe sets a new sea level (body radius) and draws a flat ocean there, painted with another body's ocean material (e.g. a Kerbin ocean on the Mun); craft splash down and float on it.
- `shell` operation: a hollow layer under the surface with a rough ceiling and floor (own seeds, ceiling kept under a crust) for subsurface oceans; works on planets and asteroids.
- `shell` absolute mode: `ceilingAltitude` / `floorAltitude` place the shell at fixed altitudes, with ceiling bumps only going down, for a full subsurface ocean under a crust of exact minimum thickness.
- Fix: inside a subsurface ocean or deep cave, rock under the planet's lowest ground is no longer sunlit beyond the sun's shadow range (5 km in flight): the far shell floor showed as a pale, sunlit band along its horizon. Away from the camera that rock now gets no sunlight; near it, its own shadows and craft lamps light it as before.
- Vall has a subsurface ocean: a 5 km thick shell 500 m under its lowest ground, full of water.
- The cheat menu's Set Position accepts altitudes below the ground and below sea level.
- The flight camera is no longer pushed up out of the ground on replaced planets.
- Digging in planets with caves or a shell is faster.
- Fix: with the Deferred mod, the whole ground of a planet with caves or a shell no longer turns black at times while craft and rocks stay sunlit.
- Fix: a recipe ocean using Kerbin's water is drawn when Scatterer is installed (Scatterer hides Kerbin's own ocean material, and it was copied hidden).
- Fix: shell ceilings and floors are smooth instead of faceted in steps.
- Fix: the surface of planets with caves or a shell no longer shows cracks along detail-level borders: deep rock reads the same from every node, so neighbouring nodes and levels build matching borders.
- Fix: reloading a save with a craft resting in a dug hole no longer sometimes destroys it ("crashed through terrain") during loading: such craft are saved LANDED and held at their saved spot until the ground is ready.
- Fix: on a body whose recipe ocean moves sea level, the terrain altitude KSP reports now counts from sea level like every other altitude (craft placed on the ground no longer hang above it waiting for ground contact).
- Cave digging works and shows fast: a drill's cuts in a recipe cave appear in seconds instead of waiting behind a view rebuild, and recipe caves build faster (cave shapes are looked up through a bounding tree and the ground is only sampled where the caves leave rock).
- Recipe caves rebuild faster: distant terrain away from any cave reads the ground the way a plain planet does instead of the full terrain at every point.
- Fix: drills cut from the front of their colliders, not their head transform (the RC-500 Bore Head's body reaches 2.4 m past it and hung on the floor of its own hole); a craft resting on a dug floor below the 2D ground is LANDED and kept awake while its floor is dug away; and a craft saved down a dug hole reloads where it was instead of being lifted out or killed as "crashed through terrain".

## 0.0.5-alpha (2026-12-10)

- Volumetric planets: rocky planets and moons with ported PQS mod stacks (stock, OPM, MPE, including `VertexHeightOblateAdvanced` and `VertexMitchellNetravaliHeightMap`) are replaced with diggable volumetric rock and full-resolution streamed colliders. Toggle with `planets = True/False` or per-body `planetBlacklist` in `Settings.cfg`.
- Stock-matched unmodified terrain: unmodified planet surfaces interpolate on stock KSP's cube-face PQS vertex grid (`14 * 2^maxLevel` per face), matching stock terrain smoothness and geometry while keeping 1 m volumetric digging on top.
- Digging on planets: drills and the RC-500 Bore Head dig shafts, caves, and side tunnels into replaced bodies, with colliders, height queries, and compact `.vad` dig files saved and reloaded alongside the save.
- Overhang and cave support: vessels parked or flying inside dug caves and side tunnels stay underground across rails time warp, scene switches, and quicksave reloads instead of being snapped to the roof or destroyed by stock's 2D terrain checks.
- Parallax Continued integration: per-piece Parallax terrain materials by altitude, adaptive stand-in scatter quads covering the full scatter range (with KSC masking), per-quad `blockMap` scatter and collider removal around dig sites, and direct clearing of collideable Parallax boulders in front of drills.
- Oceans (stock and Scatterer): stock oceans animate waves and specularity via `PQSMod_OceanFX`; Scatterer FFT oceans, local atmospheric scattering, godrays, and caustics activate properly on replaced bodies (with `Scatterer/invisible` meshes skipped).
- Performance and responsiveness: cross-request `LodCache` for undug planet nodes, thread-local stock-grid vertex cache, capped gameplay listing parallelism, incremental frame-budgeted scatter quad building, worker-thread piece altitude bounds, 512-piece planet pool, `MinFloor`-scaled ocean update slack, and wider collider prefetch.
- Cheat menu "Set Position" middle-click in flight view now intersects replaced planet surfaces out to the horizon.
- KSP Retooled (Unity 6 / PhysX 5): wakes sleeping rigidbodies when dug planet colliders swap.

## 0.0.4-alpha (2026-12-04)

- With Kerbalism: rock around a crewed craft, in a tunnel or behind a rock, cuts its habitat radiation. 2 m of rock halves it (`rockShieldingHalving`); at least 2 percent always gets through (`rockShieldingFloor`). Switch it off with `rockShielding = False` in `Settings.cfg`. Nothing changes without Kerbalism or with Kerbalism's radiation off.
- Near a rock, parts of craft between the crew and space shield them too: each part as Kerbalism counts it, a cube of aluminium of its mass. 1 m of that halves the radiation (`rockShieldingPartHalving`); `rockShieldingParts = False` counts rock only.
- Shielding work is spread over frames (at most about 0.5 ms a frame), so many crew parts don't cause a stutter.
- Giant asteroids show their real class letter, and the game uses their known size before they first load.
- Giants can be seen from far away before they load, using stock's asteroid material and far texture tiling.
- Fixed a stall on contact with a rock while a nearby surface piece was still being built in the background.
- Fixed texture stripes on giant rocks.

## 0.0.3-alpha (2026-12-03)

- Fixed small pieces of a rock's surface drawn as untextured or wrong strips up close: Unity batched them together, which lost the texture placement.

## 0.0.2-alpha (2026-12-03)

- The RC-500 Rock Cutter: a 5 m cutting head that bores a tunnel wide enough for a 5 m craft. With TweakScale both cutters resize, and the tunnel follows. With VAB Organizer both are listed with the drills.
- The RC-125 Rock Cutter can now be surface-attached.
- Support for KSPShipyard: a rock can be shown on a part with no vessel in the KSPShipyard design view, held still, from that rock's own shape and digs.
- For finding drawing faults: an optional key (`reportKey` in `Settings.cfg`) that writes every rock's surface state to the log with a screenshot.
- Giant asteroids around Dres: new size classes L (about 900 m radius) and M (about 1500 m), a few at a time, found and
  tracked in the Tracking Station like stock's, with the class in their name. Untracked ones disappear after some days as
  stock's do. Five shapes of their own: ridged lumps, contact binaries, long bent rocks, cratered balls and a rare hollow one.
  Mass and ore follow stock's rules. Settings in `Settings.cfg` (`docs/DRES_GIANTS.md`). Other asteroids are unchanged.

## 0.0.1-alpha (2026-12-01)

First public alpha.


- Project set up: plan, folder structure, build for stock KSP and compile check for KSP Retooled.
- Test instances, deploy and launch-test scripts, and an in-game test driver for both games.
- Measured every asteroid class in both games (`docs/ASTEROID_CLASSES.md`).
- Core: density field, shape recipes, surface-nets mesher and digs, with unit tests; same result in both games.
- Physics spike in both games. Collision will be a kinematic shell (`docs/PHYSICS_SPIKE.md`).
- Asteroids are drawn from their density field, in several levels of detail, with the game's own asteroid material
  (`docs/RENDERING.md`). Stock's asteroid stays visible if anything fails.
- Settings file, with full detail around every loaded craft as an option (off by default).
- Shader source for a later bundle build, never compiled.
- Collision with caves: asteroids are solid exactly where they are drawn, at full resolution, in both games.
- Digging: rock can be removed, with picture and collision changing together (`docs/DIGGING.md`). A debug dig key, off by default.
- After a failure, the mod's colliders and picture stay while a vessel is near, and stock's return when it has left. Unfinished digs are taken back.
- Parts faster than 15 m/s no longer pass through asteroid walls.
- Fixed black patches on the rock's outside after digging, and on huge rocks, in both games, and the colour pops they caused.
- Dug walls are bright enough for the game's lamps; undug rock never gets the dug material.
- Digs are saved in small files of their own in the game's save folder; the save only names them. Unused ones are deleted when a game is loaded from the main menu. Saves move between stock KSP and Retooled if that folder goes with them (`docs/SAVING.md`).
- A craft in a tunnel stays where it was over loads in KSP Retooled too.
- Dug-out space costs almost nothing in memory and in files: both follow the dug walls, not the volume. Files of earlier development builds are not read.
- Dug rock takes its share of mass and ore with it, and the centre of mass follows (`docs/MASS.md`). Recipes other than stock scale the starting mass by their volume.
- All shape operations of the plan for recipe writers: capsule and height map sources, cellular noise, warp, terracing, caves, tunnels and voids, and scale, rotation and offset for each (`docs/SHAPES.md`). The default shape is unchanged.
- The RC-125 Rock Cutter: a 1.25 m part that cuts a 2 m tunnel into asteroids at 0.2 m/s for 6 electric charge a second. It collects nothing; the cut rock and the ore in it are gone. Stock drills are unchanged (`docs/DRILL.md`).
- Shape recipes can be for spawn areas: `groups` (Kopernicus asteroid groups) and `bodies` (the body a rock appeared at).
- Fixed small gaps that came and went where pieces of different detail meet.
- Dug rock no longer stretches its texture along tunnels: flat texture placement with the outside's own texture and measured colours.
- Small rocks, every stock size among them, are drawn at full detail everywhere: no detail zones, nothing changes as the camera moves (`fullDetailTriangles`).
- The game's part highlighter no longer gives every surface piece its own copy of the rock's material.
