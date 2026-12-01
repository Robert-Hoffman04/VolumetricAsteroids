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
            public EditTree Before, After; // the field's edits; under the lock on this
            public bool Swapping;
            public readonly Dictionary<LodKey, Piece> New = new Dictionary<LodKey, Piece>();
            public IDigShape[] Digs;
            public readonly ChangedChunks Changed = new ChangedChunks(); // written before Listed is set
            public AsteroidCollision.Batch Batch;
            public Stopwatch Age;
        }

        [ThreadStatic] private static LodMesher _mesher;
        private readonly List<IDigShape> _digs = new List<IDigShape>();

        private LodSurface _surface;
        private double _extent;
        private bool _full; // all at full detail: small enough that detail levels save nothing worth having
        private Material[] _outside, _both;
        private RockMaterial.Cut _cut;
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
        public Action<EditTree> Dug;
        /// <summary>In the background, before the dig is shown.</summary>
        public Action<EditTree> Measure;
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

        /// <summary>For tests: the viewpoints of the last set asked for, in the rock's frame.</summary>
        public Double3[] LastEyes => _eyes;

        /// <summary>For tests: the shown set's keys, meshes and mesh origins in the rock's frame.</summary>
        public IEnumerable<(LodKey Key, Mesh Mesh, Vector3 Origin)> ShownMeshes()
        {
            foreach (var kv in _shown) if (kv.Value != null) yield return (kv.Key, kv.Value.Mesh, kv.Value.Go.transform.localPosition);
        }

        public static AsteroidSurface Create(Transform parent, LodSurface surface, double extent, Renderer stock, Material material, Part part)
        {
            var go = new GameObject("VolumetricSurface") { layer = stock.gameObject.layer };
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<AsteroidSurface>();
            s._surface = surface; s._extent = extent; s._outside = new[] { material }; s._layer = go.layer; s._part = part;
            s._full = FullDetailTriangles(extent, surface.Field.VoxelSize) <= Settings.FullDetailTriangles;
            // carries the secondary asteroids' seeded glow colour
            s._block = new MaterialPropertyBlock();
            stock.GetPropertyBlock(s._block);
            s._cut = RockMaterial.For(material, s._block, go.layer);
            s._both = new[] { material, s._cut.Material };
            return s;
        }

        /// <summary>About how many triangles the whole surface has at full detail: two per voxel face of a sphere that wide.</summary>
        public static double FullDetailTriangles(double extent, double voxel) => 8 * Math.PI * extent * extent / (voxel * voxel);

        /// <summary>Drawn at full detail everywhere, so the camera's place doesn't matter.</summary>
        public bool Full => _full;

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
                if (!r.Swapping && r.Before != null) _surface.Field.Edits = r.Before;
            }
            if (r.Swapping || Collision == null) return;
            if (r.Batch != null) { Collision.Cancel(r.Batch); r.Batch = null; }
            Collision.Refresh(r.Changed);
        }

        private void Step()
        {
            if (_request == null)
            {
                Double3[] eyes = Eyes();
                if (eyes.Length > 0 && (_digs.Count > 0 || (_full ? _eyes == null : Moved(eyes)))) Begin(eyes);
            }
            Request r = _request;
            if (r == null) return;
            if (r.Error != null) throw new InvalidOperationException("meshing failed", r.Error);
            if (!r.Listed) return;
            if (r.Batch == null && Collision != null && !r.Changed.IsEmpty) r.Batch = Collision.Begin(r.Changed, _surface.Field);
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
            double extent = _extent, factor = _full ? double.PositiveInfinity : Settings.DetailDistance;
            RockMaterial.Cut cut = _cut;
            var have = new HashSet<LodKey>(_shown.Keys);
            WorkQueue.Add(() =>
            {
                try
                {
                    // only here, one request at a time, so no picture is ever made from a half-dug field
                    ChangedChunks changed = r.Changed;
                    lock (r)
                    {
                        if (r.Cancelled) return;
                        r.Before = surface.Field.Edits;
                        foreach (IDigShape d in r.Digs) surface.Field.Dig(d, changed);
                        r.After = surface.Field.Edits;
                    }
                    if (r.After != r.Before) Measure?.Invoke(r.After);
                    // a node also reads samples of those touching it
                    if (!changed.IsEmpty) have.RemoveWhere(k => changed.Touches(k.Level, k.Coord));
                    var wanted = new HashSet<LodKey>(new LodTree(surface.Field, extent, factor, eyes).Select());
                    var missing = new List<LodKey>();
                    foreach (LodKey k in wanted) if (!have.Contains(k)) missing.Add(k);
                    r.Wanted = wanted; r.Missing = missing.Count; r.Listed = true;
                    if (r.Digs.Length > 0) missing.Sort((a, b) => Away(surface, a, eyes[0]).CompareTo(Away(surface, b, eyes[0])));
                    foreach (LodKey k in missing) WorkQueue.Add(() => Make(r, surface, k, cut), r.Digs.Length > 0);
                }
                catch (Exception e) { r.Error = e; r.Listed = true; }
            });
        }

        private static double Away(LodSurface s, LodKey k, Double3 eye)
        {
            double size = s.Field.ChunkSize * (1 << k.Level);
            return (new Double3((k.Coord.X + 0.5) * size, (k.Coord.Y + 0.5) * size, (k.Coord.Z + 0.5) * size) - eye).LengthSquared;
        }

        private static void Make(Request r, LodSurface surface, LodKey k, RockMaterial.Cut cut)
        {
            if (r.Cancelled || r.Error != null) return;
            try
            {
                if (_mesher == null) _mesher = new LodMesher();
                r.Done.Enqueue(Convert(_mesher.Build(surface, k), cut) ?? new Made { Key = k });
            }
            catch (Exception e) { r.Error = e; }
        }

        private static Made Convert(LodMesh m, RockMaterial.Cut cutMaterial)
        {
            if (m == null) return null;
            int n = m.VertexCount;
            // Triangles of dug rock get their own copies of vertices, one per axis the texture is projected along: the outside's shader
            // places its texture by direction from the centre and would stretch it along tunnels.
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
            float s = 1 / RockMaterial.CutPeriod;
            for (int i = 0; i < total; i++)
            {
                int v = i < n ? i : source[i - n];
                Vector3 p = At(m.Positions, v);
                r.Positions[i] = p;
                r.Normals[i] = At(m.Normals, v);
                // the lowest band of stock's shader is black, so edges of dug rock stay out of it
                float height = m.Open[v] < 0.99f ? Mathf.Max(m.Uv[2 * v + 1], RockMaterial.TintLow) : m.Uv[2 * v + 1];
                if (i < n)
                {
                    r.Uv[i] = new Vector2(m.Uv[2 * v], height);
                    r.Colors[i] = new Color32(255, 255, 255, 255);
                    if (r.Tangents != null) r.Tangents[i] = new Vector4(1, 0, 0, 1);
                }
                else
                {
                    // in the rock's frame, so the texture runs on across pieces
                    Vector3 q = p + new Vector3((float)m.Origin.X, (float)m.Origin.Y, (float)m.Origin.Z);
                    int axis = axes[i - n], kind = axis >> 1;
                    float sign = (axis & 1) == 0 ? 1 : -1;
                    r.Uv[i] = kind == 0 ? new Vector2(q.z * s, q.y * s) : kind == 1 ? new Vector2(q.x * s, q.z * s) : new Vector2(q.x * s, q.y * s);
                    r.Tangents[i] = kind == 0 ? new Vector4(0, 0, 1, -sign) : new Vector4(1, 0, 0, kind == 1 ? -sign : sign);
                    // the colour the outside has at this height; no darkening by depth, the game's shaders multiply lamps by it too
                    r.Colors[i] = cutMaterial.At(height);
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
            if (r.After != r.Before) Dug?.Invoke(r.After);
            Pieces = pieces; Triangles = triangles; if (changed) Swaps++;
            if (first) { Ready = true; First?.Invoke(); }
            if (changed && _part != null)
            {
                _part.RefreshHighlighter(); // its outline covers whichever renderers exist
                Unshare();
            }
            LastBuildMs = r.Age.Elapsed.TotalMilliseconds;
            LastSwapMs = watch.Elapsed.TotalMilliseconds;
            if (r.Digs.Length > 0) { Digs += r.Digs.Length; LastDigMs = LastBuildMs; WorstDigSwapMs = Math.Max(WorstDigSwapMs, LastSwapMs); }
            Swapped?.Invoke();
        }

        // The game's highlighter reads renderer.material while it collects renderers, which gives every piece its own copy of the
        // rock's material, a new one each time the piece's materials were set again. The pieces get the shared ones back.
        private void Unshare()
        {
            foreach (Piece p in _shown.Values) if (p != null) Unshare(p);
            foreach (Piece p in _pool) Unshare(p);
        }

        private void Unshare(Piece p)
        {
            Material now = p.Renderer.sharedMaterial;
            if (p.Materials == null || now == p.Materials[0]) return;
            p.Renderer.sharedMaterials = p.Materials;
            if (now != null && now != _outside[0] && (_cut == null || now != _cut.Material)) Destroy(now);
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
            // a glowing rock's dug material is its own; the others share theirs
            if (_cut != null && _block != null && !_block.isEmpty) Destroy(_cut.Material);
        }
    }
}
