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
        private sealed class Piece { public GameObject Go; public Mesh Mesh; public MeshRenderer Renderer; public Material[] Materials; }

        // A mesh ready for Unity; made in the background.
        private sealed class Made
        {
            public LodKey Key;
            public Vector3[] Positions, Normals;
            public Vector2[] Uv;
            public Color32[] Colors;
            public int[] Triangles, Cut;
            public Vector4[] Tangents; // only with Cut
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
            public readonly Dictionary<ChunkCoord, sbyte[]> Before = new Dictionary<ChunkCoord, sbyte[]>(); // under the lock on this
            public bool Swapping;
            public readonly Dictionary<LodKey, Piece> New = new Dictionary<LodKey, Piece>();
            public IDigShape[] Digs;
            public HashSet<ChunkCoord> Changed; // written before Listed is set
            public AsteroidCollision.Batch Batch;
            public Stopwatch Age;
        }

        [ThreadStatic] private static LodMesher _mesher;
        private readonly List<IDigShape> _digs = new List<IDigShape>();

        private LodSurface _surface;
        private double _extent;
        private Material[] _outside, _both;
        private MaterialPropertyBlock _block;
        private int _layer;
        private Part _part;
        // Every key of the current set; null for nodes without a surface.
        private Dictionary<LodKey, Piece> _shown = new Dictionary<LodKey, Piece>();
        private readonly Stack<Piece> _pool = new Stack<Piece>();
        private Request _request;
        private Double3[] _eyes;

        /// <summary>Its dug chunks are swapped in the same frame as their pictures. May be null.</summary>
        public AsteroidCollision Collision;

        /// <summary>Called when the first set is about to be shown, when a later one was, and on an error (once).</summary>
        public Action First, Swapped;
        /// <summary>Digs are in the picture and the colliders; the chunks they edited.</summary>
        public Action<IEnumerable<ChunkCoord>> Dug;
        public Action<Exception> Failed;
        public bool Ready { get; private set; }

        // Figures for tests and tuning.
        public int Pieces { get; private set; }
        public int Triangles { get; private set; }
        public int Swaps { get; private set; }
        public double LastSwapMs { get; private set; }
        public double WorstUploadMs { get; set; }
        public double LastBuildMs { get; private set; }
        public bool Busy => _request != null || _digs.Count > 0;
        public double LastDigMs { get; private set; }
        public int Digs { get; private set; }
        public double WorstDigSwapMs { get; set; }
        /// <summary>Keeps the current set, for comparing it with the next one.</summary>
        public bool HoldSwap { get; set; }
        /// <summary>The next set is complete and hidden.</summary>
        public bool SwapPending { get; private set; }

        public static AsteroidSurface Create(Transform parent, LodSurface surface, double extent, Renderer stock, Material material, Material cut, Part part)
        {
            var go = new GameObject("VolumetricSurface") { layer = stock.gameObject.layer };
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<AsteroidSurface>();
            s._surface = surface; s._extent = extent; s._outside = new[] { material }; s._both = new[] { material, cut }; s._layer = go.layer; s._part = part;
            // carries the secondary asteroids' seeded glow colour
            s._block = new MaterialPropertyBlock();
            stock.GetPropertyBlock(s._block);
            return s;
        }

        /// <summary>Removes rock. The field is dug in the background, then picture and colliders change together.</summary>
        public void Dig(IDigShape dig) { _digs.Add(dig); }

        private void LateUpdate()
        {
            try { Step(); }
            catch (Exception e) { Fail(e); }
        }

        private void Fail(Exception e)
        {
            Stop();
            Failed?.Invoke(e);
        }

        /// <summary>Changes nothing any more. A dig that wasn't shown yet is taken out of the field again.</summary>
        public void Stop()
        {
            enabled = false;
            Request r = _request;
            if (r == null || r.Cancelled) return;
            lock (r)
            {
                r.Cancelled = true;
                if (!r.Swapping) _surface.Field.Restore(r.Before);
            }
            if (r.Swapping || Collision == null) return;
            if (r.Batch != null) { Collision.Cancel(r.Batch); r.Batch = null; }
            Collision.Refresh(r.Before.Keys);
        }

        private void Step()
        {
            if (_request == null)
            {
                Double3[] eyes = Eyes();
                if (eyes.Length > 0 && (_digs.Count > 0 || Moved(eyes))) Begin(eyes);
            }
            Request r = _request;
            if (r == null) return;
            if (r.Error != null) throw new InvalidOperationException("meshing failed", r.Error);
            if (!r.Listed) return;
            if (r.Batch == null && Collision != null && r.Changed.Count > 0) r.Batch = Collision.Begin(r.Changed, _surface.Field);
            if (r.Batch != null) Collision.Work(r.Batch); // colliders before pictures
            Upload(r);
            SwapPending = r.Taken == r.Missing && (r.Batch == null || r.Batch.Ready);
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
            var r = new Request { Eyes = eyes, Digs = _digs.ToArray(), Age = Stopwatch.StartNew() };
            _digs.Clear();
            _request = r; _eyes = eyes;
            LodSurface surface = _surface;
            double extent = _extent, factor = Settings.DetailDistance;
            var have = new HashSet<LodKey>(_shown.Keys);
            WorkQueue.Add(() =>
            {
                try
                {
                    // only here, one request at a time, so no picture is ever made from a half-dug field
                    var changed = new HashSet<ChunkCoord>();
                    lock (r)
                    {
                        if (r.Cancelled) return;
                        foreach (IDigShape d in r.Digs) changed.UnionWith(surface.Field.Dig(d, r.Before));
                    }
                    r.Changed = changed;
                    if (changed.Count > 0)
                    {
                        // a node also reads samples of those touching it
                        var dirty = new HashSet<(int, ChunkCoord)>();
                        foreach (ChunkCoord c in changed)
                            for (int l = 0, top = LodTree.TopLevel(extent, surface.Field.VoxelSize); l <= top; l++)
                                for (int i = 0; i < 27; i++) dirty.Add((l, new ChunkCoord((c.X >> l) + i % 3 - 1, (c.Y >> l) + i / 3 % 3 - 1, (c.Z >> l) + i / 9 - 1)));
                        have.RemoveWhere(k => dirty.Contains((k.Level, k.Coord)));
                    }
                    var wanted = new HashSet<LodKey>(new LodTree(surface.Field, extent, factor, eyes).Select());
                    var missing = new List<LodKey>();
                    foreach (LodKey k in wanted) if (!have.Contains(k)) missing.Add(k);
                    r.Wanted = wanted; r.Missing = missing.Count; r.Listed = true;
                    if (r.Digs.Length > 0) missing.Sort((a, b) => Away(surface, a, eyes[0]).CompareTo(Away(surface, b, eyes[0])));
                    foreach (LodKey k in missing) WorkQueue.Add(() => Make(r, surface, k), r.Digs.Length > 0);
                }
                catch (Exception e) { r.Error = e; r.Listed = true; }
            });
        }

        private static double Away(LodSurface s, LodKey k, Double3 eye)
        {
            double size = s.Field.ChunkSize * (1 << k.Level);
            return (new Double3((k.Coord.X + 0.5) * size, (k.Coord.Y + 0.5) * size, (k.Coord.Z + 0.5) * size) - eye).LengthSquared;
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
            // Triangles of dug rock get their own copies of vertices, one per axis the texture is projected along.
            var outside = new List<int>(); var cut = new List<int>(); var source = new List<int>(); var axes = new List<int>();
            var copy = new Dictionary<int, int>();
            for (int t = 0; t < m.Triangles.Length; t += 3)
            {
                int a = m.Triangles[t], b = m.Triangles[t + 1], c = m.Triangles[t + 2];
                if (m.Open[a] > 0.99f && m.Open[b] > 0.99f && m.Open[c] > 0.99f) { outside.Add(a); outside.Add(b); outside.Add(c); continue; }
                // not the triangle's own direction, which is noisy and would make the borders ragged
                Vector3 nrm = At(m.Normals, a) + At(m.Normals, b) + At(m.Normals, c);
                float ax = Mathf.Abs(nrm.x), ay = Mathf.Abs(nrm.y), az = Mathf.Abs(nrm.z);
                int axis = ax >= ay && ax >= az ? (nrm.x > 0 ? 0 : 1) : ay >= az ? (nrm.y > 0 ? 2 : 3) : nrm.z > 0 ? 4 : 5;
                for (int k = 0; k < 3; k++)
                {
                    int v = m.Triangles[t + k], id = v * 6 + axis;
                    if (!copy.TryGetValue(id, out int at)) { copy[id] = at = n + source.Count; source.Add(v); axes.Add(axis); }
                    cut.Add(at);
                }
            }
            int total = n + source.Count;
            var r = new Made { Key = m.Key, Positions = new Vector3[total], Normals = new Vector3[total], Uv = new Vector2[total], Colors = new Color32[total], Triangles = outside.ToArray() };
            if (cut.Count > 0) { r.Cut = cut.ToArray(); r.Tangents = new Vector4[total]; }
            var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 hi = -lo;
            for (int i = 0; i < total; i++)
            {
                int v = i < n ? i : source[i - n];
                Vector3 p = At(m.Positions, v);
                r.Positions[i] = p;
                r.Normals[i] = At(m.Normals, v);
                if (i < n)
                {
                    // the lowest band of stock's shader is black, so edges of dug rock stay out of it
                    r.Uv[i] = new Vector2(m.Uv[2 * v], m.Open[v] < 0.99f ? Mathf.Max(m.Uv[2 * v + 1], 0.3f) : m.Uv[2 * v + 1]);
                    r.Colors[i] = new Color32(255, 255, 255, 255);
                    if (r.Tangents != null) r.Tangents[i] = new Vector4(1, 0, 0, 1);
                }
                else
                {
                    int axis = axes[i - n], kind = axis >> 1;
                    float sign = (axis & 1) == 0 ? 1 : -1, s = 1 / RockMaterial.CutPeriod;
                    r.Uv[i] = kind == 0 ? new Vector2(p.z * s, p.y * s) : kind == 1 ? new Vector2(p.x * s, p.z * s) : new Vector2(p.x * s, p.y * s);
                    r.Tangents[i] = kind == 0 ? new Vector4(0, 0, 1, -sign) : new Vector4(1, 0, 0, kind == 1 ? -sign : sign);
                    r.Colors[i] = new Color32(255, 255, 255, 255); // the game's shaders multiply lamps by it too, so no darkening by depth
                }
                lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
            }
            r.Bounds = new Bounds((lo + hi) * 0.5f, hi - lo);
            r.Origin = new Vector3((float)m.Origin.X, (float)m.Origin.Y, (float)m.Origin.Z);
            return r;
        }

        private static Vector3 At(float[] a, int i) => new Vector3(a[3 * i], a[3 * i + 1], a[3 * i + 2]);

        private void Upload(Request r)
        {
            double before = FrameBudget.Used;
            var watch = Stopwatch.StartNew();
            // Stops early enough that one more mesh of the usual cost still fits.
            double last = 0;
            while (before + watch.Elapsed.TotalMilliseconds + last < Settings.UploadBudget && r.Done.TryDequeue(out Made m))
            {
                double t = watch.Elapsed.TotalMilliseconds;
                r.Taken++;
                r.New[m.Key] = m.Triangles == null ? null : Fill(m);
                last = watch.Elapsed.TotalMilliseconds - t;
            }
            double used = watch.Elapsed.TotalMilliseconds;
            FrameBudget.Add(used);
            if (before + used > WorstUploadMs) WorstUploadMs = before + used;
        }

        private Piece Fill(Made m)
        {
            Piece p = _pool.Count > 0 ? _pool.Pop() : NewPiece();
            Mesh mesh = p.Mesh;
            // Not Clear(): it keeps the channels, and a reused mesh's left-over tangents, all zero, make stock's shader draw black.
            mesh.Clear(false);
            mesh.vertices = m.Positions; mesh.normals = m.Normals; mesh.uv = m.Uv; mesh.colors32 = m.Colors;
            if (m.Cut != null)
            {
                mesh.tangents = m.Tangents;
                mesh.subMeshCount = 2;
                mesh.SetTriangles(m.Cut, 1, false);
            }
            mesh.SetTriangles(m.Triangles, 0, false);
            Material[] materials = m.Cut != null ? _both : _outside;
            if (p.Materials != materials) { p.Renderer.sharedMaterials = materials; p.Materials = materials; }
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
            p.Renderer.sharedMaterials = _outside;
            p.Renderer.shadowCastingMode = ShadowCastingMode.On;
            p.Renderer.enabled = false;
            if (!_block.isEmpty) p.Renderer.SetPropertyBlock(_block);
            return p;
        }

        private void Swap(Request r)
        {
            var watch = Stopwatch.StartNew();
            r.Swapping = true;
            bool first = !Ready;
            var next = new Dictionary<LodKey, Piece>(r.Wanted.Count);
            int pieces = 0, triangles = 0;
            bool changed = r.Missing > 0 || r.Wanted.Count != _shown.Count;
            foreach (LodKey k in r.Wanted)
            {
                if (!r.New.TryGetValue(k, out Piece p)) p = _shown[k];
                next[k] = p;
                if (p == null) continue;
                pieces++; for (int i = 0; i < p.Mesh.subMeshCount; i++) triangles += (int)p.Mesh.GetIndexCount(i) / 3;
                if (!p.Renderer.enabled) p.Renderer.enabled = true;
            }
            foreach (var old in _shown)
            {
                if (old.Value == null || next.TryGetValue(old.Key, out Piece p) && p == old.Value) continue;
                Recycle(old.Value);
            }
            if (r.Batch != null) Collision.Commit(r.Batch);
            _shown = next; _request = null; SwapPending = false;
            if (r.Before.Count > 0) Dug?.Invoke(r.Before.Keys);
            Pieces = pieces; Triangles = triangles; if (changed) Swaps++;
            if (first) { Ready = true; First?.Invoke(); }
            if (changed && _part != null) _part.RefreshHighlighter(); // its outline covers whichever renderers exist
            LastBuildMs = r.Age.Elapsed.TotalMilliseconds;
            LastSwapMs = watch.Elapsed.TotalMilliseconds;
            if (r.Digs.Length > 0) { Digs += r.Digs.Length; LastDigMs = LastBuildMs; WorstDigSwapMs = Math.Max(WorstDigSwapMs, LastSwapMs); }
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
                if (_request.Batch != null && Collision != null) Collision.Cancel(_request.Batch);
                foreach (Piece p in _request.New.Values) if (p != null) Destroy(p.Mesh);
            }
            foreach (Piece p in _shown.Values) if (p != null) Destroy(p.Mesh);
            foreach (Piece p in _pool) Destroy(p.Mesh);
        }
    }
}
