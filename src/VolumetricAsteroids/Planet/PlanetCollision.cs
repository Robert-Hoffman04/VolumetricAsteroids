using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// A replaced body's ground for physics: full-resolution chunk meshes from our field as MeshColliders on PQS's layer with its
    /// quad colliders' material, streamed around every loaded vessel as <see cref="AsteroidCollision"/> streams them around craft.
    /// Each chunk sits at the world root, placed in doubles from the body's own position and rotation (what PQS places its quads
    /// with), so that its vertices are within a chunk of its origin and every contact is exact to well under a centimetre.
    /// </summary>
    [DefaultExecutionOrder(9000)] // after the game has moved its frame of reference
    public sealed class PlanetCollision : MonoBehaviour, IDigCollision
    {
        public const int Layer = 15;
        public float LoadRange = 64, KeepRange = 96, NearRange = 8;

        private sealed class Entry
        {
            public ChunkMesh Surface;
            public GameObject Object;
            public Mesh Mesh;
            public object Id;
            public volatile bool Meshed, Baked, Dropped;
            public bool Uploaded;
            public volatile string Error;
            /// <summary>Coarser-neighbour mask it is meshed with (the drawn level-0 piece's).</summary>
            public int Coarser;
            /// <summary>The collider this one replaces once attached (built with another mask); it serves until then.</summary>
            public Entry Replaces;
            public bool Settled => Object != null || Replaces != null && Replaces.Object != null || (Meshed && Surface == null && Error == null);
        }

        public CelestialBody Body;
        public DensityField Field;
        /// <summary>PQSMod_QuadMeshColliders' physics material (its type is named differently in the two Unity versions).</summary>
        public UnityEngine.Object Material;
        private static readonly System.Reflection.PropertyInfo SharedMaterial = typeof(Collider).GetProperty("sharedMaterial");
        /// <summary>Highest the ground reaches from the centre, metres.</summary>
        public double Top;
        public Action<Exception> Failed;
        /// <summary>The drawn level-0 piece's coarser-neighbour mask at a chunk (0 where none is drawn); planets only.</summary>
        public Func<ChunkCoord, int> CoarserOf;
        public int Remasked;
        public int Chunks, Triangles, SyncBuilds;
        /// <summary>Largest difference between a collider's place from doubles and where the frame shift had moved it, metres.</summary>
        public double LargestDrift;

        private readonly Dictionary<ChunkCoord, Entry> _entries = new Dictionary<ChunkCoord, Entry>();
        private readonly Queue<Entry> _upload = new Queue<Entry>(), _attach = new Queue<Entry>();
        private readonly HashSet<ChunkCoord> _anchors = new HashSet<ChunkCoord>();
        private readonly List<Entry> _orphans = new List<Entry>();
        private readonly List<KeyValuePair<ChunkCoord, Entry>> _placed = new List<KeyValuePair<ChunkCoord, Entry>>();
        [ThreadStatic] private static SurfaceNets _nets;
        [ThreadStatic] private static LodMesher _lod;

        public static PlanetCollision Create(CelestialBody body, DensityField field, double top)
        {
            var go = new GameObject("VolumetricPlanetCollision");
            var c = go.AddComponent<PlanetCollision>();
            c.Body = body; c.Field = field; c.Top = top;
            var mat = typeof(PQSMod_QuadMeshColliders).GetField("physicsMaterial");
            foreach (PQSMod_QuadMeshColliders m in body.pqsController.GetComponentsInChildren<PQSMod_QuadMeshColliders>(true))
                if (mat.GetValue(m) is UnityEngine.Object o && o != null) { c.Material = o; break; }
            GameEvents.onFloatingOriginShift.Add(c.OnShift);
            return c;
        }

        private void OnDestroy()
        {
            GameEvents.onFloatingOriginShift.Remove(OnShift);
            foreach (Entry e in _entries.Values) Drop(e);
            _entries.Clear();
        }

        // ---- where things are ----

        /// <summary>A world point in the body's frame (that of the field), from the body's double position and rotation.</summary>
        public Double3 Local(Vector3 world)
        {
            Vector3d d = QuaternionD.Inverse(Body.rotation) * ((Vector3d)world - Body.position);
            return new Double3(d.x, d.y, d.z);
        }

        public Vector3 WorldPoint(Double3 local) => World(local);

        private Vector3d World(Double3 local) => Body.position + Body.rotation * new Vector3d(local.X, local.Y, local.Z);

        private void Place(ChunkCoord c, Entry e, bool measure)
        {
            double s = Field.ChunkSize;
            Vector3d w = World(new Double3(c.X * s, c.Y * s, c.Z * s));
            Transform t = e.Object.transform;
            if (measure) LargestDrift = Math.Max(LargestDrift, (w - (Vector3d)t.position).magnitude);
            Vector3 p = w;
            Quaternion q = Body.rotation;
            if (t.position != p) t.position = p;
            if (t.rotation != q) t.rotation = q;
        }

        private void OnShift(Vector3d offset, Vector3d nonFrame)
        {
            Vector3 o = offset;
            foreach (var k in _entries) if (k.Value.Object != null) k.Value.Object.transform.position -= o;
        }

        private void PlaceAll(bool measure)
        {
            foreach (var k in _entries) if (k.Value.Object != null) Place(k.Key, k.Value, measure);
        }

        // ---- building ----

        private static void MeshJob(Entry e, DensityField field, ChunkCoord c)
        {
            if (e.Dropped) return;
            try
            {
                if (field.Height == null) e.Surface = (_nets ?? (_nets = new SurfaceNets())).Build(field, c);
                else
                {
                    // the full-detail render piece itself: same samples, same vertices exactly on height(direction)
                    LodMesh m = (_lod ?? (_lod = new LodMesher())).Build(new LodSurface { Field = field, LowestRadius = 0, HighestRadius = 1, OriginStep = 1000 }, new LodKey(0, c, e.Coarser, 0));
                    e.Surface = m == null ? null : ChunkMesh.FromLod(m, field.VoxelSize);
                }
            }
            catch (Exception x) { e.Error = x.ToString(); }
            e.Meshed = true;
        }

        private void MakeMesh(Entry e)
        {
            var v = new Vector3[e.Surface.VertexCount];
            for (int i = 0; i < v.Length; i++) v[i] = new Vector3(e.Surface.Local(3 * i), e.Surface.Local(3 * i + 1), e.Surface.Local(3 * i + 2));
            e.Mesh = new Mesh { vertices = v, triangles = e.Surface.Triangles };
            e.Id = PhysicsCompat.Id(e.Mesh);
            e.Uploaded = true;
        }

        private static void BakeJob(Entry e)
        {
            try { PhysicsCompat.BakeMesh(e.Id, false); }
            catch (Exception x) { e.Error = x.ToString(); }
            e.Baked = true;
        }

        private void Attach(Entry e, ChunkCoord c)
        {
            var go = new GameObject("planet chunk") { layer = Layer };
            go.SetActive(false);
            e.Object = go;
            Place(c, e, false);
            MeshCollider mc = go.AddComponent<MeshCollider>();
            if (Material != null) SharedMaterial.SetValue(mc, Material, null);
            mc.sharedMesh = e.Mesh;
            go.SetActive(true);
            if (e.Replaces != null) { Drop(e.Replaces); e.Replaces = null; }
            Chunks++; Triangles += (int)e.Mesh.GetIndexCount(0) / 3;
        }

        private void Drop(Entry e)
        {
            e.Dropped = true;
            if (e.Replaces != null) { Drop(e.Replaces); e.Replaces = null; }
            if (e.Object != null) { Chunks--; Triangles -= (int)e.Mesh.GetIndexCount(0) / 3; Destroy(e.Object); e.Object = null; }
            if (e.Mesh != null && (!e.Uploaded || e.Baked)) Destroy(e.Mesh);
            else if (e.Mesh != null) _orphans.Add(e); // being baked on another thread
        }

        private void BuildNow(Entry e, ChunkCoord c)
        {
            if (!e.Meshed) MeshJob(e, Field, c);
            if (e.Error != null) throw new InvalidOperationException(e.Error);
            if (e.Surface == null) return;
            if (!e.Uploaded) MakeMesh(e);
            else while (!e.Baked) System.Threading.Thread.Sleep(0);
            e.Baked = true;
            Attach(e, c);
            SyncBuilds++;
        }

        // ---- streaming ----

        private double DistanceToChunk(ChunkCoord c, Double3 p)
        {
            double s = Field.ChunkSize;
            double dx = Math.Max(0, Math.Max(c.X * s - p.X, p.X - (c.X + 1) * s)), dy = Math.Max(0, Math.Max(c.Y * s - p.Y, p.Y - (c.Y + 1) * s)),
                dz = Math.Max(0, Math.Max(c.Z * s - p.Z, p.Z - (c.Z + 1) * s));
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        private IEnumerable<ChunkCoord> Around(Double3 p, double reach)
        {
            ChunkCoord lo = Field.ChunkAt(p - new Double3(reach, reach, reach)), hi = Field.ChunkAt(p + new Double3(reach, reach, reach));
            for (int z = lo.Z; z <= hi.Z; z++)
                for (int y = lo.Y; y <= hi.Y; y++)
                    for (int x = lo.X; x <= hi.X; x++)
                        yield return new ChunkCoord(x, y, z);
        }

        /// <summary>Every part of every loaded vessel, and loose objects, by place and velocity in the world.</summary>
        private static void Points(Action<Vector3, Vector3> act)
        {
            for (int v = 0; v < FlightGlobals.VesselsLoaded.Count; v++)
            {
                Vessel vessel = FlightGlobals.VesselsLoaded[v];
                Vector3 vel = vessel.rootPart != null && vessel.rootPart.rb != null && !vessel.packed ? vessel.rootPart.rb.velocity : Vector3.zero;
                for (int i = 0; i < vessel.parts.Count; i++) act(vessel.parts[i].transform.position, vel);
                // a vessel still being loaded (or held) may have no parts listed yet: stream around the vessel itself
                if (vessel.parts.Count == 0) act(vessel.transform.position, vel);
            }
            foreach (physicalObject o in FlightGlobals.physicalObjects) if (o != null && o.rb != null) act(o.transform.position, o.rb.velocity);
        }

        /// <summary>Whether every chunk this close to every loaded part has its collider.</summary>
        public bool ReadyAroundVessels()
        {
            bool all = true;
            Points((w, _) => { Double3 p = Local(w); if (all && p.Length < Top + 1000) all = Exists(p, NearRange); });
            return all;
        }

        public bool Exists(Double3 p, double reach)
        {
            foreach (ChunkCoord k in Around(p, reach))
                if (DistanceToChunk(k, p) <= reach && May(k) && !(_entries.TryGetValue(k, out Entry e) && e.Settled)) return false;
            return true;
        }

        /// <summary>Builds now what is missing this close.</summary>
        public void Ensure(Double3 p, double reach)
        {
            foreach (ChunkCoord k in Around(p, reach))
            {
                if (_entries.TryGetValue(k, out Entry e) && e.Settled) continue;
                if (DistanceToChunk(k, p) > reach) continue;
                Entry was = e;
                if (e != null && !e.Meshed) e.Dropped = true;
                if (e == null || !e.Meshed) _entries[k] = e = new Entry { Coarser = Mask(k), Replaces = Take(was) };
                if (e.Uploaded && !e.Baked && e.Object == null && e.Surface != null)
                {
                    var fresh = new Entry { Surface = e.Surface, Meshed = true, Coarser = e.Coarser, Replaces = Take(e) };
                    e.Dropped = true; _orphans.Add(e);
                    _entries[k] = e = fresh;
                }
                if (!May(k)) { e.Meshed = true; continue; }
                using (MainClock.Use("collider build now", true)) BuildNow(e, k);
            }
        }

        /// <summary>Everything near every vessel, at once (scene start).</summary>
        public void EnsureAll() => Points((w, v) => { Double3 p = Local(w); if (p.Length < Top + 1000) Ensure(p, NearRange); });

        private void FixedUpdate()
        {
            try { using (MainClock.Use("planet colliders")) Step(); }
            catch (Exception e) { enabled = false; if (Failed == null) throw; Failed(e); }
        }

        private void LateUpdate() { if (Body != null && Field != null) using (MainClock.Use("collider place")) PlaceAll(false); }

        private void Step()
        {
            if (Body == null || Field == null) return;
            PlaceAll(true);
            KeepWaking();
            for (int i = _orphans.Count - 1; i >= 0; i--) if (_orphans[i].Baked) { Destroy(_orphans[i].Mesh); _orphans.RemoveAt(i); }
            var now = new HashSet<ChunkCoord>();
            var ensured = new HashSet<ChunkCoord>();
            bool changed = false;
            double s = Field.ChunkSize, far = Top + LoadRange + 1000;
            Points((w, vel) =>
            {
                Double3 p = Local(w);
                if (p.Length > far) return; // high above the ground: nothing to stream
                Vector3d rel = QuaternionD.Inverse(Body.rotation) * (Vector3d)vel;
                ChunkCoord c = Field.ChunkAt(p);
                if (now.Add(c) && !_anchors.Contains(c)) changed = true;
                Double3 ahead = p + new Double3(rel.x, rel.y, rel.z) * Math.Min(1, 200 / Math.Max(1, rel.magnitude));
                ChunkCoord a = Field.ChunkAt(ahead);
                if (now.Add(a) && !_anchors.Contains(a)) changed = true;
                if (!ensured.Add(c)) return; // once per chunk of parts
                // a roof overhead (a hollow planet's ceiling) gets colliders too, however far up
                bool over; ChunkCoord roof;
                using (MainClock.Use("collider roof", true)) over = Overhead(c, p, out roof);
                if (over && now.Add(roof) && !_anchors.Contains(roof)) changed = true;
                // what it could touch within a few steps must exist now
                Ensure(new Double3((c.X + 0.5) * s, (c.Y + 0.5) * s, (c.Z + 0.5) * s), NearRange + 0.87 * s + Math.Min(rel.magnitude * 0.1, 30));
            });
            if (changed || now.Count != _anchors.Count) { _anchors.Clear(); _anchors.UnionWith(now); Request(); }
            if (_plan != null && _plan.Done) using (MainClock.Use("collider request", true)) TakePlan();
            for (int n = 0; n < 8 && _upload.Count > 0 && _upload.Peek().Meshed && FrameBudget.Left;)
            {
                Entry e = _upload.Dequeue();
                if (e.Dropped || e.Object != null || e.Uploaded) continue;
                if (e.Error != null) throw new InvalidOperationException(e.Error);
                if (e.Surface == null) { if (e.Replaces != null) { Drop(e.Replaces); e.Replaces = null; } continue; }
                using (FrameBudget.Use()) using (MainClock.Use("collider mesh", true)) MakeMesh(e);
                Entry job = e;
                WorkQueue.Add(() => BakeJob(job), true);
                _attach.Enqueue(e);
                n++;
            }
            for (int n = 0; n < 8 && _attach.Count > 0 && _attach.Peek().Baked && FrameBudget.Left; n++)
            {
                Entry e = _attach.Dequeue();
                if (e.Error != null && !e.Dropped) throw new InvalidOperationException(e.Error);
                if (!e.Dropped && e.Object == null) using (FrameBudget.Use()) using (MainClock.Use("collider attach", true)) Attach(e, e.Surface.Coord);
            }
        }

        /// <summary>Range straight up searched for a roof (a hollow planet's ceiling) to give colliders.</summary>
        public double RoofRange = 1500;
        private readonly Dictionary<ChunkCoord, ChunkCoord?> _roofs = new Dictionary<ChunkCoord, ChunkCoord?>();

        /// <summary>The first chunk straight above <paramref name="c"/>, past the load range, that may hold surface (cached per chunk).</summary>
        private bool Overhead(ChunkCoord c, Double3 p, out ChunkCoord roof)
        {
            if (!_roofs.TryGetValue(c, out ChunkCoord? r))
            {
                if (_roofs.Count > 256) _roofs.Clear();
                r = null;
                double s = Field.ChunkSize, len = p.Length;
                if (len > 0 && len < Top)
                {
                    Double3 up = p * (1 / len);
                    // march up through the field itself (bounds alone can't tell an open gap from its ceiling); rock found = the roof
                    var scratch = new SampleBlock();
                    double v = Field.VoxelSize, step = 2 * v;
                    for (double t = LoadRange; t <= RoofRange && len + t < Top + s; t += step)
                    {
                        Double3 q = p + up * t;
                        ChunkCoord k = Field.ChunkAt(q);
                        if (!May(k)) { t += s * 0.5 - step; continue; }
                        if (Field.SampleAt(0, (int)Math.Round(q.X / v), (int)Math.Round(q.Y / v), (int)Math.Round(q.Z / v), true, null, scratch) > 0) { r = k; break; }
                    }
                }
                _roofs[c] = r;
            }
            roof = r ?? default;
            return r.HasValue;
        }

        /// <summary>
        /// The colliders wanted around the anchors (within <see cref="LoadRange"/>), and those gone past <see cref="KeepRange"/>:
        /// planned on a worker (the chunks' surface checks are most of it: hundreds of ms when a big craft first loads, tens of ms
        /// each time a falling craft enters new chunks), then taken in on the main thread a few ms a frame, nearest first. What a
        /// part could touch soon never waits for this: <see cref="Ensure"/> builds that at once, every step.
        /// </summary>
        private sealed class Plan
        {
            public DensityField Field;
            public object Edits;
            public ChunkCoord[] Anchors, Keys;
            public double LoadRange, KeepRange;
            public List<KeyValuePair<double, ChunkCoord>> Wanted;
            public List<ChunkCoord> NoSurface, Gone;
            public int Taken;
            public volatile bool Done;
            public volatile string Error;
        }

        private Plan _plan;
        private bool _replan;
        /// <summary>Main-thread time per frame for taking a plan in, ms.</summary>
        public double RequestBudget = 2;
        public int Plans;

        private void Request()
        {
            if (_plan != null) { _replan = true; return; }
            _replan = false;
            var plan = new Plan { Field = Field, Edits = Field.Edits, Anchors = new ChunkCoord[_anchors.Count], Keys = new ChunkCoord[_entries.Count], LoadRange = LoadRange, KeepRange = KeepRange };
            _anchors.CopyTo(plan.Anchors);
            _entries.Keys.CopyTo(plan.Keys, 0);
            _plan = plan;
            Plans++;
            WorkQueue.Add(() => PlanJob(plan), true);
        }

        private void PlanJob(Plan p)
        {
            try
            {
                DensityField field = p.Field;
                double s = field.ChunkSize;
                int n = (int)Math.Ceiling(p.LoadRange / s);
                var best = new Dictionary<ChunkCoord, double>();
                var known = new HashSet<ChunkCoord>(p.Keys);
                foreach (ChunkCoord a in p.Anchors)
                {
                    if (!MayFor(p, a) && !NearSurface(p, a, n)) continue;
                    var c = new Double3((a.X + 0.5) * s, (a.Y + 0.5) * s, (a.Z + 0.5) * s);
                    for (int z = -n; z <= n; z++)
                        for (int y = -n; y <= n; y++)
                            for (int x = -n; x <= n; x++)
                            {
                                var k = new ChunkCoord(a.X + x, a.Y + y, a.Z + z);
                                if (known.Contains(k)) continue;
                                double d = Distance(s, k, c);
                                if (d > p.LoadRange) continue;
                                if (!best.TryGetValue(k, out double was) || d < was) best[k] = d;
                            }
                }
                p.Wanted = new List<KeyValuePair<double, ChunkCoord>>(best.Count);
                p.NoSurface = new List<ChunkCoord>();
                foreach (var k in best) if (MayFor(p, k.Key)) p.Wanted.Add(new KeyValuePair<double, ChunkCoord>(k.Value, k.Key)); else p.NoSurface.Add(k.Key);
                p.Wanted.Sort((x, y) => x.Key.CompareTo(y.Key));
                p.Gone = new List<ChunkCoord>();
                foreach (ChunkCoord k in p.Keys)
                {
                    bool keep = false;
                    foreach (ChunkCoord a in p.Anchors)
                        if (Distance(s, k, new Double3((a.X + 0.5) * s, (a.Y + 0.5) * s, (a.Z + 0.5) * s)) < p.KeepRange) { keep = true; break; }
                    if (!keep) p.Gone.Add(k);
                }
            }
            catch (Exception x) { p.Error = x.ToString(); }
            p.Done = true;
        }

        /// <summary>Takes a finished plan in, under the per-frame budget: new entries (nearest first, their meshes queued), then
        /// what went out of range (only if the anchors are still those it was planned for).</summary>
        private void TakePlan()
        {
            Plan p = _plan;
            if (p == null || !p.Done) return;
            if (p.Error != null) { _plan = null; throw new InvalidOperationException(p.Error); }
            if (!ReferenceEquals(p.Field, Field)) { _plan = null; return; }
            bool same = ReferenceEquals(p.Edits, Field.Edits);
            long from = Stopwatch.GetTimestamp(), limit = (long)(RequestBudget * Stopwatch.Frequency / 1000);
            if (p.NoSurface != null)
            {
                foreach (ChunkCoord k in p.NoSurface)
                    if (!_entries.ContainsKey(k)) { _entries.Add(k, new Entry { Coarser = Mask(k), Meshed = true }); if (same) SetMay(k, false); }
                p.NoSurface = null;
            }
            DensityField field = Field;
            while (p.Taken < p.Wanted.Count)
            {
                if ((p.Taken & 15) == 0 && Stopwatch.GetTimestamp() - from > limit) return;
                ChunkCoord c = p.Wanted[p.Taken++].Value;
                if (_entries.ContainsKey(c)) continue;
                var e = new Entry { Coarser = Mask(c) };
                _entries.Add(c, e);
                if (!same && !May(c)) { e.Meshed = true; continue; }
                if (same) SetMay(c, true);
                _upload.Enqueue(e);
                WorkQueue.Add(() => MeshJob(e, field, c), true); // ahead of picture pieces: a vessel must never wait behind them
            }
            if (!_replan && p.Gone != null)
                foreach (ChunkCoord k in p.Gone) if (_entries.TryGetValue(k, out Entry e)) { Drop(e); _entries.Remove(k); }
            _plan = null;
            if (_replan) Request();
        }

        private static double Distance(double s, ChunkCoord c, Double3 p)
        {
            double dx = Math.Max(0, Math.Max(c.X * s - p.X, p.X - (c.X + 1) * s)), dy = Math.Max(0, Math.Max(c.Y * s - p.Y, p.Y - (c.Y + 1) * s)),
                dz = Math.Max(0, Math.Max(c.Z * s - p.Z, p.Z - (c.Z + 1) * s));
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        /// <summary>Attached colliders, and of them those whose mask differs from the drawn level-0 piece's with no replacement under way.</summary>
        public (int attached, int differ, int strip) MaskCheck()
        {
            int a = 0, d = 0, b = 0;
            foreach (var k in _entries)
            {
                Entry e = k.Value.Object != null ? k.Value : k.Value.Replaces;
                if (e == null || e.Object == null) continue;
                a++;
                if (e.Coarser != 0) b++;
                if (k.Value.Object != null && CoarserOf != null && e.Coarser != CoarserOf(k.Key)) d++;
            }
            return (a, d, b);
        }

        private int Mask(ChunkCoord k) => Field.Height != null && CoarserOf != null ? CoarserOf(k) : 0;

        private static Entry Take(Entry e) { if (e == null) return null; Entry r = e.Replaces; e.Replaces = null; return r; }

        // ---- digging: as AsteroidCollision's, driven by the surface's dig requests ----

        /// <summary>The field was dug. Chunks that aren't loaded need nothing: they will be made from the new field.</summary>
        public AsteroidCollision.Batch Begin(ChangedChunks changed, DensityField field)
        {
            var b = new AsteroidCollision.Batch();
            foreach (ChunkCoord c in _entries.Keys)
            {
                if (!changed.Contains(c)) continue;
                var e = new Entry { Coarser = Mask(c) };
                b.New[c] = e;
                b.Upload.Enqueue(e);
                ChunkCoord k = c;
                WorkQueue.Add(() => MeshJob(e, field, k), true);
            }
            b.Ready = b.Count == 0;
            return b;
        }

        /// <summary>Main-thread work on a batch while there is time.</summary>
        public void Work(AsteroidCollision.Batch b)
        {
            if (b.Ready) return;
            while (b.Upload.Count > 0 && ((Entry)b.Upload.Peek()).Meshed && FrameBudget.Left)
            {
                var e = (Entry)b.Upload.Dequeue();
                if (e.Error != null) throw new InvalidOperationException(e.Error);
                if (e.Surface == null) continue;
                using (FrameBudget.Use()) MakeMesh(e);
                b.Waiting.Add(e);
                WorkQueue.Add(() => BakeJob(e), true);
            }
            if (b.Upload.Count > 0) return;
            foreach (object o in b.Waiting) { var e = (Entry)o; if (e.Error != null) throw new InvalidOperationException(e.Error); if (!e.Baked) return; }
            b.Ready = true;
        }

        /// <summary>Each new collider is in place before the old one goes.</summary>
        public void Commit(AsteroidCollision.Batch b)
        {
            foreach (var k in b.New)
            {
                var e = (Entry)k.Value;
                if (!_entries.TryGetValue(k.Key, out Entry old)) { Drop(e); continue; } // streamed out meanwhile
                if (e.Surface != null) Attach(e, k.Key);
                _entries[k.Key] = e;
                Drop(old);
            }
            // Wake vessels near swapped dug colliders so neither PhysX 5 nor KSP's LANDED sleep lock leaves them hovering in mid-air.
            if (b.New.Count > 0)
                for (int i = 0; i < FlightGlobals.VesselsLoaded.Count; i++)
                {
                    Vessel v = FlightGlobals.VesselsLoaded[i];
                    if (v == null || v.packed) continue;
                    Double3 vp = Local(v.CoM);
                    double cs = Field.ChunkSize;
                    var vc = new ChunkCoord((int)Math.Floor(vp.X / cs), (int)Math.Floor(vp.Y / cs), (int)Math.Floor(vp.Z / cs));
                    bool near = false;
                    foreach (ChunkCoord c in b.New.Keys)
                        if (Math.Abs(c.X - vc.X) <= 1 && Math.Abs(c.Y - vc.Y) <= 1 && Math.Abs(c.Z - vc.Z) <= 1) { near = true; break; }
                    if (!near) continue;
                    _waking[v] = Time.fixedTime + WakeSeconds;
                    Wake(v);
                }
        }

        // A dig can leave a craft hanging over a hole deeper than its drill reaches: once the drill finds no rock no more
        // colliders swap, so a single wake let the LANDED rest lock put it back to sleep mid-air (Kerbin, 1.4 m into a 4.5 m hole).
        // Keep waking it for a few seconds after each swap so it falls onto the new floor.
        private const float WakeSeconds = 3f;
        private readonly Dictionary<Vessel, float> _waking = new Dictionary<Vessel, float>();

        private static void Wake(Vessel v)
        {
            if (v.Landed) { v.Landed = false; v.permanentGroundContact = false; }
            for (int j = 0; j < v.parts.Count; j++)
                if (v.parts[j].rb != null && !v.parts[j].rb.isKinematic) v.parts[j].rb.WakeUp();
        }

        private static bool Touching(Vessel v)
        {
            for (int j = 0; j < v.parts.Count; j++) if (v.parts[j].GroundContact) return true;
            return false;
        }

        private void KeepWaking()
        {
            // A craft asleep with no part touching anything is hanging in mid-air (its floor was dug away after the last swap):
            // the sleep, not anything solid, holds it. Wake it so gravity takes it down.
            if (Field != null && !Field.Edits.IsEmpty)
                for (int i = 0; i < FlightGlobals.VesselsLoaded.Count; i++)
                {
                    Vessel v = FlightGlobals.VesselsLoaded[i];
                    if (v == null || v.packed || v.rootPart == null || v.rootPart.rb == null) continue;
                    // A craft that came to rest on a dug floor below the 2D ground stays FLYING to stock (it measures from that
                    // ground). Saved FLYING, it is put back on rails at load and falls through its hole while the scene is held.
                    if (!v.Landed && !v.Splashed && !_waking.ContainsKey(v) && v.srf_velocity.sqrMagnitude < 0.09 && Touching(v)) v.Landed = true;
                    if (!v.rootPart.rb.IsSleeping()) continue;
                    if (Local(v.CoM).Length > Top + 1000) continue;
                    if (Touching(v)) continue;
                    for (int j = 0; j < v.parts.Count; j++)
                        if (v.parts[j].rb != null && !v.parts[j].rb.isKinematic) v.parts[j].rb.WakeUp();
                }
            if (_waking.Count == 0) return;
            foreach (Vessel v in new List<Vessel>(_waking.Keys))
                if (v == null || v.packed || Time.fixedTime > _waking[v]) _waking.Remove(v);
                else Wake(v);
        }

        public void Cancel(AsteroidCollision.Batch b) { foreach (object e in b.New.Values) Drop((Entry)e); }

        /// <summary>The field was set back here: what was made but has no collider yet is made again.</summary>
        public void Refresh(ChangedChunks changed)
        {
            var again = new List<ChunkCoord>();
            foreach (var k in _entries) if (k.Value.Object == null && changed.Touches(0, k.Key)) again.Add(k.Key);
            foreach (ChunkCoord k in again)
            {
                Entry was = _entries[k];
                var e = new Entry { Coarser = Mask(k), Replaces = Take(was) };
                was.Dropped = true;
                _entries[k] = e;
                if (!May(k)) { e.Meshed = true; continue; }
                _upload.Enqueue(e);
                DensityField field = Field;
                WorkQueue.Add(() => MeshJob(e, field, k), true);
            }
        }

        /// <summary>After the drawing swapped: colliders meshed with another neighbour mask than the drawn level-0 piece now has
        /// are meshed again with its mask (the old one serves until the new one is attached).</summary>
        public void Remask()
        {
            if (Field == null || Field.Height == null || CoarserOf == null) return;
            List<KeyValuePair<ChunkCoord, Entry>> redo = null;
            foreach (var k in _entries)
                if (k.Value.Coarser != CoarserOf(k.Key) && !k.Value.Dropped && (k.Value.Object != null || k.Value.Replaces != null || !k.Value.Meshed || k.Value.Surface != null)) (redo ?? (redo = new List<KeyValuePair<ChunkCoord, Entry>>())).Add(k);
            if (redo == null) return;
            DensityField field = Field;
            foreach (var k in redo)
            {
                Entry old = k.Value, keep;
                if (old.Object != null) { keep = old; }
                else { keep = Take(old); Drop(old); } // a replacement still under way, for a mask that is gone too
                var e = new Entry { Coarser = CoarserOf(k.Key), Replaces = keep };
                _entries[k.Key] = e;
                ChunkCoord c = k.Key;
                _upload.Enqueue(e);
                WorkQueue.Add(() => MeshJob(e, field, c), true);
                Remasked++;
            }
        }

        /// <summary>Whether a chunk this many chunks from an anchor could have ground: the anchor's height against the field's bounds.</summary>
        /// <summary>Whether a chunk may hold surface, kept per chunk until the field's edits change: it depends on nothing else, and
        /// the streaming asks it of the same few thousand chunks around the craft every time a craft enters a new chunk (a falling
        /// craft: tens of ms each time, the jitter while landing).</summary>
        private bool May(ChunkCoord k)
        {
            lock (_may)
            {
                if (!ReferenceEquals(_mayEdits, Field.Edits) || _may.Count > 200000) { _may.Clear(); _mayEdits = Field.Edits; }
                if (_may.TryGetValue(k, out bool m)) return m;
            }
            bool r = Field.MayHaveSurface(k);
            lock (_may) if (ReferenceEquals(_mayEdits, Field.Edits)) _may[k] = r;
            return r;
        }

        private void SetMay(ChunkCoord k, bool m) { lock (_may) if (ReferenceEquals(_mayEdits, Field.Edits)) _may[k] = m; }

        /// <summary><see cref="May"/> on a worker for a plan: the shared cache while it is for the plan's edits.</summary>
        private bool MayFor(Plan p, ChunkCoord k)
        {
            lock (_may) if (ReferenceEquals(_mayEdits, p.Edits) && _may.TryGetValue(k, out bool m)) return m;
            bool r = p.Field.MayHaveSurface(k);
            lock (_may) if (ReferenceEquals(_mayEdits, p.Edits) && _may.Count < 200000) _may[k] = r;
            return r;
        }

        private readonly Dictionary<ChunkCoord, bool> _may = new Dictionary<ChunkCoord, bool>();
        private object _mayEdits;

        private bool NearSurface(Plan p, ChunkCoord a, int n)
        {
            double s = p.Field.ChunkSize;
            var c = new Double3((a.X + 0.5) * s, (a.Y + 0.5) * s, (a.Z + 0.5) * s);
            // well above the highest ground (a craft coming down): nothing within reach
            if (c.Length - (n + 1) * s * 1.7320508075688772 > Top) return false;
            ChunkCoord lo = p.Field.ChunkAt(c - new Double3((n + 1) * s, (n + 1) * s, (n + 1) * s)), hi = p.Field.ChunkAt(c + new Double3((n + 1) * s, (n + 1) * s, (n + 1) * s));
            for (int z = lo.Z; z <= hi.Z; z++)
                for (int y = lo.Y; y <= hi.Y; y++)
                    for (int x = lo.X; x <= hi.X; x++)
                        if (MayFor(p, new ChunkCoord(x, y, z))) return true;
            return false;
        }
    }
}
