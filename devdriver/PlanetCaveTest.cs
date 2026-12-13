using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// Planet recipe volume stage in game: needs the test-only Mun recipe (pqs + tunnels) in the dev GameData. Lands a drill probe
    /// in daylight, then adds at its site a sloping tunnel with an open mouth just east of the craft and a rock arch over a trench to
    /// the north (off-centre subtracted spheres), reloads, pushes the craft through the mouth into the tunnel, checks it rests on the
    /// cave floor under rock, digs there. Shots: volasteroids-cave-mouth/-arch/-inside/-inside-dug.png. Word: planetcave.
    /// </summary>
    public class PlanetCaveTest : PlanetShapeTest
    {
        private bool _end;
        protected override bool Complete => _end;

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(3);
            yield return Guarded(Cave(), "cave");
            _end = true;
        }

        private static ShapeNode Sphere(Double3 c, double r) => new ShapeNode("OP").Add("type", "sphere").Add("combine", "subtract")
            .Add("radius", S(r) + "m").Add("offset", S(c.X) + "m," + S(c.Y) + "m," + S(c.Z) + "m");

        private bool InRock(PlanetTerrain t, Vessel v)
        {
            foreach (Part p in v.parts)
            {
                Double3 l = t.Collision.Local(p.transform.position);
                var b = new SampleBlock(); b.SetPoints(1, l, 0.1); b.X[0] = l.X; b.Y[0] = l.Y; b.Z[0] = l.Z;
                t.Field.EvaluatePoints(b, true);
                if (b.D[0] > 0.3) return true;
            }
            return false;
        }

        private IEnumerator Cave()
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == "Mun");
            if (!Check(PlanetRecipes.For("Mun") != null, "cave: a test recipe for the Mun was loaded")) yield break;
            double lat = 10, lon = SunLon(k, lat, _ => true);
            yield return Place(k, lat, lon, "cave rover", new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank", "VABoreHead" });
            yield return Ready("cave site");
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Shape.HasVolume, "cave: the Mun recipe has a volume stage");
            yield return new WaitForSecondsRealtime(5);
            // site frame in the field's space
            Double3 o = t.Collision.Local(v.CoM), up = o.Normalized;
            Vector3 wn = Vector3.ProjectOnPlane((Vector3)(k.GetWorldSurfacePosition(lat + 0.02, lon, 0) - k.GetWorldSurfacePosition(lat, lon, 0)), (Vector3)(v.CoM - k.position)).normalized;
            Double3 north = (t.Collision.Local(v.CoM + wn * 100) - o).Normalized;
            Double3 east = Double3.Cross(up, north).Normalized;
            Double3 At(Double3 p, double depth) { Double3 d = p.Normalized; return d * (t.Heights.Height(d) - depth); }
            ShapeNode recipe = new ShapeNode(PlanetRecipe.NodeName).Add("name", "cave-site").Add("bodies", "Mun");
            foreach (UrlDir.UrlConfig c in GameDatabase.Instance.GetConfigs(PlanetRecipe.NodeName))
                if (c.config.GetValue("bodies") == "Mun") foreach (ConfigNode n in c.config.GetNodes("OP")) recipe.Add(ConfigNodeAdapter.ToShapeNode(o2(n)));
            // the tunnel: from a mouth 14 m east of the craft, sloping down to the east
            for (int s = 0; s < 9; s++) recipe.Add(Sphere(At(o + east * (14 + 9 * s), 4 + 3.2 * s), 10));
            // the arch: a trench running north-south 50 m west of the craft, its middle (due west) under a rock bridge, so a camera
            // east of the craft looking west sees the bridge side-on across the trench
            for (int s = 0; s <= 12; s++) recipe.Add(Sphere(At(o - east * 50 + north * (5 * (s - 6)), Math.Abs(s - 6) <= 1 ? 11 : 3), 8));
            PlanetRecipes.All.Clear();
            PlanetRecipes.All.Add(PlanetRecipe.Parse(recipe));
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Guid me = v.id;
            yield return Load(me, "cave recipe");
            v = FlightGlobals.ActiveVessel; t = PlanetTerrain.Instance;
            yield return new WaitForSecondsRealtime(6);
            Check(SunElevation(k, v.latitude, v.longitude) > 15, "cave: daylight (sun " + S(Math.Round(SunElevation(k, v.latitude, v.longitude), 1)) + " deg up)");
            Check(!InRock(t, v), "cave: the craft starts outside rock");
            Check(v.Landed && v.srfSpeed < 0.3, "cave: the craft rests outside the mouth (speed " + S(Math.Round(v.srfSpeed, 3)) + ")");
            Vector3 wEast = (Vector3)(t.Collision.WorldPoint(o + east * 10) - t.Collision.WorldPoint(o)).normalized;
            Vector3 wNorth = (Vector3)(t.Collision.WorldPoint(o + north * 10) - t.Collision.WorldPoint(o)).normalized;
            FlightCamera cam = FlightCamera.fetch;
            yield return ShotFacing("cave-mouth", wEast, 0.35f, 30);
            // the mouth is open: a ray down at its middle passes the height-stage ground and hits the pit floor
            Vector3 wUp0 = (Vector3)(v.CoM - k.position).normalized;
            Vector3 above = (Vector3)t.Collision.WorldPoint(At(o + east * 16, -20));
            bool hitMouth = Physics.Raycast(above, -wUp0, out RaycastHit mh, 80, 1 << 15);
            Check(hitMouth && mh.distance > 20 + 8, "cave: the mouth's colliders are open (ray down hits " + (hitMouth ? S(Math.Round(mh.distance - 20, 1)) + " m below the ground" : "nothing") + ")");
            // wedged at rest? the craft's colliders against the terrain colliders it touches (penetration depth, 0 = resting on top)
            {
                float deepest = 0;
                foreach (Part p in v.parts) foreach (Collider col in p.GetComponentsInChildren<Collider>())
                    if (col.enabled && !col.isTrigger)
                        foreach (Collider g in Physics.OverlapSphere(col.bounds.center, col.bounds.extents.magnitude + 0.5f, 1 << 15))
                            if (Physics.ComputePenetration(col, col.transform.position, col.transform.rotation, g, g.transform.position, g.transform.rotation, out Vector3 _, out float d))
                                deepest = Mathf.Max(deepest, d);
                Trace("cave: deepest penetration into the ground at rest " + S(Math.Round(deepest, 3)) + " m");
            }
            // into the tunnel: Kopernicus's Ground material (static friction 0.6, as stock terrain) rightly holds the craft against a
            // gentle push, so place it in the tunnel 44 m east of the site, a third of the way down (its middle, under the roof), and
            // let the righting below drop it onto the floor
            double under = 0;
            Vector3 floorUp = Vector3.up;
            // move it the way stock teleports do (as PlanetDigTest's overhang step): pack the vessel, set position and rotation,
            // unpack a few frames later. Moving the live rigidbodies split the craft's joints (runs 072349, 073021).
            // stock's Collision Enhancer takes the jump for a punch through the ground (run 072655): bypass it around the move
            CollisionEnhancer.bypass = true;
            {
                // the tunnel floor slopes unevenly: sample the floor along the tunnel and take the flattest spot (a tilted craft
                // slid 1.6 m/s after 30 s on a slope: run 074843)
                Vector3 dest = Vector3.zero, tUp = Vector3.up, mid = Vector3.zero;
                float bestSlope = float.MaxValue; double bestE = 44;
                for (double e = 30; e <= 60; e += 2)
                {
                    Double3 sL = At(o + east * e, 4 + 3.2 * (e * 30.0 / 44 / 9));
                    t.Collision.Ensure(sL, t.Collision.NearRange);
                    Vector3 sm = (Vector3)t.Collision.WorldPoint(sL);
                    Vector3 su = (Vector3)((Vector3d)sm - k.position).normalized;
                    if (!Physics.Raycast(sm, -su, out RaycastHit sh0, 30, 1 << 15)) continue;
                    // the normal must hold around the spot too, not only under its middle
                    float slope = Vector3.Angle(sh0.normal, su);
                    foreach (Vector3 dx in new[] { wEast, -wEast, Vector3.Cross(su, wEast).normalized, -Vector3.Cross(su, wEast).normalized })
                        if (Physics.Raycast(sm + dx * 1.2f, -su, out RaycastHit sh1, 30, 1 << 15)) slope = Mathf.Max(slope, Vector3.Angle(sh1.normal, su));
                        else slope = float.MaxValue;
                    if (slope < bestSlope) { bestSlope = slope; bestE = e; mid = sm; tUp = sh0.normal; floorUp = tUp; dest = sh0.point + sh0.normal * 1f; }
                }
                Trace("cave: flattest floor " + S(Math.Round(bestSlope, 1)) + " deg, " + S(bestE) + " m east of the site");
                if (bestSlope >= 10) Trace("cave: WARNING no floor spot under 10 deg");
                Trace("cave: teleport target " + S(Math.Round(Vector3.Distance(dest, mid), 1)) + " m below the tunnel middle");
                // keep it Landed: a packed landed vessel is held at its latitude/longitude/altitude, so set those to the target
                // (Landed = false plus SetWorldVelocity put it on an orbit and it flew off at 1837 m/s: run 073410)
                // hold the unpack: in load range stock unpacks a packed vessel on the next update (run 074034: packed and
                // unpacked 2 ms apart, before the move)
                OrbitPhysicsManager.HoldVesselUnpack(10);
                v.GoOnRails();
                yield return new WaitForFixedUpdate();
                v.SetRotation(Quaternion.FromToRotation(v.rootPart.transform.up, tUp) * v.rootPart.transform.rotation);
                v.SetPosition(dest);
                v.latitude = k.GetLatitude(dest); v.longitude = k.GetLongitude(dest); v.altitude = k.GetAltitude(dest);
                v.srfRelRotation = Quaternion.Inverse(k.bodyTransform.rotation) * v.transform.rotation;
                for (int i = 0; i < 3; i++) yield return new WaitForFixedUpdate();
                CollisionEnhancer.bypass = true;
                v.GoOffRails();
                foreach (Part p in v.parts)
                    if (p.rb != null) { p.rb.velocity = Vector3.zero; p.rb.angularVelocity = Vector3.zero; }
            }
            for (int i = 0; i < 5; i++) yield return new WaitForFixedUpdate();
            CollisionEnhancer.bypass = false;
            { Double3 c = t.Collision.Local(v.CoM); under = t.Heights.Height(c.Normalized) - c.Length; }
            Trace("cave: pushed, CoM " + S(Math.Round(under, 1)) + " m below the height-stage ground, " + S(Math.Round(Double3.Dot(t.Collision.Local(v.CoM) - o, east), 1)) + " m east of the site");
            // the push tumbles the round probe (it rolled on its rim down the sloping floor, drill pointing at the wall: run M6 shot).
            // Stand it back up on the floor, drill down, as a player would land or right a rover, then let the floor hold it.
            {
                Vector3 u0 = floorUp; // the floor normal at the flattest spot
                v.SetRotation(Quaternion.FromToRotation(v.rootPart.transform.up, u0) * v.rootPart.transform.rotation);
                yield return new WaitForFixedUpdate();
                if (Physics.Raycast(v.CoM + u0 * 3, -u0, out RaycastHit fh, 40, 1 << 15))
                {
                    float low = float.MaxValue;
                    foreach (Part p in v.parts) foreach (Collider col in p.GetComponentsInChildren<Collider>())
                        if (col.enabled && !col.isTrigger)
                        {
                            // bounding-box corners: ClosestPoint is unreliable on mesh colliders; this errs high, so the craft drops a little
                            Bounds bb = col.bounds;
                            for (int c = 0; c < 8; c++)
                            {
                                Vector3 q = bb.center + Vector3.Scale(bb.extents, new Vector3((c & 1) == 0 ? -1 : 1, (c & 2) == 0 ? -1 : 1, (c & 4) == 0 ? -1 : 1));
                                low = Mathf.Min(low, Vector3.Dot(q - fh.point, u0));
                            }
                        }
                    if (low < float.MaxValue) v.SetPosition(v.transform.position + u0 * (0.3f - low));
                }
                // hold it upright on the spot for ~2 s of physics frames while the floor contacts settle
                Quaternion hold = v.transform.rotation; Vector3 holdPos = v.transform.position;
                int holdFrames = Mathf.CeilToInt(2f / Time.fixedDeltaTime);
                for (int i = 0; i < holdFrames; i++)
                {
                    v.SetRotation(hold);
                    if (i < holdFrames / 2) v.SetPosition(holdPos);
                    foreach (Part p in v.parts) if (p.rb != null) { p.rb.velocity = Vector3.zero; p.rb.angularVelocity = Vector3.zero; }
                    yield return new WaitForFixedUpdate();
                }
                Trace("cave: righted the craft on the floor");
            }
            // the tunnel floor slopes: wait (bounded) until the craft has actually stopped, not a fixed time
            float end = Time.realtimeSinceStartup + 30;
            float still = 0;
            while (Time.realtimeSinceStartup < end && still < 2)
            {
                still = v.srfSpeed < 0.3 ? still + Time.unscaledDeltaTime : 0;
                yield return null;
            }
            Double3 cc = t.Collision.Local(v.CoM);
            under = t.Heights.Height(cc.Normalized) - cc.Length;
            Vector3 wUp = (Vector3)(v.CoM - k.position).normalized;
            bool down = Physics.Raycast(v.CoM, -wUp, out RaycastHit dh, 30, 1 << 15), roof = Physics.Raycast(v.CoM, wUp, out RaycastHit uh, 60, 1 << 15);
            Trace("cave: rest " + S(Math.Round(under, 1)) + " m under ground, floor " + (down ? S(Math.Round(dh.distance, 2)) : "none") + " m below CoM, roof " + (roof ? S(Math.Round(uh.distance, 2)) : "none") + " m above, speed " + S(Math.Round(v.srfSpeed, 3)) + ", landed " + v.Landed + ", terrainAltitude " + S(Math.Round(v.terrainAltitude, 1)) + " (height-stage " + S(Math.Round(t.Heights.Height(cc.Normalized) - k.Radius, 1)) + ")");
            Check(under > 4, "cave: the craft is inside the tunnel, " + S(Math.Round(under, 1)) + " m under the surface");
            Check(roof && uh.distance < under + 1, "cave: rock colliders over the craft (the roof)");
            Check(down && dh.distance < 4, "cave: a floor collider right under the craft");
            Check(v.srfSpeed < 0.3 && !InRock(t, v), "cave: the craft rests on the cave floor, not in rock");
            Check(Math.Abs(v.terrainAltitude - (t.Heights.Height(cc.Normalized) - k.Radius)) < 2 || v.terrainAltitude < v.altitude, "cave: height queries keep a sane terrain height");
            var lightGo = new GameObject("cave light");
            Light light = lightGo.AddComponent<Light>(); light.type = LightType.Point; light.range = 80; light.intensity = 3; light.color = Color.white;
            lightGo.transform.position = v.CoM + wUp * 2.5f - wEast * 4;
            yield return ShotFacing("cave-inside", wEast, 0.05f, 9);
            Part head = v.parts.FirstOrDefault(p => p.partInfo.name == "VABoreHead");
            if (!Check(head != null, "cave: the drill is still on the craft")) { UnityEngine.Object.Destroy(lightGo); PlanetRecipes.Reload(); yield break; }
            var drill = head.FindModuleImplementing<ModuleAsteroidDigger>();
            CheatOptions.InfiniteElectricity = true;
            drill.StartCutting();
            end = Time.realtimeSinceStartup + 35;
            { float tr = 0; while (Time.realtimeSinceStartup < end && drill.Digs < 50) { if (Time.realtimeSinceStartup > tr) { tr = Time.realtimeSinceStartup + 5; Trace("cave: digging, status '" + drill.status + "', tilt " + S(Math.Round(Vector3.Angle(v.rootPart.transform.up, (Vector3)(v.CoM - k.position).normalized), 1)) + " deg, head tilt " + S(Math.Round(Vector3.Angle(-head.transform.up, -(Vector3)(v.CoM - k.position).normalized), 1)) + " deg"); } yield return null; } }
            drill.StopCutting();
            // the surface takes queued digs into the field on its own worker: wait (bounded) for them to land
            end = Time.realtimeSinceStartup + 15;
            while (Time.realtimeSinceStartup < end && (t.Field.Edits.IsEmpty || t.Surface.Busy)) yield return null;
            Trace("cave: drill status '" + drill.status + "', cuts " + drill.Digs + ", ground digs " + PlanetDigs.Digs + ", surface digs " + t.Surface.Digs + ", busy " + t.Surface.Busy + ", edits empty " + t.Field.Edits.IsEmpty + ", same terrain " + (t == PlanetTerrain.Instance));
            Check(drill.Digs > 5 && !t.Field.Edits.IsEmpty, "cave: the drill dug the cave floor (" + drill.Digs + " cuts)");
            Check(!InRock(t, v), "cave: still not in rock after the dig");
            {
                // the dug spot from above the floor, in the tunnel's open air: the craft sat on it, so its parts are hidden for the
                // shot. FlightCamera's orbit frame turns over in the tunnel, so the camera is placed by hand (FlightCamera paused),
                // a few metres up and back along the tunnel, looking down at the floor under the drill head.
                Vector3 up2 = (Vector3)(v.CoM - k.position).normalized;
                bool roof2 = Physics.Raycast(v.CoM, up2, out RaycastHit rh, 60, 1 << 15);
                Vector3 hp = head.transform.position;
                Vector3 spot = Physics.Raycast(hp + up2 * 0.5f, -up2, out RaycastHit sh, 10, 1 << 15) ? sh.point : hp - up2;
                float lift = Mathf.Clamp((roof2 ? Vector3.Dot(rh.point - spot, up2) : 8) - 1.5f, 2, 3);
                Vector3 back = Vector3.ProjectOnPlane(-wEast, up2).normalized;
                Vector3 side = Vector3.Cross(up2, back).normalized;
                // stay in the tunnel: back along it from above the spot, stopping 1 m short of any wall, at most 3 m
                Vector3 overSpot = spot + up2 * lift;
                float backD = Physics.Raycast(overSpot, back, out RaycastHit bh, 4f, 1 << 15) ? Mathf.Clamp(bh.distance - 1f, 0.3f, 3f) : 3f;
                Vector3 eye = overSpot + back * backD;
                bool clear = !Physics.Linecast(eye, spot + up2 * 0.3f, 1 << 15);
                // a low light from the side: the near wall of the hole in shadow, the far wall lit
                float sideD = Physics.Raycast(spot + up2 * 0.8f, side, out RaycastHit lh, 4f, 1 << 15) ? Mathf.Clamp(lh.distance - 0.5f, 0.5f, 3f) : 3f;
                lightGo.transform.position = spot + up2 * 0.8f + side * sideD;
                light.intensity = 4; light.range = 25; light.shadows = LightShadows.Hard;
                var hidden = new List<Renderer>();
                foreach (Part p in v.parts) foreach (Renderer r in p.GetComponentsInChildren<Renderer>()) if (r.enabled) { r.enabled = false; hidden.Add(r); }
                FlightCamera fc = FlightCamera.fetch;
                fc.enabled = false;
                fc.transform.position = eye;
                fc.transform.rotation = Quaternion.LookRotation(spot - eye, up2);
                Trace("cave: dug-spot shot, roof " + (roof2 ? S(Math.Round(rh.distance, 2)) : "none") + " m above the craft, camera " + S(Math.Round(lift, 2)) + " m above the floor, " + S(Math.Round(backD, 2)) + " m back, light " + S(Math.Round(sideD, 2)) + " m aside, line of sight clear " + clear);
                GameEvents.onHideUI.Fire();
                yield return new WaitForSecondsRealtime(2);
                ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-cave-inside-dug.png");
                yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
                GameEvents.onShowUI.Fire();
                fc.enabled = true;
                foreach (Renderer r in hidden) if (r != null) r.enabled = true;
            }
            UnityEngine.Object.Destroy(lightGo);
            PlanetRecipes.Reload();
        }

        // the shown pieces at the mouth, as drawn and rebuilt fresh, with each vertex's density, for replay (mouth-dump.txt)
        private void DumpMouth(PlanetTerrain t, Double3 mouth)
        {
            var sb = new System.Text.StringBuilder();
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            DensityField f = t.Field;
            sb.AppendLine("mouth " + mouth.X.ToString("R", inv) + " " + mouth.Y.ToString("R", inv) + " " + mouth.Z.ToString("R", inv) + " voxel " + f.VoxelSize);
            // for replay: the resolved recipe, and the ground (the height stage) on a 0.25 m tangent grid of +-40 m around the mouth
            void Node(ShapeNode n, string ind) { sb.AppendLine(ind + "node " + n.Name); foreach (var kv in n.Values) sb.AppendLine(ind + " " + kv.Key + " = " + kv.Value); foreach (ShapeNode c in n.Nodes) Node(c, ind + " "); sb.AppendLine(ind + "end"); }
            Node(t.Shape.Resolved, "");
            Double3 up = mouth.Normalized, ax = Double3.Cross(up, new Double3(0, 0, 1)).Normalized, ay = Double3.Cross(up, ax);
            sb.AppendLine("frame " + string.Join(" ", new[] { ax.X, ax.Y, ax.Z, ay.X, ay.Y, ay.Z }.Select(x => x.ToString("R", inv))) + " min " + t.Stack.Min.ToString("R", inv) + " max " + t.Stack.Max.ToString("R", inv) + " plain " + t.Heights.IsPlain + " cells " + t.Stack.StockGridCells);
            for (int j = -160; j <= 160; j++)
            {
                sb.Append("h");
                for (int i = -160; i <= 160; i++) sb.Append(' ').Append(t.Stack.Height(mouth + ax * (i * 0.25) + ay * (j * 0.25)).ToString("R", inv));
                sb.AppendLine();
            }
            var lod = new LodSurface { Field = f, LowestRadius = t.Heights.Min, HighestRadius = t.Shape.MaxHeight, OriginStep = 1000 };
            var mesher = new LodMesher();
            foreach (var (key, mesh, origin) in t.Surface.ShownMeshes())
            {
                double size = f.ChunkSize * (1 << key.Level);
                var cen = new Double3((key.Coord.X + 0.5) * size, (key.Coord.Y + 0.5) * size, (key.Coord.Z + 0.5) * size);
                if ((cen - mouth).Length > 30 + size) continue;
                var c = new ChunkCoord(key.Coord.X, key.Coord.Y, key.Coord.Z);
                sb.AppendLine("piece " + key.Coord.X + " " + key.Coord.Y + " " + key.Coord.Z + " " + key.Coarser + " " + key.Finer + " level " + key.Level + " volume " + f.HasVolumeNear(key.Level, c) + " edits " + f.HasEditsNear(key.Level, c));
                Vector3[] vs = mesh.vertices;
                var blk = new SampleBlock();
                foreach (Vector3 vv in vs)
                {
                    var q = new Double3(origin.x + vv.x, origin.y + vv.y, origin.z + vv.z);
                    blk.SetPoints(1, q, 0.1); blk.X[0] = q.X; blk.Y[0] = q.Y; blk.Z[0] = q.Z; f.EvaluatePoints(blk, true);
                    sb.AppendLine("v " + q.X.ToString("R", inv) + " " + q.Y.ToString("R", inv) + " " + q.Z.ToString("R", inv) + " " + blk.D[0].ToString("R", inv) + " " + t.Heights.Height(q).ToString("R", inv));
                }
                int[] tr = mesh.triangles; sb.Append("t"); foreach (int i in tr) sb.Append(' ').Append(i); sb.AppendLine();
                LodMesh fresh = mesher.Build(lod, key);
                sb.AppendLine("fresh " + (fresh == null ? 0 : fresh.VertexCount));
                if (fresh != null) for (int i = 0; i < fresh.VertexCount; i++)
                {
                    var q = fresh.Origin + new Double3(fresh.Positions[3 * i], fresh.Positions[3 * i + 1], fresh.Positions[3 * i + 2]);
                    blk.SetPoints(1, q, 0.1); blk.X[0] = q.X; blk.Y[0] = q.Y; blk.Z[0] = q.Z; f.EvaluatePoints(blk, true);
                    sb.AppendLine("f " + q.X.ToString("R", inv) + " " + q.Y.ToString("R", inv) + " " + q.Z.ToString("R", inv) + " " + blk.D[0].ToString("R", inv));
                }
            }
            System.IO.File.WriteAllText(KSPUtil.ApplicationRootPath + "volasteroids-mouth-dump.txt", sb.ToString());
            Trace("cave: mouth dump written");
        }

        private static ConfigNode o2(ConfigNode n) => n;

        // camera behind the craft looking along a world direction
        private IEnumerator ShotFacing(string name, Vector3 look, float pitch, float dist)
        {
            FlightCamera cam = FlightCamera.fetch;
            Vector3 up = (Vector3)(FlightGlobals.ActiveVessel.CoM - FlightGlobals.ActiveVessel.mainBody.position).normalized;
            Quaternion frame = cam.transform.parent != null ? cam.transform.parent.rotation : Quaternion.identity;
            Vector3 lf = Quaternion.Inverse(frame) * Vector3.ProjectOnPlane(look, up).normalized;
            yield return Shot(name, pitch, Mathf.Atan2(lf.x, lf.z), dist);
        }
    }
}
