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
    /// Planet shape recipes in game: needs a test-only VOLUMETRIC_PLANET_SHAPE for the Mun (crater + noise) in the dev GameData.
    /// Lands a drill probe on the recipe's ground, checks the craft rests on it, the altitude readout and colliders follow it,
    /// digs, saves (the save carries the shape hash), reloads (digs kept), then changes the recipe and reloads (digs dropped).
    /// Then lands on sunlit Kerbin (test-only noise recipe) and checks stock scatter sits on the recipe's ground.
    /// Shots: volasteroids-shape-landed/-wide/-hole/-scatter/-scatter-wide.png. Word: planetshape.
    /// </summary>
    public class PlanetShapeTest : DevTest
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
            yield return Guarded(Shape(), "shape");
            _done = true;
        }

        protected IEnumerator Ready(string what)
        {
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed
                && PlanetTerrain.Instance != null && PlanetTerrain.Instance.ShownAt >= 0, 240, what + " flight ready");
            yield return new WaitForSecondsRealtime(3);
        }

        protected IEnumerator Shot(string name, float pitch, float hdg, float dist)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(dist); cam.camPitch = pitch; cam.camHdg = hdg;
            yield return new WaitForSecondsRealtime(3);
            float quiet = Time.realtimeSinceStartup + 30;
            while (PlanetTerrain.Instance.Surface.Busy && Time.realtimeSinceStartup < quiet) yield return null;
            Vessel av = FlightGlobals.ActiveVessel;
            if (av != null) Trace(name + ": camera " + S(Math.Round((cam.transform.position - av.transform.position).magnitude, 1)) + " m from the craft, parts active " + av.parts.Count(p => p.gameObject.activeInHierarchy) + "/" + av.parts.Count + ", camera altitude " + S(Math.Round(av.mainBody.GetAltitude(cam.transform.position) - av.mainBody.GetAltitude(av.transform.position), 1)) + " m over the craft");
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".png");
            yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
            GameEvents.onShowUI.Fire();
        }

        private double Ground(PlanetTerrain t, Vector3 world, out double stock)
        {
            Double3 u = t.Collision.Local(world).Normalized;
            stock = t.Stack.Height(u) - t.Body.Radius;
            return t.Heights.Height(u) - t.Body.Radius;
        }

        protected IEnumerator Load(Guid me, string what)
        {
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(p => p.vesselID == me));
            yield return new WaitForSecondsRealtime(2);
            yield return Ready(what);
        }

        // sun elevation (deg) at a surface point
        protected static double SunElevation(CelestialBody k, double lat, double lon)
        {
            Vector3d sun = (Planetarium.fetch.Sun.position - k.position).normalized;
            return Math.Asin(Vector3d.Dot(k.GetSurfaceNVector(lat, lon), sun)) * 180 / Math.PI;
        }

        // the longitude at this latitude nearest the subsolar point that passes ok; slightly west of noon, so the site stays lit while it loads
        protected double SunLon(CelestialBody k, double lat, Func<double, bool> ok)
        {
            double best = 0, bestE = -99;
            for (double lon = -180; lon < 180; lon += 2)
            {
                double e = SunElevation(k, lat, lon);
                if (e > bestE && ok(lon)) { bestE = e; best = lon; }
            }
            Trace(k.bodyName + ": site lat " + S(lat) + " lon " + S(best) + ", sun " + S(Math.Round(bestE, 1)) + " deg up");
            return best;
        }

        protected IEnumerator Place(CelestialBody k, double lat, double lon, string name, string[] partNames)
        {
            ConfigNode[] parts = PhysicsSpike.Stack(partNames);
            ConfigNode n = ProtoVessel.CreateVesselNode(name, VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0, parts);
            double terrain = k.TerrainAltitude(lat, lon, true); // our patched query: the recipe's ground before the scene even starts
            n.SetValue("sit", "LANDED"); n.SetValue("landed", "True"); n.SetValue("splashed", "False");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(terrain + 4)); n.SetValue("hgt", S(4), true);
            ConfigNode on = n.GetNode("ORBIT"); on.ClearData();
            new OrbitSnapshot(new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k)).Save(on);
            Vector3 up0 = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up0)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0);
            yield return new WaitForSecondsRealtime(2);
        }

        // Kerbin with a test-only noise recipe: stock scatter must sit on the recipe's ground, not stock's
        private IEnumerator KerbinScatter()
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == "Kerbin");
            if (!Check(PlanetRecipes.For("Kerbin") != null, "scatter: a test recipe for Kerbin was loaded")) yield break;
            double lat = 0, lon = SunLon(k, lat, l => k.TerrainAltitude(lat, l, true) > 150);
            yield return Place(k, lat, lon, "scatter probe", new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank" });
            yield return Ready("scatter");
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Shape != null && !t.Heights.IsPlain, "scatter: Kerbin's ground is built from the recipe");
            Check(SunElevation(k, v.latitude, v.longitude) > 15, "scatter: the Kerbin site is in daylight (sun " + S(Math.Round(SunElevation(k, v.latitude, v.longitude), 1)) + " deg up)");
            yield return new WaitForSecondsRealtime(10);
            PQS pqs = k.pqsController;
            Vector3 vp = v.transform.position;
            var near = UnityEngine.Object.FindObjectsOfType<PQSMod_LandClassScatterQuad>().Where(q => q.quad != null && q.quad.sphereRoot == pqs && q.mesh != null && q.mesh.vertexCount > 0 && (q.transform.position - vp).magnitude < 3000).ToList();
            var ours = new List<double>(); var stock = new List<double>();
            foreach (var q in near)
            {
                Transform tr = q.mr != null ? q.mr.transform : q.transform;
                var low = new Dictionary<long, Double3>();
                foreach (Vector3 vx in q.mesh.vertices)
                {
                    Vector3 l = pqs.transform.InverseTransformPoint(tr.TransformPoint(vx));
                    var d = new Double3(l.x, l.y, l.z);
                    long key = ((long)Math.Floor(l.x / 2) * 73856093) ^ ((long)Math.Floor(l.y / 2) * 19349663) ^ ((long)Math.Floor(l.z / 2) * 83492791);
                    if (!low.TryGetValue(key, out Double3 o) || d.Length < o.Length) low[key] = d;
                }
                foreach (Double3 d in low.Values) { ours.Add(d.Length - t.Heights.Height(d.Normalized)); stock.Add(d.Length - t.Stack.Height(d.Normalized)); }
            }
            double Med(List<double> x) { x.Sort(); return x.Count == 0 ? double.NaN : x[x.Count / 2]; }
            double mo = Med(ours), ms = Med(stock);
            Trace("scatter: " + near.Count + " stock scatter quads within 3 km, " + ours.Count + " cells; lowest points above recipe ground median " + S(Math.Round(mo, 2)) + " m, above stock ground " + S(Math.Round(ms, 2)) + " m; Parallax quads " + PlanetScatter.ParallaxQuads);
            if (near.Count > 0)
                Check(Math.Abs(mo) < 1.5 && Math.Abs(ms) > 3, "scatter: the scatter sits on the recipe's ground (" + S(Math.Round(mo, 2)) + " m), not stock's (" + S(Math.Round(ms, 2)) + " m)");
            else
                Check(PlanetScatter.ParallaxQuads > 0, "scatter: Parallax scatter quads are built on the recipe's ground (" + PlanetScatter.ParallaxQuads + ")");
            yield return Shot("shape-scatter", 0.15f, 0.5f, 25);
            yield return Shot("shape-scatter-wide", 0.1f, 1.2f, 120);
        }

        private IEnumerator Shape()
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == "Mun");
            PlanetRecipe recipe = PlanetRecipes.For("Mun");
            if (!Check(recipe != null, "shape: a test recipe for the Mun was loaded from the configs (" + PlanetRecipes.All.Count + " planet shapes)")) yield break;
            double lat = 10, lon = SunLon(k, lat, _ => true);
            yield return Place(k, lat, lon, "shape cutter", new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank", "VABoreHead" });
            yield return Ready("shape");
            Vessel v = FlightGlobals.ActiveVessel;
            Check(SunElevation(k, v.latitude, v.longitude) > 15, "shape: the Mun site is in daylight (sun " + S(Math.Round(SunElevation(k, v.latitude, v.longitude), 1)) + " deg up)");

            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == k && t.Shape != null && !t.Heights.IsPlain, "shape: the Mun's ground is built from the recipe (hash " + (t.Shape != null ? t.Shape.Hash.ToString("x16") : "-") + ")");
            yield return new WaitForSecondsRealtime(8); // settle
            Part dp = v.parts.First(p => p.partInfo.name == "VABoreHead");
            double h = Ground(t, dp.transform.position, out double stockH);
            Trace("shape: at the drill recipe ground " + S(Math.Round(h, 2)) + " m, stock ground " + S(Math.Round(stockH, 2)) + " m, terrain query " + S(Math.Round(k.TerrainAltitude(v.latitude, v.longitude, true), 2))
                + ", vessel altitude " + S(Math.Round(v.altitude, 2)) + ", terrainAltitude " + S(Math.Round(v.terrainAltitude, 2)) + ", heightFromTerrain " + S(Math.Round(v.heightFromTerrain, 2)) + ", srf speed " + S(Math.Round(v.srfSpeed, 3)) + ", landed " + v.Landed);
            Check(Math.Abs(h - stockH) > 2, "shape: the recipe moved the ground here (" + S(Math.Round(h - stockH, 1)) + " m)");
            Check(v.Landed && v.srfSpeed < 0.3, "shape: the craft rests on the ground");
            Vector3 wUp = (dp.transform.position - k.position).normalized;
            double tip = k.GetAltitude(dp.transform.position);
            Check(Math.Abs(tip - h) < 2.5, "shape: the drill sits on the recipe's ground (" + S(Math.Round(tip - h, 2)) + " m above it)");
            Check(Math.Abs(v.terrainAltitude - Ground(t, v.CoMD, out _)) < 1.0, "shape: the altitude readout's terrain height is the recipe's (" + S(Math.Round(v.terrainAltitude, 2)) + ")");
            bool hit = Physics.Raycast(dp.transform.position + wUp * 20, -wUp, out RaycastHit rh, 60, 1 << 15);
            Check(hit && Math.Abs(k.GetAltitude(rh.point) - h) < 1.0, "shape: the colliders follow the recipe's ground (" + (hit ? S(Math.Round(k.GetAltitude(rh.point) - h, 2)) : "no hit") + ")");
            Trace("shape: scatter " + (t.Scatter != null ? t.Scatter.Count + " quads" : "none on this body"));
            yield return Shot("shape-landed", 0.25f, 0.5f, 14);
            yield return Shot("shape-wide", 0.12f, 1.8f, 400);
            // dig, save, reload: the digs come back with the same recipe
            var drill = dp.FindModuleImplementing<ModuleAsteroidDigger>();
            CheatOptions.InfiniteElectricity = true;
            drill.StartCutting();
            float end = Time.realtimeSinceStartup + 20;
            while (Time.realtimeSinceStartup < end && drill.Digs < 25) yield return null;
            drill.StopCutting();
            yield return new WaitForSecondsRealtime(2);
            Check(drill.Digs > 5 && !t.Field.Edits.IsEmpty, "shape: the drill dug the recipe's ground (" + drill.Digs + " cuts)");
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            string sfs = System.IO.File.ReadAllText(KSPUtil.ApplicationRootPath + "saves/" + Save + "/persistent.sfs");
            Check(sfs.Contains("shape = " + t.Shape.Hash.ToString("x16")), "shape: the save records the Mun's shape hash");
            Guid me = v.id;
            yield return Load(me, "reload");
            t = PlanetTerrain.Instance;
            Trace("shape: reload " + PlanetDigs.LastLoad);
            Check(!t.Field.Edits.IsEmpty, "shape: same recipe, the digs came back");
            yield return Shot("shape-hole", 1.3f, 0.5f, 22);
            // a changed recipe: one more faint noise, so another hash; its digs must go
            ShapeNode changed = new ShapeNode(PlanetRecipe.NodeName).Add("name", "changed").Add("bodies", "Mun");
            foreach (UrlDir.UrlConfig c in GameDatabase.Instance.GetConfigs(PlanetRecipe.NodeName))
                if (c.config.GetValue("bodies") == "Mun")
                    foreach (ConfigNode o in c.config.GetNodes("OP")) changed.Add(ConfigNodeAdapter.ToShapeNode(o));
            changed.Add(new ShapeNode("OP").Add("type", "noise").Add("amplitude", "0.3m").Add("wavelength", "0.01"));
            PlanetRecipes.All.Clear();
            PlanetRecipes.All.Add(PlanetRecipe.Parse(changed));
            yield return Load(me, "changed");
            t = PlanetTerrain.Instance;
            Trace("shape: changed recipe load " + PlanetDigs.LastLoad + ", hash " + t.Shape.Hash.ToString("x16"));
            Check(t.Field.Edits.IsEmpty && (PlanetDigs.LastLoad ?? "").Contains("dropped"), "shape: a changed recipe dropped the Mun's digs");
            PlanetRecipes.Reload();
            yield return KerbinScatter();
        }
    }
}
