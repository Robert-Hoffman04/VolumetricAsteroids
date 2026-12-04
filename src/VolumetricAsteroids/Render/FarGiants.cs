using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Giants (class L, M) are seen from far beyond the game's load distance. While one isn't loaded, or is loaded but its own
    /// surface isn't shown yet, a picture of it is drawn here: its surface at the coarsest detail, built from what its vessel saved
    /// (recipe, digs) by the same code as the loaded rock, with no colliders. It follows the vessel's orbit; beyond the flight
    /// camera's far plane it is drawn in scaled space. Only giants within <see cref="WidthsSeen"/> of their width, at most
    /// <see cref="Most"/>, the nearest.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class FarGiants : MonoBehaviour
    {
        /// <summary>Seen out to this many times the rock's width (about 2 pixels at 1080p, 60 degrees).</summary>
        public const double WidthsSeen = 1000;
        public const int Most = 4;
        private const int ScaledLayer = 10;

        public sealed class Far
        {
            public Vessel Vessel;
            public GameObject Holder;
            public AsteroidSurface Surface;
            public Material Made;
            public volatile Tuple<LodSurface, double> Built;
            public volatile Exception Error;
            public double Extent, Distance, BuildMs;
            public bool Shown, Scaled, Failed;
            public Vector3d Place;            // where it is drawn, world
            public Quaternion Turn;
            public int Layer;
            public bool Layered;
            public Matrix4x4 Rel;
            public System.Diagnostics.Stopwatch Age;
            // the first build is made a step per frame: stock's prefab loads in the background, then material, dug-rock colours, surface
            public ResourceRequest Load;
            public bool Loaded, Cut;
            public Material Source, Material;
        }

        private readonly Dictionary<Guid, Far> _far = new Dictionary<Guid, Far>();
        private float _next;
        private int _frame = -1;
        private bool _loggedCamera;

        /// <summary>For testing.</summary>
        public static FarGiants Instance { get; private set; }
        public IEnumerable<Far> All => _far.Values;

        private void Start()
        {
            Instance = this;
            Camera.onPreCull += PreCull;
        }

        private void OnDestroy()
        {
            Camera.onPreCull -= PreCull;
            foreach (Far f in _far.Values) Remove(f);
            _far.Clear();
            if (Instance == this) Instance = null;
        }

        private static Vector3d Eye()
        {
            FlightCamera c = FlightCamera.fetch;
            return c != null && c.mainCamera != null ? (Vector3d)c.mainCamera.transform.position : Vector3d.zero;
        }

        private void Update()
        {
            try
            {
                using (MainClock.Use("far make")) foreach (Far f in _far.Values) if (f.Surface == null && !f.Failed && (f.Built != null || f.Error != null)) Make(f);
                if (Time.realtimeSinceStartup < _next || FlightGlobals.Vessels == null) return;
                _next = Time.realtimeSinceStartup + 0.5f;
                Vector3d eye = Eye();
                var near = new List<KeyValuePair<double, Vessel>>();
                foreach (Vessel v in FlightGlobals.Vessels)
                {
                    double r = GiantClasses.Radius(AsteroidSpawn.ClassOf(v));
                    if (!(r > 0) || v.orbit == null) continue;
                    double d = (v.GetWorldPos3D() - eye).magnitude, reach = WidthsSeen * 2 * r * 1.25;
                    if (d < reach * (_far.ContainsKey(v.id) ? 1.1 : 1)) near.Add(new KeyValuePair<double, Vessel>(d, v));
                }
                var keep = new HashSet<Guid>(near.OrderBy(n => n.Key).Take(Most).Select(n => n.Value.id));
                foreach (Guid id in _far.Keys.Where(k => !keep.Contains(k)).ToList()) { Remove(_far[id]); _far.Remove(id); }
                foreach (KeyValuePair<double, Vessel> n in near)
                    if (keep.Contains(n.Value.id) && !_far.ContainsKey(n.Value.id)) Begin(n.Value);
            }
            catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] far giants: " + e); }
        }

        private void Begin(Vessel v)
        {
            var f = new Far { Vessel = v, Age = System.Diagnostics.Stopwatch.StartNew() };
            _far[v.id] = f;
            Func<Tuple<LodSurface, double>> build = ModuleVolumetricAsteroid.ViewOf(v);
            if (build == null) { f.Failed = true; return; }
            WorkQueue.Add(() =>
            {
                try { f.Built = build(); }
                catch (Exception e) { f.Error = e; }
            });
        }

        private static Renderer Template(Vessel v, out Matrix4x4 rel)
        {
            rel = Matrix4x4.identity;
            Part prefab = v.protoVessel?.protoPartSnapshots?.FirstOrDefault()?.partInfo?.partPrefab;
            if (prefab == null) return null;
            PAsteroid pa = prefab.GetComponentInChildren<PAsteroid>(true);
            Renderer r = pa != null && pa.VisualRenderer != null ? pa.VisualRenderer : prefab.GetComponentsInChildren<MeshRenderer>(true).FirstOrDefault();
            if (r != null) rel = prefab.transform.worldToLocalMatrix * r.transform.localToWorldMatrix;
            return r;
        }

        private static readonly System.Reflection.FieldInfo Primary = typeof(ProceduralSpaceObject).GetField("primaryMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public),
            Secondary = typeof(ProceduralSpaceObject).GetField("secondaryMaterial", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

        /// <summary>
        /// The material stock gives the rock when it loads (ModuleAsteroid: its procedural prefab's primary or secondary material);
        /// the part's own model holds an untextured one. Null if not found.
        /// </summary>
        private static Material StockMaterial(Vessel v, Far f)
        {
            ConfigNode rock = v.protoVessel?.protoPartSnapshots?.FirstOrDefault()?.modules.FirstOrDefault(m => m.moduleName == "ModuleAsteroid")?.moduleValues;
            if (rock == null || Primary == null) { f.Loaded = true; return null; }
            string url = rock.GetValue("prefabBaseURL");
            if (string.IsNullOrEmpty(url)) url = "Procedural/PA_" + v.DiscoveryInfo?.objectSize;
            if (f.Load == null) { f.Load = Resources.LoadAsync<ProceduralAsteroid>(url); return null; } // loads over frames, not in one
            if (!f.Load.isDone) return null;
            f.Loaded = true;
            ProceduralAsteroid pa = f.Load.asset as ProceduralAsteroid;
            if (pa == null) { Debug.LogWarning("[VolumetricAsteroids] far giants: no stock asteroid at " + url); return null; }
            Material m = rock.GetValue("currentState") == "2" && Secondary != null ? Secondary.GetValue(pa) as Material : null;
            return m != null ? m : Primary.GetValue(pa) as Material;
        }

        private void Make(Far f)
        {
            if (f.Error != null)
            {
                f.Failed = true;
                Debug.LogWarning("[VolumetricAsteroids] " + f.Vessel.vesselName + " can't be seen from afar: " + f.Error.Message);
                return;
            }
            Renderer stock;
            using (MainClock.Use("far template", true)) stock = Template(f.Vessel, out f.Rel);
            if (stock == null || stock.sharedMaterial == null) { f.Failed = true; Debug.LogWarning("[VolumetricAsteroids] far giants: no asteroid material"); return; }
            // one step per frame, each timed on its own
            if (!f.Loaded)
            {
                using (MainClock.Use("far stock load", true)) f.Source = StockMaterial(f.Vessel, f);
                return;
            }
            Material source = f.Source ?? stock.sharedMaterial;
            bool warm;
            using (MainClock.Use("far warm", true)) warm = RockMaterial.Warm(source);
            if (!warm) return; // tried again next frame
            if (f.Material == null)
            {
                using (MainClock.Use("far material", true)) f.Material = RockMaterial.For(source, f.Built.Item2, out bool made) ;
                if (f.Material != source) f.Made = f.Material;
                return;
            }
            if (!f.Cut)
            {
                // the dug-rock colours, measured by drawing: cached by material, so Create below finds them made
                var block = new MaterialPropertyBlock();
                stock.GetPropertyBlock(block);
                if (block.isEmpty) using (MainClock.Use("far cut colours", true)) RockMaterial.For(f.Material, block, stock.gameObject.layer);
                f.Cut = true;
                return;
            }
            LodSurface lod = f.Built.Item1;
            f.Extent = f.Built.Item2;
            f.BuildMs = f.Age.Elapsed.TotalMilliseconds;
            f.Holder = new GameObject("VolumetricFarGiant");
            using (MainClock.Use("far create", true)) f.Surface = AsteroidSurface.Create(f.Holder.transform, lod, f.Extent, stock, f.Material, null);
            f.Layer = stock.gameObject.layer;
            // seen from far off in every direction: no node splits, all are at the coarsest level, built once
            Transform h = f.Holder.transform;
            double away = f.Extent * 1e4;
            f.Surface.EyesFrom = () => new[] { h.TransformPoint(new Vector3((float)away, 0, 0)) };
            f.Surface.Failed = e => { f.Failed = true; Debug.LogWarning("[VolumetricAsteroids] far view of " + f.Vessel.vesselName + " failed: " + e.Message); };
            f.Surface.First = () => Debug.Log("[VolumetricAsteroids] far view of " + f.Vessel.vesselName + ": " + f.Surface.Triangles + " triangles in "
                + f.Surface.Pieces + " pieces, " + f.Age.Elapsed.TotalMilliseconds.ToString("F0") + " ms (field " + f.BuildMs.ToString("F0") + " ms)");
            Place(f);
        }

        private static void Remove(Far f)
        {
            if (f.Holder != null) Destroy(f.Holder);
            if (f.Made != null) Destroy(f.Made);
            f.Holder = null; f.Surface = null;
        }

        // After every LateUpdate, before the first camera draws: the place is the one of this frame, and whether the loaded rock shows.
        private void PreCull(Camera c)
        {
            if (Time.frameCount == _frame) return;
            _frame = Time.frameCount;
            try { foreach (Far f in _far.Values) Place(f); }
            catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] far giants: " + e); }
        }

        /// <summary>Whether the vessel's own picture is missing: unloaded, or loaded with its rock not built yet.</summary>
        private static bool Missing(Vessel v, out Transform visual)
        {
            visual = null;
            if (!v.loaded || v.rootPart == null) return true;
            var m = v.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            Renderer stock = m != null ? m.StockRenderer : null;
            if (stock != null) visual = stock.transform;
            if (m == null) return false;
            return !m.Shown && !m.HasFailed && (stock == null || !stock.enabled);
        }

        /// <summary>Where the game puts the rock's model when the vessel loads: rotation from the body, centre of mass on the orbit.</summary>
        public static void Unloaded(Far f, out Vector3d at, out Quaternion turn, out Vector3 scale)
        {
            Vessel v = f.Vessel;
            ProtoPartSnapshot p = v.protoVessel.protoPartSnapshots[0];
            Quaternion vessel = v.mainBody.bodyTransform.rotation * v.srfRelRotation;
            Vector3d root = v.orbit.getPositionAtUT(Planetarium.GetUniversalTime()) - (Vector3d)(vessel * v.localCoM);
            Quaternion part = vessel * p.rotation;
            Vector3d partAt = root + (Vector3d)(vessel * p.position);
            at = partAt + (Vector3d)(part * (Vector3)f.Rel.GetColumn(3));
            turn = part * f.Rel.rotation;
            scale = f.Rel.lossyScale;
        }

        private void Place(Far f)
        {
            if (f.Holder == null) return;
            Vessel v = f.Vessel;
            bool missing = v != null && Missing(v, out Transform visual);
            bool ready = f.Surface != null && f.Surface.Ready;
            f.Shown = ready && missing && !f.Failed && !MapView.MapIsEnabled;
            bool active = !f.Failed && (!ready || f.Shown);
            if (f.Holder.activeSelf != active) f.Holder.SetActive(active);
            if (!active || v == null) return;
            Missing(v, out visual);
            Vector3d at; Quaternion turn; Vector3 scale;
            if (visual != null) { at = visual.position; turn = visual.rotation; scale = visual.lossyScale; }
            else Unloaded(f, out at, out turn, out scale);
            f.Place = at; f.Turn = turn;
            Vector3d eye = Eye();
            f.Distance = (at - eye).magnitude;
            FlightCamera fc = FlightCamera.fetch;
            float far = fc != null && fc.mainCamera != null ? fc.mainCamera.farClipPlane : 0;
            if (!_loggedCamera && fc != null && fc.mainCamera != null)
            {
                _loggedCamera = true;
                Debug.Log("[VolumetricAsteroids] far giants: flight camera far plane " + far.ToString("F0") + " m; cameras " + string.Join(", ", Camera.allCameras.Select(c => c.name + " " + c.farClipPlane.ToString("F0")).ToArray()));
            }
            bool scaled = f.Distance + f.Extent > far * 0.9;
            Transform h = f.Holder.transform;
            if (scaled)
            {
                h.position = ScaledSpace.LocalToScaledSpace(at);
                h.localScale = scale * (float)ScaledSpace.InverseScaleFactor;
            }
            else
            {
                h.position = at;
                h.localScale = scale;
            }
            h.rotation = turn;
            int layer = scaled ? ScaledLayer : f.Layer;
            if (scaled != f.Scaled || !f.Layered && ready)
            {
                f.Scaled = scaled; f.Layered = ready;
                foreach (Transform t in f.Holder.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = layer;
            }
        }
    }
}
