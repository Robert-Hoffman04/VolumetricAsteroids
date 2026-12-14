using System;
using System.Collections;
using System.Collections.Generic;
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
        /// <summary>planetsurface BODY: only the surface step, no recipe needed (Vall: planetshell's site lat -4 lon -117).</summary>
        public string SurfaceOnly;

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(3);
            if (SurfaceOnly != null)
            {
                CelestialBody b = FlightGlobals.Bodies.First(x => x.bodyName == SurfaceOnly);
                _lat = -4; _lon = -117;
                if (SurfaceOnly != "Vall")
                {
                    double best = -99;
                    for (double la = -40; la <= 40; la += 4)
                        for (double lo = -180; lo < 180; lo += 3) { double e = SunElevation(b, la, lo); if (e > best) { best = e; _lat = la; _lon = lo; } }
                }
                Trace("planetsurface " + SurfaceOnly + " at lat " + S(_lat) + " lon " + S(_lon) + ", recipe " + (PlanetRecipes.For(SurfaceOnly) != null));
                yield return Guarded(Surface(), "surface");
                _end = true; yield break;
            }
            yield return Guarded(Shell(), "shell");
            if (_site) yield return Guarded(Surface(), "surface");
            _end = true;
        }

        /// <summary>Ceiling and floor radii along a direction: first open radius going down from the ground, then rock again.</summary>
        private static bool Gap(Shape s, Double3 dir, double ground, out double ceiling, out double floor)
        {
            ceiling = floor = double.NaN;
            double r = ground - 50;
            while (r > ground - 12000 && s.Evaluate(dir * r) > 0) r -= 10;
            if (r <= ground - 12000) return false;
            ceiling = r;
            while (r > ground - 16000 && s.Evaluate(dir * r) <= 0) r -= 10;
            floor = r;
            return r > ground - 16000;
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
            // sunlit; the shell is full (sea level = its highest ceiling), so the gap under the site holds water, sea at least 100 m below the ceiling and above the floor
            double lat = 0, lon = 0, bestE = -99, cl = 0, fl = 0;
            for (double la = -40; la <= 40; la += 4)
                for (double lo = -180; lo < 180; lo += 3)
                {
                    double e = SunElevation(k, la, lo);
                    if (e <= bestE || e < 20) continue;
                    Double3 d = Dir(la, lo);
                    double gnd = build.Height.Height(d);
                    if (!Gap(build.Shape, d, gnd, out double c, out double f)) continue;
                    if (c - pqsR - sea > 0.5 || c - f < 1000) continue;
                    bestE = e; lat = la; lon = lo; cl = c; fl = f;
                }
            if (!Check(bestE > 20, "shell: a sunlit site over the full shell (lat " + S(lat) + " lon " + S(lon) + ", ceiling " + S(Math.Round(cl - pqsR - sea)) + " m and floor " + S(Math.Round(fl - pqsR - sea)) + " m from sea level)")) yield break;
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
            Check(cmax - cmin > 60 && cmax < -1000 + 10, "shell: the ceiling is rough and under the crust (depths " + S(Math.Round(-cmax)) + " to " + S(Math.Round(-cmin)) + " m)");
            Check(fmax - fmin > 60, "shell: the floor is rough (depths " + S(Math.Round(-fmax)) + " to " + S(Math.Round(-fmin)) + " m)");

            ConfigNode[] parts = PhysicsSpike.Stack(new[] { "probeCoreOcto2_v2", "batteryBankMini", "SmallTank" });
            Orbit o = new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k);
            ConfigNode n = ProtoVessel.CreateVesselNode("shell boat", VesselType.Probe, o, 0, parts);
            n.SetValue("sit", "SPLASHED"); n.SetValue("landed", "False"); n.SetValue("splashed", "True");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(cl - pqsR - sea - 40)); n.SetValue("hgt", S(-1), true);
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
            // buoyant, it rises to the ceiling: wait until it has settled there (vertical speed under 0.3 m/s), at most 40 s
            yield return new WaitForSecondsRealtime(3);
            until = Time.realtimeSinceStartup + 40;
            while (Math.Abs(v.verticalSpeed) >= 0.3 && Time.realtimeSinceStartup < until) yield return new WaitForSecondsRealtime(0.5f);
            yield return new WaitForSecondsRealtime(1);
            Trace("shell: altitude " + S(Math.Round(v.altitude, 2)) + " vertical speed " + S(Math.Round(v.verticalSpeed, 3)) + " situation " + v.situation);
            int wet = v.parts.Count(x => x.WaterContact);
            Trace("shell: parts in water " + wet + "/" + v.parts.Count);
            // buoyant, it rises against the ceiling: KSP then calls it LANDED (rock contact) though it is under water. The ceiling is
            // read at the craft's own direction (it drifts from the site, and the ceiling is rough).
            Vector3d c0 = k.position, p = v.vesselTransform.position; Vector3 up = (Vector3)(p - c0).normalized;
            Double3 vd = t.Collision.Local(p).Normalized;
            bool gap = Gap(build.Shape, vd, build.Height.Height(vd), out double lc, out double lf);
            double lcAlt = lc - pqsR - sea, lfAlt = lf - pqsR - sea;
            RaycastHit h = Physics.RaycastAll((Vector3)p, up, 5000f, ~0).Where(x => x.collider.GetComponentInParent<Part>() == null).OrderBy(x => x.distance).FirstOrDefault();
            bool hit = h.collider != null;
            Trace("shell: raycast up " + (hit ? "hit " + h.collider.name + " at " + S(Math.Round(h.distance, 1)) + " m" : "no hit") + ", ceiling here " + S(Math.Round(lcAlt, 1)) + " floor " + S(Math.Round(lfAlt, 1)) + " (sea-level altitudes)");
            Check(gap && wet == v.parts.Count && v.altitude < 0 && v.altitude < lcAlt + 12 && v.altitude > lfAlt && Math.Abs(v.verticalSpeed) < 0.5, "shell: the craft is held underwater in the full shell (" + v.situation + ", parts in water " + wet + "/" + v.parts.Count + ", altitude " + S(Math.Round(v.altitude, 2)) + ", ceiling here " + S(Math.Round(lcAlt, 1)) + ")");
            Check(hit && h.distance < 20 && Math.Abs(v.altitude + h.distance - lcAlt) < 25, "shell: rock overhead, raycast up hits the ceiling");
            Shape live = t.Shape.Shape;
            double Air(Vector3 w) => live.Evaluate(t.Collision.Local(w));
            yield return Shot("shell-water", -0.3f, 0.6f, 25);
            Trace("shell: water shot camera density " + S(Math.Round(Air(FlightCamera.fetch.transform.position), 1)));
            // the shell floor's far side (7 to 40 km off) fills the bottom of these views: past the sun's shadow distance (5 km) it was
            // drawn sunlit, a pale band along its horizon. It must have the surface's unlit material (AsteroidSurface.Bury).
            Check(t.Surface.BuriedMaterial != null, "shell: far buried rock has its unlit material (under " + S(Math.Round(t.Surface.BuriedBelow)) + " m from the centre)");
            void Floor(string shot)
            {
                var (r, d) = Band(t, k, shot);
                bool far = r != null && d > 1500;
                if (far) Check(r.sharedMaterial == t.Surface.BuriedMaterial, shot + ": the far shell floor at the bottom (" + S(Math.Round(d)) + " m) is drawn without sunlight (" + r.sharedMaterial.name + ")");
                else Trace(shot + ": nothing far at the bottom" + (r != null ? " (" + r.name + " at " + S(Math.Round(d)) + " m)" : ""));
            }
            Floor("shell-water");
            yield return Shot("shell-water-turned", -0.3f, 2.2f, 25);
            Floor("shell-water-turned");
            yield return Shot("shell-water-pitched", -0.1f, 0.6f, 25);
            Floor("shell-water-pitched");
            // diagnostic: the same view with our ocean hidden, then with the terrain hidden: cracks that stay belong to what is left
            t.Ocean.ShowPieces(false); yield return Shot("shell-water-noocean", -0.3f, 0.6f, 25); t.Ocean.ShowPieces(true);
            // the water itself: the sea surface lies in the rock just over the ceiling, facing up, so with the terrain hidden a camera
            // above it shows the water sheet over the craft
            t.Surface.ShowPieces(false); yield return Shot("shell-water-oceanonly", 0.6f, 0.6f, 250);
            Trace("shell: ocean-only shot camera " + S(Math.Round(k.GetAltitude(FlightCamera.fetch.transform.position), 1)) + " m from sea level"); t.Surface.ShowPieces(true);
            yield return Shot("shell-ceiling", -0.7f, 0.6f, 120);
            Trace("shell: ceiling shot camera density " + S(Math.Round(Air(FlightCamera.fetch.transform.position), 1)));
            yield return Shot("shell-wide", -0.15f, 2.0f, 150);
            Trace("shell: wide shot camera density " + S(Math.Round(Air(FlightCamera.fetch.transform.position), 1)));
        }

        /// <summary>What draws the bottom-centre pixels: every enabled renderer the main camera draws whose mesh the pixel's ray
        /// hits (exact triangle test on readable meshes, bounds only otherwise), nearest first: name, parents, layer, shader, distance,
        /// altitude from sea level, facing, normal against up and sun; and the cameras that draw that layer. Also the lighting state.</summary>
        private (Renderer, float) Band(PlanetTerrain t, CelestialBody k, string name)
        {
            Renderer first = null; float firstD = 0;
            Camera c = FlightCamera.fetch.mainCamera;
            Vector3 sun = (Vector3)(Planetarium.fetch.Sun.position - (Vector3d)c.transform.position).normalized;
            Trace(name + " light: shadowDistance " + S(QualitySettings.shadowDistance) + " cascades " + QualitySettings.shadowCascades + " shadows " + QualitySettings.shadows
                + ", cameraAlt " + S(Math.Round(FlightCamera.fetch.cameraAlt, 1)) + " ocean " + k.ocean + ", ambient " + RenderSettings.ambientMode + " " + RenderSettings.ambientLight
                + ", _LocalCameraPos.w " + S(Shader.GetGlobalVector("_LocalCameraPos").w) + " fog colour " + Shader.GetGlobalColor("_UnderwaterFogColor") + " max albedo " + S(Shader.GetGlobalFloat("_UnderwaterMaxAlbedoFog"))
                + " albedo scalar " + S(Shader.GetGlobalFloat("_UnderwaterAlbedoDistanceScalar")) + ", sun elevation " + S(Math.Round(Mathf.Asin(Vector3.Dot(sun, FlightCamera.fetch.upAxis)) * Mathf.Rad2Deg, 1)));
            foreach (Light l in FindObjectsOfType<Light>())
                if (l.enabled && l.type == LightType.Directional) Trace(name + " light " + l.name + " intensity " + S(l.intensity) + " cull " + l.cullingMask + " shadows " + l.shadows);
            Renderer[] all = FindObjectsOfType<Renderer>();
            foreach (float y in new[] { 0.02f, 0.06f })
            {
                Ray ray = c.ViewportPointToRay(new Vector3(0.5f, y, 0));
                var hits = new List<(float d, Renderer r, string how)>();
                foreach (Renderer r in all)
                {
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || (c.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                    if (!r.bounds.IntersectRay(ray, out float bd)) continue;
                    MeshFilter mf = r.GetComponent<MeshFilter>();
                    Mesh m = mf != null ? mf.sharedMesh : null;
                    if (m == null || !m.isReadable) { hits.Add((bd, r, "bounds only")); continue; }
                    Matrix4x4 w2l = r.transform.worldToLocalMatrix, l2w = r.transform.localToWorldMatrix;
                    Vector3 o = w2l.MultiplyPoint3x4(ray.origin), dir = w2l.MultiplyVector(ray.direction);
                    Vector3[] v = m.vertices; int[] tri = m.triangles;
                    float best = float.MaxValue; Vector3 bn = Vector3.zero;
                    for (int i = 0; i < tri.Length; i += 3)
                    {
                        Vector3 a = v[tri[i]], e1 = v[tri[i + 1]] - a, e2 = v[tri[i + 2]] - a;
                        Vector3 pv = Vector3.Cross(dir, e2); float det = Vector3.Dot(e1, pv);
                        if (Mathf.Abs(det) < 1e-12f) continue;
                        float inv = 1 / det; Vector3 tv = o - a; float u = Vector3.Dot(tv, pv) * inv;
                        if (u < 0 || u > 1) continue;
                        Vector3 qv = Vector3.Cross(tv, e1); float w = Vector3.Dot(dir, qv) * inv;
                        if (w < 0 || u + w > 1) continue;
                        float d = Vector3.Dot(e2, qv) * inv;
                        if (d > 0 && d < best) { best = d; bn = Vector3.Cross(e1, e2); }
                    }
                    if (best == float.MaxValue) continue;
                    Vector3 wn = l2w.MultiplyVector(bn).normalized, hp = ray.GetPoint(best), upv = (hp - (Vector3)k.position).normalized;
                    hits.Add((best, r, (Vector3.Dot(wn, ray.direction) < 0 ? "front" : "BACK") + " face, normal.up " + S(Math.Round(Vector3.Dot(wn, upv), 2)) + " normal.sun " + S(Math.Round(Vector3.Dot(wn, sun), 2))));
                }
                foreach (var hh in hits.OrderBy(x => x.d).Take(4))
                {
                    Renderer r = hh.r; Transform tp = r.transform.parent;
                    string path = r.name + (tp != null ? " < " + tp.name + (tp.parent != null ? " < " + tp.parent.name : "") : "");
                    string cams = string.Join(",", Camera.allCameras.Where(x => (x.cullingMask & (1 << r.gameObject.layer)) != 0).Select(x => x.name).ToArray());
                    Vector3 hp = ray.GetPoint(hh.d);
                    Bounds b = r.bounds;
                    Trace(name + " y=" + S(y) + ": " + path + " layer " + r.gameObject.layer + " shader " + (r.sharedMaterial != null ? r.sharedMaterial.shader.name : "none") + " at " + S(Math.Round(hh.d))
                        + " m, altitude " + S(Math.Round(k.GetAltitude(hp))) + ", " + hh.how + ", bounds size " + S(Math.Round(b.size.magnitude)) + " altitude " + S(Math.Round(k.GetAltitude(b.center)))
                        + ", ours " + (r.transform.IsChildOf(t.Surface.transform) ? "surface" : t.Ocean != null && r.transform.IsChildOf(t.Ocean.transform) ? "ocean" : "no") + ", cameras " + cams);
                }
                if (hits.Count == 0) Trace(name + " y=" + S(y) + ": no renderer");
                else if (y == 0.02f) { var n0 = hits.OrderBy(x => x.d).First(); first = n0.r; firstD = n0.d; }
            }
            return (first, firstD);
        }

        /// <summary>The same site's normal ground with the shell recipe on: a probe landed on it, the ground rendered and solid under it.</summary>
        private IEnumerator Surface()
        {
            CelestialBody k = FlightGlobals.Bodies.First(b => b.bodyName == (SurfaceOnly ?? "Vall"));
            PlanetTerrain t0 = PlanetTerrain.Instance;
            Vector3d d0 = k.GetRelSurfaceNVector(_lat, _lon);
            double gnd = (t0 != null && t0.Body == k ? t0.Heights.Height(new Double3(d0.x, d0.y, d0.z)) : k.pqsController.GetSurfaceHeight(d0)) - k.Radius;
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
            // the wide camera must be in open air: 400 m away at a low pitch it can sit inside a hill, and a shot from inside rock
            // shows only back-culled terrain (thin slits and a dark sky-coloured area) - not cracks. Raise the pitch until it is out.
            float pw = 0.15f;
            FlightCamera fc = FlightCamera.fetch;
            for (; pw < 0.9f; pw += 0.05f)
            {
                fc.SetDistance(400); fc.camPitch = pw; fc.camHdg = 2.0f;
                yield return new WaitForSecondsRealtime(1.5f);
                if (t.Shape.Shape.Evaluate(cam()) < -10) break;
            }
            Trace("surface: wide shot pitch " + S(Math.Round(pw, 2)));
            yield return Shot("surface-wide", pw, 2.0f, 400);
            Check(t.Shape.Shape.Evaluate(cam()) < 0, "surface: the wide shot camera is in open air");
            if (t.Ocean != null) { t.Ocean.ShowPieces(false); yield return Shot("surface-wide-noocean", pw, 2.0f, 400); t.Ocean.ShowPieces(true); }
            Trace("surface: wide shot camera density " + S(Math.Round(t.Shape.Shape.Evaluate(cam()), 1)));
            // the stock terrain limit is off: pitched to look up from below, the camera goes under the ground
            fc.SetDistance(60); fc.camPitch = -0.6f; fc.camHdg = 0.6f;
            yield return new WaitForSecondsRealtime(2f);
            Double3 cl = cam(); double under = t.Heights.Height(cl.Normalized) - cl.Length;
            Trace("surface: camera pitch " + S(Math.Round(fc.camPitch, 2)) + ", " + S(Math.Round(under, 1)) + " m under the ground");
            Check(under > 10, "surface: the camera goes through the ground (" + S(Math.Round(under, 1)) + " m under it)");
            yield return Shot("surface-camera-under", -0.6f, 0.6f, 60);
        }
    }
}
