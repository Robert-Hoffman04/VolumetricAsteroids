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
    /// Planets milestone 4: stock PQS off on replaced bodies with our colliders and sites. Kerbal X on the pad (sits, launches),
    /// Bug-E Buggy on Kerbin grass (settles, drives, vessel switch), Two-Stage Lander landed on the Mun (still, no jitter), and a
    /// probe falling from Kerbin's SOI into the Mun's. Each scene: per frame from its start, drawn and built PQ quads on replaced
    /// bodies. Words: any of pad rover mun soi (default all).
    /// </summary>
    public class PlanetGroundTest : DevTest
    {
        public string[] Only = new string[0];
        private bool _done;
        protected override bool Complete => _done;
        private bool Want(string w) => Only.Length == 0 || Only.Contains(w);
        private StockFrameWatch _watch;
        private static string Ships => KSPUtil.ApplicationRootPath + "Ships/";

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(3);
            // "planetground first 4:-1 6:200 ... [pad rover mun]": the first build's variants (floor:radius), timed per scene
            if (Only.Contains("first"))
            {
                string[] variants = Only.Where(w => w.Contains(":")).ToArray();
                string[] scenes = Only.Where(w => w == "pad" || w == "rover" || w == "mun").ToArray();
                if (scenes.Length == 0) scenes = new[] { "pad", "rover", "mun" };
                foreach (string v in variants)
                    foreach (string sc in scenes) yield return Guarded(Timed(sc, v), "first " + v + " " + sc);
                _done = true; yield break;
            }
            if (Want("pad")) yield return Guarded(Pad(), "pad");
            if (Want("rover")) yield return Guarded(Rover(), "rover");
            if (Want("mun")) yield return Guarded(Mun("mun"), "mun");
            if (Want("soi")) yield return Guarded(Soi(), "soi");
            // dev only: a dig 300 m from the pad, where lower-detail grid-meshed pieces meet the dug ones
            if (Only.Contains("seam")) yield return Guarded(Seam(), "seam");
            // dev only, never by default: the same Mun landing with stock's terrain (planets off), to compare how still it sits
            if (Only.Contains("munstock")) { Settings.Planets = false; yield return Guarded(Mun("munstock"), "munstock"); Settings.Planets = true; }
            _done = true;
        }

        // ---- helpers ----

        private void Watch()
        {
            if (_watch != null) UnityEngine.Object.Destroy(_watch.gameObject);
            _watch = new GameObject("planet frame watch").AddComponent<StockFrameWatch>();
            UnityEngine.Object.DontDestroyOnLoad(_watch.gameObject);
        }

        private void Frames(string what)
        {
            Trace(what + " frame check: " + _watch.Report() + "; spheres refused " + PlanetSphere.Refused + ", reset " + PlanetSphere.Resets);
            Check(_watch.FramesWithStock == 0 && _watch.FramesWithQuads == 0 && _watch.ActiveSpheres == 0 && _watch.Frames > 0,
                what + ": no PQ quad drawn or built, no replaced sphere active, in any of " + _watch.Frames + " frames from scene start");
        }

        private void Launch(string craft, string site)
        {
            string path = Ships + craft + ".craft";
            ConfigNode cn = ConfigNode.Load(path);
            VesselCrewManifest m = VesselCrewManifest.FromConfigNode(cn);
            m = HighLogic.CurrentGame.CrewRoster.DefaultCrewForVessel(cn, m);
            Watch();
            FlightDriver.StartWithNewLaunch(path, "Squad/Flags/default", site, m);
        }

        private IEnumerator Ready(string what)
        {
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed
                && (!Settings.Planets || PlanetTerrain.Instance != null && PlanetTerrain.Instance.ShownAt >= 0), 240, what + " flight ready");
            PlanetTerrain t = PlanetTerrain.Instance;
            if (!Settings.Planets) { yield return new WaitForSecondsRealtime(5); yield break; }
            Trace(what + ": ground ready " + S(Math.Round(t.ShownAt, 1)) + " s after scene start; body " + (t.Body != null ? t.Body.bodyName : "none") + "; colliders "
                + (t.Collision != null ? t.Collision.Chunks + " chunks, " + t.Collision.Triangles + " triangles" : "none"));
        }

        /// <summary>Waits until the vessel has come to rest after unpacking (under 0.2 m/s for a second), at most some seconds.</summary>
        private IEnumerator Settle(Vessel v, string what, float most)
        {
            float end = Time.time + most, calm = -1;
            while (Time.time < end && v != null)
            {
                yield return new WaitForFixedUpdate();
                if (v.packed || v.srf_velocity.magnitude > 0.2) { calm = -1; continue; }
                if (calm < 0) calm = Time.time;
                else if (Time.time - calm > 1) break;
            }
            Trace(what + ": settled after unpack " + (calm >= 0 ? "yes" : "NO") + ", speed " + S(Math.Round(v.srf_velocity.magnitude, 3)) + " m/s");
        }

        /// <summary>The vessel's lowest point over the ground for a while: how much it moves and whether it ever sinks; and how far it
        /// slides along the ground (body-fixed, from latitude and longitude).</summary>
        private IEnumerator Still(string what, float seconds, double maxSpeed, double maxJitter, Vessel v = null, double maxDrift = double.PositiveInfinity)
        {
            v = v ?? FlightGlobals.ActiveVessel;
            double lo = double.MaxValue, hi = double.MinValue, fastest = 0;
            // body-fixed, in doubles (single floats of a body-local point 600 km out are 6 cm apart)
            Vector3d Fixed(Vector3d w) => v.mainBody.GetRelSurfacePosition(v.mainBody.GetLatitude(w), v.mainBody.GetLongitude(w), 0);
            Vector3d comStart = Fixed(v.CoMD), rootStart = Fixed(v.rootPart.transform.position);
            float end = Time.time + seconds;
            while (Time.time < end)
            {
                yield return new WaitForFixedUpdate();
                if (v == null) break;
                double h = v.altitude - v.terrainAltitude;
                lo = Math.Min(lo, h); hi = Math.Max(hi, h);
                fastest = Math.Max(fastest, v.srf_velocity.magnitude);
            }
            PlanetTerrain t = PlanetTerrain.Instance;
            // Slide = the centre of mass's move along the ground, body-fixed. Not latitude/longitude: those follow the root part,
            // which rocks on wheel suspension (the rover's root moved 0.086 m while its centre of mass moved 0.034 m).
            Vector3 up = (v.CoMD - v.mainBody.position).normalized;
            Vector3d comMove = Fixed(v.CoMD) - comStart;
            double drift = comMove.magnitude;
            if (Physics.Raycast(v.CoMD + up * 3, -up, out RaycastHit hit, 50, 1 << 15))
            {
                Vector3 down = Vector3.ProjectOnPlane(-up, hit.normal).normalized;
                // the downhill direction, as a point a metre away, in the same body-fixed frame
                Vector3d downFixed = Fixed(v.CoMD + (Vector3d)down) - Fixed(v.CoMD);
                double along = Vector3d.Dot(comMove, downFixed.normalized);
                double root = (Fixed(v.rootPart.transform.position) - rootStart).magnitude;
                double slope = Vector3.Angle(hit.normal, up);
                Trace(what + ": ground slope " + S(Math.Round(slope, 2)) + " deg, moved along downhill " + S(Math.Round(along, 3)) + " m of " + S(Math.Round(drift, 3))
                    + " m horizontal (centre of mass), root part " + S(Math.Round(root, 3)) + " m; brakes " + v.ActionGroups[KSPActionGroup.Brakes]);
            }
            Trace(what + " (" + v.vesselName + "): over " + seconds + " s height over terrain " + S(Math.Round(lo, 3)) + " to " + S(Math.Round(hi, 3)) + " m, fastest " + S(Math.Round(fastest, 3))
                + " m/s, centre of mass slid " + S(Math.Round(drift, 3)) + " m along the ground, situation " + v.situation + ", planets " + (Settings.Planets ? "on" : "off")
                + (t != null && t.Collision != null ? ", collider drift " + S(Math.Round(t.Collision.LargestDrift, 4)) + " m" : ""));
            Check(v.situation == Vessel.Situations.LANDED || v.situation == Vessel.Situations.PRELAUNCH, what + ": landed (" + v.situation + ")");
            Check(fastest < maxSpeed && hi - lo < maxJitter && lo > -2 && drift < maxDrift, what + ": sits still (speed under " + maxSpeed + " m/s, height moves under " + maxJitter
                + " m, slides under " + maxDrift + " m, never below ground)");
        }

        private string Under(Vessel v)
        {
            Vector3 up = (v.CoMD - v.mainBody.position).normalized;
            if (!Physics.Raycast(v.CoMD + up * 2, -up, out RaycastHit hit, 50, 1 << 15)) return "nothing";
            return hit.collider.name + " (" + S(Math.Round(hit.distance - 2, 2)) + " m below the centre of mass)";
        }

        private IEnumerator Shot(string name, float pitch, float hdg, float dist)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(dist); cam.camPitch = pitch; cam.camHdg = hdg;
            yield return new WaitForSecondsRealtime(3);
            yield return Until(() => !PlanetTerrain.Instance.Surface.Busy, 60, "surface settles");
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".png");
            yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
            GameEvents.onShowUI.Fire();
        }

        private static ConfigNode Node(Vessel v)
        {
            var n = new ConfigNode("VESSEL");
            v.BackupVessel().Save(n);
            return n;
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

        private IEnumerator Fly(List<ConfigNode> vessels, int focus, string what)
        {
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            var ids = new List<Guid>();
            foreach (ConfigNode n in vessels) { var pv = new ProtoVessel(n, g); g.flightState.protoVessels.Add(pv); ids.Add(pv.vesselID); }
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            Watch();
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(p => p.vesselID == ids[focus]));
            yield return new WaitForSecondsRealtime(2);
            yield return Ready(what);
        }

        // ---- first build variants ----

        private static ConfigNode _rover, _lander;

        private class FrameTimes : MonoBehaviour
        {
            public readonly List<float> Ms = new List<float>();
            public readonly List<int> Frames = new List<int>();
            public readonly HashSet<int> Gc = new HashSet<int>(), Test = new HashSet<int>();
            public bool On;
            private int _gc = System.GC.CollectionCount(0);
            private void Update()
            {
                int g = System.GC.CollectionCount(0);
                if (On) { Ms.Add(Time.unscaledDeltaTime * 1000); Frames.Add(Time.frameCount - 1); if (g != _gc) Gc.Add(Time.frameCount - 1); }
                _gc = g;
            }
        }

        private IEnumerator Timed(string scene, string variant)
        {
            string[] fr = variant.Split(':');
            Settings.PlanetFirstFloor = int.Parse(fr[0]);
            Settings.PlanetFirstRadius = double.Parse(fr[1], System.Globalization.CultureInfo.InvariantCulture);
            string tag = "first " + variant + " " + scene;
            float asked = 0;
            if (scene == "pad") { asked = Time.realtimeSinceStartup; Launch("VAB/Kerbal X", "LaunchPad"); }
            else if (scene == "rover")
            {
                if (_rover == null)
                {
                    Launch("SPH/Bug-E Buggy", "Runway");
                    yield return Ready("runway");
                    Vessel b = FlightGlobals.ActiveVessel;
                    _rover = Node(b);
                    PlaceLanded(_rover, b.mainBody, -0.0486, -74.78, Math.Max(0.3, b.altitude - b.terrainAltitude));
                }
                asked = Time.realtimeSinceStartup;
                yield return FlyOnly(new List<ConfigNode> { _rover.CreateCopy() });
            }
            else
            {
                if (_lander == null)
                {
                    Launch("VAB/Two-Stage Lander", "LaunchPad");
                    yield return Ready("lander on the pad");
                    Vessel b = FlightGlobals.ActiveVessel;
                    _lander = Node(b);
                    CelestialBody mun = FlightGlobals.GetBodyByName("Mun");
                    Vector3d sun = (FlightGlobals.Bodies[0].position - mun.position).normalized;
                    Vector3d under = mun.position + sun * mun.Radius;
                    PlaceLanded(_lander, mun, Math.Max(-60, Math.Min(60, mun.GetLatitude(under) + 20)), mun.GetLongitude(under), Math.Max(0.5, b.altitude - b.terrainAltitude) + 0.3);
                }
                asked = Time.realtimeSinceStartup;
                yield return FlyOnly(new List<ConfigNode> { _lander.CreateCopy() });
            }
            yield return Until(() => HighLogic.LoadedSceneIsFlight && PlanetTerrain.Instance != null && PlanetTerrain.Instance.StartedAt > asked && PlanetTerrain.Instance.ShownAt >= 0 && PlanetTerrain.Instance.Surface != null, 240, tag + " released");
            PlanetTerrain t = PlanetTerrain.Instance;
            AsteroidSurface surf = t.Surface;
            float released = Time.realtimeSinceStartup;
            var ft = new GameObject("frame times").AddComponent<FrameTimes>();
            surf.WorstUploadMs = 0;
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(scene == "pad" ? 70 : 25); cam.camPitch = 0.12f; cam.camHdg = 2.4f;
            yield return null; yield return null;
            ft.On = true;
            MainClock.Log.Clear();
            string safe = variant.Replace(":", "_").Replace("-", "m");
            ft.Test.Add(Time.frameCount);
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-first-" + safe + "-" + scene + "-release.png");
            bool coarseAtRelease = surf.Coarse;
            yield return Until(() => surf == null || surf.DetailAt >= 0, 300, tag + " full detail");
            ft.On = false;
            double swapMs = surf != null ? surf.LastSwapMs : -1;
            var slowMod = MainClock.Log.GroupBy(x => x.Frame).ToDictionary(x => x.Key, x => x.First());
            for (int i = 1; i < ft.Ms.Count; i++)
                if (ft.Ms[i] > 50)
                    Trace("NOTE " + tag + " slow frame #" + ft.Frames[i] + " (" + i + " after release) " + S(Math.Round(ft.Ms[i], 1)) + " ms" + (ft.Test.Contains(ft.Frames[i]) ? " [test screenshot]" : "")
                        + (ft.Gc.Contains(ft.Frames[i]) ? " [GC]" : "") + "; mod " + (slowMod.TryGetValue(ft.Frames[i], out var sm) ? S(Math.Round(sm.Ms, 1)) + " ms: " + sm.Steps : "under " + S(MainClock.Keep) + " ms"));
            List<float> ms = ft.Ms.Skip(1).ToList();
            float most = ms.Count > 0 ? ms.Max() : 0, avg = ms.Count > 0 ? ms.Average() : 0;
            int slow = ms.Count(x => x > 50);
            double full = surf != null && surf.DetailAt >= 0 ? surf.DetailAt - t.StartedAt : -1;
            Trace("TIMING " + tag + ": behind loading " + S(Math.Round(t.ShownAt, 1)) + " s, full detail " + S(Math.Round(full, 1)) + " s after scene start, coarse at release " + coarseAtRelease
                + "; refinement " + ms.Count + " frames, max " + S(Math.Round(most, 1)) + " ms, avg " + S(Math.Round(avg, 1)) + " ms, over 50 ms " + slow + ", worst upload " + S(Math.Round(surf.WorstUploadMs, 2))
                + " ms, full swap " + S(Math.Round(swapMs, 1)) + " ms; colliders " + t.Collision.Chunks + " chunks");
            UnityEngine.Object.Destroy(ft.gameObject);
            yield return new WaitForSecondsRealtime(1);
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-first-" + safe + "-" + scene + "-full.png");
            yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
            GameEvents.onShowUI.Fire();
            Check(full > 0, tag + ": reached full detail");
            yield return new WaitForSecondsRealtime(3);
            if (t.Collision != null)
            {
                var mc = t.Collision.MaskCheck();
                Check(mc.differ == 0, tag + ": colliders meshed with the drawn level-0 pieces' neighbour masks (" + mc.attached + " attached, " + mc.strip + " at a coarser border, " + mc.differ + " differ; " + t.Collision.Remasked + " remeshed after swaps)");
                // "border": the camera far from the craft, so the full-detail zone (around the camera) ends among the craft's colliders
                if (Only.Contains("border"))
                {
                    FlightCamera c2 = FlightCamera.fetch;
                    // the craft's own viewpoint keeps detail full around it, so the border reaches its colliders only at middle
                    // distances (900 m out found none): step out until colliders sit on it
                    foreach (float far in new[] { 120f, 200f, 320f, 500f })
                    {
                        c2.SetDistance(far); c2.camPitch = 0.5f;
                        float until = Time.realtimeSinceStartup + 12;
                        while (Time.realtimeSinceStartup < until && t.Collision.MaskCheck().strip == 0) yield return new WaitForSecondsRealtime(0.5f);
                        if (t.Collision.MaskCheck().strip > 0) break;
                    }
                    yield return new WaitForSecondsRealtime(5); // swaps settle and remeshed colliders attach
                    var bc = t.Collision.MaskCheck();
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-first-" + safe + "-" + scene + "-border.png");
                    Check(bc.strip > 0 && bc.differ == 0, tag + " border: camera " + S(Math.Round(c2.Distance)) + " m out, colliders at a coarser border " + bc.strip + " of " + bc.attached + " attached, " + bc.differ + " differ; " + t.Collision.Remasked + " remeshed after swaps");
                    c2.SetDistance(scene == "pad" ? 70 : 25);
                }
            }
        }

        private IEnumerator FlyOnly(List<ConfigNode> vessels)
        {
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.protoVessels.Clear();
            foreach (ConfigNode n in vessels) g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            Watch();
            FlightDriver.StartAndFocusVessel(g2, 0);
            yield return new WaitForSecondsRealtime(2);
        }

        // ---- scenarios ----

        private IEnumerator Seam()
        {
            Launch("VAB/Kerbal X", "LaunchPad");
            yield return Ready("seam");
            Vessel v = FlightGlobals.ActiveVessel;
            PlanetTerrain t = PlanetTerrain.Instance;
            Vector3 lp = v.mainBody.pqsController.transform.InverseTransformPoint(v.transform.position);
            Double3 dir = new Double3(lp.x, lp.y, lp.z).Normalized;
            Double3 side = Double3.Cross(dir, new Double3(0, 1, 0)).Normalized;
            yield return Shot("seam-before", 1.2f, 0f, 900);
            foreach (double away in new[] { 300.0, 330.0 })
            {
                Double3 d = (dir + side * (away / t.Stack.Sphere.Radius)).Normalized;
                Double3 at = d * t.Stack.Height(d);
                t.Surface.Dig(new DigCapsule(at, at + side * 20, 18));
            }
            yield return new WaitForSecondsRealtime(2);
            yield return Shot("seam-dug", 1.2f, 0f, 900);
            yield return Shot("seam-close", 0.6f, 0f, 1400);
            Trace("seam: digs " + t.Surface.Digs + ", last dig build " + S(Math.Round(t.Surface.LastDigMs)) + " ms");
            Check(t.Surface.Digs > 0, "seam: dug next to grid-meshed terrain");
        }

        private IEnumerator Pad()
        {
            Launch("VAB/Kerbal X", "LaunchPad");
            yield return Ready("pad");
            Vessel v = FlightGlobals.ActiveVessel;
            Trace("pad: under the vessel " + Under(v));
            var ksc = UnityEngine.Object.FindObjectsOfType<PQSCity>().Where(c => c.sphere == v.mainBody.pqsController).ToList();
            int shown = ksc.Sum(c => c.GetComponentsInChildren<Renderer>(false).Count(r => r.enabled));
            Trace("pad: " + ksc.Count + " PQSCity sites, " + shown + " renderers shown: " + string.Join(", ", ksc.Select(c => c.name).ToArray()));
            Check(shown > 0, "pad: KSC drawn with the sphere off");
            yield return Still("pad", 8, 0.3, 0.1);
            yield return Shot("pad-ksc", 0.1f, 2.4f, 60);
            Frames("pad");
            // lift-off
            double start = v.altitude;
            v.OnFlyByWire += s => s.mainThrottle = 1;
            FlightInputHandler.state.mainThrottle = 1;
            KSP.UI.Screens.StageManager.ActivateNextStage();
            float end = Time.time + 20;
            while (Time.time < end && v != null && v.altitude - start < 1000) yield return null;
            Trace("pad: climbed " + S(Math.Round(v.altitude - start, 1)) + " m after staging, vertical speed " + S(Math.Round(v.verticalSpeed, 1)) + " m/s");
            Check(v.altitude - start > 100 && v.verticalSpeed > 5, "pad: launches");
            // the coast east of the space center, from the climbing rocket: our ocean beside our land
            PlanetTerrain t = PlanetTerrain.Instance;
            Trace("pad: ocean " + (t.Ocean != null ? t.Ocean.Pieces + " pieces, " + t.Ocean.Triangles + " triangles, ready " + t.Ocean.Ready : "none"));
            Check(t.Ocean != null, "pad: Kerbin's ocean drawn by us");
            yield return Shot("coast", 0.35f, 1.6f, 80);
        }

        private IEnumerator Rover()
        {
            Launch("SPH/Bug-E Buggy", "Runway");
            yield return Ready("runway");
            Vessel v = FlightGlobals.ActiveVessel;
            double above = v.altitude - v.terrainAltitude;
            Trace("runway: buggy " + S(Math.Round(above, 2)) + " m over terrain; under " + Under(v));
            ConfigNode rover = Node(v);
            CelestialBody k = v.mainBody;
            const double lat = -0.0486, lon = -74.78; // grass west of the space center
            PlaceLanded(rover, k, lat, lon, Math.Max(0.3, above));
            ConfigNode probe = ProtoVessel.CreateVesselNode("grass probe", VesselType.Probe, new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Planetarium.GetUniversalTime(), k), 0,
                new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
            PlaceLanded(probe, k, lat + 0.0008, lon, 0.5);
            yield return Fly(new List<ConfigNode> { rover, probe }, 0, "rover");
            v = FlightGlobals.ActiveVessel;
            Trace("rover: under " + Under(v));
            Check(Under(v).StartsWith("planet chunk"), "rover: stands on our planet colliders");
            // parked: free wheels roll down even a 0.14 deg slope (seen: 0.099 of 0.103 m straight downhill), as they would on stock ground
            v.ActionGroups.SetGroup(KSPActionGroup.Brakes, true);
            yield return Settle(v, "rover", 20);
            yield return Still("rover", 8, 0.3, 0.1, v, 0.1);
            Frames("rover settle");
            // drive
            FlightInputCallback drive = s => { s.wheelThrottle = 1; s.wheelSteer = 0.1f; };
            v.OnFlyByWire += drive;
            ActionGroups(v);
            Vector3d from = v.GetWorldPos3D();
            double lo = double.MaxValue, hi = double.MinValue, fastest = 0;
            float end = Time.time + 12;
            while (Time.time < end)
            {
                yield return new WaitForFixedUpdate();
                double h = v.altitude - v.terrainAltitude; lo = Math.Min(lo, h); hi = Math.Max(hi, h);
                fastest = Math.Max(fastest, v.srf_velocity.magnitude);
            }
            double moved = (v.GetWorldPos3D() - from).magnitude;
            Trace("rover: drove " + S(Math.Round(moved, 1)) + " m, top speed " + S(Math.Round(fastest, 1)) + " m/s, height over terrain " + S(Math.Round(lo, 2)) + " to " + S(Math.Round(hi, 2)) + " m; under " + Under(v));
            Check(moved > 10 && lo > -1 && hi < 3, "rover: drives on the grass without sinking or flying off");
            v.OnFlyByWire -= drive;
            yield return Shot("rover-grass", 0.25f, 0.8f, 18);
            // vessel switch to the probe beside it
            Vessel p = FlightGlobals.VesselsLoaded.FirstOrDefault(x => x.vesselName == "grass probe");
            if (Check(p != null, "rover: the probe beside it is loaded"))
            {
                FlightGlobals.ForceSetActiveVessel(p);
                yield return Until(() => FlightGlobals.ActiveVessel == p, 30, "active vessel is the probe");
                yield return Settle(p, "switched to probe", 20);
                yield return Still("switched to probe", 5, 0.3, 0.1, p, 0.1);
            }
            Frames("rover + switch");
        }

        private static void ActionGroups(Vessel v)
        {
            v.ActionGroups.SetGroup(KSPActionGroup.Brakes, false);
        }

        private IEnumerator Mun(string what)
        {
            Launch("VAB/Two-Stage Lander", "LaunchPad");
            yield return Ready("lander on the pad");
            Vessel v = FlightGlobals.ActiveVessel;
            double above = v.altitude - v.terrainAltitude;
            ConfigNode n = Node(v);
            CelestialBody mun = FlightGlobals.GetBodyByName("Mun");
            Vector3d sun = (FlightGlobals.Bodies[0].position - mun.position).normalized;
            Vector3d under = mun.position + sun * mun.Radius;
            double lat = Math.Max(-60, Math.Min(60, mun.GetLatitude(under) + 20)), lon = mun.GetLongitude(under);
            PlaceLanded(n, mun, lat, lon, Math.Max(0.5, above) + 0.3);
            yield return Fly(new List<ConfigNode> { n }, 0, what);
            v = FlightGlobals.ActiveVessel;
            Trace(what + ": under " + Under(v));
            if (Settings.Planets) Check(Under(v).StartsWith("planet chunk"), "mun: stands on our planet colliders");
            yield return Still(what + " settle", 6, 1.5, 1.0);
            yield return Settle(v, what, 20);
            yield return Still(what, 10, 0.05, 0.02, v, 0.05);
            if (!Settings.Planets) yield break;
            yield return Shot("mun-lander", 0.2f, 0.6f, 25);
            Frames("mun");
        }

        private IEnumerator Soi()
        {
            CelestialBody kerbin = FlightGlobals.GetBodyByName("Kerbin"), mun = FlightGlobals.GetBodyByName("Mun");
            double ut = Planetarium.GetUniversalTime();
            Vector3d r = mun.orbit.getRelativePositionAtUT(ut), vel = mun.orbit.getOrbitalVelocityAtUT(ut);
            Vector3d dir = r.normalized;
            var o = new Orbit();
            o.UpdateFromStateVectors(r + dir * (mun.sphereOfInfluence + 4000), vel - dir * 800, kerbin, ut);
            ConfigNode n = ProtoVessel.CreateVesselNode("soi probe", VesselType.Probe, o, 0, new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
            yield return Fly(new List<ConfigNode> { n }, 0, "soi");
            Vessel v = FlightGlobals.ActiveVessel;
            Check(v.mainBody == kerbin, "soi: starts in Kerbin's SOI (" + v.mainBody.bodyName + ")");
            yield return Until(() => FlightGlobals.ActiveVessel.mainBody == mun, 60, "Mun SOI");
            yield return new WaitForSecondsRealtime(3);
            PlanetTerrain t = PlanetTerrain.Instance;
            Check(t.Body == mun, "soi: our terrain moved to the Mun (" + (t.Body != null ? t.Body.bodyName : "none") + ")");
            Check(!kerbin.pqsController.isActive && !kerbin.pqsController.isAlive && !mun.pqsController.isActive && !mun.pqsController.isAlive, "soi: neither sphere started");
            Frames("soi");
        }
    }
}
