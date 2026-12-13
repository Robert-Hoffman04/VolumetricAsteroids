using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// Recipe oceans in game: needs a test-only VOLUMETRIC_PLANET_SHAPE with an OCEAN block for the body named after the word
    /// (default Mun). Drops a probe from 15 m over a sunlit spot whose recipe ground is under the new sea level; checks the ocean is
    /// drawn, KSP's ocean is on, the craft splashes down and floats at sea level, and the altitude readouts measure from it.
    /// Shots: volasteroids-ocean-&lt;body&gt;-close/-wide.png. Word: planetocean [body].
    /// </summary>
    public class PlanetOceanTest : PlanetShapeTest
    {
        public string Body; // null: the Mun, then Kerbin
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
            foreach (string b in Body != null ? new[] { Body } : new[] { "Kerbin", "Mun" })
                yield return Guarded(Ocean(b), "ocean " + b);
            _end = true;
        }

        /// <summary>Radii at the craft: sea level, recipe height, collider hit, nearest drawn vertices per mesh owner.</summary>
        private void Measure(PlanetTerrain t, CelestialBody k, Vessel v)
        {
            Vector3d c = k.position, p = v.vesselTransform.position; Vector3d up = (p - c).normalized;
            double hh = t.Heights != null ? t.Heights.Height(new Double3(up.x, up.y, up.z)) : double.NaN;
            Trace("ocean measure: pqsR " + S(k.pqsController.radius) + " b.Radius " + S(k.Radius) + " craft r " + S(Math.Round((p - c).magnitude, 2)) + " Heights " + S(Math.Round(hh, 2)) + " Stack " + S(Math.Round(t.Stack.Height(new Double3(up.x, up.y, up.z)), 2)) + " pqs.GetSurfaceHeight " + S(Math.Round(k.pqsController.GetSurfaceHeight(k.bodyTransform.InverseTransformDirection(up)), 2)));
            foreach (RaycastHit h in Physics.RaycastAll(p + up * 50, -up, 5000f, ~0))
                Trace("ocean measure: hit r " + S(Math.Round(((Vector3d)h.point - c).magnitude, 2)) + " " + h.collider.name + " layer " + h.collider.gameObject.layer + " part " + (h.collider.GetComponentInParent<Part>() != null));
            var best = new System.Collections.Generic.Dictionary<string, double[]>();
            foreach (MeshFilter f in UnityEngine.Object.FindObjectsOfType<MeshFilter>())
            {
                if (f.sharedMesh == null || !f.sharedMesh.isReadable || f.GetComponentInParent<Part>() != null) continue;
                Renderer rr = f.GetComponent<Renderer>(); if (rr == null || !rr.enabled) continue;
                if ((rr.bounds.ClosestPoint(p) - (Vector3)p).magnitude > 3000) continue;
                Transform top = f.transform; while (top.parent != null && top.parent != k.pqsController.transform && top.parent.parent != null) top = top.parent;
                string key = top.name + "/" + rr.sharedMaterial?.shader?.name;
                Vector3[] vs = f.sharedMesh.vertices; Matrix4x4 m = f.transform.localToWorldMatrix;
                foreach (Vector3 lv in vs)
                {
                    Vector3d w = m.MultiplyPoint3x4(lv); Vector3d d = w - c; double r = d.magnitude;
                    double off = (d - up * Vector3d.Dot(d, up)).magnitude;
                    if (Vector3d.Dot(d, up) < 0 || off > 60) continue;
                    if (!best.TryGetValue(key, out double[] b) || off < b[0]) best[key] = new[] { off, r };
                }
            }
            foreach (Renderer rr in t.Ocean.GetComponentsInChildren<Renderer>(true).Take(1))
                Trace("ocean measure: ocean renderer enabled " + rr.enabled + " active " + rr.gameObject.activeInHierarchy + " shader " + rr.sharedMaterial.shader.name + " queue " + rr.sharedMaterial.renderQueue + " opacity " + (rr.sharedMaterial.HasProperty("_PlanetOpacity") ? S(rr.sharedMaterial.GetFloat("_PlanetOpacity")) : "-") + " pieces " + t.Ocean.GetComponentsInChildren<Renderer>(true).Length);
            foreach (var e in best) Trace("ocean measure: mesh " + e.Key + " nearest vertex off " + S(Math.Round(e.Value[0], 1)) + " m, radius " + S(Math.Round(e.Value[1], 2)));
        }

        private string _kerbinProps;
        private static string Prop(string props, string key) { foreach (string w in props.Split(' ')) if (w.StartsWith(key + "=")) return w.Substring(key.Length + 1); return "?"; }

        private IEnumerator Ocean(string body)
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == body);
            PlanetRecipe recipe = PlanetRecipes.For(body);
            if (!Check(recipe != null && recipe.Ocean != null, "ocean: a test recipe with an OCEAN for " + body + " was loaded")) yield break;
            double sea = recipe.Ocean.Altitude, pqsR = k.pqsController.radius, stockR = k.Radius;
            // a sunlit spot whose ground (the recipe's, from our terrain query, stock radius frame) is 40+ m under the new sea level
            PqsStack port = PlanetPort.Port(k.pqsController, out string pwhy);
            if (!Check(port != null, "ocean: the recipe ground of " + body + " ports (" + pwhy + ")")) yield break;
            double Ground(double la, double lo) { Vector3d d = k.GetRelSurfaceNVector(la, lo); return port.Height(new Double3(d.x, d.y, d.z)) - k.Radius; }
            double lat = 0, lon = 0, bestE = -99;
            for (double la = -40; la <= 40; la += 4)
                for (double lo = -180; lo < 180; lo += 3)
                {
                    double e = SunElevation(k, la, lo);
                    if (e <= bestE || e < 20) continue;
                    if (Ground(la, lo) < -40) { bestE = e; lat = la; lon = lo; }
                }
            if (!Check(bestE > 20 && Ground(lat, lon) < -40, "ocean: a sunlit flooded site was found (lat " + S(lat) + " lon " + S(lon) + ", sun " + S(Math.Round(bestE, 1)) + " deg up, recipe ground " + S(Math.Round(Ground(lat, lon), 1)) + " m, stock query " + S(Math.Round(k.TerrainAltitude(lat, lon, true), 1)) + " m)")) yield break;
            ConfigNode[] parts = PhysicsSpike.Stack(new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank" });
            Orbit o = new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k);
            ConfigNode n = ProtoVessel.CreateVesselNode("ocean drop", VesselType.Probe, o, 0, parts);
            n.SetValue("sit", "SPLASHED"); n.SetValue("landed", "False"); n.SetValue("splashed", "True"); // placed at lat, lon, alt on the water (FLYING keeps the orbit)
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(1)); n.SetValue("hgt", S(-1), true); // the body radius is already the recipe sea level (set at the main menu)
            ConfigNode on = n.GetNode("ORBIT"); on.ClearData(); new OrbitSnapshot(o).Save(on);
            Vector3 up0 = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up0)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0);
            float log = Time.realtimeSinceStartup + 120;
            while (Time.realtimeSinceStartup < log && !(HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed && PlanetTerrain.Instance != null && PlanetTerrain.Instance.ShownAt >= 0))
            {
                Vessel a = FlightGlobals.ActiveVessel;
                if (a != null) Trace("ocean wait: packed " + a.packed + " loaded " + a.loaded + " situation " + a.situation + " altitude " + S(Math.Round(a.altitude, 1)) + " radius " + S(k.Radius));
                yield return new WaitForSecondsRealtime(1);
            }
            yield return Ready("ocean");

            PlanetTerrain t = PlanetTerrain.Instance;
            Vessel v = FlightGlobals.ActiveVessel;
            Check(t.Body == k && t.Ocean != null, "ocean: our ocean surface is drawn on " + body);
            Check(k.ocean, "ocean: KSP's ocean is on for " + body);
            Check(Math.Abs(stockR - (pqsR + sea)) < 0.01, "ocean: sea level was already set before the game loaded");
            Check(Math.Abs(k.Radius - (pqsR + sea)) < 0.01, "ocean: sea level (body radius) is " + S(Math.Round(k.Radius - pqsR, 2)) + " m over the terrain radius, recipe " + S(sea));
            float until = Time.realtimeSinceStartup + 40;
            while (!v.Splashed && Time.realtimeSinceStartup < until) yield return null;
            Check(v.Splashed && v.situation == Vessel.Situations.SPLASHED, "ocean: the craft splashed down (" + v.situation + ")");
            yield return new WaitForSecondsRealtime(12);
            double dist = ((Vector3d)v.vesselTransform.position - k.position).magnitude;
            Measure(t, k, v);
            Trace("ocean: altitude " + S(Math.Round(v.altitude, 2)) + ", terrainAltitude " + S(Math.Round(v.terrainAltitude, 2)) + ", vertical speed " + S(Math.Round(v.verticalSpeed, 3)) + ", situation " + v.situation + ", depth to ground " + S(Math.Round(v.altitude - v.terrainAltitude, 1)));
            Check(v.Splashed && Math.Abs(v.altitude) < 3 && Math.Abs(v.verticalSpeed) < 0.5, "ocean: the craft floats at sea level (altitude " + S(Math.Round(v.altitude, 2)) + " m, vertical speed " + S(Math.Round(v.verticalSpeed, 2)) + ")");
            Check(Math.Abs(v.altitude - (dist - pqsR - sea)) < 0.5, "ocean: the altitude readout is measured from the recipe's sea level");
            Check(v.terrainAltitude < -30, "ocean: the ground under the craft reads below sea level (" + S(Math.Round(v.terrainAltitude, 1)) + " m)");
            string props = t.OceanProps();
            Trace("ocean props " + body + ": " + props);
            Renderer[] rs = t.Ocean.GetComponentsInChildren<Renderer>(false);
            Check(rs.Any(x => x.enabled && x.isVisible), "ocean: an ocean piece is enabled and seen by a camera on " + body + " (" + rs.Count(x => x.isVisible) + " of " + rs.Length + ")");
            if (body == "Kerbin") _kerbinProps = props;
            else if (_kerbinProps != null)
                foreach (string key in new[] { "_PlanetOpacity", "_oceanOpacity", "_fadeStart", "_fadeEnd", "_Color" })
                    Check(Prop(props, key) == Prop(_kerbinProps, key), "ocean: " + body + "'s ocean material " + key + " " + Prop(props, key) + " matches Kerbin's visible ocean " + Prop(_kerbinProps, key));
            yield return Shot("ocean-" + body + "-close", 0.25f, 0.6f, 25);
            yield return Shot("ocean-" + body + "-wide", 0.12f, 1.4f, 600);
        }
    }
}
