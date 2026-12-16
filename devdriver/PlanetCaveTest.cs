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
    /// cave floor under rock, digs there. Shots: volasteroids-cave-mouth/-arch/-inside/-inside-dug(-noshadows/-nocast).png; the inside shots are judged by pixels (sky or black on rock, blown out). Word: planetcave.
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
            ScatterStats("cave-mouth");
            // only with Parallax Continued installed (the plain run has no Parallax scatter to look for)
            if (AssemblyLoader.loadedAssemblies.Any(x => x.assembly.GetType("Parallax.ConfigLoader", false) != null))
                Check(LastPlxQuads > 0 && LastStandIns > 0, "cave: Parallax scatter has quads near the mouth (" + LastPlxQuads + " Parallax, " + LastStandIns + " stand-in)");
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
            Light light = lightGo.AddComponent<Light>(); light.type = LightType.Point; light.range = 40; light.intensity = 1.2f; light.color = Color.white;
            lightGo.transform.position = v.CoM + wUp * 2.5f - wEast * 4;
            {
                // placed by hand in the tunnel's open air (FlightCamera's orbit put it in the sloping floor: sky through the rock):
                // up off the floor, back along the tunnel, short of the walls, looking at the craft
                Vector3 back = Vector3.ProjectOnPlane(-wEast, wUp).normalized;
                Vector3 from = v.CoM + wUp * 1.5f;
                float bd = Physics.Raycast(from, back, out RaycastHit bh, 9f, 1 << 15) ? Mathf.Max(bh.distance - 1f, 2f) : 8f;
                Vector3 eye = from + back * bd;
                if (Physics.Raycast(eye, -wUp, out RaycastHit fh, 10f, 1 << 15) && fh.distance < 1.5f) eye += wUp * (1.5f - fh.distance);
                // comparison: the test's own point light (range 40) lights far more under Deferred than in forward rendering,
                // stock parts included; judged shots use a stock lamp's light (what players carry), aimed at the craft
                yield return HandShot("cave-inside-testlight", eye, v.CoM, wUp, false);
                Light stock = null;
                foreach (string pn in new[] { "spotLight1", "spotLight2", "spotLight3", "domeLight1", "groundLight1", "groundLight2" })
                {
                    AvailablePart ap = PartLoader.getPartInfoByName(pn);
                    stock = ap?.partPrefab?.GetComponentsInChildren<Light>(true).FirstOrDefault();
                    if (stock != null) { Trace("cave: stock lamp " + pn + " light " + stock.type + " intensity " + S(stock.intensity) + " range " + S(stock.range) + " spot " + S(stock.spotAngle)); break; }
                }
                if (Check(stock != null, "cave: a stock lamp part's light found"))
                {
                    light.type = stock.type; light.intensity = stock.intensity; light.range = stock.range; light.spotAngle = stock.spotAngle; light.color = stock.color;
                    lightGo.transform.position = eye + wUp * 0.5f;
                    lightGo.transform.rotation = Quaternion.LookRotation(v.CoM - lightGo.transform.position, wUp);
                }
                Trace("cave: rendering path " + FlightCamera.fetch.mainCamera.actualRenderingPath);
                yield return HandShot("cave-inside", eye, v.CoM, wUp, true);
                light.type = LightType.Point; light.range = 40; light.intensity = 1.2f; light.color = Color.white;
                lightGo.transform.position = v.CoM + wUp * 2.5f - wEast * 4;
                Check(LastFloorDark < 0.02f, "cave: no hard dark patches on the cave floor (" + S(Math.Round(LastFloorDark * 100, 1)) + "% dark)");
                ScatterStats("cave-inside");
            }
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
                light.intensity = 1.5f; light.range = 25; light.shadows = LightShadows.Hard;
                var hidden = new List<Renderer>();
                foreach (Part p in v.parts) foreach (Renderer r in p.GetComponentsInChildren<Renderer>()) if (r.enabled) { r.enabled = false; hidden.Add(r); }
                FlightCamera fc = FlightCamera.fetch;
                fc.enabled = false;
                fc.transform.position = eye;
                fc.transform.rotation = Quaternion.LookRotation(spot - eye, up2);
                Trace("cave: dug-spot shot, roof " + (roof2 ? S(Math.Round(rh.distance, 2)) : "none") + " m above the craft, camera " + S(Math.Round(lift, 2)) + " m above the floor, " + S(Math.Round(backD, 2)) + " m back, light " + S(Math.Round(sideD, 2)) + " m aside, line of sight clear " + clear);
                fc.enabled = true;
                yield return HandShot("cave-inside-dug", eye, spot, up2, true);
                Check(LastDark < 0.02f, "cave: no hard dark patches on the dug spot (" + S(Math.Round(LastDark * 100, 1)) + "% dark)");
                // diagnosis: the same without the lamp's shadows, and with the ground casting none
                light.shadows = LightShadows.None;
                yield return HandShot("cave-inside-dug-noshadows", eye, spot, up2, false);
                light.shadows = LightShadows.Hard;
                var casts = new List<Renderer>();
                foreach (Renderer r in t.Surface.GetComponentsInChildren<Renderer>()) if (r.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.Off) { r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; casts.Add(r); }
                yield return HandShot("cave-inside-dug-nocast", eye, spot, up2, false);
                foreach (Renderer r in casts) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On;
                Light sun = FindObjectsOfType<Light>().Where(l => l.type == LightType.Directional && l.enabled).OrderByDescending(l => l.intensity).FirstOrDefault();
                if (sun != null)
                {
                    LightShadows was = sun.shadows;
                    sun.shadows = LightShadows.None;
                    yield return HandShot("cave-inside-dug-sunnoshadow", eye, spot, up2, false);
                    sun.shadows = was; sun.enabled = false;
                    yield return HandShot("cave-inside-dug-sunoff", eye, spot, up2, false);
                    sun.enabled = true;
                    Trace("cave: sun " + sun.name + " intensity " + S(sun.intensity) + " shadows " + was + ", shadow distance " + S(QualitySettings.shadowDistance) + ", rendering path " + FlightCamera.fetch.mainCamera.actualRenderingPath);
                }
                {
                    Material stock = t.Body.pqsController.surfaceMaterial;
                    var swapped = new List<(Renderer, Material[])>();
                    foreach (Renderer r in t.Surface.GetComponentsInChildren<Renderer>()) if (r.sharedMaterial != null && r.sharedMaterial.shader.name.Contains("Parallax")) { swapped.Add((r, r.sharedMaterials)); r.sharedMaterial = stock; }
                    Trace("cave: stock material " + (stock != null ? stock.shader.name : "none") + " on " + swapped.Count + " pieces for the -stockmat shot");
                    yield return HandShot("cave-inside-dug-stockmat", eye, spot, up2, false);
                    foreach (var (r, m) in swapped) if (r != null) r.sharedMaterials = m;
                }
                {
                    // which of Parallax's inputs makes the hard dark patches: each keyword off, displacement off, one material for all
                    // pieces, the local sun off, flat vertex colours (shared materials: restored after each shot)
                    var plx = new List<(Renderer R, Material[] M)>();
                    foreach (Renderer r in t.Surface.GetComponentsInChildren<Renderer>()) if (r.sharedMaterial != null && r.sharedMaterial.shader.name.Contains("Parallax")) plx.Add((r, r.sharedMaterials));
                    var mats = plx.Select(x => x.R.sharedMaterial).Distinct().ToList();
                    foreach (Material m in mats)
                    {
                        var names = new List<string>();
                        for (int i = 0; i < m.shader.GetPropertyCount(); i++) { string pn = m.shader.GetPropertyName(i); var ty = m.shader.GetPropertyType(i); names.Add(pn + (ty == UnityEngine.Rendering.ShaderPropertyType.Float || ty == UnityEngine.Rendering.ShaderPropertyType.Range ? "=" + S(m.GetFloat(pn)) : "")); }
                        Trace("cave: parallax material " + m.name + " (" + plx.Count(x => x.R.sharedMaterial == m) + " pieces) keywords [" + string.Join(" ", m.shaderKeywords) + "] props " + string.Join(" ", names));
                    }
                    IEnumerator Kw(string kw)
                    {
                        var had = mats.Where(m => m.IsKeywordEnabled(kw)).ToList();
                        foreach (Material m in had) m.DisableKeyword(kw);
                        yield return HandShot("cave-inside-dug-no" + kw.ToLowerInvariant(), eye, spot, up2, false);
                        foreach (Material m in had) m.EnableKeyword(kw);
                    }
                    yield return Kw("ADVANCED_BLENDING");
                    yield return Kw("AMBIENT_OCCLUSION");
                    {
                        var was = mats.Where(m => m.HasProperty("_DisplacementScale")).Select(m => (m, m.GetFloat("_DisplacementScale"))).ToList();
                        foreach (var (m, _) in was) m.SetFloat("_DisplacementScale", 0);
                        yield return HandShot("cave-inside-dug-nodisp", eye, spot, up2, false);
                        foreach (var (m, f) in was) m.SetFloat("_DisplacementScale", f);
                    }
                    Material full = mats.FirstOrDefault(m => m.IsKeywordEnabled("PARALLAX_FULL"));
                    if (full != null)
                    {
                        foreach (var (r, _) in plx) r.sharedMaterial = full;
                        yield return HandShot("cave-inside-dug-allfull", eye, spot, up2, false);
                        foreach (var (r, m) in plx) if (r != null) r.sharedMaterials = m;
                    }
                    Light local = FindObjectsOfType<Light>().FirstOrDefault(l => l.type == LightType.Directional && l.enabled && l.name == "SunLight");
                    if (local != null)
                    {
                        local.enabled = false;
                        yield return HandShot("cave-inside-dug-localsunoff", eye, spot, up2, false);
                        local.enabled = true;
                    }
                    else Trace("cave: no local SunLight");
                    var cols = new List<(Mesh, Color[])>();
                    foreach (var (key, mesh, origin) in t.Surface.ShownMeshes()) { Color[] c = mesh.colors; if (c == null || c.Length == 0) continue; cols.Add((mesh, c)); var avg = new Color(c.Average(x => x.r), c.Average(x => x.g), c.Average(x => x.b), c.Average(x => x.a)); mesh.colors = Enumerable.Repeat(avg, c.Length).ToArray(); }
                    yield return HandShot("cave-inside-dug-flatcolour", eye, spot, up2, false);
                    foreach (var (mesh, c) in cols) if (mesh != null) mesh.colors = c;
                    // what draws at the spot: every renderer whose bounds reach it; then the shot with only the surface's own pieces
                    var near = FindObjectsOfType<Renderer>().Where(r => r.enabled && r.gameObject.activeInHierarchy && r.bounds.SqrDistance(spot) < 4f).ToList();
                    string Path(Transform x) => x == null ? "" : Path(x.parent) + "/" + x.name;
                    foreach (Renderer r in near.Take(40)) Trace("cave: at spot " + Path(r.transform) + " layer " + r.gameObject.layer + " mats " + string.Join(",", r.sharedMaterials.Select(m => m == null ? "null" : m.name + ":" + m.shader.name + ":q" + m.renderQueue)) + " mesh " + (r.GetComponent<MeshFilter>()?.sharedMesh?.name ?? "-") + " subs " + (r.GetComponent<MeshFilter>()?.sharedMesh?.subMeshCount ?? 0));
                    Trace("cave: " + near.Count + " renderers reach the spot");
                    var off = near.Where(r => !(r.transform.IsChildOf(t.Surface.transform) && r.name != "buried")).ToList();
                    foreach (Renderer r in off) r.enabled = false;
                    yield return HandShot("cave-inside-dug-onlysurface", eye, spot, up2, false);
                    foreach (Renderer r in off) if (r != null) r.enabled = true;
                    var bur = t.Surface.GetComponentsInChildren<Renderer>().Where(r => r.enabled && r.name == "buried").ToList();
                    foreach (Renderer r in bur) r.enabled = false;
                    yield return HandShot("cave-inside-dug-noburied", eye, spot, up2, false);
                    foreach (Renderer r in bur) if (r != null) r.enabled = true;
                }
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

        // camera placed by hand (FlightCamera paused) at eye looking at target; with check, the shot is judged: rays from the camera
        // through a grid of pixels that hit rock within 150 m must not show the sky (black) there, and the picture must not be
        // blown out to white
        private IEnumerator HandShot(string name, Vector3 eye, Vector3 target, Vector3 up, bool check)
        {
            FlightCamera fc = FlightCamera.fetch;
            fc.enabled = false;
            fc.transform.position = eye;
            fc.transform.rotation = Quaternion.LookRotation(target - eye, up);
            GameEvents.onHideUI.Fire();
            yield return new WaitForSecondsRealtime(2);
            float quiet = Time.realtimeSinceStartup + 20;
            while (PlanetTerrain.Instance.Surface.Busy && Time.realtimeSinceStartup < quiet) yield return null;
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".png");
            yield return null;
            yield return new WaitForEndOfFrame();
            Texture2D tex = ScreenCapture.CaptureScreenshotAsTexture();
            Camera c = fc.mainCamera;
            int rock = 0, sky = 0, white = 0, all = 0;
            for (int gy = 1; gy < 24; gy++) for (int gx = 1; gx < 32; gx++)
            {
                int px = gx * tex.width / 32, py = gy * tex.height / 24;
                Color col = tex.GetPixel(px, py);
                all++;
                if (col.r > 0.97f && col.g > 0.97f && col.b > 0.97f) white++;
                if (!Physics.Raycast(c.ScreenPointToRay(new Vector3(px, py, 0)), 150, 1 << 15)) continue;
                rock++;
                if (col.r + col.g + col.b < 0.04f) sky++;
            }
            {
                // hard dark patches: on a 96x72 grid, the share of pixels much darker than the median, and the share of neighbour
                // steps bigger than a third of the median (hard edges)
                const int W = 96, H = 72;
                var L = new float[W * H];
                for (int gy = 0; gy < H; gy++) for (int gx = 0; gx < W; gx++) { Color col = tex.GetPixel((gx * 2 + 1) * tex.width / (W * 2), (gy * 2 + 1) * tex.height / (H * 2)); L[gy * W + gx] = 0.2126f * col.r + 0.7152f * col.g + 0.0722f * col.b; }
                var sorted = (float[])L.Clone(); Array.Sort(sorted); float med = Mathf.Max(sorted[sorted.Length / 2], 1e-3f);
                int dark = 0, edges = 0, pairs = 0;
                for (int gy = 0; gy < H; gy++) for (int gx = 0; gx < W; gx++)
                {
                    float l = L[gy * W + gx];
                    if (l < med * 0.5f) dark++;
                    if (gx + 1 < W) { pairs++; if (Mathf.Abs(L[gy * W + gx + 1] - l) > med / 3) edges++; }
                    if (gy + 1 < H) { pairs++; if (Mathf.Abs(L[(gy + 1) * W + gx] - l) > med / 3) edges++; }
                }
                LastDark = (float)dark / L.Length; LastEdges = (float)edges / pairs;
                {
                    // the floor band (bottom 22% of the picture: below the craft in the cave-inside shot), against its own median
                    int rows = H * 22 / 100; var band = new float[rows * W]; Array.Copy(L, band, band.Length);
                    var bs = (float[])band.Clone(); Array.Sort(bs); float bm = Mathf.Max(bs[bs.Length / 2], 1e-3f);
                    LastFloorDark = (float)band.Count(x => x < bm * 0.5f) / band.Length;
                    Trace(name + ": floor band dark (<half its median) " + S(Math.Round(LastFloorDark * 100, 1)) + "%");
                }
                Trace(name + ": median luminance " + S(Math.Round(med, 3)) + ", dark (<half median) " + S(Math.Round(LastDark * 100, 1)) + "%, hard steps " + S(Math.Round(LastEdges * 100, 1)) + "%");
            }
            UnityEngine.Object.Destroy(tex);
            GameEvents.onShowUI.Fire();
            fc.enabled = true;
            float skyF = rock > 0 ? (float)sky / rock : 0, whiteF = (float)white / all;
            Trace(name + ": camera " + S(Math.Round((eye - target).magnitude, 1)) + " m from its target, in rock " + InRockAt(eye) + ", rock in " + rock + "/" + all + " grid pixels, black on rock " + S(Math.Round(skyF * 100, 1)) + "%, blown white " + S(Math.Round(whiteF * 100, 1)) + "%");
            if (!check) yield break;
            Check(!InRockAt(eye), name + ": the camera is in open air");
            Check(skyF < 0.1f, name + ": no sky or black holes where rock is (" + S(Math.Round(skyF * 100, 1)) + "% of rock pixels black)");
            Check(whiteF < 0.1f, name + ": not blown out (" + S(Math.Round(whiteF * 100, 1)) + "% pure white)");
        }

        private float LastDark, LastEdges, LastFloorDark;
        private int LastPlxQuads, LastStandIns;

        private static bool InRockAt(Vector3 world) { PlanetTerrain t = PlanetTerrain.Instance; return t.Field.Evaluate(t.Collision.Local(world)) > 0; }

        // Parallax scatter: its quads and each active renderer's instance counts (ScatterRenderer.LogStats to the log)
        private void ScatterStats(string what)
        {
            try
            {
                Type sm = AssemblyLoader.loadedAssemblies.Select(a => a.assembly.GetType("Parallax.ScatterManager", false)).FirstOrDefault(x => x != null);
                if (sm == null) { Trace(what + ": no Parallax scatter"); return; }
                Type sc = sm.Assembly.GetType("Parallax.ScatterComponent");
                var quads = sc?.GetField("scatterQuadData")?.GetValue(null) as IDictionary;
                object inst = sm.GetField("Instance")?.GetValue(null);
                var act = inst != null ? sm.GetField("activeScatterRenderers")?.GetValue(inst) as IList : null;
                LastPlxQuads = quads?.Count ?? -1;
                LastStandIns = PlanetTerrain.Instance.Scatter != null ? ((typeof(PlanetScatter).GetField("_quads", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(PlanetTerrain.Instance.Scatter) as ICollection)?.Count ?? -1) : -1;
                if (act != null && act.Count > 0)
                {
                    object r0 = act[0];
                    Trace(what + ": renderer fields " + string.Join(" ", r0.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Select(f => f.Name + ":" + f.FieldType.Name)));
                }
                Trace(what + ": Parallax scatter quads " + (quads?.Count ?? -1) + ", active renderers " + (act?.Count ?? -1));
                PlanetScatter ps = PlanetTerrain.Instance.Scatter;
                if (ps == null) Trace(what + ": no PlanetScatter");
                else
                {
                    var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                    string F(string n) { object x = typeof(PlanetScatter).GetField(n, bf)?.GetValue(ps); return x is ICollection c ? c.Count.ToString() : x?.ToString() ?? "null"; }
                    Trace(what + ": stand-in quads " + F("_quads") + ", max level " + F("_maxLevelQuads") + ", pending " + F("_pending") + ", plx " + F("_plx") + ", minSub " + F("_minSub") + ", range " + F("_maxRange") + ", planned " + F("_planned"));
                }
                if (act != null) foreach (object r in act) r.GetType().GetMethod("LogStats")?.Invoke(r, null);
            }
            catch (Exception e) { Trace(what + ": scatter stats failed " + e.Message); }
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
