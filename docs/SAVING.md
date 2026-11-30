# Saving (M4)

Code: `src/VolumetricAsteroids.Core/Saving/` (`DigFile`, `DigPacker`, `DigFolder`, `RangeCoder`), `ModuleVolumetricAsteroid`,
`DigCleaner` in `Startup.cs`. Test: `devdriver/SaveTest.cs` (`spike S`).

## Where

- In the `.sfs`, in the module's node: the resolved recipe in plain text, `voxelSize`, `shapeRadius`, and, once dug, `digs`: the name
  of a file. `unreadableDigs` names an earlier file that couldn't be used, if the player dug after that.
- In `saves/<game>/VolumetricAsteroids/`: one file per version of a dug asteroid, `<part persistent id>-<FNV-1a 64 of the bytes>.vad`.
  A file is written to `.tmp`, then renamed, in `OnSave`, before the node names it; it never changes. An identical file is used again.
- Undug: no file. Nothing of the original rock or its height map is stored anywhere.

## File format 1

Little endian: `VAD`, version byte, CRC-32 of everything after it (xor the version), voxel size (double), check value (8 bytes),
number of chunks (4 bytes), one range-coded stream to the end. The bytes depend only on the data and are the same in both games.

- The stream: chunks sorted by z, y, x. Place as differences; then per sample either "not lowered", "saturated" (-127) or a value.
- A value is guessed from 13 samples already coded (chunks before it included) and the one a distance field's steepness suggests,
  with weights that adapt while coding (one set per kind of the three nearest neighbours). The guess's error is coded with
  adaptive bits chosen by the errors nearby. Plain Deflate of differences is 1.5 to 2.3 times as large.
- Neither position nor value is coded from the original rock, so a file can be read when the rock no longer matches.
- Only + - * /, square root and floor of doubles are used, so that both games agree.
- Check value: sum over the stored chunks of a hash of the original rock's samples. If it differs, there is one warning and the digs
  are used as they are (each sample the lower of rock and dig).
- Positions in a chunk are 16 x 16 x 16; "not lowered" in empty places costs about 0.002 bits.

## When

- Only digs whose picture and colliders are in use are saved.
- Packing is in the background half a second after the last dig, and every 2 s while digging goes on. A save with newer digs
  packs on the main thread (a known limit: up to 0.2 s with 200 digs seconds before). Which samples are lowered is remembered per
  chunk, so only new chunks are compared with the rock; the stream itself is always coded anew.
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

- With a missing, damaged or newer file a craft parked in a tunnel is inside solid rock.
- A save file copied to another game without the folder loads undug.
- Digs that overlap into a sponge have much surface, so they are large: 5000 balls of 2 m in an 80 m rock make 859 kB.

## Why a craft in a tunnel was 11.586 m off (stock)

Stock 1.12 takes a packed asteroid's centre from its collider's mass centre, 11.6 m from the part in a class F, and places the part
so that this centre is on the orbit. After unpacking the centre is `CoMOffset` (0) again, which is what the saved orbit was for. So a
loaded rock was put 11.6 m away from where it had been while its neighbours weren't. `KeepCentre()` sets the body's centre to
`CoMOffset` while the rock is packed. Rechecked in stock: moved 0.002 m in the tunnel on quickload and after both unloaded.

## Measured

Unit test (80 m rock with 0.5 m voxels; 'big': 2 km radius recipe, 1 m voxels; Release, .NET 8):

| | chunks | bytes | Deflate | target | pack first / again | read | put on rock |
|---|---|---|---|---|---|---|---|
| undug | 0 | no file | | no file | | | |
| 50 m tunnel, 100 capsules of 3 m | 32 | 7 199 | 12 095 | 15 KB | 22 / 2 ms | 2 ms | 20 ms |
| room 20 m wide | 36 | 9 740 | 18 587 | | 26 / 3 | 3 | 23 |
| 200 scattered digs of 3 m | 465 | 148 505 | 343 993 | 150 KB | 364 / 44 | 44 | 308 |
| 5000 overlapping digs of 2 m | 674 | 858 585 | 1 304 542 | | 576 / 153 | 156 | 422 |
| 200 m tunnel in a 2 km rock, 4 m | 50 | 8 772 | 15 226 | | 26 / 6 | 6 | 21 |

Memory: 4 KB per chunk for the dug samples as before, 0.6 KB per chunk for the packer, and the packed bytes.

In game, class F, identical in stock and Retooled: cave of 35 chunks and 200 digs of 3 m (361 chunks): 129 946 bytes, hash
1E0810574F6EFC04 in both. Packed first 218 / 207 ms, again 82 / 80, read 79 / 77, put on the rock 135 / 125 (stock / Retooled).
Module node of a dug asteroid: 177 characters. A save right after the last of 200 digs takes 198 / 193 ms, later 8 ms. `OnSave` while
digging goes on: mostly 0.1 to 3 ms, up to 52 / 88 ms. Worst frame in the 60 after a save 13 ms (stock). Worst frame
after a load is shown: 36 to 53 ms at 0.06 s (stock), not compared with a load without the mod. Cleaning looked at 26 saves in 135 ms.

## Open

- **Retooled: the same 11.586 m** when rock and craft both load packed, on loading a save with the active ship outside, and
  on coming back from the space centre. `KeepCentre` sets the centre in every step (150 of 150) and every step something sets it back to
  11.587 before the game reads it, so at unpacking the rock is 11.6 m off. Quickload with the craft in the tunnel was right in run 125226.
  Tried without success: `automaticCenterOfMass = false` together with setting it at execution order -30000 (run 131016). That also made
  the quickload wrong, so it was taken back. Next: find what resets it (mass or collider changes), or move the
  rock back by the change of its centre when it unpacks, before its orbit is taken from its position.
- A save in the half second after digs packs on the main thread, above all if many new chunks were dug.
