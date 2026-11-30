# Stock KSP and KSP Retooled

Both games are supported equally. A feature is finished only when it works in both.

| | Stock | Retooled |
|---|---|---|
| Version | 1.12.x (checked: 1.12.5) | 1.13.0 (checked: 1.13.0-rc31) |
| Unity (logged in game) | 2019.4.18f1 | 6000.7.0b11 |
| Graphics API | Direct3D 11 | Direct3D 11 in the checked log; ships a `D3D12` folder too |
| `netstandard.dll` | absent | present |
| Burst / Collections / Mathematics | only with KSPBurst | built in |

Everything below was read from the two games' assemblies. Items marked **unverified** need an in-game check.

Checked in game in M0:

- The same DLL, compiled against stock, loads in both games and logs its version.
- For the same seed both games build the same asteroid, for all nine classes (`ASTEROID_CLASSES.md`).
- The generated visual and collider source meshes are readable in both games.
- The driver uses only public members of `ModuleAsteroid`, `ModuleAsteroidInfo`, `PAsteroid` and `ProceduralAsteroid`
  (`Generate` included), and they work in both. `visualMesh` itself is internal; `VisualRenderer` leads to the mesh.
- A minimal Retooled needs only Squad, SquadExpansion, Retooled and, for this mod, ModuleManager (4.2.3 loaded).

Checked in game in M1 (same DLL in both, `PHYSICS_SPIKE.md`):

- Golden Core shape and all silhouette mesh hashes are bit-identical.
- Kinematic shell: raycasts, hold, impact, kerbal, claw and r = 2000 m were run in both; one 2 km hold failed on stock; results and limits in the spike document.
- `GameEvents.onFloatingOriginShift` exists in both, and positions lose the offset in both.

Checked in game in M2 (same DLL in both, numbers in `RENDERING.md`):

- Shape against stock's, fallback, detail levels, save and load, a non-stock recipe and the 2 km recipe were run in both.
- `Comet`, `Asteroid Emissive`, `KSP/Bumped` work on our meshes in both; `Comet Triplanar` is world-space in both.
- `AssetBundle` loading of shaders is untested: no bundles exist.
- In the Retooled instance highlighting a part shows no outline on stock's own asteroid mesh either, so ours couldn't be compared.

## Approach: one DLL

1. Ship one plugin, compiled against **stock** as net472. Stock is the older API, and stock plugins run on Retooled.
2. `tools/build.sh` also compiles against Retooled's assemblies as a check. That output is never shipped.
3. Code that must differ goes in `src/VolumetricAsteroids/Compat/`. It picks the right member **once at startup**, by
   looking for the member and never by comparing version numbers.
4. If a difference can't be handled that way, build a second DLL and load the right one. Last resort.
5. Shaders are the exception: one asset bundle per game (below).

The compile check is not proof. A DLL built against stock can still fail at run time where a signature changed, so each
milestone is also run in both games.

## Known differences

| Area | What differs | Rule |
|---|---|---|
| Asteroid classes | `ModuleAsteroid`, `PAsteroid`, `ModuleAsteroidInfo`, `ModuleAsteroidDrill`, `SpaceObjectCollider` exist in both. Public members match except `PSpaceObject.Setup`. | Build on these |
| `PSpaceObject.Setup` | Parameters changed from `PhysicMaterial` to `PhysicsMaterial` | Never call it, never patch it by exact signature |
| Asteroid private members | Names and compiler-generated types differ (`get_vertex` / `GetVertex`, coroutine classes) | Don't reflect into or transpile them |
| `PhysicMaterial` | Renamed to `PhysicsMaterial`. The old type remains but is an error-level obsolete. | No direct use, including `Collider.sharedMaterial`; copy a stock collider's material through `Compat` |
| `Physics.BakeMesh` | Stock: `(int, bool)`. Retooled: `(EntityId, bool)`. The int overload is an error-level obsolete, and `GetInstanceID()` returns a legacy id while `EntityId` is 64-bit. Checked in game (M1): on Retooled the int overload bakes nothing the collider uses and `EntityId` works; on stock int works. | Resolve through `Compat`; fall back to baking on the main thread |
| `Rigidbody.velocity`, `drag` | Still work, marked obsolete | Use as is |
| `Object.FindObjectsOfType` | Still works, marked obsolete | Avoid in hot paths anyway |
| `Mesh.MeshDataArray` | Missing in stock's Unity | Use `SetVertexBufferParams` / `SetVertexBufferData`, which are in both |
| `Unity.Collections` | 0.8 preview (KSPBurst) against Unity 6's version | Don't use. `NativeArray` from CoreModule is fine |
| Burst | Optional in stock, built in on Retooled | Not in v1: plain C# worker threads. Revisit only if profiling requires it |

## Shaders

Compiled shaders belong to a Unity version, so build one bundle with each editor and choose by `Application.unityVersion`:
`Shaders/volasteroids-2019.4` and `Shaders/volasteroids-6000`. If neither loads, fall back to the material on the
stock asteroid and log one warning; digging must still work. Whether the 2019.4 bundle also loads on Retooled is
**unverified** (check in M2); if it does, the second bundle goes away.

## Save compatibility

Saves must move between the two games. The save format is written by `VolumetricAsteroids.Core`, which has no Unity
references. Each asteroid saves its resolved shape recipe; digs are in files of their own (`SAVING.md`); heights are rebuilt. Noise
is implemented in Core in double precision, because Unity's random numbers and `Mathf.PerlinNoise` are not guaranteed
identical across engine versions.

Checked (M4): saves with their dig files went both ways with identical field and collider hashes, no shape warning, and the craft in its
tunnel (runs 130037-stock, 130220-retooled). The same digs give byte-identical files. A packed asteroid in Retooled can have a body whose centre can't be set. The module sets `Vessel.localCoM` of packed vessels with an
asteroid itself, before the game places them, in both games and without Harmony (`SAVING.md`).

## Test instances

`volasteroids-dev` (stock) and `volasteroids-retooled` (Retooled) live in this repository's ignored `instances/` folder, from
the templates in `tools/instances/`. They are launched by path, so they aren't in the launcher's list, and they use the
launcher's base game and an existing Retooled game as read-only bases: all writes land in the instance's `state/`. Neither
`with-mod` nor `retooled-user` is ever used for this mod's tests.
