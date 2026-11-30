# Mass, ore and balance

- **Volume.** A sample counts as rock in proportion to its density, from half a voxel outside to half a voxel inside. Every part of the edit
  tree remembers how much it took (`DugVolume`), so after a dig only the changed chunks are added up. The sum depends on the edits alone:
  nothing accumulates, and each load counts again from nothing. The share is taken of the field's own original volume
  (`RockMoments.Of`), not of stock's `volume`. Counting runs in the background.
- **Mass and ore.** When a dig is shown, `currentMassVal` and `massThresholdVal` are multiplied by (share after / share before); digs that were
  never shown change nothing. Stock's module passes the mass on. Abundances and added ore modules aren't touched.
- **Saves.** The game's values already include the digs, so loading changes neither. If a dig file is missing, the rock looks undug but keeps
  its mass. Digs saved by builds before this one keep the mass they were saved with. Saved besides: `startMass`, `centreOfMass`.
- **Starting mass.** A recipe other than `stock` multiplies both values once by its volume against the stock shape's. Rocks that already have a
  mass in the save, or were opened by an earlier build, keep theirs.
- **Dug away.** At least 0.001 of the rock's mass stays, so the limit never gets to zero (the game would choose a new one).
- **Centre and inertia.** Both are always those of the remaining rock, dug or not; stock's centre isn't used. A rock that never had one gets it
  at once while it loads, before physics; if a craft is attached or near, and after each dig, the centre goes there by at most 0.5 m/s and only
  with physics. Inertia follows within seconds. The velocity is set
  so that no point of the rock changes its own. The centre on the way is saved and set again before `OnStart` ends.

Measured (class F): ball of 10 m, expected share 0.971690, got 0.971672; ore and mass exact to 1e-9 of that. Against a dense count after 200
digs the removed volume is 0.8 % off, the rest 0.3 %, the centre 6 cm. Moving the centre by 0.55 m: relative speed changes by
at most 1.3e-5 m/s in a step, a craft inside moves 3 to 4 mm, an attached part 0.3 mm. Two loads: the same numbers.
Stock drill, Retooled: 1 t of ore, then 0.98630199 t after a dig with factor 0.98630199; stops at the limit.

Open:
- The drill check was never run to its end on stock KSP: in both its runs the test's own drill set-up was wrong (no stack node, then not
  deployed). The corrected test passed on Retooled.
- In game untested: recipe starting mass, a spinning rock, craft clawed by a real claw, digs taken back, saves moved between the games.
