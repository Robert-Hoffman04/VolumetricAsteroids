# Stock KSP and KSP Retooled

Both games are supported equally. A feature is finished only when it works in both.

| | Stock | Retooled |
|---|---|---|
| Version | 1.12.x | 1.13.0 (checked: 1.13.0-rc31) |
| Unity | 2019.4.18 | 6000.7.0b11 |
| Graphics API | Direct3D 11 | Direct3D 11 in the checked log; ships a `D3D12` folder too |
| `netstandard.dll` | absent | present |
| Burst / Collections / Mathematics | only with KSPBurst | built in |

Everything below was read from the two games' assemblies. Items marked **unverified** need an in-game check.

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
| `Physics.BakeMesh` | Stock: `(int, bool)`. Retooled: `(EntityId, bool)`. The int overload is an error-level obsolete, and `GetInstanceID()` returns a legacy id while `EntityId` is 64-bit, so passing one to the other may silently bake nothing (**unverified**). | Resolve through `Compat`; fall back to baking on the main thread |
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
references. Each asteroid saves its resolved shape recipe, plus the sampled heights when the `stock` source is used. Noise
is implemented in Core in double precision, because Unity's random numbers and `Mathf.PerlinNoise` are not guaranteed
identical across engine versions.

## Test instances

`volasteroids-dev` (stock) and `volasteroids-retooled` (Retooled), created in M0. Neither `with-mod` nor `retooled-user`
is ever used for this mod's tests.
