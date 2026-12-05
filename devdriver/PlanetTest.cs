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
    /// Planets milestone 1: detection, blacklist, the field's surface against PQS's own heights per body, and screenshots of
    /// the drawn planet surface over stock's terrain. Words: body names to land on (default Kerbin Mun Minmus Duna plus the
    /// first modded rocky bodies found).
    /// </summary>
    public class PlanetTest : DevTest
    {
        public string[] Only = new string[0];
        private bool _done;
        protected override bool Complete => _done;

        private static readonly HashSet<string> Stock = new HashSet<string> { "Sun", "Kerbin", "Mun", "Minmus", "Moho", "Eve", "Gilly", "Duna", "Ike", "Dres", "Jool", "Laythe", "Vall", "Tylo", "Bop", "Pol", "Eeloo" };

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(5);

            // detection
            var survey = Planets.Survey();
            Trace("survey " + Planets.Describe(survey));
            string V(string n) => survey.Where(s => s.Key.bodyName == n).Select(s => s.Value ?? "replaced").FirstOrDefault() ?? "absent";
            foreach (string n in new[] { "Kerbin", "Mun", "Minmus", "Duna" }) Check(V(n) == "replaced", n + " replaced: " + V(n));
            foreach (string n in new[] { "Sun", "Jool", "Sarnus", "Urlum", "Neidon" }) Check(V(n) != "replaced" && V(n) != "absent", n + " exempt: " + V(n));
            Settings.PlanetBlacklist.Add("Minmus");
            Check(Planets.Exempt(FlightGlobals.GetBodyByName("Minmus")) == "blacklisted", "blacklisted Minmus exempt");
            Settings.PlanetBlacklist.Remove("Minmus");
            Check(Planets.Exempt(FlightGlobals.GetBodyByName("Minmus")) == null, "Minmus back once off the blacklist");
            List<string> modded = survey.Where(s => s.Value == null && !Stock.Contains(s.Key.bodyName)).Select(s => s.Key.bodyName).ToList();
            Trace("modded rocky bodies: " + string.Join(", ", modded.ToArray()));

            var bodies = Only.Length > 0 ? Only.ToList() : new List<string> { "Kerbin", "Mun", "Minmus", "Duna" };
            if (Only.Length == 0)
            {
                string opm = modded.FirstOrDefault(n => new[] { "Tekto", "Thatmo", "Hale", "Ovok", "Eeloo", "Slate", "Tal", "Wal", "Nissee", "Polta", "Priax", "Plock", "Karen" }.Contains(n));
                string mpm = modded.FirstOrDefault(n => n != opm && !new[] { "Tekto", "Thatmo", "Hale", "Ovok", "Slate", "Tal", "Wal", "Nissee", "Polta", "Priax", "Plock", "Karen" }.Contains(n));
                if (opm != null) bodies.Add(opm);
                if (mpm != null) bodies.Add(mpm);
                Check(opm != null && mpm != null, "an OPM (" + opm + ") and an MPM (" + mpm + ") rocky body found");
            }
            foreach (string n in bodies) yield return Guarded(Visit(n), n);
            _done = true;
        }

        private IEnumerator Visit(string name)
        {
            CelestialBody b = FlightGlobals.GetBodyByName(name);
            if (!Check(b != null, name + " exists")) yield break;
            double lat = 0.2, lon = 10;
            if (name == "Kerbin") { lat = -0.0972; lon = -74.5577; } // the launch pad
            double terrain = b.TerrainAltitude(lat, lon, true);
            double alt = Math.Max(terrain, b.ocean ? 0 : terrain) + 2;
            var orbit = new Orbit(0, 0, b.Radius + 200000, 0, 0, 0, Planetarium.GetUniversalTime(), b);
            ConfigNode vn = ProtoVessel.CreateVesselNode("planet " + name, VesselType.Probe, orbit, 0, new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
            vn.SetValue("sit", b.ocean && terrain < 0 ? "SPLASHED" : "LANDED");
            vn.SetValue("landed", (!(b.ocean && terrain < 0)).ToString());
            vn.SetValue("splashed", (b.ocean && terrain < 0).ToString());
            vn.SetValue("lat", S(lat)); vn.SetValue("lon", S(lon)); vn.SetValue("alt", S(alt));
            Guid me = HighLogic.CurrentGame.AddVessel(vn).vesselRef.id;
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(v => v.vesselID == me));
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null
                && FlightGlobals.ActiveVessel.id == me && !FlightGlobals.ActiveVessel.packed, 180, "flight at " + name);
            yield return Until(() => PlanetTerrain.Instance != null && PlanetTerrain.Instance.Surface != null && PlanetTerrain.Instance.Surface.Ready, 240, name + " surface ready");
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == b, name + ": terrain built for it (" + (t.Body != null ? t.Body.bodyName : "none") + "), sampled in " + S(Math.Round(t.BakeMs)) + " ms");
            Measure(t, b);
            yield return new WaitForSecondsRealtime(3);
            if (name == "Kerbin" || name == "Mun" || !Stock.Contains(name)) yield return Shots(t, name);
            HighLogic.CurrentGame = g2;
        }

        private void Measure(PlanetTerrain t, CelestialBody b)
        {
            PQS pqs = b.pqsController;
            Vessel v = FlightGlobals.ActiveVessel;
            // the vessel stands on the PQS terrain: our frame must put it there
            Vector3 lv = pqs.transform.InverseTransformPoint(v.transform.position);
            var vd = new Double3(lv.x, lv.y, lv.z);
            double vr = vd.Length, vh = Planets.Height(pqs, vd.Normalized), terrainAlt = b.TerrainAltitude(v.latitude, v.longitude, true) + b.Radius;
            Trace(b.bodyName + ": vessel " + S(Math.Round(vr - vh, 2)) + " m above PQS height in our frame; PQS height there vs TerrainAltitude " + S(Math.Round(vh - terrainAlt, 3)) + " m");
            Check(Math.Abs(vh - terrainAlt) < 0.5 && Math.Abs(vr - vh) < 30, b.bodyName + ": PQS frame matches the vessel's place");
            var rng = new System.Random(7);
            Double3 e1 = Double3.Cross(t.Around, new Double3(0.6, 0.8, 0)).Normalized, e2 = Double3.Cross(t.Around, e1);
            foreach (double span in new[] { 200.0, 5000.0, 100000.0, -1 })
            {
                double worst = 0, worstField = 0, sum = 0; int n = 200;
                for (int i = 0; i < n; i++)
                {
                    Double3 d = span < 0 ? new Double3(Gauss(rng), Gauss(rng), Gauss(rng)).Normalized
                        : (t.Around + e1 * ((rng.NextDouble() * 2 - 1) * span / b.Radius) + e2 * ((rng.NextDouble() * 2 - 1) * span / b.Radius)).Normalized;
                    double truth = Planets.Height(pqs, d), ours = t.Heights.Sample(d);
                    worst = Math.Max(worst, Math.Abs(ours - truth)); sum += Math.Abs(ours - truth);
                    if (span > 0 && span <= 5000)
                    {
                        // where the field's voxels put the surface: bisect the sampled density along the ray
                        double lo = ours - 3, hi = ours + 3;
                        for (int k = 0; k < 30; k++) { double m = (lo + hi) / 2; if (t.Field.Evaluate(d * m) > 0) lo = m; else hi = m; }
                        worstField = Math.Max(worstField, Math.Abs((lo + hi) / 2 - truth));
                    }
                }
                string where = span < 0 ? "whole body" : "within " + S(span) + " m";
                Trace(b.bodyName + " error " + where + ": heights max " + S(Math.Round(worst, 3)) + " m, mean " + S(Math.Round(sum / n, 3)) + " m"
                    + (span > 0 && span <= 5000 ? "; voxel surface max " + S(Math.Round(worstField, 3)) + " m" : ""));
                if (span > 0 && span <= 200) Check(worst < 0.5 && worstField < 1.0, b.bodyName + ": surface within 1 m of PQS near the vessel");
            }
            Check(t.Surface.Pieces > 0, b.bodyName + ": " + t.Surface.Pieces + " pieces, " + t.Surface.Triangles + " triangles drawn");
        }

        private static double Gauss(System.Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

        private IEnumerator Shots(PlanetTerrain t, string name)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(40);
            foreach (float pitch in new[] { 0.35f, 0.08f })
            {
                cam.camPitch = pitch; cam.camHdg = 0.6f;
                yield return new WaitForSecondsRealtime(2);
                yield return Until(() => !t.Surface.Busy, 60, "surface settles");
                t.Surface.gameObject.SetActive(true);
                yield return new WaitForSecondsRealtime(1);
                string tag = KSPUtil.ApplicationRootPath + "volasteroids-planet-" + name + "-" + (pitch > 0.2f ? "high" : "low");
                ScreenCapture.CaptureScreenshot(tag + "-ours.png"); yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
                // ours alone: stock's quads hidden for one frame's worth
                var quads = t.Body.pqsController.GetComponentsInChildren<MeshRenderer>().Where(r => r.enabled && r.transform.IsChildOf(t.Body.pqsController.transform) && !r.transform.IsChildOf(t.Surface.transform)).ToList();
                foreach (var q in quads) q.enabled = false;
                yield return null;
                ScreenCapture.CaptureScreenshot(tag + "-oursonly.png"); yield return null; yield return null;
                foreach (var q in quads) if (q != null) q.enabled = true;
                yield return new WaitForSecondsRealtime(1);
                t.Surface.gameObject.SetActive(false);
                yield return new WaitForSecondsRealtime(1);
                ScreenCapture.CaptureScreenshot(tag + "-stock.png"); yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
                t.Surface.gameObject.SetActive(true);
            }
            GameEvents.onShowUI.Fire();
        }
    }
}
