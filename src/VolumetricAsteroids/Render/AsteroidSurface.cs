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
    /// <summary>Gives a planet surface's vertices what the body's own terrain meshes carry. Called from worker threads.</summary>
    public abstract class SurfacePaint
    {
        /// <param name="position">The vertex in the parent's frame.</param>
        public abstract void Paint(Double3 position, Vector3 normal, out Color color, out Vector2 uv, out Vector2 uv2, out Vector2 uv3, out Vector2 uv4, out Vector4 tangent);
    }

    /// <summary>
    /// Draws an asteroid's surface at several levels of detail. Pictures only: nothing here makes or changes a collider.
    /// For each new viewpoint all missing meshes are made in the background and uploaded hidden, within a time budget. Then
    /// the old set is swapped for the new one within one frame, so neighbouring pieces always fit.
    /// </summary>
    public sealed class AsteroidSurface : MonoBehaviour
    {
        private sealed class Piece
        {
            public GameObject Go; public Mesh Mesh; public MeshRenderer Renderer; public Material[] Materials; public int Fills; public float Low, High;
            // the buried triangles (see Bury), a child renderer of their own; null until a piece first has some
            public Mesh UnderMesh; public MeshRenderer Under; public bool HasUnder;
        }

        // A mesh ready for Unity; made in the background.
        private sealed class Made
        {
            public LodKey Key;
            public Vector3[] Positions, Normals;
            public Vector2[] Uv;
            public Color32[] Colors;
            public Color[] FColors; // only with Paint: float colours like PQS quads (Parallax reads them as data)
            public int[] Triangles, Cut;
            public Vector4[] Tangents; // only with Cut or Paint
            public Vector2[] Uv2, Uv3, Uv4; // only with Paint
            public Vector3 Origin;
            public Bounds Bounds;
            public float Low, High;
            public Made Under; // the buried triangles (see Bury), or null
        }

        private sealed class Request
        {
            public Double3[] Eyes;
            public HashSet<LodKey> Wanted; // written before Listed is set
            public volatile bool Listed;
            public int Missing;
            public int Taken;
            public long[] ProfileAtStart = Profile.Snapshot();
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
            public int Floor;
            public bool Coarse; // the first build's coarse set; full detail follows
            public readonly long[] LevelTicks = new long[24]; public readonly int[] LevelMade = new int[24];
            public long MakeTicks; public int Empty; public double ListMs; // for the build log
        }

        [ThreadStatic] private static LodMesher _mesher;
        private readonly List<IDigShape> _digs = new List<IDigShape>();

        private LodSurface _surface;
        private double _extent;
        private bool _full; // all at full detail: small enough that detail levels save nothing worth having
        private Material[] _outside, _both;
        private RockMaterial.Cut _cut;
        private SurfacePaint _paint;
        private MaterialPropertyBlock _block;
        private int _pieces;
        private bool _ownCut; // a glowing rock's dug material is its own
        private int _layer;
        private Part _part;
        // Every key of the current set; null for nodes without a surface.
        private Dictionary<LodKey, Piece> _shown = new Dictionary<LodKey, Piece>();
        private readonly Stack<Piece> _pool = new Stack<Piece>();
        private Request _request;
        private Double3[] _eyes;

        /// <summary>Its dug chunks are swapped in the same frame as their pictures. May be null.</summary>
        public IDigCollision Collision;
        /// <summary>Optional thread-safe per-vertex colour tint for asteroids (from ResourceTemplate + 3D VeinField).</summary>
        public Func<Double3, float, Color> AsteroidTint;

        /// <summary>Called when the first set is about to be shown, when a later one was, and on an error (once).</summary>
        public Action First, Swapped;
        /// <summary>Shown full-detail (level 0) pieces by chunk: their coarser-neighbour masks. Replaced at every swap; main thread.
        /// Colliders are meshed with the same mask, so they are the drawn surface also where full detail meets a coarser level.</summary>
        public Dictionary<ChunkCoord, int> Level0 { get; private set; } = new Dictionary<ChunkCoord, int>();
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

        /// <summary>Turns the shown pieces' renderers off or on (diagnostic shots).</summary>
        public void ShowPieces(bool on)
        {
            foreach (var kv in _shown)
            {
                if (kv.Value == null || kv.Value.Renderer == null) continue;
                kv.Value.Renderer.enabled = on;
                if (kv.Value.Under != null) kv.Value.Under.enabled = on && kv.Value.HasUnder;
            }
        }

        // Buried rock: the sun lights it like open ground wherever its shadows stop (QualitySettings.shadowDistance, 5 km in flight),
        // so beyond that a subsurface ocean's floor, km under the crust, was drawn sunlit (a pale band along the floor's horizon).
        // Not by a layer the sun's culling mask leaves out: deferred rendering marks such layers in stencil bits, the terrain shaders
        // (Parallax's, and Deferred's of stock's) write the stencil themselves, and then the sun could skip the whole ground: black.
        private float _buriedBelow;
        private float _buriedCheck;
        private Material[] _dark;

        /// <summary>Planets: triangles lying wholly nearer the centre than <paramref name="radius"/> (under the lowest ground, so
        /// rock is over them) are drawn by a renderer of their own. Away from the camera it has an unlit material of the ambient
        /// light's brightness: what the rock's shadow, which ends at the shadow distance, gives them nearer. Near the camera they
        /// have the surface's material, in the sun's shadows and lamps' light. False if the game lacks the unlit shader.</summary>
        public bool Bury(float radius)
        {
            Shader s = Shader.Find("Unlit/Color");
            if (s == null) return false;
            if (_dark == null) _dark = new[] { new Material(s) { name = "VolumetricAsteroidBuried" } };
            _buriedBelow = radius;
            return true;
        }

        /// <summary>For tests: the buried radius (0: off) and the far buried rock's material.</summary>
        public float BuriedBelow => _buriedBelow;
        public Material BuriedMaterial => _dark?[0];

        /// <summary>Within this distance of the camera buried triangles keep the surface's material: well inside the sun's shadow
        /// distance (a piece reaches a third of its distance past its nearest point), and the reach of lamps. 0 without shadows.</summary>
        private static float BuriedNear()
        {
            if (QualitySettings.shadows == ShadowQuality.Disable) return 0;
            return Mathf.Min(1000f, 0.5f * QualitySettings.shadowDistance);
        }

        private void PlaceUnder(Piece p, Vector3 eye, float near)
        {
            Material[] mats = p.Under.bounds.SqrDistance(eye) < near * near ? p.Materials : _dark;
            if (p.Under.sharedMaterial != mats[0]) p.Under.sharedMaterials = mats;
        }

        private void PlaceBuried()
        {
            if (_dark == null || Time.realtimeSinceStartup < _buriedCheck) return;
            _buriedCheck = Time.realtimeSinceStartup + 0.2f;
            Camera c = Camera.main;
            if (c == null) return;
            _dark[0].color = RenderSettings.ambientLight * 0.5f; // the ambient light on middling grey rock
            Vector3 eye = c.transform.position; float near = BuriedNear();
            foreach (Piece p in _shown.Values) if (p != null && p.HasUnder) PlaceUnder(p, eye, near);
        }

        /// <summary>For tests: the shown set's keys, meshes and mesh origins in the rock's frame.</summary>
        public IEnumerable<(LodKey Key, Mesh Mesh, Vector3 Origin)> ShownMeshes()
        {
            foreach (var kv in _shown) if (kv.Value != null) yield return (kv.Key, kv.Value.Mesh, kv.Value.Go.transform.localPosition);
        }

        /// <summary>
        /// For the report key: every shown piece's state as drawn, against a fresh build of what should be shown. Returns lines.
        /// </summary>
        public List<string> Report(Camera eye)
        {
            var lines = new List<string>();
            Vector3 cam = eye != null ? transform.InverseTransformPoint(eye.transform.position) : Vector3.zero;
            double inRock = eye != null ? _surface.Field.Evaluate(new Double3(cam.x, cam.y, cam.z)) : double.NaN;
            lines.Add("surface: full detail " + _full + ", extent " + _extent.ToString("F1") + " m, voxel " + _surface.Field.VoxelSize + ", shown keys " + _shown.Count
                + ", pieces " + Pieces + ", busy " + Busy + ", swaps " + Swaps + ", digs jumped " + DigsJumped + ", pool " + _pool.Count + ", enabled " + enabled
                + "; transform scale " + transform.lossyScale.ToString("F3") + ", layer " + gameObject.layer
                + "; camera " + (eye != null ? eye.name + " at " + cam.magnitude.ToString("F1") + " m from the centre, rock field there " + inRock.ToString("F2")
                    + (inRock > 0 ? " (INSIDE ROCK)" : " (open)") + ", near " + eye.nearClipPlane + ", far " + eye.farClipPlane + ", culling mask has layer " + ((eye.cullingMask >> gameObject.layer & 1) == 1) : "none"));
            // what should be shown, built again now
            int missing = 0, stale = 0, extra = 0;
            if (_request == null)
            {
                double factor = _full ? double.PositiveInfinity : Settings.DetailDistance;
                var wanted = new LodTree(_surface.Field, _extent, factor, _eyes ?? new Double3[0]).Select();
                var mesher = new LodMesher();
                var want = new HashSet<LodKey>();
                foreach (LodKey k in wanted)
                {
                    want.Add(k);
                    LodMesh m = mesher.Build(_surface, k);
                    _shown.TryGetValue(k, out Piece p);
                    if (m == null) { if (p != null) { extra++; lines.Add("  extra piece " + Name(k)); } continue; }
                    if (p == null) { missing++; lines.Add("  MISSING " + Name(k) + ": " + m.Triangles.Length / 3 + " triangles"); continue; }
                    long t = 0;
                    for (int i = 0; i < p.Mesh.subMeshCount; i++) t += p.Mesh.GetIndexCount(i) / 3;
                    if (t != m.Triangles.Length / 3) { stale++; lines.Add("  STALE " + Name(k) + ": " + t + " triangles, should be " + m.Triangles.Length / 3); }
                }
                foreach (LodKey k in _shown.Keys) if (!want.Contains(k)) { extra++; lines.Add("  shown but not wanted " + Name(k)); }
            }
            else lines.Add("  (a new set is being made; no comparison)");
            int off = 0, unseen = 0, noMaterial = 0, block = 0, n = 0, reused = 0, cut = 0, renewed = 0;
            var meshes = new HashSet<Mesh>();
            foreach (var kv in _shown)
            {
                Piece p = kv.Value;
                if (p == null) continue;
                n++;
                if (p.Fills > 1) reused++;
                if (p.Fills < 0) renewed++;
                if (p.Mesh != null && p.Mesh.subMeshCount > 1) cut++;
                Renderer r = p.Renderer;
                Mesh mesh = p.Mesh;
                bool inView = eye != null && r != null && InView(eye, r.bounds);
                var mpb = new MaterialPropertyBlock();
                if (r != null) r.GetPropertyBlock(mpb);
                Material[] mats = r != null ? r.sharedMaterials : null;
                bool badMat = mats == null || mats.Length == 0 || Array.IndexOf(mats, null) >= 0 || mesh != null && mats.Length < mesh.subMeshCount;
                bool isOff = r == null || !r.enabled || !r.gameObject.activeInHierarchy || r.forceRenderingOff || mesh == null || mesh.vertexCount == 0 || !meshes.Add(mesh);
                if (isOff) off++;
                if (badMat) noMaterial++;
                if (!mpb.isEmpty) block++;
                // in the camera's view, switched on, but Unity drew it nowhere last frame
                bool notDrawn = inView && !isOff && !r.isVisible;
                if (notDrawn) unseen++;
                if (isOff || badMat || notDrawn)
                    lines.Add("  piece " + Name(kv.Key) + ": " + (isOff ? "OFF " : "") + (badMat ? "BAD MATERIAL " : "") + (notDrawn ? "IN VIEW BUT NOT DRAWN " : "")
                        + "renderer " + (r != null && r.enabled) + ", active " + (r != null && r.gameObject.activeInHierarchy) + ", visible " + (r != null && r.isVisible)
                        + ", vertices " + (mesh != null ? mesh.vertexCount : -1) + ", submeshes " + (mesh != null ? mesh.subMeshCount : -1)
                        + ", materials " + (mats == null ? "none" : string.Join("/", Array.ConvertAll(mats, x => x == null ? "NULL" : x.name + ":" + x.shader.name)))
                        + ", property block " + (mpb.isEmpty ? "empty" : "set, _Opacity " + mpb.GetFloat("_Opacity"))
                        + ", bounds " + (r != null ? r.bounds.center.ToString("F1") + " size " + r.bounds.size.ToString("F1") : "?")
                        + ", mesh bounds " + (mesh != null ? mesh.bounds.center.ToString("F1") + " size " + mesh.bounds.size.ToString("F1") : "?")
                        + ", layer " + (r != null ? r.gameObject.layer : -1));
            }
            lines.Insert(1, "pieces: " + n + " shown, " + missing + " missing, " + stale + " stale, " + extra + " extra, " + off + " switched off or empty, " + noMaterial
                + " with a bad material, " + unseen + " in view but not drawn, " + block + " with a property block; " + reused + " reused from the pool, "
                + cut + " with dug rock, " + renewed + " renewed by hand");
            return lines;
        }

        /// <summary>For the report: every shown piece gets a brand-new mesh with the same contents, the old one is destroyed.</summary>
        public int Renew()
        {
            int n = 0;
            foreach (Piece p in _shown.Values) if (p != null && p.Mesh != null) { RenewPiece(p); n++; }
            return n;
        }

        private static void RenewPiece(Piece p)
        {
            {
                Mesh old = p.Mesh;
                var m = new Mesh { name = old.name };
                m.vertices = old.vertices; m.normals = old.normals; m.uv = old.uv;
                if (old.HasVertexAttribute(VertexAttribute.Color) && old.GetVertexAttributeFormat(VertexAttribute.Color) == VertexAttributeFormat.Float32) m.colors = old.colors; else m.colors32 = old.colors32;
                if (old.HasVertexAttribute(VertexAttribute.TexCoord1)) m.uv2 = old.uv2;
                if (old.HasVertexAttribute(VertexAttribute.TexCoord2)) m.uv3 = old.uv3;
                if (old.HasVertexAttribute(VertexAttribute.TexCoord3)) m.uv4 = old.uv4;
                if (old.HasVertexAttribute(VertexAttribute.Tangent)) m.tangents = old.tangents;
                m.subMeshCount = old.subMeshCount;
                for (int i = 0; i < old.subMeshCount; i++) m.SetTriangles(old.GetTriangles(i), i, false);
                m.bounds = old.bounds;
                m.UploadMeshData(false);
                p.Go.GetComponent<MeshFilter>().sharedMesh = m;
                p.Mesh = m;
                p.Fills = -1;
                Destroy(old);
            }
        }

        /// <summary>
        /// For the report: every shown piece in the camera's view is drawn alone off-screen, both sides, nothing in front, and its
        /// pixels counted. A piece that gives none has nothing usable on the graphics card. Those get a brand-new mesh with the
        /// same contents and are drawn again.
        /// </summary>
        /// <summary>For tests: the draw check treats the first piece it draws as having drawn nothing.</summary>
        public static bool TestFailFirst;

        public List<string> DrawCheck(Camera eye)
        {
            var lines = new List<string>();
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) { lines.Add("draw check: no probe shader"); return lines; }
            var probe = new Material(sh) { color = Color.white };
            probe.SetInt("_Cull", (int)CullMode.Off); probe.SetInt("_ZTest", (int)CompareFunction.Always); probe.SetInt("_ZWrite", 0);
            int w = 320, h = 200;
            var rt = new RenderTexture(w, h, 16);
            var read = new Texture2D(w, h, TextureFormat.RGB24, false);
            var cb = new CommandBuffer { name = "VolumetricAsteroids draw check" };
            Matrix4x4 view = eye.worldToCameraMatrix, proj = GL.GetGPUProjectionMatrix(eye.projectionMatrix, true);
            int Pixels(Piece p) => Draw(p.Mesh, p.Renderer.localToWorldMatrix, view);
            int Draw(Mesh mesh, Matrix4x4 model, Matrix4x4 v) => DrawWith(mesh, model, v, proj);
            int DrawWith(Mesh mesh, Matrix4x4 model, Matrix4x4 v, Matrix4x4 proj)
            {
                cb.Clear();
                cb.SetRenderTarget(rt);
                cb.ClearRenderTarget(true, true, Color.black);
                cb.SetViewProjectionMatrices(v, proj);
                for (int i = 0; i < mesh.subMeshCount; i++) cb.DrawMesh(mesh, model, probe, i);
                Graphics.ExecuteCommandBuffer(cb);
                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                RenderTexture.active = null;
                int n = 0;
                // the probe shader multiplies by vertex colour, which dug pieces have (dark where deep), so any colour counts
                foreach (Color32 c in read.GetPixels32()) if (c.r > 0 || c.g > 0 || c.b > 0) n++;
                return n;
            }
            int tested = 0, empty = 0, emptyReused = 0, fixedByNew = 0, reusedTested = 0;
            var notes = new List<string>();
            try
            {
                foreach (var kv in _shown)
                {
                    Piece p = kv.Value;
                    if (p == null || p.Mesh == null || p.Renderer == null || !p.Renderer.enabled || !InView(eye, p.Renderer.bounds)) continue;
                    // too small on screen to be sure of a pixel
                    Vector3 a = eye.WorldToViewportPoint(p.Renderer.bounds.min), b = eye.WorldToViewportPoint(p.Renderer.bounds.max);
                    if (Mathf.Abs(a.x - b.x) * w < 3 && Mathf.Abs(a.y - b.y) * h < 3) continue;
                    tested++;
                    bool reused = p.Fills > 1;
                    if (reused) reusedTested++;
                    int px = Pixels(p);
                    if (TestFailFirst && empty == 0) px = 0;
                    else if (px > 0 || Area(eye, p, w, h) < 20) continue; // slivers can miss every pixel centre
                    empty++;
                    if (reused) emptyReused++;
                    int fills = p.Fills, verts = p.Mesh.vertexCount, subs = p.Mesh.subMeshCount;
                    // what is in it, and does it draw from farther away, or rebuilt from the rock
                    Vector3[] vs = p.Mesh.vertices;
                    int bad = 0; Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
                    foreach (Vector3 q in vs) { if (float.IsNaN(q.x + q.y + q.z) || float.IsInfinity(q.x + q.y + q.z)) bad++; else { lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); } }
                    double area = Area(eye, p, w, h);
                    Vector3 back = eye.transform.forward * Vector3.Distance(eye.transform.position, p.Renderer.bounds.center) * 2;
                    int far = Draw(p.Mesh, p.Renderer.localToWorldMatrix, view * Matrix4x4.Translate(back));
                    LodMesh fresh = new LodMesher().Build(_surface, kv.Key);
                    int rebuilt = -1;
                    string differs = "";
                    if (fresh != null)
                    {
                        Made made = Convert(fresh, _cut, _paint);
                        var fm = new Mesh();
                        fm.vertices = made.Positions;
                        fm.subMeshCount = made.Cut != null ? 2 : 1;
                        fm.SetTriangles(made.Triangles, 0);
                        if (made.Cut != null) fm.SetTriangles(made.Cut, 1);
                        rebuilt = Draw(fm, transform.localToWorldMatrix * Matrix4x4.Translate(made.Origin), view);
                        int diff = 0;
                        for (int i = 0; i < Math.Min(vs.Length, made.Positions.Length); i++) if ((vs[i] - made.Positions[i]).sqrMagnitude > 1e-6f) diff++;
                        differs = ", " + diff + " of its vertices differ from a rebuild (" + vs.Length + " against " + made.Positions.Length + ")";
                        Destroy(fm);
                    }
                    Matrix4x4 near1000 = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(eye.fieldOfView, eye.aspect, eye.nearClipPlane, 1000), true);
                    Matrix4x4 plain = GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(eye.fieldOfView, eye.aspect, eye.nearClipPlane, eye.farClipPlane), true);
                    int with1000 = DrawWith(p.Mesh, p.Renderer.localToWorldMatrix, view, near1000);
                    int withPlain = DrawWith(p.Mesh, p.Renderer.localToWorldMatrix, view, plain);
                    int sideways = Draw(p.Mesh, p.Renderer.localToWorldMatrix, view * Matrix4x4.Translate(eye.transform.right * 3));
                    // nearest and farthest vertex from the camera, along its view
                    float zmin = float.MaxValue, zmax = float.MinValue, x0 = 9, x1 = -9, y0 = 9, y1 = -9;
                    Matrix4x4 mv = view * p.Renderer.localToWorldMatrix;
                    foreach (Vector3 q in vs)
                    {
                        float z = -mv.MultiplyPoint3x4(q).z; zmin = Math.Min(zmin, z); zmax = Math.Max(zmax, z);
                        Vector3 sp = eye.WorldToViewportPoint(p.Renderer.localToWorldMatrix.MultiplyPoint3x4(q));
                        x0 = Math.Min(x0, sp.x); x1 = Math.Max(x1, sp.x); y0 = Math.Min(y0, sp.y); y1 = Math.Max(y1, sp.y);
                    }
                    string where = "on screen x " + x0.ToString("F2") + " to " + x1.ToString("F2") + ", y " + y0.ToString("F2") + " to " + y1.ToString("F2") + ", depth " + zmin.ToString("F1") + " to " + zmax.ToString("F1") + " m, far plane 1000 m " + with1000 + " px, plain projection " + withPlain + " px, 3 m sideways " + sideways + " px, area " + area.ToString("F0") + " px, " + bad + " bad vertices, local " + lo.ToString("F1") + " to " + hi.ToString("F1")
                        + ", origin " + p.Go.transform.localPosition.ToString("F1") + ", drawn from twice as far " + far + " px, rebuilt from the rock " + rebuilt + " px" + differs;
                    RenewPiece(p);
                    int again = Pixels(p);
                    if (again > 0) fixedByNew++;
                    if (notes.Count < 12) notes.Add("  draws nothing: " + Name(kv.Key) + ", filled " + fills + " times, " + verts + " vertices, " + subs + " submeshes; with a new mesh " + again + " px; " + where);
                }
            }
            finally { Destroy(probe); Destroy(rt); Destroy(read); cb.Release(); }
            lines.Add("draw check: " + tested + " pieces in view drawn alone (" + reusedTested + " of them reused from the pool); " + empty + " drew nothing (" + emptyReused
                + " reused); " + fixedByNew + " of those drew once given a new mesh");
            lines.AddRange(notes);
            return lines;
        }

        // Screen area in pixels of the piece's triangles in front of the camera, from its data in memory.
        private static double Area(Camera eye, Piece p, int w, int h)
        {
            Vector3[] v = p.Mesh.vertices;
            Matrix4x4 m = p.Renderer.localToWorldMatrix;
            var s = new Vector3[v.Length];
            for (int i = 0; i < v.Length; i++) { Vector3 q = eye.WorldToViewportPoint(m.MultiplyPoint3x4(v[i])); s[i] = new Vector3(q.x * w, q.y * h, q.z); }
            double area = 0;
            for (int k = 0; k < p.Mesh.subMeshCount; k++)
            {
                int[] t = p.Mesh.GetTriangles(k);
                for (int i = 0; i + 2 < t.Length; i += 3)
                {
                    Vector3 a = s[t[i]], b = s[t[i + 1]], c = s[t[i + 2]];
                    if (a.z <= 0 || b.z <= 0 || c.z <= 0) continue;
                    // only triangles whose middle is on screen
                    float mx = (a.x + b.x + c.x) / 3, my = (a.y + b.y + c.y) / 3;
                    if (mx < 0 || mx > w || my < 0 || my > h) continue;
                    area += Math.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5;
                }
            }
            return area;
        }

        // Some corner or the centre of the box is on screen in front of the camera.
        private static bool InView(Camera eye, Bounds b)
        {
            for (int i = 0; i < 9; i++)
            {
                Vector3 p = i == 8 ? b.center : b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2) * 2 - 1));
                Vector3 v = eye.WorldToViewportPoint(p);
                if (v.z > 0 && v.x >= 0 && v.x <= 1 && v.y >= 0 && v.y <= 1) return true;
            }
            return false;
        }

        private static string Name(LodKey k) => "L" + k.Level + " " + k.Coord.X + "," + k.Coord.Y + "," + k.Coord.Z;

        private static readonly int NoBatch = Shader.PropertyToID("_VolumetricAsteroidPiece");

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
            // Never dynamically batched: a batch is drawn in world space, and stock's shader places its texture by direction from
            // the mesh's origin, so with deferred shading (the Deferred mod) small pieces lost their texture or were drawn wrongly.
            // A property block keeps Unity from batching a renderer.
            s._ownCut = !s._block.isEmpty;
            s._cut = RockMaterial.For(material, s._block, go.layer);
            s._block.SetFloat(NoBatch, 1);
            s._both = new[] { material, s._cut.Material };
            return s;
        }

        /// <summary>
        /// A planet's surface, drawn with the body's own terrain material on a layer. No dug-rock material: planets aren't dug yet.
        /// </summary>
        public static AsteroidSurface CreatePlanet(Transform parent, LodSurface surface, double extent, int layer, Material material, SurfacePaint paint = null)
        {
            var go = new GameObject("VolumetricPlanetSurface") { layer = layer };
            go.transform.SetParent(parent, false);
            var s = go.AddComponent<AsteroidSurface>();
            s._surface = surface; s._extent = extent; s._outside = new[] { material }; s._layer = layer;
            s._full = false;
            s._paint = paint;
            s._block = new MaterialPropertyBlock();
            s._block.SetFloat(NoBatch, 1);
            s._both = s._outside;
            s._planet = true;
            s._lodCache = new LodCache();
            return s;
        }

        /// <summary>Picks each planet piece's materials from its lowest and highest distance from the body's centre (e.g. Parallax's
        /// low/mid/high terrain materials); null keeps the body's own material.</summary>
        public Func<float, float, bool, Material[]> PickPlanet;

        /// <summary>Whether the piece reaches recipe cave volume or digs: drawn there by lamps more than by the sun.</summary>
        private bool Opened(LodKey k) => _surface?.Field != null && _surface.Field.HasEditsNear(k.Level, k.Coord);
        private bool _planet;
        private LodCache _lodCache;
        /// <summary>Nodes the last selection split, for the next one's hysteresis (<see cref="LodTree.Previous"/>).</summary>
        private volatile HashSet<LodCache.Key> _splitBefore;

        /// <summary>For the probe: what this surface knows about a renderer.</summary>
        public string Describe(Renderer r)
        {
            string where = "none";
            Piece f = null;
            foreach (Piece p in _shown.Values) if (p != null && p.Renderer == r) { where = "shown"; f = p; }
            if (f == null) foreach (Piece p in _pool) if (p.Renderer == r) { where = "pool"; f = p; }
            return "surface#" + GetInstanceID() + " in " + where + ", piece materials " + (f?.Materials == null ? "null" : f.Materials[0].name) + ", picker " + (PickPlanet != null)
                + ", fills " + (f != null ? f.Fills : 0) + ", low/high " + (f != null ? f.Low + "/" + f.High : "-");
        }

        /// <summary>Sets <see cref="PickPlanet"/> and redraws every piece with it.</summary>
        public void SetPlanetPicker(Func<float, float, bool, Material[]> pick)
        {
            PickPlanet = pick;
            foreach (var kv in _shown)
            {
                Piece p = kv.Value;
                if (p == null || p.Materials == _both && _both != _outside) continue;
                if (p.Low == float.MaxValue || p.Low == 0 && p.High == 0)
                {
                    Vector3[] v = p.Mesh.vertices; Vector3 o = p.Go.transform.localPosition; p.Low = float.MaxValue; p.High = float.MinValue;
                    foreach (Vector3 x in v) { float h = (x + o).magnitude; if (h < p.Low) p.Low = h; if (h > p.High) p.High = h; }
                }
                Material[] mats = pick(p.Low, p.High, Opened(kv.Key)) ?? _outside;
                p.Renderer.sharedMaterials = mats; p.Materials = mats;
                p.Renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
                if (p.Under != null) { p.Under.sharedMaterials = mats; p.Under.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox; }
            }
        }

        /// <summary>About how many triangles the whole surface has at full detail: two per voxel face of a sphere that wide.</summary>
        public static double FullDetailTriangles(double extent, double voxel) => 8 * Math.PI * extent * extent / (voxel * voxel);

        /// <summary>Drawn at full detail everywhere, so the camera's place doesn't matter.</summary>
        public bool Full => _full;

        /// <summary>Removes rock. The field is dug in the background, then picture and colliders change together.</summary>
        public void Dig(IDigShape dig) { _digs.Add(dig); }

        private void LateUpdate()
        {
            try { using (MainClock.Use("surface")) { Step(); PlaceBuried(); } }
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
            // A dig waits for no view rebuild: a new viewpoint (a craft moved into a cave) can take a minute to mesh, and a
            // drill's cuts would sit unseen behind it. A request without digs changed nothing in the field, so drop it.
            if (_request != null && _digs.Count > 0 && Ready && !HoldSwap) Abandon(_request);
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
            if (r.Batch != null) using (MainClock.Use("dig colliders", true)) Collision.Work(r.Batch); // colliders before pictures
            Upload(r);
            SwapPending = r.Taken == r.Missing && (r.Batch == null || r.Batch.Ready);
            if (SwapPending && !HoldSwap) using (MainClock.Use("surface swap", true)) Swap(r);
        }

        private void Abandon(Request r)
        {
            if (r.Digs.Length > 0 || r.Swapping || r.Coarse || r.Batch != null) return;
            lock (r) r.Cancelled = true;
            foreach (Piece p in r.New.Values) if (p != null) { Destroy(p.Mesh); if (p.UnderMesh != null) Destroy(p.UnderMesh); }
            _request = null; SwapPending = false;
            DigsJumped++;
        }

        /// <summary>View rebuilds dropped so that queued digs could start.</summary>
        public int DigsJumped { get; private set; }

        /// <summary>Where detail is wanted, in world space, instead of the flight camera and craft (a copy of the rock shown on a
        /// part with no vessel, see <see cref="ModuleVolumetricAsteroid.ShowOn"/>).</summary>
        public Func<IEnumerable<Vector3>> EyesFrom;
        public LodSurface Lod => _surface;

        private Double3[] Eyes()
        {
            var list = new List<Double3>();
            if (EyesFrom != null) { foreach (Vector3 w in EyesFrom()) list.Add(Local(w)); return list.ToArray(); }
            FlightCamera cam = FlightCamera.fetch;
            if (cam != null && cam.mainCamera != null) list.Add(Local(cam.mainCamera.transform.position));
            if (Settings.DetailAroundAllCraft)
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                {
                    if (v == null) continue;
                    if (_part != null && v == _part.vessel)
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
            double minChunk = _surface.Field.ChunkSize * (1 << MinFloor);
            for (int i = 0; i < eyes.Length; i++)
            {
                double slack = Math.Max(minChunk * 0.25, 0.02 * Math.Max(0, eyes[i].Length - _extent));
                if ((eyes[i] - _eyes[i]).LengthSquared > slack * slack) return true;
            }
            return false;
        }

        /// <summary>The finest level of the first build: a coarse surface to the horizon is up fast, finer ones follow at once.</summary>
        public int FirstFloor;
        /// <summary>First build only: within this distance of a viewpoint (graded) levels under <see cref="FirstFloor"/> are still
        /// split, so detail is full near it and coarse beyond. Negative: coarse everywhere.</summary>
        public double FirstRadius = -1;
        /// <summary>Real time (s since startup) when a set at full detail was first shown; negative before.</summary>
        public float DetailAt = -1;
        /// <summary>The shown set is the first build's coarse one.</summary>
        public bool Coarse { get; private set; }
        /// <summary>The finest level ever built (a flat ocean needs no small cells: a 64 m chord of a planet sags under a millimetre).</summary>
        public int MinFloor;

        // The viewpoints the shown set was selected for (null: none yet, or the coarse first set).
        private Double3[] _shownEyes;

        private void Begin(Double3[] eyes)
        {
            // A dig re-meshes only what it changed and swaps those pieces onto the shown set: selected for the shown set's
            // viewpoints, the wanted set is the shown one, so nothing else is missing (a view rebuild it jumped, see Step, would
            // otherwise be redone whole first). The view catches up after it, as the eyes then count as moved.
            if (_digs.Count > 0 && Ready && !Coarse && _shownEyes != null) eyes = _shownEyes;
            bool coarse = !Ready && FirstFloor > MinFloor;
            int floor = MinFloor, coarseFloor = coarse ? FirstFloor : -1;
            double radius = FirstRadius;
            var r = new Request { Eyes = eyes, Digs = _digs.ToArray(), Age = Stopwatch.StartNew(), Coarse = coarse };
            _digs.Clear();
            _request = r; _eyes = eyes;
            LodSurface surface = _surface;
            double extent = _extent, factor = _full ? double.PositiveInfinity : Settings.DetailDistance;
            RockMaterial.Cut cut = _cut;
            SurfacePaint paint = _paint;
            Func<Double3, float, Color> tint = AsteroidTint;
            LodCache cache = _lodCache;
            if (surface.Projections == null) surface.Projections = new ProjectionCache();
            bool planet = _planet;
            float buried = _buriedBelow;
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
                    var lw = Stopwatch.StartNew();
                    int maxPar = coarse || !Ready ? Math.Max(1, Environment.ProcessorCount - 1) : Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
                    var tree = new LodTree(surface.Field, extent, factor, eyes) { Floor = floor, CoarseFloor = coarseFloor, NearRadius = radius, Parallel = true, MaxParallelism = maxPar, Cache = cache, Previous = _splitBefore };
                    var wanted = new HashSet<LodKey>(tree.Select());
                    _splitBefore = new HashSet<LodCache.Key>(tree.SplitNodes);
                    var patches = tree.Patches;
                    r.Floor = coarse ? coarseFloor : floor;
                    r.ListMs = lw.Elapsed.TotalMilliseconds;
                    var missing = new List<LodKey>();
                    foreach (LodKey k in wanted) if (!have.Contains(k)) missing.Add(k);
                    r.Wanted = wanted; r.Missing = missing.Count; r.Listed = true;
                    // nearest first: a dig's pieces, and the ground around the viewpoint while the rest is still being made
                    if (eyes.Length > 0) missing.Sort((a, b) => Away(surface, a, eyes[0]).CompareTo(Away(surface, b, eyes[0])));
                    foreach (LodKey k in missing) { patches.TryGetValue(k, out GridPatch gp); WorkQueue.Add(() => Make(r, surface, k, cut, paint, planet, gp, tint, buried), r.Digs.Length > 0); }
                }
                catch (Exception e) { r.Error = e; r.Listed = true; }
            });
        }

        private static double Away(LodSurface s, LodKey k, Double3 eye)
        {
            double size = s.Field.ChunkSize * (1 << k.Level);
            return (new Double3((k.Coord.X + 0.5) * size, (k.Coord.Y + 0.5) * size, (k.Coord.Z + 0.5) * size) - eye).LengthSquared;
        }

        private static void Make(Request r, LodSurface surface, LodKey k, RockMaterial.Cut cut, SurfacePaint paint, bool planet, GridPatch patch = null, Func<Double3, float, Color> tint = null, float buried = 0)
        {
            if (r.Cancelled || r.Error != null) return;
            try
            {
                if (_mesher == null) _mesher = new LodMesher();
                long t0 = Stopwatch.GetTimestamp();
                _mesher.Patch = patch;
                LodMesh built = _mesher.Build(surface, k);
                long tc = Profile.Now();
                Made made = Convert(built, cut, paint, planet, tint);
                if (made != null && buried > 0) Bury(made, buried);
                Profile.Add(Profile.Convert, tc);
                long dt = Stopwatch.GetTimestamp() - t0;
                System.Threading.Interlocked.Add(ref r.MakeTicks, dt);
                if (k.Level < r.LevelTicks.Length) { System.Threading.Interlocked.Add(ref r.LevelTicks[k.Level], dt); System.Threading.Interlocked.Increment(ref r.LevelMade[k.Level]); }
                if (made == null) System.Threading.Interlocked.Increment(ref r.Empty);
                r.Done.Enqueue(made ?? new Made { Key = k });
            }
            catch (Exception e) { r.Error = e; }
        }

        private static Made Convert(LodMesh m, RockMaterial.Cut cutMaterial, SurfacePaint paint = null, bool planet = false, Func<Double3, float, Color> tint = null)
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
                if (cutMaterial == null || m.Open[a] > 0.99f && m.Open[b] > 0.99f && m.Open[c] > 0.99f) { outside.Add(a); outside.Add(b); outside.Add(c); continue; }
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
            if (cut.Count > 0 || paint != null) r.Tangents = new Vector4[total];
            if (cut.Count > 0) r.Cut = cut.ToArray();
            if (paint != null) { r.FColors = new Color[total]; r.Uv2 = new Vector2[total]; r.Uv3 = new Vector2[total]; r.Uv4 = new Vector2[total]; }
            var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 hi = -lo;
            float rLo = float.MaxValue, rHi = float.MinValue;
            var origin = new Vector3((float)m.Origin.X, (float)m.Origin.Y, (float)m.Origin.Z);
            float s = 1 / RockMaterial.CutPeriod;
            for (int i = 0; i < total; i++)
            {
                int v = i < n ? i : source[i - n];
                Vector3 p = At(m.Positions, v);
                r.Positions[i] = p;
                r.Normals[i] = At(m.Normals, v);
                if (planet) { float h = (p + origin).magnitude; if (h < rLo) rLo = h; if (h > rHi) rHi = h; }
                // the lowest band of stock's shader is black, so edges of dug rock stay out of it
                float height = m.Open[v] < 0.99f ? Mathf.Max(m.Uv[2 * v + 1], RockMaterial.TintLow) : m.Uv[2 * v + 1];
                if (i < n && paint != null)
                {
                    paint.Paint(m.Origin + new Double3(p.x, p.y, p.z), r.Normals[i], out r.FColors[i], out r.Uv[i], out r.Uv2[i], out r.Uv3[i], out r.Uv4[i], out r.Tangents[i]);
                }
                else if (i < n)
                {
                    r.Uv[i] = new Vector2(m.Uv[2 * v], height);
                    if (tint != null)
                    {
                        Color tc = tint(m.Origin + new Double3(p.x, p.y, p.z), height);
                        r.Colors[i] = new Color32((byte)(Mathf.Clamp01(tc.r) * 255f), (byte)(Mathf.Clamp01(tc.g) * 255f), (byte)(Mathf.Clamp01(tc.b) * 255f), 255);
                    }
                    else r.Colors[i] = new Color32(255, 255, 255, 255);
                    if (r.Tangents != null) r.Tangents[i] = new Vector4(1, 0, 0, 1);
                }
                else
                {
                    // in the rock's frame, so the texture runs on across pieces
                    Vector3 q = p + origin;
                    int axis = axes[i - n], kind = axis >> 1;
                    float sign = (axis & 1) == 0 ? 1 : -1;
                    r.Uv[i] = kind == 0 ? new Vector2(q.z * s, q.y * s) : kind == 1 ? new Vector2(q.x * s, q.z * s) : new Vector2(q.x * s, q.y * s);
                    r.Tangents[i] = kind == 0 ? new Vector4(0, 0, 1, -sign) : new Vector4(1, 0, 0, kind == 1 ? -sign : sign);
                    // the colour the outside has at this height; no darkening by depth, the game's shaders multiply lamps by it too
                    Color32 baseC = cutMaterial.At(height);
                    if (tint != null)
                    {
                        Color tc = tint(m.Origin + new Double3(p.x, p.y, p.z), height);
                        baseC = new Color32(
                            (byte)(Mathf.Clamp01(baseC.r / 255f * tc.r) * 255f),
                            (byte)(Mathf.Clamp01(baseC.g / 255f * tc.g) * 255f),
                            (byte)(Mathf.Clamp01(baseC.b / 255f * tc.b) * 255f), 255);
                    }
                    r.Colors[i] = baseC;
                }
                lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
            }
            r.Bounds = new Bounds((lo + hi) * 0.5f, hi - lo);
            r.Origin = origin;
            r.Low = rLo;
            r.High = rHi;
            return r;
        }

        /// <summary>Moves the triangles lying wholly under <paramref name="radius"/> from the centre into <see cref="Made.Under"/>;
        /// both keep only the vertices they use. Not for pieces with dug-rock triangles (asteroids).</summary>
        private static void Bury(Made m, float radius)
        {
            if (m.Cut != null || m.Triangles.Length == 0) return;
            float r2 = radius * radius;
            var low = new bool[m.Positions.Length];
            for (int i = 0; i < low.Length; i++) low[i] = (m.Positions[i] + m.Origin).sqrMagnitude < r2;
            var lit = new List<int>(m.Triangles.Length); var deep = new List<int>();
            for (int t = 0; t < m.Triangles.Length; t += 3)
            {
                int a = m.Triangles[t], b = m.Triangles[t + 1], c = m.Triangles[t + 2];
                List<int> to = low[a] && low[b] && low[c] ? deep : lit;
                to.Add(a); to.Add(b); to.Add(c);
            }
            if (deep.Count == 0) return;
            m.Under = Subset(m, deep);
            Made top = Subset(m, lit);
            m.Positions = top.Positions; m.Normals = top.Normals; m.Uv = top.Uv; m.Colors = top.Colors; m.FColors = top.FColors;
            m.Tangents = top.Tangents; m.Uv2 = top.Uv2; m.Uv3 = top.Uv3; m.Uv4 = top.Uv4; m.Triangles = top.Triangles;
            if (lit.Count > 0) m.Bounds = top.Bounds;
        }

        /// <summary>The piece's triangles <paramref name="tris"/> with only their vertices; same origin and Low/High (so it takes the
        /// same picked materials).</summary>
        private static Made Subset(Made s, List<int> tris)
        {
            var map = new int[s.Positions.Length];
            for (int i = 0; i < map.Length; i++) map[i] = -1;
            var used = new List<int>();
            var t = new int[tris.Count];
            for (int i = 0; i < tris.Count; i++) { int v = tris[i]; if (map[v] < 0) { map[v] = used.Count; used.Add(v); } t[i] = map[v]; }
            int n = used.Count;
            T[] Pick<T>(T[] a) { if (a == null) return null; var o = new T[n]; for (int i = 0; i < n; i++) o[i] = a[used[i]]; return o; }
            var d = new Made { Key = s.Key, Origin = s.Origin, Low = s.Low, High = s.High, Triangles = t, Positions = Pick(s.Positions), Normals = Pick(s.Normals), Uv = Pick(s.Uv),
                Colors = Pick(s.Colors), FColors = Pick(s.FColors), Tangents = Pick(s.Tangents), Uv2 = Pick(s.Uv2), Uv3 = Pick(s.Uv3), Uv4 = Pick(s.Uv4) };
            if (n > 0)
            {
                Vector3 lo = d.Positions[0], hi = lo;
                foreach (Vector3 p in d.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
                d.Bounds = new Bounds((lo + hi) * 0.5f, hi - lo);
            }
            return d;
        }

        private static Vector3 At(float[] a, int i) => new Vector3(a[3 * i], a[3 * i + 1], a[3 * i + 2]);

        private void Upload(Request r)
        {
            double before = FrameBudget.Used;
            var watch = Stopwatch.StartNew();
            // Stops early enough that one more mesh of the usual cost still fits.
            // Behind the loading screen (!Ready), use a generous budget so the initial planet finishes quickly.
            double budget = !Ready ? Math.Max(Settings.UploadBudget, 20.0) : Settings.UploadBudget;
            double last = 0;
            while (before + watch.Elapsed.TotalMilliseconds + last < budget && r.Done.TryDequeue(out Made m))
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
            p.Fills++;
            Mesh mesh = p.Mesh;
            // Not Clear(): it keeps the channels, and a reused mesh's left-over tangents, all zero, make stock's shader draw black.
            mesh.Clear(false);
            mesh.vertices = m.Positions; mesh.normals = m.Normals; mesh.uv = m.Uv;
            if (m.FColors != null) mesh.colors = m.FColors; else mesh.colors32 = m.Colors;
            if (m.Uv2 != null) { mesh.uv2 = m.Uv2; mesh.uv3 = m.Uv3; mesh.uv4 = m.Uv4; mesh.tangents = m.Tangents; }
            if (m.Cut != null)
            {
                mesh.tangents = m.Tangents;
                mesh.subMeshCount = 2;
                mesh.SetTriangles(m.Cut, 1, false);
            }
            mesh.SetTriangles(m.Triangles, 0, false);
            float lo = m.Low, hi = m.High;
            p.Low = lo; p.High = hi;
            // planets have no separate cut material (_both is _outside): their cut pieces still take the picked one (Parallax)
            Material[] materials = m.Cut != null && _both != _outside ? _both : PickPlanet != null ? PickPlanet(lo, hi, Opened(m.Key)) ?? _outside : _outside;
            if (PickPlanet != null) p.Renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox; // as stock's terrain quads
            if (p.Materials != materials) { p.Renderer.sharedMaterials = materials; p.Materials = materials; }
            mesh.bounds = m.Bounds;
            mesh.UploadMeshData(false);
            p.Go.transform.localPosition = m.Origin;
            FillUnder(p, m.Under, materials);
            p.Go.SetActive(true);
            return p;
        }

        private void FillUnder(Piece p, Made u, Material[] materials)
        {
            p.HasUnder = u != null;
            if (u == null) { if (p.Under != null) { p.Under.enabled = false; p.UnderMesh.Clear(false); } return; }
            if (p.Under == null)
            {
                var go = new GameObject("buried") { layer = _layer };
                go.transform.SetParent(p.Go.transform, false);
                p.UnderMesh = new Mesh { name = "VolumetricAsteroidBuried" };
                go.AddComponent<MeshFilter>().sharedMesh = p.UnderMesh;
                p.Under = go.AddComponent<MeshRenderer>();
                p.Under.shadowCastingMode = ShadowCastingMode.On;
                p.Under.enabled = false;
                _block.SetFloat(NoBatch, ++_pieces);
                p.Under.SetPropertyBlock(_block);
            }
            Mesh mesh = p.UnderMesh;
            mesh.Clear(false);
            mesh.vertices = u.Positions; mesh.normals = u.Normals; mesh.uv = u.Uv;
            if (u.FColors != null) mesh.colors = u.FColors; else mesh.colors32 = u.Colors;
            if (u.Uv2 != null) { mesh.uv2 = u.Uv2; mesh.uv3 = u.Uv3; mesh.uv4 = u.Uv4; }
            if (u.Tangents != null) mesh.tangents = u.Tangents;
            mesh.SetTriangles(u.Triangles, 0, false);
            mesh.bounds = u.Bounds;
            mesh.UploadMeshData(false);
            p.Under.reflectionProbeUsage = p.Renderer.reflectionProbeUsage;
            p.Under.sharedMaterials = materials;
            Camera c = Camera.main;
            if (c != null) PlaceUnder(p, c.transform.position, BuriedNear());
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
            // Each piece its own value: Unity still batches renderers whose blocks hold the same values, and a batch is drawn in world
            // space, which loses stock's texture placement (smooth untextured strips along small border pieces under Deferred).
            _block.SetFloat(NoBatch, ++_pieces);
            p.Renderer.SetPropertyBlock(_block);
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
                if (p.HasUnder) { triangles += (int)p.UnderMesh.GetIndexCount(0) / 3; if (!p.Under.enabled) p.Under.enabled = true; }
                // made while the picker was missing (SetPlanetPicker only sees shown pieces): pick now
                if (_planet && PickPlanet != null && p.Materials == _outside && p.Low <= p.High)
                {
                    Material[] mats = PickPlanet(p.Low, p.High, Opened(k)) ?? _outside;
                    p.Renderer.sharedMaterials = mats; p.Materials = mats;
                    p.Renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
                    if (p.Under != null) { p.Under.sharedMaterials = mats; p.Under.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox; }
                }
            }
            foreach (var old in _shown)
            {
                if (old.Value == null || next.TryGetValue(old.Key, out Piece p) && p == old.Value) continue;
                Recycle(old.Value);
            }
            if (r.Batch != null) Collision.Commit(r.Batch);
            _shown = next; _request = null; SwapPending = false;
            var level0 = new Dictionary<ChunkCoord, int>();
            foreach (LodKey k in r.Wanted) if (k.Level == 0) level0[k.Coord] = k.Coarser;
            Level0 = level0;
            if (r.After != r.Before) Dug?.Invoke(r.After);
            Pieces = pieces; Triangles = triangles; if (changed) Swaps++;
            if (first) { Ready = true; First?.Invoke(); }
            Coarse = r.Coarse;
            _shownEyes = r.Coarse ? null : r.Eyes;
            if (r.Coarse) _eyes = null; // the full detail next
            else if (DetailAt < 0) DetailAt = Time.realtimeSinceStartup;
            if (changed && _part != null)
            {
                _part.RefreshHighlighter(); // its outline covers whichever renderers exist
                Unshare();
            }
            LastBuildMs = r.Age.Elapsed.TotalMilliseconds;
            if (_part == null && (first || r.Coarse || LastBuildMs > 3000))
            {
                var levels = new SortedDictionary<int, int>();
                foreach (LodKey k in r.Wanted) { levels.TryGetValue(k.Level, out int c); levels[k.Level] = c + 1; }
                Debug.Log("[VolumetricAsteroids] surface build " + LastBuildMs.ToString("F0") + " ms: " + r.Wanted.Count + " nodes wanted, " + r.Missing + " made, " + r.Empty + " empty, listing "
                    + r.ListMs.ToString("F0") + " ms, meshing " + (r.MakeTicks * 1000.0 / Stopwatch.Frequency).ToString("F0") + " ms over all workers, " + r.Eyes.Length + " eyes, " + (r.Coarse ? "coarse first build, floor " + r.Floor + " beyond " + FirstRadius + " m" : "finest level " + r.Floor) + "; per level nodes:made/ms "
                    + string.Join(" ", System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Select(levels, x => x.Key + ":" + x.Value + (x.Key < r.LevelMade.Length ? "/" + r.LevelMade[x.Key] + "/" + (r.LevelTicks[x.Key] * 1000.0 / Stopwatch.Frequency).ToString("F0") : ""))))
                    + "; all pieces so far " + LodMesher.Pieces + ": rejected before sampling " + LodMesher.Rejected + " (by the grid " + LodMesher.GridRejected + "), one-sided after sampling " + LodMesher.OneSided + ", no triangles " + LodMesher.Empty
                    + "; height evaluations " + RadialGrid.Evaluations + " (" + (LodMesher.Pieces - LodMesher.Rejected > 0 ? (RadialGrid.Evaluations / (double)(LodMesher.Pieces - LodMesher.Rejected)).ToString("F0") : "0") + " per sampled piece), vertices on height(dir) " + LodMesher.Radial + ", moved by the field " + LodMesher.Moved + ", projections reused " + LodMesher.Reused);
                Debug.Log("[VolumetricAsteroids] surface profile " + LastBuildMs.ToString("F0") + " ms build, " + r.Missing + " made, swap " + watch.Elapsed.TotalMilliseconds.ToString("F0") + " ms on the main thread: " + Profile.Since(r.ProfileAtStart)
                    + "; to the field so far: by volume per level " + string.Join(" ", LodMesher.TouchedVolume) + ", by edits " + LodMesher.TouchedEdits + ", box too large " + LodMesher.TouchedLarge);
            }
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
            if (p.Under != null) p.Under.enabled = false;
            int cap = _planet ? 512 : 64;
            if (_pool.Count < cap) { _pool.Push(p); return; }
            Destroy(p.Mesh); if (p.UnderMesh != null) Destroy(p.UnderMesh); Destroy(p.Go);
        }

        private void OnDestroy()
        {
            _lodCache?.Clear();
            if (_request != null)
            {
                _request.Cancelled = true;
                if (_request.Batch != null && Collision != null) Collision.Cancel(_request.Batch);
                foreach (Piece p in _request.New.Values) if (p != null) { Destroy(p.Mesh); if (p.UnderMesh != null) Destroy(p.UnderMesh); }
            }
            foreach (Piece p in _shown.Values) if (p != null) { Destroy(p.Mesh); if (p.UnderMesh != null) Destroy(p.UnderMesh); }
            foreach (Piece p in _pool) { Destroy(p.Mesh); if (p.UnderMesh != null) Destroy(p.UnderMesh); }
            // a glowing rock's dug material is its own; the others share theirs
            if (_cut != null && _ownCut) Destroy(_cut.Material);
            if (_dark != null) Destroy(_dark[0]);
        }
    }
}
