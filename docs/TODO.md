# Remaining Work

Self-contained list of remaining features, art/UX polish, and compatibility tasks. Each item is its own block so it can be deleted cleanly once completed.

---

## Parts & Gameplay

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

## Volumetric Planets & Compatibility Polish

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
