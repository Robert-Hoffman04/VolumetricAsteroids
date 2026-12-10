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
            yield return Guarded(Dig(), "dig");
            _done = true;
        }

        private IEnumerator Ready(string what)
        {
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed
                && PlanetTerrain.Instance != null && PlanetTerrain.Instance.ShownAt >= 0, 240, what + " flight ready");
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

        private static void PlaceLanded(ConfigNode n, CelestialBody b, double lat, double lon, double above)
        {
            double terrain = b.TerrainAltitude(lat, lon, true);
            n.SetValue("sit", "LANDED"); n.SetValue("landed", "True"); n.SetValue("splashed", "False");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(terrain + above)); n.SetValue("hgt", S(above), true);
            ConfigNode on = n.GetNode("ORBIT");
            on.ClearData();
            new OrbitSnapshot(new Orbit(0, 0, b.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), b)).Save(on);
        }

        private IEnumerator Dig()
        {
            CelestialBody k = FlightGlobals.GetHomeBody();
            const double lat = -0.0486, lon = -74.78; // grass west of the space center
            ConfigNode[] parts = PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini", "batteryBankMini", "VABoreHead");
            ConfigNode n = ProtoVessel.CreateVesselNode("ground cutter", VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0, parts);
            PlaceLanded(n, k, lat, lon, 3.2);
            Vector3 up = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g1 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g1, 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("dig");
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Field != null && t.Collision != null, "dig: Kerbin's ground is ours");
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
            while (Time.realtimeSinceStartup < end)
            {
                if (Time.realtimeSinceStartup >= nextLog) { nextLog = Time.realtimeSinceStartup + 5; Trace("dig: t-" + S(Math.Round(end - Time.realtimeSinceStartup)) + " sank " + S(Math.Round(startAlt - v.altitude, 2)) + " contacts " + Contacts(v, k)); }
                yield return null;
            }
            Trace("dig: craft sank " + S(Math.Round(startAlt - v.altitude, 2)) + " m under gravity");
            Trace("dig: profile (r m: collider/field drop below the drill's origin)" + Profile(dp, k, t));
            Check(startAlt - v.altitude > 1.5, "dig: the craft sank into its hole under gravity");
            float tilt = Vector3.Angle(dp.transform.up, (dp.transform.position - k.position).normalized);
            Trace("dig: craft tilt after digging " + S(Math.Round(tilt, 1)) + " deg");
            Check(tilt < 15, "dig: the craft stayed upright");
            Trace("dig: drill status '" + drill.status + "', drill cuts " + drill.Digs + ", ground digs " + PlanetDigs.Digs + ", surface digs " + t.Surface.Digs + "; under " + Under(v));
            Check(drill.Digs > 20, "dig: the drill cut the ground (" + drill.Digs + " cuts)");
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
            wUp = (v.transform.position - k.position).normalized;
            top = k.GetWorldSurfacePosition(lat0, lon0, before) + wUp * 10;
            float until = Time.realtimeSinceStartup + 20; // colliders stream in around the craft after the scene loads
            while (!(hit = Physics.Raycast(top, -wUp, out rh, 60, 1 << 15)) && Time.realtimeSinceStartup < until) yield return null;
            Trace("dig: after reload collider " + (hit ? rh.collider.name + " " + S(Math.Round(rh.distance - 10, 2)) + " m below the old ground" : "none"));
            Check(hit && rh.distance - 10 > 1.0, "dig: colliders have the hole after loading");
            yield return Shot("dig-reload", 0.7f, 0.5f, 40);
        }
    }
}
