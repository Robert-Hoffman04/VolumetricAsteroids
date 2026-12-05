using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids.Core;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroids
{
    /// <summary>Which bodies get diggable rock for terrain, and how their heights are taken from the game.</summary>
    public static class Planets
    {
        /// <summary>Edge of a planet voxel, metres; also the spacing of the finest height samples.</summary>
        public const double Voxel = 1;
        /// <summary>Cells along a height patch's edge, patches (each twice as wide), and cube map cells per face edge.</summary>
        public const int PatchCells = 256, PatchLevels = 13, GlobalCells = 128;

        /// <summary>Why a body keeps the game's terrain; null if it is replaced. By what the body is, never by its name, but for the
        /// player's blacklist.</summary>
        public static string Exempt(CelestialBody b)
        {
            if (b == null) return "no body";
            if (b.isStar) return "star";
            if (b.pqsController == null) return "no terrain (no PQS)";
            if (!b.hasSolidSurface) return "no solid surface";
            if (Settings.PlanetBlacklist.Contains(b.bodyName)) return "blacklisted";
            double top = b.pqsController.radiusMax > b.Radius ? b.pqsController.radiusMax : b.Radius * 1.1;
            string fit = PlanetShape.Fits(top, Voxel);
            return fit;
        }

        /// <summary>Every body of the live system and its verdict, for the log.</summary>
        public static List<KeyValuePair<CelestialBody, string>> Survey() =>
            FlightGlobals.Bodies.Select(b => new KeyValuePair<CelestialBody, string>(b, Exempt(b))).ToList();

        public static string Describe(List<KeyValuePair<CelestialBody, string>> survey) =>
            "replaced: " + string.Join(", ", survey.Where(v => v.Value == null).Select(v => v.Key.bodyName).ToArray())
            + "; kept: " + string.Join(", ", survey.Where(v => v.Value != null).Select(v => v.Key.bodyName + " (" + v.Value + ")").ToArray());

        /// <summary>The terrain's own height (distance from the centre) along a direction of the PQS's frame. Main thread only:
        /// PQS mods keep state while they build a vertex.</summary>
        public static double Height(PQS pqs, Double3 d) => pqs.GetSurfaceHeight(new Vector3d(d.X, d.Y, d.Z));

        /// <summary>
        /// Samples the body's terrain around a direction of its PQS frame, on this (the main) thread. Heights are taken once and then
        /// only read, from any thread: the PQS stack is not thread-safe, so the field never calls it.
        /// </summary>
        public static PlanetHeights Bake(CelestialBody b, Double3 around)
        {
            PQS pqs = b.pqsController;
            var stack = new VertexStack(pqs);
            bool scatter = PQS.Global_AllowScatter, maps = pqs.isBuildingMaps;
            // as PQS's own CreateMaps: no scatter (it reads the quad being built, which there is none of)
            PQS.Global_AllowScatter = false; pqs.isBuildingMaps = true;
            try { return PlanetHeights.Bake(stack.Sample, VertexStack.Channels, b.Radius, around, Voxel, PatchCells, PatchLevels, GlobalCells); }
            finally { PQS.Global_AllowScatter = scatter; pqs.isBuildingMaps = maps; }
        }
    }

    /// <summary>
    /// Runs a PQS's mod stack for one direction the way it builds a quad's vertex: height mods, then vertex mods (colour,
    /// texture coordinates). Channels: vertex colour RGBA, then uv3 and uv4. Main thread only.
    /// </summary>
    public sealed class VertexStack
    {
        public const int Channels = 8;
        private static readonly System.Reflection.FieldInfo ModsField = typeof(PQS).GetField("mods", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.FieldInfo CountField = typeof(PQS).GetField("modCount", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private static readonly System.Reflection.MethodInfo MapCoords = typeof(PQS).GetMethod("BuildVertexMapCoords", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
        private readonly PQS _pqs;
        private readonly PQSMod[] _mods;
        private readonly Action<PQS.VertexBuildData> _coords;
        private readonly PQS.VertexBuildData _data = new PQS.VertexBuildData();

        public VertexStack(PQS pqs)
        {
            _pqs = pqs;
            var mods = (PQSMod[])ModsField.GetValue(pqs);
            int n = (int)CountField.GetValue(pqs);
            _mods = new PQSMod[n];
            Array.Copy(mods, _mods, n);
            _coords = (Action<PQS.VertexBuildData>)Delegate.CreateDelegate(typeof(Action<PQS.VertexBuildData>), pqs, MapCoords);
        }

        /// <summary>Height along a unit direction of the PQS frame; fills the channels.</summary>
        public double Sample(Double3 d, float[] into)
        {
            PQS.VertexBuildData v = _data;
            v.Reset();
            v.directionFromCenter = new Vector3d(d.X, d.Y, d.Z);
            v.vertHeight = _pqs.radius;
            v.vertColor = Color.white;
            v.u = v.v = v.u2 = v.v2 = v.u3 = v.v3 = v.u4 = v.v4 = 0;
            v.allowScatter = false;
            if (_pqs.reqVertexMapCoods) _coords(v);
            for (int i = 0; i < _mods.Length; i++) _mods[i].OnVertexBuildHeight(v);
            for (int i = 0; i < _mods.Length; i++) _mods[i].OnVertexBuild(v);
            Color c = v.vertColor;
            into[0] = c.r; into[1] = c.g; into[2] = c.b; into[3] = c.a;
            into[4] = (float)v.u3; into[5] = (float)v.v3; into[6] = (float)v.u4; into[7] = (float)v.v4;
            return v.vertHeight;
        }
    }

    /// <summary>
    /// What a body's PQS quads carry per vertex, for our surface: the mod stack's colour and uv3/uv4 (baked with the heights),
    /// and what PQSMod_UVPlanetRelativePosition writes (uv = position x, y; uv2 = position z, 1 - cos of the slope), tangents
    /// as PQS builds them for its quads (across one cube axis).
    /// </summary>
    public sealed class PlanetPaint : SurfacePaint
    {
        private readonly PlanetHeights _heights;
        private readonly bool _relative, _sphereUv;
        [ThreadStatic] private static float[] _buffer;

        public PlanetPaint(PQS pqs, PlanetHeights heights)
        {
            _heights = heights;
            _relative = pqs.GetComponentsInChildren<PQSMod>(true).Any(m => m.sphere == pqs && m.modEnabled && m is PQSMod_UVPlanetRelativePosition);
            _sphereUv = !_relative;
        }

        public override void Paint(Double3 p, Vector3 n, out Color32 color, out Vector2 uv, out Vector2 uv2, out Vector2 uv3, out Vector2 uv4, out Vector4 tangent)
        {
            float[] c = _buffer ?? (_buffer = new float[VertexStack.Channels]);
            _heights.Channels(p, c);
            color = new Color(c[0], c[1], c[2], c[3]);
            uv3 = new Vector2(c[4], c[5]); uv4 = new Vector2(c[6], c[7]);
            Double3 d = p.Normalized;
            if (_relative)
            {
                uv = new Vector2((float)p.X, (float)p.Y);
                uv2 = new Vector2((float)p.Z, (float)(1 - (d.X * n.x + d.Y * n.y + d.Z * n.z)));
            }
            else
            {
                double lat = Math.Asin(Math.Max(-1, Math.Min(1, d.Y))), xz = Math.Sqrt(d.X * d.X + d.Z * d.Z);
                double lon = xz > 0 ? (d.Z >= 0 ? Math.Asin(d.X / xz) : Math.PI - Math.Asin(d.X / xz)) : 0;
                uv = _sphereUv ? new Vector2((float)(lon / Math.PI * 0.5), (float)(lat / Math.PI + 0.5)) : Vector2.zero;
                uv2 = Vector2.zero;
            }
            // PQS's quads: tangent = normal x axis, the axis X on the Z and Y faces and Z on the X faces
            double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
            Vector3 t = ax >= ay && ax >= az ? new Vector3(-n.y, n.x, 0) : new Vector3(0, -n.z, n.y);
            t = t.sqrMagnitude > 1e-12f ? t.normalized : new Vector3(0, 1, 0);
            tangent = new Vector4(t.x, t.y, t.z, -1);
        }
    }

    /// <summary>In flight: the rock of the body the active vessel is at, drawn near the camera with the body's terrain material.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class PlanetTerrain : MonoBehaviour
    {
        public static PlanetTerrain Instance { get; private set; }

        public CelestialBody Body { get; private set; }
        public PlanetHeights Heights { get; private set; }
        public DensityField Field { get; private set; }
        public AsteroidSurface Surface { get; private set; }
        /// <summary>The place heights were sampled around, a unit direction of the PQS frame.</summary>
        public Double3 Around { get; private set; }
        public double BakeMs { get; private set; }

        private void Awake() { Instance = this; }

        private IEnumerator Start()
        {
            var survey = new List<KeyValuePair<CelestialBody, string>>();
            while (!FlightGlobals.ready || FlightGlobals.ActiveVessel == null) yield return null;
            if (!Settings.Planets) { Debug.Log("[VolumetricAsteroids] planets off in the settings: no body changed"); yield break; }
            Debug.Log("[VolumetricAsteroids] planets " + Planets.Describe(Planets.Survey()));
            GameEvents.onDominantBodyChange.Add(OnBody);
            Build(FlightGlobals.ActiveVessel.mainBody);
        }

        private void OnBody(GameEvents.FromToAction<CelestialBody, CelestialBody> a) => Build(a.to);

        /// <summary>Samples the body around the active vessel and starts drawing it; clears what was there. False if it is exempt.</summary>
        public bool Build(CelestialBody b)
        {
            Clear();
            string why = Planets.Exempt(b);
            if (why != null) { Debug.Log("[VolumetricAsteroids] planet " + (b != null ? b.bodyName : "none") + " keeps its terrain: " + why); return false; }
            PQS pqs = b.pqsController;
            Vessel v = FlightGlobals.ActiveVessel;
            Vector3 local = pqs.transform.InverseTransformPoint(v != null ? v.transform.position : b.transform.position + Vector3.up);
            Around = new Double3(local.x, local.y, local.z).Normalized;
            var watch = Stopwatch.StartNew();
            try { Heights = Planets.Bake(b, Around); }
            catch (Exception e) { Debug.LogError("[VolumetricAsteroids] planet " + b.bodyName + ": " + e.Message); return false; }
            BakeMs = watch.Elapsed.TotalMilliseconds;
            Body = b;
            Field = new DensityField(PlanetShape.Of(Heights), Planets.Voxel);
            var lod = new LodSurface { Field = Field, LowestRadius = Heights.Min, HighestRadius = Heights.Max, OriginStep = 1000 };
            Surface = AsteroidSurface.CreatePlanet(pqs.transform, lod, Heights.Max + 4 * Planets.Voxel, 15, pqs.surfaceMaterial, new PlanetPaint(pqs, Heights));
            Surface.Failed = e => Debug.LogException(e);
            Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + ": heights " + Heights.Min.ToString("F0") + " to " + Heights.Max.ToString("F0")
                + " m from the centre, sampled in " + BakeMs.ToString("F0") + " ms, material " + (pqs.surfaceMaterial != null ? pqs.surfaceMaterial.shader.name : "none"));
            return true;
        }

        /// <summary>Stock's quads are not drawn where ours are (all of the body). PQS keeps running: scatter, cities and colliders
        /// still come from it.</summary>
        public bool HideStock = true;
        private readonly List<PQ> _quads = new List<PQ>();
        private bool _hidden;

        private void LateUpdate()
        {
            if (Body == null || Body.pqsController == null) return;
            bool hide = HideStock && Surface != null && Surface.Ready;
            if (!hide && !_hidden) return;
            Body.pqsController.GetComponentsInChildren(true, _quads);
            foreach (PQ q in _quads) if (q.meshRenderer != null && q.meshRenderer.forceRenderingOff != hide) q.meshRenderer.forceRenderingOff = hide;
            _hidden = hide;
        }

        private void ShowStock()
        {
            if (!_hidden || Body == null || Body.pqsController == null) return;
            Body.pqsController.GetComponentsInChildren(true, _quads);
            foreach (PQ q in _quads) if (q.meshRenderer != null) q.meshRenderer.forceRenderingOff = false;
            _hidden = false;
        }

        public void Clear()
        {
            ShowStock();
            if (Surface != null) { Surface.Stop(); Destroy(Surface.gameObject); }
            Surface = null; Field = null; Heights = null; Body = null;
        }

        private void OnDestroy()
        {
            GameEvents.onDominantBodyChange.Remove(OnBody);
            Clear();
            if (Instance == this) Instance = null;
        }
    }
}
