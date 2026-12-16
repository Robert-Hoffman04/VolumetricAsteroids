using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using VolumetricAsteroids;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroidsDev
{
    /// <summary>Starts <see cref="LoadPerf"/> on the word "loadperf" (kept out of DevStart's list).</summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class LoadPerfStart : MonoBehaviour
    {
        private void Start()
        {
            string file = KSPUtil.ApplicationRootPath + "volasteroids-test.txt";
            string[] words = File.Exists(file) ? File.ReadAllText(file).Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries) : new string[0];
            if (words.Length == 0 || words[0] != "loadperf") return;
            var go = new GameObject("VolumetricAsteroids loadperf");
            DontDestroyOnLoad(go);
            go.AddComponent<LoadPerf>().Words = words.Skip(1).ToArray();
        }
    }

    /// <summary>
    /// "loadperf": what the player sees while flight loads, and frame times while landing, on replaced planets. Every presented frame is
    /// timed (end of frame to end of frame) with whether the loading picture was on it, and the mod's main-thread steps (MainClock).
    /// Cases: (a) launch Kerbal X to the pad from the space center, (b) from the pad to a probe landed on the Mun (a scene load, as the
    /// tracking station's fly), (c) to a probe 8 km over the Mun, then a forced-velocity descent to the ground (150 m/s, slowing to 4 m/s).
    /// A frozen frame that follows a frame drawn without the loading picture is a freeze the player sees on the old picture.
    /// </summary>
    public sealed class LoadPerf : DevTest
    {
        public string[] Words = new string[0];
        private bool _done;
        protected override bool Complete => _done;

        private struct Frame { public int N; public double T, Ms; public bool Mask; public GameScenes Scene; public int Gc; public float Alt; }
        private readonly List<Frame> _frames = new List<Frame>();
        private double _requestAt = -1;
        private static readonly double Tick = 1000.0 / Stopwatch.Frequency;
        private static double Now => Stopwatch.GetTimestamp() * Tick;
        private string _case = "";
        private int _shots;

        private static readonly FieldInfo MaskInst = typeof(LoadingBufferMask).GetField("Instance", BindingFlags.NonPublic | BindingFlags.Static);
        private static bool MaskShown()
        {
            var m = MaskInst?.GetValue(null) as LoadingBufferMask;
            return m != null && m.camera != null && m.camera.enabled && m.loadingObject != null && m.loadingObject.activeSelf;
        }

        private IEnumerator Record()
        {
            double last = Now;
            var eof = new WaitForEndOfFrame();
            for (;;)
            {
                yield return eof;
                double t = Now;
                float alt = HighLogic.LoadedSceneIsFlight && FlightGlobals.ActiveVessel != null ? (float)FlightGlobals.ActiveVessel.altitude : -1;
                _frames.Add(new Frame { N = Time.frameCount, T = t, Ms = t - last, Mask = MaskShown(), Scene = HighLogic.LoadedScene, Gc = GC.CollectionCount(0), Alt = alt });
                last = t;
            }
        }

        private void Requested(GameScenes s) { _requestAt = Now; Trace("NOTE " + _case + ": scene " + s + " requested at frame " + Time.frameCount + ", mask shown " + MaskShown()); }

        protected override IEnumerator Run()
        {
            StartCoroutine(Record());
            MainClock.Keep = 4;
            GameEvents.onGameSceneLoadRequested.Add(Requested);
            yield return new WaitForSecondsRealtime(5);
            Trace("game " + Versioning.GetVersionString() + ", Unity " + Application.unityVersion + ", planets " + Settings.Planets + ", upload budget " + S(Settings.UploadBudget) + " ms, burst " + AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "VolumetricAsteroids.Burst"));
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX, GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(8);

            // (a) launch to the pad
            string craft = KSPUtil.ApplicationRootPath + "Ships/VAB/Kerbal X.craft";
            if (!Check(File.Exists(craft), "stock craft Kerbal X exists")) yield break;
            yield return Load("a launch Kerbal X to the pad", () => FlightDriver.StartWithNewLaunch(craft, "Squad/Flags/default", "LaunchPad", new VesselCrewManifest()));

            // (b) and (c): saves with a probe landed on the Mun and one 8 km over it
            CelestialBody mun = FlightGlobals.GetBodyByName("Mun");
            const double lat = 2.0, lon = 25.0;
            double ut = Planetarium.GetUniversalTime() + 10;
            Game save = HighLogic.CurrentGame.Updated();
            double gnd = mun.TerrainAltitude(lat, lon, true);
            ConfigNode landed = Probe("lander", mun, lat, lon, gnd + 1.5, ut, true);
            ConfigNode high = Probe("descender", mun, lat + 0.3, lon, gnd + 8000, ut, false);
            save.flightState.universalTime = ut;
            save.flightState.protoVessels.Clear();
            save.flightState.protoVessels.Add(new ProtoVessel(landed, save));
            save.flightState.protoVessels.Add(new ProtoVessel(high, save));
            GamePersistence.SaveGame(save, "persistent", Save, SaveMode.OVERWRITE);
            Trace("NOTE Mun ground at " + S(Math.Round(gnd, 1)) + " m");
            yield return Load("b fly to a probe landed on the Mun", () => FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0));
            yield return Load("c fly to a probe 8 km over the Mun", () => FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 1));
            yield return Descend();

            // (d) an SOI change in flight: a probe leaving the Mun's SOI into Kerbin's, Kerbin's port forgotten before each run.
            // d1 ports at the SOI change on the main thread (the old way), d2 on a worker after the change, d3 ahead of it.
            Game esc = HighLogic.CurrentGame.Updated();
            double ut2 = Planetarium.GetUniversalTime() + 5;
            esc.flightState.universalTime = ut2;
            esc.flightState.protoVessels.Clear();
            esc.flightState.protoVessels.Add(new ProtoVessel(Escaper(mun, ut2), esc));
            GamePersistence.SaveGame(esc, "persistent", Save, SaveMode.OVERWRITE);
            yield return Soi("d1 SOI change, port on the main thread", true, true);
            yield return Soi("d2 SOI change, port on a worker after it", false, true);
            yield return Soi("d3 SOI change, port ahead", false, false);
            PlanetSphere.TestSyncPorts = false; PlanetTerrain.TestNoAhead = false;
            _done = true;
        }

        private static ConfigNode Probe(string name, CelestialBody k, double lat, double lon, double alt, double ut, bool down)
        {
            Vector3d pos = k.GetRelSurfacePosition(lat, lon, alt);
            Vector3d world = k.position + pos;
            Vector3d vel = k.getRFrmVel(world);
            var o = new Orbit();
            o.UpdateFromStateVectors(pos.xzy, vel.xzy, k, ut);
            ConfigNode n = ProtoVessel.CreateVesselNode(name, VesselType.Probe, o, 0, PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini", "SmallTank"));
            n.SetValue("sit", down ? "LANDED" : "FLYING"); n.SetValue("landed", down ? "True" : "False"); n.SetValue("splashed", "False");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(alt)); n.SetValue("hgt", S(down ? 1.5 : 8000), true);
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon)))), true);
            return n;
        }

        /// <summary>A probe 60 km inside the Mun's SOI edge, leaving it radially at 1500 m/s.</summary>
        private static ConfigNode Escaper(CelestialBody mun, double ut)
        {
            Vector3d dir = new Vector3d(1, 0, 0);
            var o = new Orbit();
            // not purely radial: a radial path has no angular momentum and the orbit degenerates
            o.UpdateFromStateVectors((dir * (mun.sphereOfInfluence - 60000)).xzy, (dir * 1500 + new Vector3d(0, 0, 400)).xzy, mun, ut);
            ConfigNode n = ProtoVessel.CreateVesselNode("escaper", VesselType.Probe, o, 0, PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini", "SmallTank"));
            n.SetValue("sit", "ORBITING"); n.SetValue("landed", "False"); n.SetValue("splashed", "False");
            return n;
        }

        private double _soiAt = -1;
        private void OnSoi(GameEvents.FromToAction<CelestialBody, CelestialBody> a) { if (a.from == a.to || a.from == null) return; _soiAt = Now; Trace("NOTE " + _case + ": SOI " + a.from?.bodyName + " -> " + a.to?.bodyName + " at frame " + Time.frameCount); }

        private IEnumerator Soi(string what, bool sync, bool noAhead)
        {
            CelestialBody kerbin = FlightGlobals.GetBodyByName("Kerbin");
            PlanetSphere.TestSyncPorts = sync; PlanetTerrain.TestNoAhead = noAhead;
            yield return new WaitForSecondsRealtime(1);
            PlanetSphere.TestForget(kerbin.pqsController);
            _soiAt = -1;
            GameEvents.onDominantBodyChange.Add(OnSoi);
            yield return Load(what, () => FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0));
            _case = what;
            int from = _frames.Count - 1;
            MainClock.Log.Clear();
            float until = Time.realtimeSinceStartup + 120;
            // the event's arguments did not mark the change reliably: the active vessel's body is polled too
            while (_soiAt < 0 && Time.realtimeSinceStartup < until) { if (FlightGlobals.ActiveVessel != null && FlightGlobals.ActiveVessel.mainBody == kerbin) _soiAt = Now; else yield return null; }
            GameEvents.onDominantBodyChange.Remove(OnSoi);
            if (!Check(_soiAt > 0, what + ": SOI changed")) yield break;
            double soi = _soiAt;
            while ((PlanetTerrain.Instance == null || PlanetTerrain.Instance.Body != kerbin) && Time.realtimeSinceStartup < until) yield return null;
            double built = Now;
            Check(PlanetTerrain.Instance != null && PlanetTerrain.Instance.Body == kerbin, what + ": Kerbin built after the SOI change");
            yield return new WaitForSecondsRealtime(3);
            Shot("soi");
            List<Frame> f = _frames.Skip(from).Where(x => x.T >= soi - 1000 && x.T <= built + 3000).ToList();
            List<Frame> slow = f.Where(x => x.Ms > 33).ToList();
            Trace("NOTE " + what + ": Kerbin built " + S(Math.Round(built - soi)) + " ms after the SOI change; frames " + f.Count + ", max " + S(Math.Round(f.Count > 0 ? f.Max(x => x.Ms) : 0, 1)) + " ms, over 33 ms " + slow.Count
                + ", with the loading picture " + f.Count(x => x.Mask) + "; port " + S(Math.Round(PlanetSphere.PortMs.TryGetValue(kerbin.pqsController, out double pm) ? pm : -1)) + " ms");
            var clock = MainClock.Log.ToDictionary(s => s.Frame, s => s);
            foreach (Frame x in slow.Take(20))
            {
                clock.TryGetValue(x.N, out MainClock.Slow s);
                Trace("NOTE   slow frame " + x.N + " at " + S(Math.Round(x.T - soi)) + " ms: " + S(Math.Round(x.Ms)) + " ms, mod " + S(Math.Round(s.Ms, 1)) + " ms [" + s.Steps + "]");
            }
        }

        private void Shot(string what)
        {
            string f = "volasteroids-loadperf-" + (++_shots).ToString("00") + "-" + what + ".png";
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + f);
            Trace("NOTE screenshot " + f + " (mask shown " + MaskShown() + ")");
        }

        private IEnumerator Load(string what, Action go)
        {
            _case = what;
            yield return new WaitForSecondsRealtime(2);
            int from = _frames.Count;
            MainClock.Log.Clear();
            _requestAt = -1;
            double start = Now;
            go();
            double ready = -1, ground = -1, unpacked = -1, firstMask = -1;
            bool shotMask = false, shotHeld = false;
            float until = Time.realtimeSinceStartup + 240;
            while (Time.realtimeSinceStartup < until)
            {
                yield return null;
                double t = Now - start;
                if (firstMask < 0 && _frames.Count > from && _frames[_frames.Count - 1].Mask) firstMask = t;
                if (!shotMask && firstMask >= 0 && t > firstMask + 1000) { Shot("mask"); shotMask = true; }
                if (!HighLogic.LoadedSceneIsFlight) continue;
                if (ready < 0 && FlightGlobals.ready && FlightGlobals.ActiveVessel != null) ready = t;
                var pt = PlanetTerrain.Instance;
                if (!shotHeld && ready >= 0 && t > ready + 1500 && (pt == null || pt.ShownAt < 0)) { Shot("held"); shotHeld = true; }
                if (ground < 0 && pt != null && pt.ShownAt >= 0) ground = t;
                if (unpacked < 0 && ready >= 0 && !FlightGlobals.ActiveVessel.packed) unpacked = t;
                if (unpacked >= 0 && ground >= 0 && t > Math.Max(unpacked, ground) + 4000) break;
            }
            Shot("after");
            yield return null;
            Report(what, from, start, firstMask, ready, ground, unpacked);
        }

        private void Report(string what, int from, double start, double firstMask, double ready, double ground, double unpacked)
        {
            List<Frame> f = _frames.Skip(from).ToList();
            Trace("NOTE " + what + ": request " + (_requestAt < 0 ? "-" : S(Math.Round(_requestAt - start))) + " ms, first frame drawn with the loading picture " + S(Math.Round(firstMask)) + " ms, flight ready " + S(Math.Round(ready))
                + " ms, ground ready " + S(Math.Round(ground)) + " ms, craft unpacked " + S(Math.Round(unpacked)) + " ms (from the call)");
            // a frame's time is spent showing the previous frame's picture
            double seenFrozen = 0, seenMax = 0, maskedMax = 0;
            for (int i = 1; i < f.Count; i++)
            {
                if (f[i].Ms < 100) continue;
                if (f[i - 1].Mask) maskedMax = Math.Max(maskedMax, f[i].Ms);
                else { seenFrozen += f[i].Ms; seenMax = Math.Max(seenMax, f[i].Ms); }
            }
            int masked = f.Count(x => x.Mask);
            Trace("NOTE " + what + ": " + f.Count + " frames, " + masked + " with the loading picture; frozen (>100 ms) on a picture without it: total " + S(Math.Round(seenFrozen)) + " ms, longest " + S(Math.Round(seenMax))
                + " ms; longest behind the loading picture " + S(Math.Round(maskedMax)) + " ms");
            var clock = MainClock.Log.ToDictionary(s => s.Frame, s => s);
            int lines = 0;
            for (int i = 0; i < f.Count && lines < 40; i++)
            {
                if (f[i].Ms < 100) continue;
                lines++;
                clock.TryGetValue(f[i].N, out MainClock.Slow s);
                Trace("NOTE   frame " + f[i].N + " at " + S(Math.Round(f[i].T - start)) + " ms: " + S(Math.Round(f[i].Ms)) + " ms, " + f[i].Scene + ", previous picture " + (i > 0 && f[i - 1].Mask ? "loading" : "game") + ", gc " + (i > 0 ? f[i].Gc - f[i - 1].Gc : 0)
                    + ", mod " + S(Math.Round(s.Ms, 1)) + " ms [" + s.Steps + "]");
            }
        }

        private IEnumerator Descend()
        {
            _case = "c descent";
            Vessel v = FlightGlobals.ActiveVessel;
            CelestialBody k = v.mainBody;
            Trace("NOTE descent from " + S(Math.Round(v.altitude - k.TerrainAltitude(v.latitude, v.longitude, true))) + " m over the ground");
            int from = _frames.Count;
            MainClock.Log.Clear();
            double start = Now;
            var fixedWait = new WaitForFixedUpdate();
            float until = Time.realtimeSinceStartup + 240;
            bool shot1 = false;
            double agl = 1e9;
            while (Time.realtimeSinceStartup < until)
            {
                yield return fixedWait;
                if (v == null || v.packed) continue;
                agl = v.altitude - k.TerrainAltitude(v.latitude, v.longitude, true);
                if (agl < 3 || v.Landed) break;
                double want = -Math.Min(150, Math.Max(4, agl * 0.08));
                Vector3d up = (v.CoMD - k.position).normalized;
                Vector3d target = up * want;
                v.ChangeWorldVelocity(target - v.srf_velocity);
                if (!shot1 && agl < 300) { Shot("descent300m"); shot1 = true; }
            }
            Trace("NOTE descent ended at " + S(Math.Round(agl, 1)) + " m, landed " + v.Landed + " after " + S(Math.Round((Now - start) / 1000, 1)) + " s");
            yield return new WaitForSecondsRealtime(3);
            Shot("landed");
            List<Frame> f = _frames.Skip(from).ToList();
            List<double> ms = f.Select(x => x.Ms).OrderBy(x => x).ToList();
            double P(double q) => ms[Math.Min(ms.Count - 1, (int)(ms.Count * q))];
            Trace("NOTE descent frames " + ms.Count + ": mean " + S(Math.Round(ms.Average(), 1)) + " ms, p50 " + S(Math.Round(P(0.5), 1)) + ", p95 " + S(Math.Round(P(0.95), 1)) + ", p99 " + S(Math.Round(P(0.99), 1)) + ", max " + S(Math.Round(ms.Last(), 1))
                + "; over 33 ms " + ms.Count(x => x > 33) + ", over 50 ms " + ms.Count(x => x > 50) + ", over 100 ms " + ms.Count(x => x > 100) + "; gcs " + (f.Last().Gc - f.First().Gc));
            var clock = MainClock.Log.ToDictionary(s => s.Frame, s => s);
            // the mod's share of frames over 33 ms, by step
            var steps = new Dictionary<string, double>();
            double mod = 0, all = 0;
            int lines = 0;
            for (int i = 1; i < f.Count; i++)
            {
                if (f[i].Ms < 33) continue;
                all += f[i].Ms;
                clock.TryGetValue(f[i].N, out MainClock.Slow s);
                mod += s.Ms;
                if (s.Steps != null) foreach (string part in s.Steps.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int sp = part.LastIndexOf(' ');
                    if (sp > 0 && double.TryParse(part.Substring(sp + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double x)) { steps.TryGetValue(part.Substring(0, sp), out double y); steps[part.Substring(0, sp)] = y + x; }
                }
                if (lines++ < 40) Trace("NOTE   slow frame " + f[i].N + " alt " + S(Math.Round(f[i].Alt)) + ": " + S(Math.Round(f[i].Ms)) + " ms, gc " + (f[i].Gc - f[i - 1].Gc) + ", mod " + S(Math.Round(s.Ms, 1)) + " ms [" + s.Steps + "]");
            }
            Trace("NOTE descent: frames over 33 ms total " + S(Math.Round(all)) + " ms, of which the mod's main thread " + S(Math.Round(mod)) + " ms; by step " + string.Join(", ", steps.OrderByDescending(x => x.Value).Select(x => x.Key + " " + S(Math.Round(x.Value))).ToArray()));
            var allClock = MainClock.Log.Where(s => s.Frame >= f.First().N).ToList();
            var tot = new Dictionary<string, double>();
            foreach (var s in allClock) foreach (string part in s.Steps.Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries))
            {
                int sp = part.LastIndexOf(' ');
                if (sp > 0 && double.TryParse(part.Substring(sp + 1), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double x)) { tot.TryGetValue(part.Substring(0, sp), out double y); tot[part.Substring(0, sp)] = y + x; }
            }
            Trace("NOTE descent: mod frames over " + S(MainClock.Keep) + " ms: " + allClock.Count + ", max " + S(Math.Round(allClock.Count > 0 ? allClock.Max(s => s.Ms) : 0, 1)) + " ms; by step " + string.Join(", ", tot.OrderByDescending(x => x.Value).Select(x => x.Key + " " + S(Math.Round(x.Value))).ToArray()));
            Check(true, "descent measured");
        }
    }
}
