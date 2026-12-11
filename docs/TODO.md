# Remaining Work

Self-contained list of remaining features, art/UX polish, and compatibility tasks. Each item is its own block so it can be deleted cleanly once completed.

---

## Parts & Gameplay

### 2. Kerbal EVA Hand Drill
- **Goal**: Inventory-only EVA part that equips a Kerbal to dig into asteroids and planets using the same volumetric digging path as ship drills.
- **Scope**:
  - New EVA inventory part config + model/animation under `GameData/VolumetricAsteroids/Parts/`.
  - Hooks into `ModuleAsteroidDigger` (or a thin EVA wrapper) with appropriate reach, cut radius, EC/effort, and Parallax boulder clearing.
- **Done when**: An EVA Kerbal can carry, equip, and dig tunnels/holes into both asteroids and planets, with edits saving and reloading cleanly.

---

### 3. EVA Dynamite / Shaped Charges
- **Goal**: Placeable EVA explosive part that carves a large volume in a single detonation instead of drilling bit by bit.
- **Scope**:
  - New EVA inventory/surface-attachable part under `GameData/VolumetricAsteroids/Parts/`.
  - Configurable blast shape (e.g., sphere, directional cone, cylinder/tunnel) and fuse/remote trigger.
  - Applies a single `DigShape` cut to the target asteroid or planet, clears nearby Parallax/stock scatter around the crater, and triggers blast VFX/sound.
- **Done when**: A Kerbal can place and detonate a charge on an asteroid or planet, producing the configured crater/tunnel shape with synced colliders and persisted `.vad` edits.

---

### 4. Part Art Polish (Small Drill Model & Bore Head Texturing)
- **Goal**: Upgrade the placeholder art for both existing digging parts.
- **Scope**:
  - Replace the small drill (`VADrill`) mesh with a higher-detail model.
  - Improve texturing/materials on the 5 m bore head (`VABoreHead`).
- **Done when**: Both parts look cohesive alongside stock/ReStock parts in VAB and flight (stock and Deferred).

---

### 5. Asteroid Splitting
- **Goal**: Cutting all the way through an asteroid separates disconnected rock chunks into independent vessels.
- **Scope**:
  - Connected-component detection on the density field after cuts that thin or sever the asteroid.
  - Spawn a new `PotatoRoid` / `ModuleVolumetricAsteroid` vessel for each detached piece with its own split mass, center of mass, velocity/angular momentum, and `.vad` dig state.
  - Recompute remaining mass and colliders on the parent asteroid cleanly.
- **Done when**: Slicing an asteroid in half produces two independent, solid, drivable/mineable asteroids that persist across saves and scene changes.

---

### 6. Comet Deformation
- **Goal**: Extend volumetric deformation and splitting to stock comets (`ModuleComet`).
- **Blocked by**: Asteroid Splitting (#5).
- **Scope**:
  - Support `ModuleComet` lifecycle, comet tail/dust/ion emitter anchoring, volatile mass accounting, and splitting.
- **Done when**: Comets generate volumetric density fields matching stock shapes, can be drilled and split, and persist cleanly across saves.

---

## Resource Templates, Veins & Visuals

### 7. Resource Template System
- **Goal**: Config-driven resource loadouts so asteroids (and optionally veins) carry configurable mixes of resources by shape recipe or orbital region.
- **Scope**:
  - Add resource + density/concentration config nodes alongside `VOLUMETRIC_ASTEROID_SHAPE` (and/or standalone `VOLUMETRIC_RESOURCE_TEMPLATE` nodes selectable by orbit/body/class/weight).
  - Persist the resolved template per asteroid in the save so config edits don't mutate already-visited rocks.
  - Feed directly into Digging → Resource Yield (#1).
- **Done when**: Custom ModuleManager configs can define multi-resource asteroid templates that visibly and mechanically govern what is mined.

---

### 8. Asteroid / Terrain Coloring, Emissives & Custom Shaders
- **Goal**: Richer visual customization tied to resource templates (e.g., glowing magic boulders, molten/lava chunks, mineral-tinted rock).
- **Scope**:
  - Support 3–5 key RGBA color gradients (A = glossiness/smoothness) or gradient map textures in template/shape configs.
  - Support emissive color/intensity controls.
  - Allow specifying a custom shader/material override in config, plus compiled Unity 2019.4 (stock) and Unity 6 (Retooled) shader AssetBundles under `GameData/VolumetricAsteroids/Shaders/`.
- **Done when**: Templates can drive asteroid coloration, glossiness, emission, and optional custom shaders in both stock KSP and Retooled (and Deferred).

---

### 9. Internal Hot Spots / Ore Veins
- **Goal**: Pockets or veins of a secondary resource template inside an asteroid, with configurable volume fraction (min/max) and blended colors.
- **Scope**:
  - Implement as a pure deterministic 3D field `(seed, localPos) -> blendWeight` (no extra per-voxel storage in `DensityField` or `.vad` files).
  - Sample the vein blend during meshing to lerp vertex colors/emissives from the secondary template, and during digging to compute the mixed resource yield.
- **Done when**: Drilling into an asteroid reveals visually distinct mineral veins that yield the secondary template's resources when cut.

---

### 10. Digging Dust Clouds / Deformation VFX
- **Goal**: Dust/debris plumes that scale with the amount of rock being deformed.
- **Scope**:
  - Particle/smoke emitter driven by `ModuleAsteroidDigger` (and EVA tools/dynamite), scaling emission rate, size, and velocity with removed volume per cut.
  - Tint dust from the local rock/terrain vertex color and respect vacuum vs. atmospheric drag/falloff.
- **Done when**: Drilling throws visible, color-matched dust/rock debris scaled to cut rate without hurting frame rate or breaking under Deferred/Scatterer.

---

## Volumetric Planets & Compatibility Polish

### 11. Kerbalism Radiation Shielding in Planet Caves
- **Goal**: Extend Kerbalism rock shielding to underground planet caves and overhangs, not just asteroids.
- **Scope**:
  - Update `src/VolumetricAsteroids/Module/RockShielding.cs` to also trace shielding rays against `PlanetTerrain.Instance` (`Field` / layer-15 planet colliders) when on a replaced body.
- **Done when**: A crewed vessel inside a dug cave on Mun/Duna/etc. receives reduced Kerbalism radiation matching the asteroid halving thickness.

---

### 12. Underground Cave UX (Radar Altitude & Camera Ceiling Clipping)
- **Goal**: Polish flying, driving, and viewing craft inside underground planet caves.
- **Scope**:
  - Make radar altitude readout reflect distance to the cave floor (rather than height relative to the roof) when underground.
  - Prevent the flight camera from clipping above the cave ceiling when zoomed out inside a tunnel.
- **Done when**: Radar altimeter and camera behave naturally while operating inside dug shafts and caverns.

---

### 13. `VertexHeightOblateAdvanced` `ContactBinary` Mode
- **Goal**: Support mod bodies that use the `ContactBinary` oblate mode (currently only `CustomEllipsoid` is ported).
- **Scope**:
  - Port `ContactBinary` in `src/VolumetricAsteroids.Core/Shape/Pqs/PqsMods.cs` and `src/VolumetricAsteroids/Planet/PlanetPort.cs` with proven cone bounds and unit tests.
- **Done when**: `ContactBinary` bodies port cleanly within 1 mm of stock PQS instead of being left unreplaced.

---

### 14. Indirect Mod Edge-Case Verification (SCANsat, MechJeb2, KER, etc.)
- **Goal**: Dedicated in-game verification of mods that consume terrain height/colliders indirectly around dug sites.
- **Scope**:
  - Verify SCANsat mapping, MechJeb2 landing prediction/autopilot near or inside dug craters, KER terrain altitude, and SpaceXLegs / PlanetsideExplorationTechnologies bases placed on dug terrain.
- **Done when**: Any discovered edge cases are fixed or documented in `docs/COMPATIBILITY.md`.

---

### 15. Additional Planet Pack Compatibility
- **Goal**: Test and port any unported PQS mods or edge cases used by popular third-party planet packs.
- **Scope**:
  - Test against **Kcalbeloh**, **Promised Worlds**, and **Techo's Stock Planet Revamp**.
  - Identify any bodies left unreplaced by `PlanetPort`, port missing PQS mods (with proven cone bounds), and verify terrain, oceans, and Parallax/Scatterer visuals.
- **Done when**: Supported rocky bodies across all three packs replace cleanly within 1 mm of stock PQS (or any intentional exemptions are documented).
