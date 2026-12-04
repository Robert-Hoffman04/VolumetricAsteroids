# Giant recipes handoff (all giant classes, true-size R/V stress)
Change: `classes = giant` in a shape recipe matches every class after E (ShapeRecipe.AllGiants/IsGiant); explicit lists still work. DresGiants.cfg uses it.
A giant's stock-mesh vertices are now scaled to the class radius, so even the "stock" recipe builds at class size (it used to take the prefab mesh's absolute heights: R 2.3 km).
`render stress` now spawns beyond the load range (far view must show first), then moves the rock in; checks recipe + extent in [0.6*Rmin, 1.5*Rmax] and mass = volume x 0.03 (5%).
Runs: stock runs/20261204-011907-stock (far view ok both; then a test bug, Sunny() before load, NRE; retry used up). Retooled runs/20261204-012216-retooled PASS 15/15.
Retooled numbers: R dresGiantElongated, extent 28127 m (radius 14356-23927), build 3.0 s (bg 1.5 s), 281 pieces, 150192 tris; mass 3.42e11 t.
V dresGiantRidged, extent 231688 m (radius 110772-184620), build 4.2 s (bg 2.0 s), 625 pieces, 345484 tris; mass 4.31e14 t.
Far view before load: R 7940 tris built 99 ms, V 14172 tris 97 ms. Peak KSP RSS 3.4 GB, min avail 18.3 GB, disk 24.2 GB; guard never tripped.
Open: rigidbody mass clamps at 1.0e9 t (Unity limit) vs real 3e11/4e14; float vs double vertex placement 1.3 mm (R) / 10.5 mm (V); jitter 8.7 / 31.4 mm;
contact R ended 0.68 m inside the surface point, V fine (0.45 m min). ViewOf passes no stock mesh, so a giant whose only recipe is "stock" (no giant recipe for its body) would fail the far view.
Stock game run of the fixed test still owed.
