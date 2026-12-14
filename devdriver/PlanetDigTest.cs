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
    /// Digging a replaced planet: a probe with batteries and the bore head, landed upright on Kerbin grass, cuts into the ground.
    /// Checks the drill's cuts, the colliders and the height query at the hole, then saves (the .sfs names a dig file) and loads
    /// again (hole in heights and colliders). Shots: volasteroids-dig-before/-hole/-reload.png. Word: planetdig.
    /// </summary>
    public class PlanetDigTest : DevTest
    {
        public string BodyName;
        private bool _done;
        protected override bool Complete => _done;

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(3);
            if ("overhang".Equals(BodyName, StringComparison.OrdinalIgnoreCase)) yield return Guarded(Overhang(), "overhang");
            else if ("ocean".Equals(BodyName, StringComparison.OrdinalIgnoreCase)) yield return Guarded(OceanShot(), "ocean");
            else if ("eva".Equals(BodyName, StringComparison.OrdinalIgnoreCase)) yield return Guarded(EvaTools(), "eva");
            else yield return Guarded(Dig(), "dig");
            _done = true;
        }

        private IEnumerator Ready(string what)
        {
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed
                && (!Settings.Planets || PlanetTerrain.Instance != null && PlanetTerrain.Instance.ShownAt >= 0), 240, what + " flight ready");
            yield return new WaitForSecondsRealtime(3);
        }

        private string Under(Vessel v)
        {
            Vector3 up = (v.CoMD - v.mainBody.position).normalized;
            if (!Physics.Raycast(v.CoMD + up * 2, -up, out RaycastHit hit, 50, 1 << 15)) return "nothing";
            return hit.collider.name + " (" + S(Math.Round(hit.distance - 2, 2)) + " m below the centre of mass)";
        }

        private static string Contacts(Vessel v, CelestialBody k)
        {
            var sb = new System.Text.StringBuilder();
            foreach (Part p in v.parts)
            {
                sb.Append(" [" + p.partInfo.name + ":");
                foreach (Collider c in p.currentCollisions.Keys)
                {
                    if (c == null) continue;
                    Vector3 up = (c.bounds.center - k.position).normalized;
                    sb.Append(" " + c.name + "/" + c.GetType().Name + "/L" + c.gameObject.layer + "/id" + c.GetInstanceID() + (c.enabled && c.gameObject.activeInHierarchy ? "" : "/OFF")
                        + " top " + S(Math.Round(Vector3.Dot(c.bounds.max - p.transform.position, up), 2)));
                }
                sb.Append("]");
            }
            return sb.ToString();
        }

        private static string Profile(Part dp, CelestialBody k, PlanetTerrain t)
        {
            var sb = new System.Text.StringBuilder();
            Vector3 o = dp.transform.position, up = (o - k.position).normalized;
            Vector3 s1 = Vector3.Cross(up, Vector3.Cross(up, Vector3.up).normalized + 0.0001f * Vector3.right).normalized, s2 = Vector3.Cross(up, s1);
            foreach (float r in new[] { 0f, 1f, 2f, 2.4f, 2.7f, 3.2f, 3.8f, 4.5f })
                for (int a = 0; a < 4; a++)
                {
                    Vector3 side = (a == 0 ? s1 : a == 1 ? s2 : a == 2 ? -s1 : -s2) * r, from = o + side + up * 5;
                    string col = "-";
                    foreach (RaycastHit h in Physics.RaycastAll(from, -up, 30, 1 << 15)) { double d = Math.Round(h.distance - 5, 2); col = col == "-" ? S(d) : col + "|" + S(d); }
                    string fld = "-";
                    for (float x = -5; x < 15; x += 0.05f) if (t.Field.Evaluate(t.Collision.Local(from - up * (5 + x))) > 0) { fld = S(Math.Round(x, 2)); break; }
                    if (r == 0 && a > 0) continue;
                    sb.Append(" " + S(r) + "/" + a + ": " + col + "/" + fld);
                }
            return sb.ToString();
        }

        private IEnumerator Shot(string name, float pitch, float hdg, float dist)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(dist); cam.camPitch = pitch; cam.camHdg = hdg;
            yield return new WaitForSecondsRealtime(3);
            float quiet = Time.realtimeSinceStartup + 30;
            while (PlanetTerrain.Instance.Surface.Busy && Time.realtimeSinceStartup < quiet) yield return null;
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".png");
            yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
            GameEvents.onShowUI.Fire();
        }

        private IEnumerator StockShot(string name, float pitch, float hdg, float dist)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(dist); cam.camPitch = pitch; cam.camHdg = hdg;
            yield return new WaitForSecondsRealtime(5);
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".png");
            yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
            GameEvents.onShowUI.Fire();
        }

        private static void PlaceLanded(ConfigNode n, CelestialBody b, double lat, double lon, double above)
        {
            // from Radius (sea level), like every vessel altitude: a recipe OCEAN moves Radius off the PQS radius stock's TerrainAltitude uses
            double terrain = b.pqsController.GetSurfaceHeight(b.GetRelSurfaceNVector(lat, lon)) - b.Radius;
            Trace("place: " + b.bodyName + " ground " + S(Math.Round(terrain, 1)) + " m above sea level (radius " + S(b.Radius) + ", PQS radius " + S(b.pqsController.radius) + ")");
            n.SetValue("sit", "LANDED"); n.SetValue("landed", "True"); n.SetValue("splashed", "False");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(terrain + above)); n.SetValue("hgt", S(above), true);
            ConfigNode on = n.GetNode("ORBIT");
            on.ClearData();
            new OrbitSnapshot(new Orbit(0, 0, b.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), b)).Save(on);
        }

        /// <summary>
        /// A site on another body: the sun at least 25 degrees up and the
        /// flattest ground there (height differences 30 m around it), so the craft stands upright on its drill and the shots are lit.
        /// </summary>
        private static void FlatSunlit(CelestialBody k, out double lat, out double lon)
        {
            Vector3d sun = (Planetarium.fetch.Sun.position - k.position).normalized;
            double H(double la, double lo) => k.pqsController.GetSurfaceHeight(k.GetRelSurfaceNVector(la, lo));
            double dl = 30.0 / k.Radius * 180 / Math.PI, best = double.MaxValue;
            lat = 0; lon = 0;
            for (double la = -40; la <= 40; la += 2)
                for (double lo = -180; lo < 180; lo += 2)
                {
                    double e = Math.Asin(Vector3d.Dot(k.GetSurfaceNVector(la, lo), sun)) * 180 / Math.PI;
                    if (e < 25) continue;
                    double h = H(la, lo), dlo = dl / Math.Max(0.2, Math.Cos(la * Math.PI / 180));
                    double slope = Math.Max(Math.Max(Math.Abs(H(la + dl, lo) - h), Math.Abs(H(la - dl, lo) - h)), Math.Max(Math.Abs(H(la, lo + dlo) - h), Math.Abs(H(la, lo - dlo) - h)));
                    if (slope < best) { best = slope; lat = la; lon = lo; }
                }
            Trace("dig: site on " + k.bodyName + " lat " + S(lat) + " lon " + S(lon) + ", sun " + S(Math.Round(Math.Asin(Vector3d.Dot(k.GetSurfaceNVector(lat, lon), sun)) * 180 / Math.PI, 1)) + " deg up, ground rises at most " + S(Math.Round(best, 2)) + " m over 30 m");
        }

        private IEnumerator PlaceAndLoad(CelestialBody k, double lat, double lon, double ut)
        {
            ConfigNode[] parts = PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini", "SmallTank", "VABoreHead");
            ConfigNode n = ProtoVessel.CreateVesselNode("ground cutter", VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0, parts);
            PlaceLanded(n, k, lat, lon, 3.2);
            Vector3 up = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up)), true);
            Game g = HighLogic.CurrentGame.Updated();
            if (ut >= 0) g.flightState.universalTime = ut;
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g1 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g1, 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("dig");
        }

        private IEnumerator Dig()
        {
            CelestialBody k = string.IsNullOrEmpty(BodyName) ? FlightGlobals.GetHomeBody() : FlightGlobals.Bodies.FirstOrDefault(b => b.bodyName.Equals(BodyName, StringComparison.OrdinalIgnoreCase)) ?? FlightGlobals.GetHomeBody();
            double lat = k == FlightGlobals.GetHomeBody() ? -0.0486 : 25.0;
            double lon = k == FlightGlobals.GetHomeBody() ? -74.78 : 45.0;
            if (k != FlightGlobals.GetHomeBody()) FlatSunlit(k, out lat, out lon);
            // the space centre scene's picture of another body's rotation can be off (Vall's "sunlit" site came out at night): measured
            // again at the craft once in flight, and on the night side the site is picked again there and the craft placed anew
            // a moon can also be in its planet's shadow (Vall behind Jool at a new game's start): then time moves on a third of its orbit
            double ut = -1;
            for (int attempt = 0; ; attempt++)
            {
                yield return PlaceAndLoad(k, lat, lon, ut);
                if (k == FlightGlobals.GetHomeBody()) break;
                Vector3d at0 = FlightGlobals.ActiveVessel.CoMD, sunPos = Planetarium.fetch.Sun.position;
                double sunUp = Math.Asin(Vector3d.Dot((at0 - k.position).normalized, (sunPos - at0).normalized)) * 180 / Math.PI;
                CelestialBody shade = null;
                foreach (CelestialBody o in FlightGlobals.Bodies)
                {
                    if (o == k || o == Planetarium.fetch.Sun) continue;
                    Vector3d d = sunPos - at0; double f = Vector3d.Dot(o.position - at0, d) / d.sqrMagnitude;
                    if (f > 0 && f < 1 && (at0 + d * f - o.position).magnitude < o.Radius) { shade = o; break; }
                }
                Trace("dig: sun " + S(Math.Round(sunUp, 1)) + " deg over the craft's horizon in flight, " + (shade != null ? "eclipsed by " + shade.bodyName : "not eclipsed") + " (attempt " + attempt + ", UT " + S(Math.Round(Planetarium.GetUniversalTime())) + ")");
                bool lit = sunUp >= 15 && shade == null;
                if (lit || attempt >= 3) { Check(lit, "dig: the site is in daylight (sun " + S(Math.Round(sunUp, 1)) + " deg up" + (shade != null ? ", eclipsed by " + shade.bodyName : "") + ")"); break; }
                if (shade != null) { ut = Planetarium.GetUniversalTime() + k.orbit.period / 3; continue; } // same site at the new time, then picked again there
                FlatSunlit(k, out lat, out lon);
            }
            if (!Settings.Planets) { yield return new WaitForSecondsRealtime(10); yield return StockShot("dig-before-stock", 0.3f, 0.5f, 12); yield break; } // the game's own terrain, to compare looks
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Field != null && t.Collision != null, "dig: " + k.bodyName + "'s ground is ours");
            Part dp = v.parts.First(p => p.partInfo.name == "VABoreHead");
            var drill = dp.FindModuleImplementing<ModuleAsteroidDigger>();
            Vector3 wUp = (dp.transform.position - k.position).normalized;
            Trace("dig: drill axis off straight down by " + S(Math.Round(Vector3.Angle(-dp.transform.up, -wUp), 1)) + " deg; under " + Under(v));
            Vector3 at = dp.transform.position;
            double lat0 = k.GetLatitude(at), lon0 = k.GetLongitude(at), before = k.TerrainAltitude(lat0, lon0, true);
            yield return Shot("dig-before", 0.3f, 0.5f, 12);
            CheatOptions.InfiniteElectricity = true; // the test is about the ground, not the power budget
            drill.StartCutting();
            // gravity alone: the craft rests on the drill and must sink as the rock under it goes
            float end = Time.realtimeSinceStartup + 45;
            double startAlt = v.altitude;
            float nextLog = 0;
            bool tookActiveShot = false;
            while (Time.realtimeSinceStartup < end)
            {
                if (!tookActiveShot && drill.Digs >= 15)
                {
                    tookActiveShot = true;
                    ScreenCapture.CaptureScreenshot(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(KSPUtil.ApplicationRootPath + "KSP.log"), "volasteroids-dig-active.png"));
                }
                if (Time.realtimeSinceStartup >= nextLog) { nextLog = Time.realtimeSinceStartup + 5; Trace("dig: t-" + S(Math.Round(end - Time.realtimeSinceStartup)) + " sank " + S(Math.Round(startAlt - v.altitude, 2)) + " contacts " + Contacts(v, k)); }
                yield return null;
            }
            Trace("dig: craft sank " + S(Math.Round(startAlt - v.altitude, 2)) + " m under gravity");
            Trace("dig: profile (r m: collider/field drop below the drill's origin)" + Profile(dp, k, t));
            foreach (Collider col in Physics.OverlapSphere(dp.transform.position, 8f))
            {
                if (col == null || col.name == "planet chunk" || col.GetComponentInParent<Vessel>() == v) continue;
                Vector3 d = col.bounds.center - dp.transform.position;
                Vector3 pUp = (dp.transform.position - k.position).normalized;
                float horiz = Vector3.ProjectOnPlane(d, pUp).magnitude;
                Trace("dig: nearby collider '" + col.name + "' parent '" + (col.transform.parent?.name ?? "null") + "' layer " + col.gameObject.layer + " horiz " + S(Math.Round(horiz, 2)) + " m vert " + S(Math.Round(Vector3.Dot(d, pUp), 2)) + " m size " + col.bounds.size.ToString("F2"));
            }
            double sank = startAlt - v.altitude;
            float tilt = Vector3.Angle(dp.transform.up, (dp.transform.position - k.position).normalized);
            Trace("dig: craft tilt after digging " + S(Math.Round(tilt, 1)) + " deg");
            Check(tilt < 15, "dig: the craft stayed upright");
            Trace("dig: drill status '" + drill.status + "', drill cuts " + drill.Digs + ", ore collected " + S(Math.Round(drill.OreCollected, 2)) + ", ground digs " + PlanetDigs.Digs + ", surface digs " + t.Surface.Digs + "; under " + Under(v));
            // a cut takes the rock out to its cells and the drill then waits for digSpeed to catch up: about 2 cuts per metre
            Check(drill.Digs > 10, "dig: the drill cut the ground (" + drill.Digs + " cuts)");
            PartResource oreRes = v.parts.SelectMany(p => p.Resources).FirstOrDefault(r => r.resourceName == "Ore");
            double oreInTank = oreRes != null ? oreRes.amount : 0;
            Trace("dig: Ore in tank " + S(Math.Round(oreInTank, 2)) + " / " + S(oreRes != null ? oreRes.maxAmount : 0));
            Check(drill.OreCollected > 1.0 && oreInTank > 1.0, "dig: deformation deposited Ore into tank (" + S(Math.Round(oreInTank, 1)) + " units)");
            drill.StopCutting();
            yield return new WaitForSecondsRealtime(2);
            double after = k.TerrainAltitude(lat0, lon0, true);
            {
                Double3 hp = t.Collision.Local(dp.transform.position), u = hp.Normalized;
                Trace("dig: probe at drill: field " + S(Math.Round(t.Field.Evaluate(hp), 3)) + ", 1 m below " + S(Math.Round(t.Field.Evaluate(hp - u), 3)) + ", edits empty " + t.Field.Edits.IsEmpty
                    + ", stack height - |p| " + S(Math.Round(t.Stack.Height(u) - hp.Length, 2)) + ", surface digs " + t.Surface.Digs);
            }
            Trace("dig: height at the hole " + S(Math.Round(before, 2)) + " -> " + S(Math.Round(after, 2)));
            Check(before - after > 1.0, "dig: the height query sees the hole (" + S(Math.Round(before - after, 2)) + " m lower)");
            Check(sank >= 0.7 * (before - after), "dig: the craft sank most of the hole depth (" + S(Math.Round(sank, 2)) + " of " + S(Math.Round(before - after, 2)) + " m)");
            // the planet's colliders only (layer 15; the craft's parts are on other layers), no need to move the craft
            Vector3 top = k.GetWorldSurfacePosition(lat0, lon0, before) + wUp * 10;
            bool hit = Physics.Raycast(top, -wUp, out RaycastHit rh, 60, 1 << 15);
            Trace("dig: collider under the hole " + (hit ? rh.collider.name + " " + S(Math.Round(rh.distance - 10, 2)) + " m below the old ground" : "none"));
            Check(hit && rh.collider.name.StartsWith("planet chunk") && rh.distance - 10 > 1.0, "dig: colliders follow the hole");
            yield return Shot("dig-hole", 1.0f, 0.5f, 15);
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            string dir = KSPUtil.ApplicationRootPath + "saves/" + Save + "/";
            var m = System.Text.RegularExpressions.Regex.Match(System.IO.File.ReadAllText(dir + "persistent.sfs"), "digs = ([0-9a-f]{8}-[0-9a-f]{16}\\.vad)");
            Trace("dig: save names " + (m.Success ? m.Groups[1].Value : "nothing") + ", files written " + PlanetDigs.Written);
            Check(m.Success && System.IO.File.Exists(dir + "VolumetricAsteroids/" + m.Groups[1].Value), "dig: the save points at a dig file that exists");
            Guid me = v.id;
            double savedAlt = v.altitude;
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(p => p.vesselID == me));
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("dig reload");
            t = PlanetTerrain.Instance;
            yield return Until(() => t.Surface != null && t.Surface.Ready && t.Field != null && !t.Field.Edits.IsEmpty, 60, "digs after reload");
            Trace("dig: after reload surface digs " + t.Surface.Digs + ", ground digs " + PlanetDigs.Digs + ", edits empty " + t.Field.Edits.IsEmpty);
            double again = k.TerrainAltitude(lat0, lon0, true);
            Trace("dig: after reload height " + S(Math.Round(again, 2)) + ", load " + PlanetDigs.LastLoad);
            Check(Math.Abs(again - after) < 0.3, "dig: the hole is there after loading");
            v = FlightGlobals.ActiveVessel;
            Check(v != null && v.id == me && v.parts.Count > 0 && v.rootPart != null, "dig: the craft survived the reload");
            if (v == null || v.id != me || v.rootPart == null) yield break;
            float settle = Time.realtimeSinceStartup + 10; // unpack, then let it come to rest
            while (Time.realtimeSinceStartup < settle && (v.packed || !v.Landed || v.srfSpeed > 0.1)) yield return null;
            yield return new WaitForSecondsRealtime(3);
            Trace("dig: after reload altitude " + S(Math.Round(v.altitude, 2)) + " vs saved " + S(Math.Round(savedAlt, 2)) + ", situation " + v.situation + ", parts " + v.parts.Count + ", speed " + S(Math.Round(v.srfSpeed, 2)));
            Check(v.state != Vessel.State.DEAD && v.parts.Count > 0 && Math.Abs(v.altitude - savedAlt) < 1.0, "dig: the craft reloaded where it was saved (" + S(Math.Round(v.altitude - savedAlt, 2)) + " m off)");
            Check(v.Landed, "dig: the craft is LANDED after reload");
            wUp = (v.transform.position - k.position).normalized;
            top = k.GetWorldSurfacePosition(lat0, lon0, before) + wUp * 10;
            float until = Time.realtimeSinceStartup + 20; // colliders stream in around the craft after the scene loads
            while (!(hit = Physics.Raycast(top, -wUp, out rh, 60, 1 << 15)) && Time.realtimeSinceStartup < until) yield return null;
            Trace("dig: after reload collider " + (hit ? rh.collider.name + " " + S(Math.Round(rh.distance - 10, 2)) + " m below the old ground" : "none"));
            Trace("dig: after reload craft " + S(Math.Round(Vector3.Dot(v.transform.position - k.GetWorldSurfacePosition(lat0, lon0, before), wUp), 2)) + " m above the old ground, horiz " + S(Math.Round(Vector3.ProjectOnPlane(v.transform.position - k.GetWorldSurfacePosition(lat0, lon0, before), wUp).magnitude, 2)) + " m, landed " + v.Landed + ", packed " + v.packed + "; under " + Under(v));
            Check(hit && rh.distance - 10 > 1.0, "dig: colliders have the hole after loading");
            yield return Shot("dig-reload", 0.7f, 0.5f, 40);
        }

        /// <summary>
        /// Digging down and sideways under solid rock (an overhang/cave), then parking a probe inside the cave and verifying it
        /// stays underground (not teleported onto the roof) across rails time warp and quicksave/reload.
        /// </summary>
        private IEnumerator Overhang()
        {
            CelestialBody k = FlightGlobals.GetHomeBody();
            const double lat = -0.0486, lon = -74.78;
            ConfigNode[] parts = PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini");
            ConfigNode n = ProtoVessel.CreateVesselNode("cave probe", VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0, parts);
            PlaceLanded(n, k, lat, lon, 1.5);
            Vector3 up = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g1 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g1, 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("overhang");
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Field != null && t.Collision != null, "overhang: Kerbin's ground is ours");

            // Dig a vertical shaft 12 m down, then a horizontal side tunnel 14 m sideways (leaving ~8 m of solid rock roof overhead)
            Double3 startLocal = t.Collision.Local(v.transform.position);
            Double3 u = startLocal.Normalized;
            double surfR = t.Stack.Height(u);
            Double3 side = Double3.Cross(u, Math.Abs(u.Y) < 0.9 ? new Double3(0, 1, 0) : new Double3(1, 0, 0)).Normalized;
            Double3 shaftTop = u * (surfR + 2.0);
            Double3 shaftBot = u * (surfR - 12.0);
            Double3 caveEnd = shaftBot + side * 14.0;
            Check(PlanetDigs.DigCapsule(shaftTop, shaftBot, 4.0), "overhang: dug vertical shaft");
            Check(PlanetDigs.DigCapsule(shaftBot, caveEnd, 4.0), "overhang: dug horizontal side tunnel");
            yield return Until(() => !t.Surface.Busy && !t.Field.Edits.IsEmpty, 60, "overhang surface rebuilt");
            yield return new WaitForSecondsRealtime(1);

            // Verify there is solid rock roof overhead at caveEnd and open air inside the cave
            Double3 caveDir = caveEnd.Normalized;
            double caveRoof = t.Stack.Height(caveDir);
            bool hasRoof = t.Field.Evaluate(caveDir * (caveRoof - 2.0)) > 0;
            bool hasAir = t.Field.Evaluate(caveEnd) <= 0;
            Trace("overhang: caveEnd depth " + S(Math.Round(caveRoof - caveEnd.Length, 2)) + " m, roof density " + S(Math.Round(t.Field.Evaluate(caveDir * (caveRoof - 2.0)), 2)) + ", cave density " + S(Math.Round(t.Field.Evaluate(caveEnd), 2)));
            Check(hasRoof && hasAir, "overhang: cave has solid rock roof overhead and open cavity below");

            // Place the probe ~1 m above the cave floor under the overhang (well under probeCoreOcto2's 6 m/s crash tolerance)
            Double3 probeLocal = caveEnd - caveDir * 2.6;
            t.Collision.Ensure(probeLocal, t.Collision.NearRange);
            v.Landed = false;
            v.GoOnRails();
            v.SetPosition(t.Collision.WorldPoint(probeLocal));
            v.SetWorldVelocity(Vector3d.zero);
            yield return new WaitForFixedUpdate();
            v.GoOffRails();
            v.SetPosition(t.Collision.WorldPoint(probeLocal));
            v.SetWorldVelocity(Vector3d.zero);
            yield return new WaitForSecondsRealtime(3);
            float waitLand = Time.realtimeSinceStartup + 15;
            while ((v.situation != Vessel.Situations.LANDED || v.srfSpeed > 0.2) && Time.realtimeSinceStartup < waitLand) yield return null;
            yield return new WaitForSecondsRealtime(1);
            Double3 settledLocal = t.Collision.Local(v.transform.position);
            double settledDepth = t.Stack.Height(settledLocal.Normalized) - settledLocal.Length;
            Trace("overhang: settled inside cave, depth " + S(Math.Round(settledDepth, 2)) + " m below roof, situation " + v.situation + ", radarAlt " + S(Math.Round(v.radarAltitude, 2)) + " m, speed " + S(Math.Round(v.srfSpeed, 3)) + ", under " + Under(v));
            Check(settledDepth > 8.0 && v.situation == Vessel.Situations.LANDED, "overhang: probe sits LANDED inside cave (" + S(Math.Round(settledDepth, 1)) + " m below roof)");
            Check(v.radarAltitude >= 0.0 && v.radarAltitude < 3.0, "overhang: radarAltitude reads cave floor (" + S(Math.Round(v.radarAltitude, 2)) + " m) instead of negative roof offset");

            // Test 1: rails time warp (pack -> on rails -> exit warp -> unpack -> CheckGroundCollision)
            TimeWarp.SetRate(1, true); // 5x rails warp
            yield return Until(() => v.packed, 10, "packed in rails time warp");
            yield return new WaitForSecondsRealtime(2);
            TimeWarp.SetRate(0, true); // back to 1x
            yield return Until(() => !v.packed, 30, "unpacked after time warp");
            yield return new WaitForSecondsRealtime(2);
            Double3 afterWarp = t.Collision.Local(v.transform.position);
            double warpDepth = t.Stack.Height(afterWarp.Normalized) - afterWarp.Length;
            Trace("overhang: after time warp depth " + S(Math.Round(warpDepth, 2)) + " m below roof, delta " + S(Math.Round(Math.Abs(warpDepth - settledDepth), 2)) + " m");
            Check(warpDepth > 8.0 && Math.Abs(warpDepth - settledDepth) < 1.5, "overhang: stayed underground after rails time warp");

            // Test 2: quicksave & reload
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Guid me = v.id;
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(p => p.vesselID == me));
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("overhang reload");
            t = PlanetTerrain.Instance;
            yield return Until(() => t.Surface != null && t.Surface.Ready && t.Field != null && !t.Field.Edits.IsEmpty, 60, "overhang digs after reload");
            yield return new WaitForSecondsRealtime(2);
            v = FlightGlobals.ActiveVessel;
            Double3 afterLoad = t.Collision.Local(v.transform.position);
            double loadDepth = t.Stack.Height(afterLoad.Normalized) - afterLoad.Length;
            Trace("overhang: after quicksave reload depth " + S(Math.Round(loadDepth, 2)) + " m below roof, situation " + v.situation);
            Check(loadDepth > 8.0 && Math.Abs(loadDepth - settledDepth) < 1.5, "overhang: stayed underground after quicksave reload");
        }

        /// <summary>Places a probe on Kerbin's shoreline east of KSC and captures low/high coastline screenshots facing the ocean.</summary>
        private IEnumerator OceanShot()
        {
            CelestialBody k = FlightGlobals.GetHomeBody();
            double lat = -0.0972, lon = -74.55;
            // Walk east from KSC until terrain drops to ~4 m above sea level (right on the beach)
            for (double l = -74.55; l <= -74.0; l += 0.005)
            {
                double h = k.TerrainAltitude(lat, l, true);
                if (h > 1.0 && h < 8.0) { lon = l; break; }
            }
            Trace("ocean: beach spot lat " + S(Math.Round(lat, 4)) + " lon " + S(Math.Round(lon, 4)) + " alt " + S(Math.Round(k.TerrainAltitude(lat, lon, true), 2)) + " m");
            ConfigNode[] parts = PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini");
            ConfigNode n = ProtoVessel.CreateVesselNode("beach probe", VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0, parts);
            PlaceLanded(n, k, lat, lon, 1.0);
            Vector3 up = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g1 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g1, 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("ocean");
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Surface != null && t.Surface.Ready, "ocean: Kerbin surface ready");
            if (t.Ocean != null) yield return Until(() => t.Ocean.Ready && !t.Ocean.Busy, 60, "ocean surface ready");
            Trace("ocean: Ocean surface " + (t.Ocean != null ? t.Ocean.Pieces + " pieces, mat " + (t.OceanSphere?.surfaceMaterial?.shader?.name ?? "null") : "skipped (" + (t.OceanSphere?.surfaceMaterial?.shader?.name ?? "none") + ")"));
            yield return new WaitForSecondsRealtime(3);
            // Face east (out over the open ocean)
            yield return Shot("ocean-low", 0.22f, 1.57f, 35);
            yield return Shot("ocean-high", 0.45f, 1.57f, 220);
        }

        /// <summary>Verifies VAHandDrill part/MM patch and detonates a VADynamite shaped charge on Kerbin.</summary>
        private IEnumerator EvaTools()
        {
            AvailablePart handDrill = PartLoader.getPartInfoByName("VAHandDrill");
            AvailablePart dynamite = PartLoader.getPartInfoByName("VADynamite");
            AvailablePart kerbal = PartLoader.getPartInfoByName("kerbalEVA");
            Check(handDrill != null, "eva: VAHandDrill part loaded");
            Check(dynamite != null, "eva: VADynamite part loaded");
            Check(kerbal != null && kerbal.partPrefab.FindModuleImplementing<ModuleEvaHandDrill>() != null, "eva: kerbalEVA has ModuleEvaHandDrill patched");

            CelestialBody k = FlightGlobals.GetHomeBody();
            double lat = -0.0486, lon = -74.78;
            ConfigNode[] parts = PhysicsSpike.Stack("VADynamite");
            ConfigNode n = ProtoVessel.CreateVesselNode("charge rig", VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0, parts);
            PlaceLanded(n, k, lat, lon, 1.0);
            Vector3 up = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g1 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g1, 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("eva");
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Part cp = v.parts.First(p => p.partInfo.name == "VADynamite");
            var charge = cp.FindModuleImplementing<ModuleExplosiveCharge>();
            Check(charge != null, "eva: VADynamite has ModuleExplosiveCharge");
            Vector3 at = cp.transform.position;
            double lat0 = k.GetLatitude(at), lon0 = k.GetLongitude(at), before = k.TerrainAltitude(lat0, lon0, true);
            charge.blastShape = "Cone";
            charge.blastRadius = 4.5f;
            charge.blastDepth = 9f;
            bool dug = charge.Detonate();
            Check(dug && charge.Detonated, "eva: VADynamite Cone blast detonated");
            yield return new WaitForSecondsRealtime(4);
            yield return Until(() => !t.Surface.Busy, 30, "eva blast surface ready");
            double after = k.TerrainAltitude(lat0, lon0, true);
            Trace("eva: crater depth " + S(Math.Round(before - after, 2)) + " m (" + S(Math.Round(before, 2)) + " -> " + S(Math.Round(after, 2)) + ")");
            Check(before - after > 3.0, "eva: shaped charge carved crater (" + S(Math.Round(before - after, 1)) + " m deep)");
        }
    }
}
