# Planet shape recipes: plan (final draft, awaiting go-ahead)

Goal: planets can be shaped with recipes the same way asteroids are (`docs/SHAPES.md`). A `pqs` source is the body's
unmodified stock terrain (the ported PQS stack exactly as it is rendered today), and other operations build on top of it.

## How it works today (from the code)

- Asteroids: `VOLUMETRIC_ASTEROID_SHAPE` → `ShapeRecipe.Build` → `Shape` (list of `DensityOperation`). `stock` is a source op.
- Planets: `PlanetShape.Of(stack)` hard-codes one op, `PlanetOperation` (density = PQS height(dir) − distance). Nothing is configurable.
- Many planet systems ask for **one height per direction**, `Stack.Height(dir)`, rather than the density field:
  `PlanetQueries` (PQS.GetSurfaceHeight, TerrainAltitude, landed altitude, raycasts), `PlanetScatter` (placement),
  `PlanetCollision` roof checks, `DensityField.Height`/`PlanetNear` (LOD and skipping work). Colour/UVs come from `PqsStack.Sample(p)`.

That second point shapes the design: a recipe that only changes heights keeps everything working, but caves and overhangs don't
fit "one height per direction".

## Design

1. **New node `VOLUMETRIC_PLANET_SHAPE`** with `name`, `bodies` (required, matched without case like asteroid `bodies`), `OP` list.
   Same parser and same `OP` syntax as asteroids. A body with no recipe behaves exactly as now (implicit `OP { type = pqs }`).
2. **`pqs` source op**: wraps the current `PlanetOperation`. It may only appear in planet recipes; `stock` stays asteroid-only.
   Recipes may also start from `sphere`/`heightmap` etc. and ignore stock completely.
3. **Two stages in a planet recipe**, kept apart so the height queries stay correct:
   - **Height stage** (sources plus `noise`, `crater`, `terrace`, `heightmap` with `combine`): compiled into a *height function*
     `H(dir)` = stock height with the ops applied radially. This replaces `Stack.Height` everywhere (queries, scatter, LOD, collision
     roof), so scatter, PQSCity placement and altitude readouts follow the new ground.
   - **Volume stage** (`caves`, `tunnels`, `voids`, `warp`, and any source `combine = subtract/union` that makes overhangs):
     applied to the density only. The height queries still return the height-stage surface; that matches how stock reports the
     surface above a dug hole today.
   The parser decides each op's stage from its type, and a height op after a volume op is an error that gets logged.
4. **Lengths on planets**: plain numbers are multiples of the body's radius, as for asteroids; `m` (and new `km`) suffixes give metres.
   `count = 0.02r` stays as defined.
5. **Paint**: terrain colour and UVs keep coming from the PQS stack at the direction (`PqsStack.Sample`), so stock texturing still
   applies to raised or lowered ground. Exposed cave/void walls use the same dug-wall look as digs do today. (No new materials:
   see the Vall incident; layered materials would be a separate feature.)
6. **Bounds**: every op must keep a correct `Bound` (holes otherwise). Height ops add their amplitude to the stack's cone bound;
   `PlanetShape.Fits` uses the new maximum height.
7. **Saves**: the current config is always used. Each body's save records a hash of its resolved recipe (seed = hash of the body
   name, so the same recipe always resolves the same). On load, if the hash differs, that body's digs are dropped and the log says so;
   nothing is patched onto changed rock. Configs are not expected to change once a save exists.
8. **Ocean**: a recipe may hold one `OCEAN` block: `altitude` (sea level, metres above the body's radius, may be negative) and
   `material` (the body whose ocean material to use, e.g. `Kerbin`). With no `OCEAN` block the body keeps its stock ocean (if any)
   unchanged. With one, the body gets an ocean sphere at that altitude drawn by our existing ocean path, and KSP's ocean behaviour
   is switched on for it (CelestialBody.ocean, buoyancy, splashed state, underwater fog); on a body that already has an ocean it
   moves sea level. Atmospheres are out of scope (Kopernicus does them).
9. **Settings/blacklist/auto-detect**: unchanged; a recipe on a blacklisted or exempt body is logged and ignored.

## Milestones (one agent each, run in order)

1. Core: `VOLUMETRIC_PLANET_SHAPE` parsing, `pqs` op, stage split, height-function compile, bounds; unit tests that check
   "no recipe" and `OP { type = pqs }` give exactly today's density and heights.
2. Game: load recipes, plug `H(dir)` into queries/scatter/LOD/collision, save the resolved recipe per body. One in-game run per game
   (stock + Retooled) on the Mun with a crater + noise recipe: craft lands, scatter sits on the new ground, altitude is right.
3. Volume stage: caves/voids on the Mun, collision through a cave mouth, screenshots.
4. Oceans: `OCEAN` block, ocean on an ocean-less body (e.g. Mun) and moved sea level on Kerbin; splashdown, buoyancy, screenshots.
5. Docs: a planet section in `SHAPES.md` and an example config (not active).
6. `shell` hollow (approved 2026-12-12): removes rock between a ceiling `top` and floor `bottom`, both depths below the
   shaped surface. Ceiling and floor each get their own noise (`amplitude`, `wavelength`, noise keys; optional
   `floorAmplitude`), different seeds, never smooth. Ceiling kept at least `crust` (1 km) under the surface; floor never
   crosses ceiling. Volume stage; known depth range so surface chunks skip it. Shared registry, works for asteroids.
   Unit tests + in-game Vall test (pqs + shell + tunnels shaft + OCEAN inside the gap): craft floats in the gap, ceiling
   overhead, rough surfaces, screenshots. The Vall config's ice crust (ceiling depth) is 1 km (user). Docs in `SHAPES.md`.

## Decisions (user, 2026-12-12)

1. Caves and overhangs (volume stage) are the main goal and are in v1.
2. Option B: always use the current config; a changed recipe drops that body's digs (logged). Configs shouldn't change under a save.
3. Recipes match bodies by name only.
4. Changing the ported PQS mods' own parameters is out of scope.
5. Oceans: an `OCEAN` block with material (taken from a named body) and altitude.
6. Below sea level counts as ocean everywhere, caves included, as digging already does; no special cave handling.
7. Subsurface oceans use a `shell` op with roughness built in; the real Vall config has a 1 km ice crust above the ocean.
