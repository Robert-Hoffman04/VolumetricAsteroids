using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// Test only: makes a throwaway save, spawns one asteroid of every class and records what the game generated.
    /// Uses public members only, so one DLL can measure both games.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class AsteroidSurvey : MonoBehaviour
    {
        private const string Save = "volasteroids-test";
        private const int BaseSeed = 20010;      // fixed, so both games build the same asteroids
        private const double Distance = 1500;    // metres; inside load range, outside unpack range

        private int _bad, _checks, _measured;
        private static string _trace;

        // Unbuffered, unlike KSP.log.
        private static void Trace(string s) { Debug.Log("[VolumetricAsteroidsDev] " + s); File.AppendAllText(_trace, s + "\n"); }
        private void Check(bool ok, string what) { _checks++; if (!ok) _bad++; Trace((ok ? "ok   " : "FAIL ") + what); }
        private static string S(object o) => Convert.ToString(o, CultureInfo.InvariantCulture);
        private static void Data(string cls, string key, object value) => Trace("DATA\t" + cls + "\t" + key + "\t" + S(value));

        /// <summary>Records a value, or the reason it could not be read.</summary>
        private static void Try(string cls, string key, Func<object> get)
        {
            object v;
            try { v = get(); }
            catch (Exception e) { v = "inaccessible: " + e.GetType().Name + ": " + e.Message; }
            Data(cls, key, v ?? "null");
        }

        private void Start()
        {
            _trace = KSPUtil.ApplicationRootPath + "volasteroids-trace.txt";
            DontDestroyOnLoad(this);
            StartCoroutine(Guard());
        }

        // Runs nested coroutines by hand so that any exception still ends in a RESULT line.
        private IEnumerator Guard()
        {
            var stack = new Stack<IEnumerator>();
            IEnumerator run = Run();
            for (;;)
            {
                bool more;
                try { more = run.MoveNext(); }
                catch (Exception e) { Debug.LogException(e); Check(false, "exception " + e); break; }
                if (!more) { if (stack.Count == 0) break; run = stack.Pop(); continue; }
                if (run.Current is IEnumerator inner) { stack.Push(run); run = inner; }
                else yield return run.Current;
            }
            Trace("RESULT " + (_bad == 0 && _measured > 0 ? "PASS" : "FAIL") + " (" + _checks + " checks, " + _bad + " bad, " + _measured + " classes measured)");
            yield return new WaitForSecondsRealtime(2);
            Application.Quit();
        }

        private static IEnumerator Until(Func<bool> f, float max, string what)
        {
            float t = Time.realtimeSinceStartup;
            while (!f())
            {
                if (Time.realtimeSinceStartup - t > max) throw new TimeoutException("timed out waiting for " + what);
                yield return null;
            }
        }

        private IEnumerator Run()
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

            CelestialBody home = FlightGlobals.GetHomeBody();
            string probe = PartLoader.LoadedPartsList.First(x => x.name.StartsWith("probeCoreOcto")).name;
            ConfigNode part = ProtoVessel.CreatePartNode(probe, ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState));
            var orbit = new Orbit(0.5, 0.001, home.Radius + 500000, 20, 0, 1, Planetarium.GetUniversalTime(), home);
            Guid me = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode("surveyor", VesselType.Probe, orbit, 0, new[] { part })).vesselRef.id;
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(v => v.vesselID == me));
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null
                && !FlightGlobals.ActiveVessel.packed, 120, "flight");
            yield return new WaitForSecondsRealtime(5);

            Array classes = Enum.GetValues(typeof(UntrackedObjectClass));
            Check(classes.Length > 0, classes.Length + " size classes in this game: " + string.Join(" ", classes.Cast<object>().Select(S).ToArray()));
            foreach (UntrackedObjectClass c in classes) yield return Survey(c);
        }

        private IEnumerator Survey(UntrackedObjectClass c)
        {
            string n = c.ToString();
            string url = "Procedural/PA_" + n; // the path ModuleAsteroid builds
            var prefab = Resources.Load<ProceduralAsteroid>(url);
            Data(n, "prefab", prefab == null ? "none" : url);
            if (prefab == null) { Trace("NOTE " + n + ": no prefab at " + url + ", the game can't generate this class"); yield break; }
            int seed = BaseSeed + (int)c;
            Data(n, "seed", seed);
            Data(n, "prefabName", prefab.name);
            Data(n, "prefabRadius", prefab.radius);

            // 1. A real asteroid vessel, as the game makes them.
            Orbit o = FlightGlobals.ActiveVessel.orbit;
            var near = new Orbit(o.inclination, o.eccentricity, o.semiMajorAxis, o.LAN, o.argumentOfPeriapsis,
                o.meanAnomalyAtEpoch + Distance / o.semiMajorAxis, o.epoch, o.referenceBody);
            ConfigNode pn = ProtoVessel.CreatePartNode("PotatoRoid", ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState));
            ConfigNode module = pn.AddNode("MODULE");
            module.AddValue("name", "ModuleAsteroid");
            module.AddValue("isEnabled", "True");
            module.AddValue("seed", seed);
            module.AddValue("currentState", 1); // primary
            ConfigNode discovery = ProtoVessel.CreateDiscoveryNode(DiscoveryLevels.Owned, c, 1e9, 1e9);
            Vessel v = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode("survey " + n, VesselType.SpaceObject, near, 0,
                new[] { pn }, new ConfigNode("ACTIONGROUPS"), discovery)).vesselRef;
            PAsteroid pa = null;
            float t0 = Time.realtimeSinceStartup;
            yield return Until(() => v.loaded && v.rootPart != null && v.rootPart.started
                && (pa = v.rootPart.GetComponentInChildren<PAsteroid>()) != null, 60, n + " to load");
            float tStart = Time.realtimeSinceStartup, tLast = tStart;
            int frames = 0, pieces = 0, lastFrame = 0;
            while (Time.realtimeSinceStartup - tLast < 4 && Time.realtimeSinceStartup - tStart < 60)
            {
                yield return null;
                frames++;
                int now = Pieces(pa).Length;
                if (now != pieces) { pieces = now; tLast = Time.realtimeSinceStartup; lastFrame = frames; }
            }
            Part p = v.rootPart;
            ModuleAsteroid ma = p.FindModuleImplementing<ModuleAsteroid>();
            ModuleAsteroidInfo info = p.FindModuleImplementing<ModuleAsteroidInfo>();
            Check(ma != null && ma.seed == seed && v.DiscoveryInfo.objectSize == c, n + ": asteroid vessel has the requested seed and class");
            UnityEngine.Random.State rnd = UnityEngine.Random.state;
            UnityEngine.Random.InitState(seed);
            float radius = prefab.radius * UnityEngine.Random.Range(ma.minRadiusMultiplier, ma.maxRadiusMultiplier); // as ModuleAsteroid does
            UnityEngine.Random.state = rnd;
            Data(n, "radiusMultipliers", S(ma.minRadiusMultiplier) + "-" + S(ma.maxRadiusMultiplier));
            Data(n, "generatedRadius", radius);
            Try(n, "volume", () => pa.volume);
            Try(n, "highestPoint", () => pa.highestPoint);
            Try(n, "density", () => ma.density);
            Try(n, "partMass", () => p.mass);
            Try(n, "currentMassVal", () => info.currentMassVal);
            Try(n, "massThresholdVal", () => info.massThresholdVal);
            Try(n, "vesselDistance", () => (v.transform.position - FlightGlobals.ActiveVessel.transform.position).magnitude);
            Data(n, "vesselPieces", pieces);
            Data(n, "vesselPiecesSeconds", tLast - tStart);
            Data(n, "vesselPiecesFrames", lastFrame);
            Try(n, "vesselLoadSeconds", () => tStart - t0);
            Try(n, "allPiecesConvex", () => Pieces(pa).All(m => m.convex));
            Renderer r = pa.VisualRenderer;
            Mesh mesh = null;
            Try(n, "visualVertices", () => (mesh = r.GetComponent<MeshFilter>().sharedMesh).vertexCount);
            Try(n, "visualTriangles", () => mesh.GetIndexCount(0) / 3);
            Try(n, "visualSubMeshes", () => mesh.subMeshCount);
            Try(n, "visualReadable", () => mesh.isReadable);
            Try(n, "visualVerticesRead", () => mesh.vertices.Length);
            Try(n, "boundsSize", () => mesh.bounds.size.ToString("F2"));
            Try(n, "boundsCenter", () => mesh.bounds.center.ToString("F2"));
            // Unity's bounds can be set by hand, so measure the vertices too.
            Try(n, "vertexExtent", () => Extent(mesh.vertices).ToString("F2"));
            Try(n, "vertexRadiusMin", () => mesh.vertices.Min(x => x.magnitude));
            Try(n, "vertexRadiusMax", () => mesh.vertices.Max(x => x.magnitude));
            Try(n, "rendererLayer", () => LayerMask.LayerToName(r.gameObject.layer));
            Try(n, "colliderSourceVertices", () => pa.ConvexColliderMesh.vertexCount);
            Try(n, "colliderSourceReadable", () => pa.ConvexColliderMesh.isReadable);
            Try(n, "vesselMaterial", () => r.sharedMaterial.name);
            Try(n, "vesselShader", () => r.sharedMaterial.shader.name);
            Check(mesh != null && mesh.vertexCount > 0 && pieces > 0, n + ": asteroid vessel has a visual mesh and colliders");
            float volume = pa.volume, high = pa.highestPoint;

            // 2. The same shape built directly, at zero range, to time generation; secondary look, to see its material.
            var holder = new GameObject("survey holder");
            holder.transform.position = FlightGlobals.ActiveVessel.transform.position + new Vector3(0, 20000, 0);
            bool done = false;
            float tDone = 0;
            int fDone = 0;
            float t1 = Time.realtimeSinceStartup;
            PAsteroid direct = prefab.Generate(seed, radius, holder.transform, _ => 0f,
                () => { done = true; tDone = Time.realtimeSinceStartup; fDone = Time.frameCount; }, true);
            float t2 = Time.realtimeSinceStartup;
            int f2 = Time.frameCount;
            float worst = 0, prev = t2;
            while (!done && Time.realtimeSinceStartup - t2 < 120)
            {
                yield return null;
                worst = Mathf.Max(worst, Time.realtimeSinceStartup - prev);
                prev = Time.realtimeSinceStartup;
            }
            Check(done, n + ": collider generation finished");
            Data(n, "meshSeconds", t2 - t1);
            Data(n, "colliderSeconds", done ? S(tDone - t2) : "did not finish in 120 s");
            Data(n, "colliderFrames", done ? S(fDone - f2) : "did not finish");
            Data(n, "colliderWorstFrameSeconds", worst);
            Data(n, "directPieces", Pieces(direct).Length);
            Try(n, "secondaryMaterial", () => direct.VisualRenderer.sharedMaterial.name);
            Try(n, "secondaryShader", () => direct.VisualRenderer.sharedMaterial.shader.name);
            // Built as primary too: the vessel's own material is an instance made by the part.
            PAsteroid primary = prefab.Generate(seed, radius, holder.transform, _ => 0f, () => { }, false);
            Try(n, "primaryMaterial", () => primary.VisualRenderer.sharedMaterial.name);
            Try(n, "primaryShader", () => primary.VisualRenderer.sharedMaterial.shader.name);
            yield return new WaitForSecondsRealtime(1); // let its collider coroutine finish before it is destroyed
            Check(Mathf.Approximately(direct.volume, volume) && Mathf.Approximately(direct.highestPoint, high),
                n + ": direct generation matches the vessel, so the generated radius is right");
            Destroy(holder);
            v.Die();
            _measured++;
            yield return new WaitForSecondsRealtime(2);
        }

        private static Vector3 Extent(Vector3[] v)
        {
            Vector3 lo = v[0], hi = v[0];
            foreach (Vector3 x in v) { lo = Vector3.Min(lo, x); hi = Vector3.Max(hi, x); }
            return hi - lo;
        }

        private static MeshCollider[] Pieces(PAsteroid pa) => pa.GetComponentsInChildren<MeshCollider>(true);
    }
}
