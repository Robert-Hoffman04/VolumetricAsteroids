using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace VolumetricAsteroidsDev
{
    /// <summary>Starts the test named in volasteroids-test.txt, which tools/launch-test.sh writes. No file, no test.</summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class DevStart : MonoBehaviour
    {
        private void Start()
        {
            string file = KSPUtil.ApplicationRootPath + "volasteroids-test.txt";
            string[] words = File.Exists(file) ? File.ReadAllText(file).Split(new[] { ' ', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries) : new string[0];
            if (words.Length == 0) return;
            var go = new GameObject("VolumetricAsteroids test");
            DontDestroyOnLoad(go);
            if (words[0] == "survey") go.AddComponent<AsteroidSurvey>();
            else if (words[0] == "play") go.AddComponent<PlaySave>();
            else if (words[0] == "savecheck") { var t = go.AddComponent<SaveCheck>(); if (words.Length > 2) { t.Folder = words[1]; t.File = words[2]; } t.Words = words.Skip(3).ToArray(); }
            else if (words[0] == "evaattach") { var t = go.AddComponent<EvaAttachTest>(); if (words.Length > 2) { t.Folder = words[1]; t.File = words[2]; } }
            else if (words[0] == "boundsperf") { var t = go.AddComponent<BoundsPerf>(); t.Folder = words[1]; t.File = words[2]; }
            else if (words[0] == "planetexact") go.AddComponent<PlanetExactTest>().Only = words.Skip(1).ToArray();
            else if (words[0] == "planetground") go.AddComponent<PlanetGroundTest>().Only = words.Skip(1).ToArray();
            else if (words[0] == "planetdig") { var t = go.AddComponent<PlanetDigTest>(); if (words.Length > 1) t.BodyName = words[1]; }
            else if (words[0] == "planetshape") go.AddComponent<PlanetShapeTest>();
            else if (words[0] == "planetcave") go.AddComponent<PlanetCaveTest>();
            else if (words[0] == "planetshell") go.AddComponent<PlanetShellTest>();
            else if (words[0] == "planetjump") go.AddComponent<PlanetJumpTest>();
            else if (words[0] == "planetsea") go.AddComponent<PlanetSeaTest>();
            else if (words[0] == "planetdark") go.AddComponent<PlanetDarkTest>();
            else if (words[0] == "planetsurface") go.AddComponent<PlanetShellTest>().SurfaceOnly = words.Length > 1 ? words[1] : "Vall";
            else if (words[0] == "planetocean") { var t = go.AddComponent<PlanetOceanTest>(); if (words.Length > 1) t.Body = words[1]; }
            else if (words[0] == "planets") go.AddComponent<PlanetTest>().Only = words.Skip(1).ToArray();
            else if (words[0] == "shaders") go.AddComponent<ShaderProbe>();
            else if (words[0] == "render") go.AddComponent<RenderTest>().Only = words.Skip(1).ToArray();
            else if (words[0] == "spike")
            {
                var t = go.AddComponent<PhysicsSpike>();
                t.Candidates = words.Length > 1 ? words[1] : "A";
                t.Only = words.Skip(2).Where(w => !w.Contains("=") && w != "sas").ToArray();
                t.KeepSas = words.Contains("sas");
                foreach (string w in words.Where(x => x.StartsWith("steps="))) t.HoldSteps = int.Parse(w.Substring(6));
                foreach (string w in words.Where(x => x.StartsWith("range="))) t.Range = float.Parse(w.Substring(6), CultureInfo.InvariantCulture);
            }
        }
    }

    /// <summary>Base of in-game tests: trace file, checks, and a result line whatever happens.</summary>
    public abstract class DevTest : MonoBehaviour
    {
        protected const string Save = "volasteroids-test";
        protected int Bad, Checks;
        /// <summary>The body EnterFlight's probe orbits; the home body when null.</summary>
        protected string FlightBody;
        private static string _trace;

        // Unbuffered, unlike KSP.log.
        protected static void Trace(string s) { Debug.Log("[VolumetricAsteroidsDev] " + s); File.AppendAllText(_trace, s + "\n"); }
        protected bool Check(bool ok, string what) { Checks++; if (!ok) Bad++; Trace((ok ? "ok   " : "FAIL ") + what); return ok; }
        protected static string S(object o) => Convert.ToString(o, CultureInfo.InvariantCulture);

        protected abstract IEnumerator Run();
        protected abstract bool Complete { get; }

        private void Start()
        {
            _trace = KSPUtil.ApplicationRootPath + "volasteroids-trace.txt";
            StartCoroutine(Guard());
        }

        /// <summary>Runs nested coroutines by hand so that an exception reaches the handler.</summary>
        protected IEnumerator Guarded(IEnumerator run, string what)
        {
            var stack = new Stack<IEnumerator>();
            for (;;)
            {
                bool more;
                try { more = run.MoveNext(); }
                catch (Exception e) { Debug.LogException(e); Check(false, what + ": exception " + e.ToString().Replace("\n", " | ")); yield break; }
                if (!more) { if (stack.Count == 0) yield break; run = stack.Pop(); continue; }
                if (run.Current is IEnumerator inner) { stack.Push(run); run = inner; }
                else yield return run.Current;
            }
        }

        private IEnumerator Guard()
        {
            yield return Guarded(Run(), "test");
            Trace("RESULT " + (Bad == 0 && Complete ? "PASS" : "FAIL") + " (" + Checks + " checks, " + Bad + " bad)");
            yield return new WaitForSecondsRealtime(2);
            Application.Quit();
        }

        protected static IEnumerator Until(Func<bool> f, float max, string what)
        {
            float t = Time.realtimeSinceStartup;
            while (!f())
            {
                if (Time.realtimeSinceStartup - t > max) throw new TimeoutException("timed out waiting for " + what);
                yield return null;
            }
        }

        /// <summary>New sandbox save with one probe in a 500 km orbit, in flight and unpacked.</summary>
        protected IEnumerator EnterFlight(string vesselName, Func<ConfigNode[]> parts)
        {
            yield return new WaitForSecondsRealtime(5);
            Trace("game " + Versioning.GetVersionString() + ", Unity " + Application.unityVersion + ", " + SystemInfo.graphicsDeviceType);
            Check(AssemblyLoader.loadedAssemblies.Any(a => a.assembly.GetName().Name == "VolumetricAsteroids"), "plugin assembly loaded");
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g;
            HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(8);
            CelestialBody home = FlightBody != null ? FlightGlobals.GetBodyByName(FlightBody) : FlightGlobals.GetHomeBody();
            var orbit = new Orbit(0.5, 0.001, home.Radius + 500000, 20, 0, 1, Planetarium.GetUniversalTime(), home);
            Guid me = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode(vesselName, VesselType.Probe, orbit, 0, parts())).vesselRef.id;
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(v => v.vesselID == me));
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null
                && !FlightGlobals.ActiveVessel.packed, 120, "flight");
            yield return new WaitForSecondsRealtime(5);
        }

        protected static uint NewPartId() => ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState);

        /// <summary>An asteroid, as the game makes them, ahead of the active vessel on its orbit.</summary>
        protected static Vessel SpawnAsteroid(string name, UntrackedObjectClass c, int seed, double ahead, int state = 1, Action<ConfigNode> edit = null)
        {
            ConfigNode pn = ProtoVessel.CreatePartNode("PotatoRoid", NewPartId());
            ConfigNode module = pn.AddNode("MODULE");
            module.AddValue("name", "ModuleAsteroid");
            module.AddValue("isEnabled", "True");
            module.AddValue("seed", seed);
            module.AddValue("currentState", state); // 1 = primary, 2 = secondary
            ConfigNode discovery = ProtoVessel.CreateDiscoveryNode(DiscoveryLevels.Owned, c, 1e9, 1e9);
            ConfigNode vn = ProtoVessel.CreateVesselNode(name, VesselType.SpaceObject, Ahead(ahead), 0, new[] { pn }, new ConfigNode("ACTIONGROUPS"), discovery);
            edit?.Invoke(vn);
            return HighLogic.CurrentGame.AddVessel(vn).vesselRef;
        }

        protected static Orbit Ahead(double metres)
        {
            Orbit o = FlightGlobals.ActiveVessel.orbit;
            return new Orbit(o.inclination, o.eccentricity, o.semiMajorAxis, o.LAN, o.argumentOfPeriapsis,
                o.meanAnomalyAtEpoch + metres / o.semiMajorAxis, o.epoch, o.referenceBody);
        }
    }
}
