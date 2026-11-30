using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using VolumetricAsteroids.Core;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Draws an asteroid's surface at several levels of detail. Pictures only: nothing here makes or changes a collider.
    /// For each new viewpoint all missing meshes are made in the background and uploaded hidden, within a time budget. Then
    /// the old set is swapped for the new one within one frame, so neighbouring pieces always fit.
    /// </summary>
    public sealed class AsteroidSurface : MonoBehaviour
    {
        private sealed class Piece { public GameObject Go; public Mesh Mesh; public MeshRenderer Renderer; }

        // A mesh ready for Unity; made in the background.
        private sealed class Made
        {
            public LodKey Key;
            public Vector3[] Positions, Normals;
            public Vector2[] Uv;
            public Color32[] Colors;
            public int[] Triangles;
            public Vector3 Origin;
            public Bounds Bounds;
        }

        private sealed class Request
        {
            public Double3[] Eyes;
            public HashSet<LodKey> Wanted; // written before Listed is set
            public volatile bool Listed;
            public int Missing;
            public int Taken;
            public readonly ConcurrentQueue<Made> Done = new ConcurrentQueue<Made>();
            public volatile Exception Error;
            public volatile bool Cancelled;
            public readonly Dictionary<LodKey, Piece> New = new Dictionary<LodKey, Piece>();
            public bool Fresh; // reuse nothing
            public Stopwatch Age;
        }

        [ThreadStatic] private static LodMesher _mesher;
        private static int _budgetFrame;
        private static double _budgetUsed;

        private LodSurface _surface;
        private double _extent;
        private Material _material;
        private MaterialPropertyBlock _block;
        private int _layer;
        private Part _part;
        // Every key of the current set; null for nodes without a surface.
        private Dictionary<LodKey, Piece> _shown = new Dictionary<LodKey, Piece>();
        private readonly Stack<Piece> _pool = new Stack<Piece>();
        private Request _request;
        private Double3[] _eyes;
        private bool _stale;

        /// <summary>Called when the first set is about to be shown, when a later one was, and on an error (once).</summary>
        public Action First, Swapped;
        public Action<Exception> Failed;
        public bool Ready { get; private set; }

        // Figures for tests and tuning.
        public int Pieces { get; private set; }
        public int Triangles { get; private set; }
        public int Swaps { get; private set; }
        public double LastSwapMs { get; private set; }
        public double WorstUploadMs { get; set; }
        public double LastBuildMs { get; private set; }
        public bool Busy => _request != null || _stale;
        /// <summary>Keeps the current set, for comparing it with the next one.</summary>
        public bool HoldSwap { get; set; }
        /// <summary>The next set is complete and hidden.</summary>
        public bool SwapPending { get; private set; }

        public static AsteroidSurface Create(Transform parent, LodSurface surface, double extent, Renderer stock, Material material, Part part)
        {
            var go = new GameObject("VolumetricSurface") { layer = stock.gameObject.layer };
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<AsteroidSurface>();
            s._surface = surface; s._extent = extent; s._material = material; s._layer = go.layer; s._part = part;
            // carries the secondary asteroids' seeded glow colour
            s._block = new MaterialPropertyBlock();
            stock.GetPropertyBlock(s._block);
            return s;
        }

        /// <summary>The field was dug: build everything again.</summary>
        public void Refresh() { _stale = true; }

        private void LateUpdate()
        {
            try { Step(); }
            catch (Exception e) { Fail(e); }
        }

        private void Fail(Exception e)
        {
            enabled = false;
            if (_request != null) _request.Cancelled = true;
            Failed?.Invoke(e);
        }

        private void Step()
        {
            if (_request == null)
            {
                Double3[] eyes = Eyes();
                if (eyes.Length > 0 && (_stale || Moved(eyes))) Begin(eyes);
            }
            Request r = _request;
            if (r == null) return;
            if (r.Error != null) throw new InvalidOperationException("meshing failed", r.Error);
            if (!r.Listed) return;
            Upload(r);
            SwapPending = r.Taken == r.Missing;
            if (SwapPending && !HoldSwap) Swap(r);
        }

        private Double3[] Eyes()
        {
            var list = new List<Double3>();
            FlightCamera cam = FlightCamera.fetch;
            if (cam != null && cam.mainCamera != null) list.Add(Local(cam.mainCamera.transform.position));
            if (Settings.DetailAroundAllCraft)
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                {
                    if (v == null) continue;
                    if (v == _part.vessel)
                    {
                        foreach (Part p in v.parts) if (p != _part) Near(list, p.transform.position);
                    }
                    else if (v.vesselType != VesselType.SpaceObject) Near(list, v.CoM);
                }
            return list.ToArray();
        }

        private void Near(List<Double3> list, Vector3 world)
        {
            Double3 p = Local(world);
            double size = _surface.Field.ChunkSize;
            if (p.Length > _extent + size * Settings.DetailDistance * 2) return;
            foreach (Double3 e in list) if ((e - p).LengthSquared < size * size) return;
            list.Add(p);
        }

        private Double3 Local(Vector3 world)
        {
            Vector3 p = transform.InverseTransformPoint(world);
            return new Double3(p.x, p.y, p.z);
        }

        private bool Moved(Double3[] eyes)
        {
            if (_eyes == null || _eyes.Length != eyes.Length) return true;
            for (int i = 0; i < eyes.Length; i++)
            {
                double slack = Math.Max(_surface.Field.ChunkSize * 0.25, 0.02 * Math.Max(0, eyes[i].Length - _extent));
                if ((eyes[i] - _eyes[i]).LengthSquared > slack * slack) return true;
            }
            return false;
        }

        private void Begin(Double3[] eyes)
        {
            var r = new Request { Eyes = eyes, Fresh = _stale, Age = Stopwatch.StartNew() };
            _request = r; _eyes = eyes; _stale = false;
            LodSurface surface = _surface;
            double extent = _extent, factor = Settings.DetailDistance;
            var have = r.Fresh ? new HashSet<LodKey>() : new HashSet<LodKey>(_shown.Keys);
            WorkQueue.Add(() =>
            {
                try
                {
                    var wanted = new HashSet<LodKey>(new LodTree(surface.Field, extent, factor, eyes).Select());
                    var missing = new List<LodKey>();
                    foreach (LodKey k in wanted) if (!have.Contains(k)) missing.Add(k);
                    r.Wanted = wanted; r.Missing = missing.Count; r.Listed = true;
                    foreach (LodKey k in missing) WorkQueue.Add(() => Make(r, surface, k));
                }
                catch (Exception e) { r.Error = e; r.Listed = true; }
            });
        }

        private static void Make(Request r, LodSurface surface, LodKey k)
        {
            if (r.Cancelled || r.Error != null) return;
            try
            {
                if (_mesher == null) _mesher = new LodMesher();
                r.Done.Enqueue(Convert(_mesher.Build(surface, k)) ?? new Made { Key = k });
            }
            catch (Exception e) { r.Error = e; }
        }

        private static Made Convert(LodMesh m)
        {
            if (m == null) return null;
            int n = m.VertexCount;
            var r = new Made { Key = m.Key, Positions = new Vector3[n], Normals = new Vector3[n], Uv = new Vector2[n], Colors = new Color32[n], Triangles = m.Triangles };
            var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 hi = -lo;
            for (int i = 0; i < n; i++)
            {
                var p = new Vector3(m.Positions[3 * i], m.Positions[3 * i + 1], m.Positions[3 * i + 2]);
                r.Positions[i] = p;
                r.Normals[i] = new Vector3(m.Normals[3 * i], m.Normals[3 * i + 1], m.Normals[3 * i + 2]);
                // Rock below the original surface: the shader's low, darkest band.
                r.Uv[i] = new Vector2(m.Uv[2 * i], m.Uv[2 * i + 1] * m.Open[i]);
                var c = (byte)(255 * (0.25f + 0.75f * m.Open[i]));
                r.Colors[i] = new Color32(c, c, c, 255);
                lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
            }
            r.Bounds = new Bounds((lo + hi) * 0.5f, hi - lo);
            r.Origin = new Vector3((float)m.Origin.X, (float)m.Origin.Y, (float)m.Origin.Z);
            return r;
        }

        private void Upload(Request r)
        {
            if (_budgetFrame != Time.frameCount) { _budgetFrame = Time.frameCount; _budgetUsed = 0; }
            var watch = Stopwatch.StartNew();
            // Stops early enough that one more mesh of the usual cost still fits.
            double last = 0;
            while (_budgetUsed + watch.Elapsed.TotalMilliseconds + last < Settings.UploadBudget && r.Done.TryDequeue(out Made m))
            {
                double t = watch.Elapsed.TotalMilliseconds;
                r.Taken++;
                r.New[m.Key] = m.Triangles == null ? null : Fill(m);
                last = watch.Elapsed.TotalMilliseconds - t;
            }
            double used = watch.Elapsed.TotalMilliseconds;
            _budgetUsed += used;
            if (_budgetUsed > WorstUploadMs) WorstUploadMs = _budgetUsed;
        }

        private Piece Fill(Made m)
        {
            Piece p = _pool.Count > 0 ? _pool.Pop() : NewPiece();
            Mesh mesh = p.Mesh;
            mesh.Clear();
            mesh.vertices = m.Positions; mesh.normals = m.Normals; mesh.uv = m.Uv; mesh.colors32 = m.Colors;
            mesh.SetTriangles(m.Triangles, 0, false);
            mesh.bounds = m.Bounds;
            mesh.UploadMeshData(false);
            p.Go.transform.localPosition = m.Origin;
            p.Go.SetActive(true);
            return p;
        }

        private Piece NewPiece()
        {
            var go = new GameObject("piece") { layer = _layer };
            go.transform.SetParent(transform, false);
            var p = new Piece { Go = go, Mesh = new Mesh { name = "VolumetricAsteroid" } };
            go.AddComponent<MeshFilter>().sharedMesh = p.Mesh;
            p.Renderer = go.AddComponent<MeshRenderer>();
            p.Renderer.sharedMaterial = _material;
            p.Renderer.shadowCastingMode = ShadowCastingMode.On;
            p.Renderer.enabled = false;
            if (!_block.isEmpty) p.Renderer.SetPropertyBlock(_block);
            return p;
        }

        private void Swap(Request r)
        {
            var watch = Stopwatch.StartNew();
            bool first = !Ready;
            var next = new Dictionary<LodKey, Piece>(r.Wanted.Count);
            int pieces = 0, triangles = 0;
            bool changed = r.Missing > 0 || r.Wanted.Count != _shown.Count;
            foreach (LodKey k in r.Wanted)
            {
                if (!r.New.TryGetValue(k, out Piece p)) p = _shown[k];
                next[k] = p;
                if (p == null) continue;
                pieces++; triangles += (int)p.Mesh.GetIndexCount(0) / 3;
                if (!p.Renderer.enabled) p.Renderer.enabled = true;
            }
            foreach (var old in _shown)
            {
                if (old.Value == null || next.TryGetValue(old.Key, out Piece p) && p == old.Value) continue;
                Recycle(old.Value);
            }
            _shown = next; _request = null; SwapPending = false;
            Pieces = pieces; Triangles = triangles; if (changed) Swaps++;
            if (first) { Ready = true; First?.Invoke(); }
            if (changed && _part != null) _part.RefreshHighlighter(); // its outline covers whichever renderers exist
            LastBuildMs = r.Age.Elapsed.TotalMilliseconds;
            LastSwapMs = watch.Elapsed.TotalMilliseconds;
            Swapped?.Invoke();
        }

        private void Recycle(Piece p)
        {
            p.Renderer.enabled = false;
            if (_pool.Count < 64) { _pool.Push(p); return; }
            Destroy(p.Mesh); Destroy(p.Go);
        }

        private void OnDestroy()
        {
            if (_request != null)
            {
                _request.Cancelled = true;
                foreach (Piece p in _request.New.Values) if (p != null) Destroy(p.Mesh);
            }
            foreach (Piece p in _shown.Values) if (p != null) Destroy(p.Mesh);
            foreach (Piece p in _pool) Destroy(p.Mesh);
        }
    }
}
