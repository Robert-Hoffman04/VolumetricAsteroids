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
    /// Subsurface ocean in game: needs the test-only Vall recipe (pqs + tunnels + shell + OCEAN inside the shell). Finds a sunlit
    /// site whose sea level lies in the open shell, puts a probe on the water there; checks it floats, rock is overhead (raycast),
    /// and ceiling and floor are rough. Shots: volasteroids-shell-water/-ceiling/-wide.png. Word: planetshell.
    /// </summary>
    public class PlanetShellTest : PlanetShapeTest
    {
        private bool _end, _site;
        private double _lat, _lon;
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
            yield return Guarded(Shell(), "shell");
            if (_site) yield return Guarded(Surface(), "surface");
            _end = true;
        }

        /// <summary>Ceiling and floor radii along a direction: first open radius going down from the ground, then rock again.</summary>
        private static bool Gap(Shape s, Double3 dir, double ground, out double ceiling, out double floor)
        {
            ceiling = floor = double.NaN;
            double r = ground - 50;
            while (r > ground - 6000 && s.Evaluate(dir * r) > 0) r -= 10;
            if (r <= ground - 6000) return false;
            ceiling = r;
            while (r > ground - 8000 && s.Evaluate(dir * r) <= 0) r -= 10;
            floor = r;
            return r > ground - 8000;
        }

        private IEnumerator Shell()
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == "Vall");
            PlanetRecipe recipe = PlanetRecipes.For("Vall");
            if (!Check(recipe != null && recipe.Ocean != null, "shell: the Vall test recipe with an OCEAN was loaded")) yield break;
            double sea = recipe.Ocean.Altitude, pqsR = k.pqsController.radius;
            PqsStack port = PlanetPort.Port(k.pqsController, out string pwhy);
            if (!Check(port != null, "shell: Vall ports (" + pwhy + ")")) yield break;
            PlanetBuild build = recipe.Build(port, "Vall");
            Double3 Dir(double la, double lo) { Vector3d d = k.GetRelSurfaceNVector(la, lo); return new Double3(d.x, d.y, d.z); }
            // sunlit, ground 1.3 to 1.7 km over the sea, sea at least 100 m below the ceiling and above the floor
            double lat = 0, lon = 0, bestE = -99, cl = 0, fl = 0;
            for (double la = -40; la <= 40; la += 4)
                for (double lo = -180; lo < 180; lo += 3)
                {
                    double e = SunElevation(k, la, lo);
                    if (e <= bestE || e < 20) continue;
                    Double3 d = Dir(la, lo);
                    double gnd = build.Height.Height(d);
                    if (gnd - pqsR - sea < 1300 || gnd - pqsR - sea > 1700) continue;
                    if (!Gap(build.Shape, d, gnd, out double c, out double f)) continue;
                    if (c - pqsR - sea < 100 || f - pqsR - sea > -100) continue;
                    bestE = e; lat = la; lon = lo; cl = c; fl = f;
                }
            if (!Check(bestE > 20, "shell: a sunlit site with the sea inside the shell (lat " + S(lat) + " lon " + S(lon) + ", ceiling " + S(Math.Round(cl - pqsR - sea)) + " m and floor " + S(Math.Round(fl - pqsR - sea)) + " m from sea level)")) yield break;
            _site = true; _lat = lat; _lon = lon;
            // roughness: ceiling and floor radii around the site, relative to the ground, vary
            double cmin = 1e18, cmax = -1e18, fmin = 1e18, fmax = -1e18;
            for (int i = 0; i < 25; i++)
            {
                Double3 d = Dir(lat + (i / 5 - 2) * 0.4, lon + (i % 5 - 2) * 0.4);
                double gnd = build.Height.Height(d);
                if (!Gap(build.Shape, d, gnd, out double c, out double f)) continue;
                cmin = Math.Min(cmin, c - gnd); cmax = Math.Max(cmax, c - gnd); fmin = Math.Min(fmin, f - gnd); fmax = Math.Max(fmax, f - gnd);
            }
            Trace("shell samples: ceiling depth " + S(Math.Round(-cmax)) + ".." + S(Math.Round(-cmin)) + " floor depth " + S(Math.Round(-fmax)) + ".." + S(Math.Round(-fmin)));
            Check(cmax - cmin > 60 && cmax < -300 - 9, "shell: the ceiling is rough and under the crust (depths " + S(Math.Round(-cmax)) + " to " + S(Math.Round(-cmin)) + " m)");
            Check(fmax - fmin > 60, "shell: the floor is rough (depths " + S(Math.Round(-fmax)) + " to " + S(Math.Round(-fmin)) + " m)");

            ConfigNode[] parts = PhysicsSpike.Stack(new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank" });
            Orbit o = new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k);
            ConfigNode n = ProtoVessel.CreateVesselNode("shell boat", VesselType.Probe, o, 0, parts);
            n.SetValue("sit", "SPLASHED"); n.SetValue("landed", "False"); n.SetValue("splashed", "True");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(1)); n.SetValue("hgt", S(-1), true);
            ConfigNode on = n.GetNode("ORBIT"); on.ClearData(); new OrbitSnapshot(o).Save(on);
            Vector3 up0 = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up0)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0);
            yield return Ready("shell");
            PlanetTerrain t = PlanetTerrain.Instance;
            Vessel v = FlightGlobals.ActiveVessel;
            Check(t.Body == k && t.Shape.HasVolume && t.Ocean != null, "shell: Vall has a volume stage and our ocean");
            float until = Time.realtimeSinceStartup + 40;
            while (!v.Splashed && Time.realtimeSinceStartup < until) yield return null;
            yield return new WaitForSecondsRealtime(12);
            Trace("shell: altitude " + S(Math.Round(v.altitude, 2)) + " vertical speed " + S(Math.Round(v.verticalSpeed, 3)) + " situation " + v.situation);
            Check(v.Splashed && Math.Abs(v.altitude) < 3 && Math.Abs(v.verticalSpeed) < 0.5, "shell: the craft floats in the shell (" + v.situation + ", altitude " + S(Math.Round(v.altitude, 2)) + ")");
            Vector3d c0 = k.position, p = v.vesselTransform.position; Vector3 up = (Vector3)(p - c0).normalized;
            RaycastHit h = Physics.RaycastAll((Vector3)p + up * 20, up, 5000f, ~0).Where(x => x.collider.GetComponentInParent<Part>() == null).OrderBy(x => x.distance).FirstOrDefault();
            bool hit = h.collider != null;
            Trace("shell: raycast up " + (hit ? "hit " + h.collider.name + " at " + S(Math.Round(h.distance + 20, 1)) + " m" : "no hit") + ", expected ceiling at " + S(Math.Round(cl - pqsR - sea, 1)) + " m");
            Check(hit && Math.Abs(h.distance + 20 - (cl - pqsR - sea)) < 60, "shell: rock overhead, raycast up hits the ceiling");
            Shape live = t.Shape.Shape;
            double Air(Vector3 w) => live.Evaluate(t.Collision.Local(w));
            yield return Shot("shell-water", 0.25f, 0.6f, 40);
            Trace("shell: water shot camera density " + S(Math.Round(Air(FlightCamera.fetch.transform.position), 1)));
            yield return Shot("shell-ceiling", -0.7f, 0.6f, 120);
            Trace("shell: ceiling shot camera density " + S(Math.Round(Air(FlightCamera.fetch.transform.position), 1)));
            yield return Shot("shell-wide", 0.02f, 2.0f, 300);
            Trace("shell: wide shot camera density " + S(Math.Round(Air(FlightCamera.fetch.transform.position), 1)));
        }

        /// <summary>The same site's normal ground with the shell recipe on: a probe landed on it, the ground rendered and solid under it.</summary>
        private IEnumerator Surface()
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == "Vall");
            PlanetTerrain t0 = PlanetTerrain.Instance;
            Vector3d d0 = k.GetRelSurfaceNVector(_lat, _lon);
            double gnd = t0.Heights.Height(new Double3(d0.x, d0.y, d0.z)) - k.Radius;
            ConfigNode[] parts = PhysicsSpike.Stack(new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank" });
            Orbit o = new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k);
            ConfigNode n = ProtoVessel.CreateVesselNode("surface lander", VesselType.Probe, o, 0, parts);
            n.SetValue("sit", "LANDED"); n.SetValue("landed", "True"); n.SetValue("splashed", "False");
            n.SetValue("lat", S(_lat)); n.SetValue("lon", S(_lon)); n.SetValue("alt", S(gnd + 2)); n.SetValue("hgt", S(2), true);
            ConfigNode on = n.GetNode("ORBIT"); on.ClearData(); new OrbitSnapshot(o).Save(on);
            Vector3 up0 = k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(_lat, _lon));
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, up0)), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0);
            yield return Ready("surface");
            PlanetTerrain t = PlanetTerrain.Instance;
            Vessel v = FlightGlobals.ActiveVessel;
            float until = Time.realtimeSinceStartup + 30;
            while (!v.Landed && Time.realtimeSinceStartup < until) yield return null;
            yield return new WaitForSecondsRealtime(8);
            Trace("surface: ground at " + S(Math.Round(gnd, 1)) + " m, craft altitude " + S(Math.Round(v.altitude, 2)) + " vertical speed " + S(Math.Round(v.verticalSpeed, 3)) + " situation " + v.situation);
            Check(v.Landed && Math.Abs(v.verticalSpeed) < 0.5 && Math.Abs(v.altitude - gnd) < 10, "surface: the craft rests on Vall's ground (" + v.situation + ", altitude " + S(Math.Round(v.altitude, 1)) + ", ground " + S(Math.Round(gnd, 1)) + ")");
            Vector3 p = v.vesselTransform.position, up = (Vector3)(p - k.position).normalized;
            RaycastHit h = Physics.RaycastAll(p + up * 20, -up, 100f, ~0).Where(x => x.collider.GetComponentInParent<Part>() == null).OrderBy(x => x.distance).FirstOrDefault();
            Trace("surface: raycast down " + (h.collider != null ? "hit " + h.collider.name + " at " + S(Math.Round(h.distance - 20, 1)) + " m below the craft" : "no hit"));
            Check(h.collider != null && Math.Abs(h.distance - 20) < 10, "surface: a ground collider is under the craft");
            int shown = 0, near = 0;
            foreach (var r in t.Surface.GetComponentsInChildren<MeshRenderer>())
            {
                if (!r.enabled || r.forceRenderingOff) continue;
                var mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null || mf.sharedMesh.vertexCount == 0) continue;
                shown++;
                if (r.bounds.SqrDistance(p) < 200f * 200f) near++;
            }
            Trace("surface: " + shown + " terrain pieces drawn, " + near + " within 200 m of the craft");
            Check(near > 0, "surface: terrain pieces are drawn at the craft (" + near + " within 200 m, " + shown + " in all)");
            Double3 cam() => t.Collision.Local(FlightCamera.fetch.transform.position);
            yield return Shot("surface-ground", 0.35f, 0.6f, 40);
            Trace("surface: ground shot camera density " + S(Math.Round(t.Shape.Shape.Evaluate(cam()), 1)));
            yield return Shot("surface-wide", 0.15f, 2.0f, 400);
            Trace("surface: wide shot camera density " + S(Math.Round(t.Shape.Shape.Evaluate(cam()), 1)));
        }
    }
}
