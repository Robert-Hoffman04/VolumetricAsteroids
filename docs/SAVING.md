# Saving (M4)

Code: `src/VolumetricAsteroids.Core/Saving/` (`DigFile`, `DigBytes`, `DigPacker`, `DigFolder`, `RangeCoder`), `Field/EditTree.cs`, `ModuleVolumetricAsteroid`,
`DigCleaner` in `Startup.cs`. Test: `devdriver/SaveTest.cs` (`spike S`).

## Where

- In the `.sfs`, in the module's node: the resolved recipe in plain text, `voxelSize`, `shapeRadius`, and, once dug, `digs`: the name
  of a file. `unreadableDigs` names an earlier file that couldn't be used, if the player dug after that.
- In `saves/<game>/VolumetricAsteroids/`: one file per version of a dug asteroid, `<part persistent id>-<FNV-1a 64 of the bytes>.vad`.
  A file is written to `.tmp`, then renamed, in `OnSave`, before the node names it; it never changes. An identical file is used again.
- Undug: no file. Nothing of the original rock or its height map is stored anywhere.

## File format

Not released before; the format of earlier development builds is not read (reported as damaged).

Little endian. Head: `VAD`, version byte 1, CRC-32 of everything after it in the head (xor the version), voxel size (double), check value
(8 bytes), length of the tree (4 bytes), the tree. Then sections to the end of the file, each: length (4 bytes), CRC-32, range-coded data.
The bytes depend only on the edits and are the same in both games.

- **Tree:** eight octrees that meet in the rock's centre, no higher than needed. Per cube: untouched, gone, or more detail, down to cubes of
  8 x 8 x 8 chunks. A cube that is gone costs a fraction of a byte, whatever its size.
- **Section:** one such cube with more detail, in the order of the tree: the tree inside it, then its chunks with samples by z, y, x;
  per sample "not lowered", "saturated" (-127) or a value.
- A value is guessed from 13 samples already coded, and the one a distance field's steepness suggests, with weights that adapt while
  coding. The guess's error is coded with adaptive bits chosen by the errors nearby. Samples of chunks in sections on the earlier sides are
  used too, so sections are read in waves. Every section starts from what coding some made-up digs teaches (`Teach`, part of the format).
- Neither position nor value is coded from the original rock, so a file can be read when the rock no longer matches.
- Only + - * /, square root and floor of doubles are used, so that both games agree.
- Check value: sum of hashes of the original rock's samples in at most 512 chunks with samples, chosen by their place. If it differs, there
  is one warning and the digs are used as they are (each sample the lower of rock and dig). Cubes that are gone aren't checked.
- The same digs in any order give the same bytes. Different digs that happen to give the same field may not, if one of them is a huge one
  that reaches into space where the recipe's bounds can't exclude rock: that space is marked gone as well.

### Limits of the format

Chunks are within 2^22 of the centre (67 000 km at 1 m; further digs do nothing). A section is at most 16 MB (nothing but noise makes 2.4), the
tree at most 256 MB; the file's length is 64 bits. Nothing is held in one array of the file's size, but the sections and edits are all in
memory. A tree has at most 2^31 chunks with samples (4 TB of memory, so never reached).

## When

- Only digs whose picture and colliders are in use are saved.
- Packing is in the background half a second after the last dig, and every 2 s while digging goes on. Only sections that were dug, or
  touch what was dug, are coded again, on up to 4 threads (8 if a save waits for it). Packing needs no sampling of the rock, except
  for the check value after loading, for chunks not yet looked at.
- `OnSave` without new digs only looks whether the file is there (0.1 ms).
- Missing, damaged or newer file, or a name that isn't one: undug, one warning, the name stays in the save. No exception.
- While an asteroid with digs isn't ready and craft are near, the game's physics for craft is held back (`HoldVesselUnpack`, at most
  60 s), because the game's closed colliders would hit a craft in a tunnel.
- A `SaveFolder` with empty or dot-only parts, or a colon, is refused (no saving, a warning). Subfolders (missions) are allowed.
  Comparisons of file names ignore case when cleaning.

## Cleanup

On leaving the main menu for a game (`onGameSceneSwitchRequested`), never on scene changes or quickloads. Every `.sfs` in the save folder
and all folders below it is searched for file names. Files of our naming (and `.tmp` ones) directly in our folder that no
save names are deleted. If a save can't be opened, has no `GAME` or doesn't end in `}`, nothing is deleted. One line in the log, with
counts and time; none if there are no files. Saves kept elsewhere (or zipped) by other mods are not seen: their digs' files may go.

## Limits

- A huge rock's centre can be further away than the game gives a vessel physics (350 m), so the game doesn't unpack it. Not handled.
- With a missing, damaged or newer file a craft parked in a tunnel is inside solid rock.
- A save file copied to another game without the folder loads undug.
- Digs that overlap into a sponge have much surface, so they are large: 5000 balls of 2 m in an 80 m rock make 859 kB.

## Why a craft in a tunnel was 11.586 m off (stock)

Both games take a packed vessel's centre from its bodies (`VesselPrecalculate.CalculatePhysicsStats`, into `Vessel.localCoM`), and
`OrbitDriver.updateFromParameters` puts the vessel so that `localCoM` is on its orbit. No game code sets a packed body's centre after
`Part.Start` (`FlightIntegrator` sets it to `CoMOffset` for unpacked parts only), so it is the collider's, 11.6 m off in a class F.
With physics it is `CoMOffset`, which the saved orbit is for. Setting the body's centre is enough in stock. In Retooled (Unity 6) some
loads leave a packed body whose centre can't be set: reading it right after setting it gives 11.587 again, with
`automaticCenterOfMass` off (run 132819). Nothing resets it; the engine doesn't take the value. Why is unknown.

So `KeepCentre()` runs at `TimingStage.ObscenelyEarly`, before the game places the vessel in the step, and also sets `localCoM` of a
packed vessel to what it will be with physics (the rock's share from `CoMOffset`). It is worked out anew from the parts, so nothing adds
up, and it is the same code in both games, without Harmony. `CoMD` of such a packed rock in Retooled still reads 11.6 m off until one
step after unpacking; its place is right. M5 must set `CoMOffset` when digging moves the centre, and restore it before `OnStart` ends.
A centre moved while the rock is packed would move the rock by that; not handled.

In each load a craft moves about 2 mm in both games, always alike, so it adds up (6 loads: 13 mm, about 25 loads: 50 mm). Likely the same effect in the
craft's own parts: their packed `localCoM` is 0.2548 m and 0.2528 m with physics. Not measured without the mod.
A turning rock stops on loading (the game's doing) while the craft keeps its way along: it moves by that speed times the time held, 32 mm
at 0.005 rad/s. Test: 12 cycles of load and save, every second by the space centre, 6 of them turning, 3 with the centre moved by (3, -4, 2).

## Measured

Unit test (80 m rock with 0.5 m voxels; 'big': 2 km radius recipe, 1 m voxels; Release, .NET 8, 24 threads). Before: one stream, full chunks.

| | chunks | bytes before | bytes | Deflate | target | memory before | memory |
|---|---|---|---|---|---|---|---|
| undug | 0 | no file | no file | | no file | 0 | 0 |
| 50 m tunnel, 100 capsules of 3 m | 32 | 7 199 | 4 917 | 12 095 | 15 KB | 147 KB | 45 KB |
| room 20 m wide | 36 | 9 740 | 6 921 | 18 587 | | 166 KB | 51 KB |
| 200 scattered digs of 3 m | 465 | 148 505 | 144 246 | 343 993 | 150 KB | 2.1 MB | 0.74 MB |
| 5000 overlapping digs of 2 m | 674 | 858 585 | 856 580 | 1 304 542 | | 3.1 MB | 2.0 MB |
| 200 m tunnel in a 2 km rock, 4 m | 50 | 8 772 | 6 224 | 15 226 | | 230 KB | 62 KB |

A ball dug from the middle of a noisy recipe rock, 1 m voxels:

| ball's radius | chunks with samples | chunks gone | dig | memory | file | pack | read |
|---|---|---|---|---|---|---|---|
| 375 m | 11 609 | 48 323 | 0.46 s | 19.7 MB | 1.41 MB | 0.33 s | 0.39 s |
| 750 m | 45 531 | 408 920 | 1.75 s | 79.3 MB | 5.37 MB | 0.80 s | 0.98 s |
| 1500 m (rock of 2 km) | 182 198 | 3 361 191 | 7.1 s | 320 MB | 20.8 MB | 2.6 s | 3.6 s |

Before, the last would have been 3.5 million chunks: 14.5 GB of samples and 2.1 GB in the packer (worked out). Twice the radius costs 4.0 times as much.
The same 2 km rock removed entirely: 3 ms, 112 nodes, 0.3 MB, a file of 75 bytes. 3000 tunnels (80 m, 4 m radius) in a 1 km rock: 2.0 s,
26 753 chunks, 43 MB, 7.6 MB in the file, read in 1.1 s.

Measured before the format was cut into sections:

In game, class F, identical in stock and Retooled: cave of 35 chunks and 200 digs of 3 m (361 chunks): 129 946 bytes, hash
1E0810574F6EFC04 in both. Packed first 218 / 207 ms, again 82 / 80, read 79 / 77, put on the rock 135 / 125 (stock / Retooled).
Module node of a dug asteroid: 177 characters. A save right after the last of 200 digs takes 198 / 193 ms, later 8 ms. `OnSave` while
digging goes on: mostly 0.1 to 3 ms, up to 52 / 88 ms. Worst frame in the 60 after a save 13 ms (stock). Worst frame
after a load is shown, craft in the tunnel, with / without the mod's patch: stock 39 / 39 ms, Retooled 23 / 43 ms; Retooled outside 238 / 222 ms.
Single loads. Stock outside wasn't measured (the trace test with the hold off wrecks the craft first). Undug asteroid's module node: 365 characters with tabs; dug 407 (counted in the saves' .sfs). Cleaning looked at 26 saves in 135 ms.

## Open

- A save in the half second after digs packs on the main thread (accepted).
