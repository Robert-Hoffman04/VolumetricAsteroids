using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>Members that differ between the two Unity versions, found once by looking for them.</summary>
    public static class PhysicsCompat
    {
        public static readonly string BakeRoute;
        private static readonly MethodInfo Bake, EntityIdOf;
        private static readonly PropertyInfo Material = typeof(Collider).GetProperty("sharedMaterial");
        public static readonly MethodInfo IntBake = typeof(Physics).GetMethod("BakeMesh", new[] { typeof(int), typeof(bool) });

        static PhysicsCompat()
        {
            EntityIdOf = typeof(UnityEngine.Object).GetMethod("GetEntityId", Type.EmptyTypes);
            if (EntityIdOf != null) Bake = typeof(Physics).GetMethod("BakeMesh", new[] { EntityIdOf.ReturnType, typeof(bool) });
            if (Bake != null) { BakeRoute = "EntityId"; return; }
            EntityIdOf = null;
            Bake = IntBake;
            BakeRoute = Bake != null ? "int" : "none";
        }

        /// <summary>The mesh's id for baking; main thread only.</summary>
        public static object Id(Mesh m) => EntityIdOf != null ? EntityIdOf.Invoke(m, null) : m.GetInstanceID();
        /// <summary>Any thread.</summary>
        public static void BakeMesh(object id, bool convex) { if (Bake != null) Bake.Invoke(null, new[] { id, convex }); }
        public static void CopyMaterial(Collider from, Collider to) => Material.SetValue(to, Material.GetValue(from, null), null);
    }

    /// <summary>
    /// An asteroid's collision: full-resolution chunk meshes on kinematic bodies, streamed around every loaded rigidbody. Each
    /// 64 m cell of the asteroid has a body of its own with its origin at the cell's centre, so that every contact is precise
    /// however many craft there are and however large the rock. All bodies follow one pose kept in doubles.
    /// </summary>
    [DefaultExecutionOrder(9000)] // after the game has moved its frame of reference
    public sealed class AsteroidCollision : MonoBehaviour, IDigCollision
    {
        public const float NearRange = 6, CellSize = 64;
        public float LoadRange = 30, KeepRange = 45;

        private sealed class Entry
        {
            public ChunkMesh Surface;                 // null: no surface
            public GameObject Object;
            public MeshCollider Collider;
            public Mesh Mesh;
            public object Id;
            public volatile bool Meshed, Baked, Failed;
            public bool Uploaded;
            public volatile string Error;
            public bool Settled => Object != null || (Meshed && Surface == null && Error == null);
        }

        private sealed class Cell { public Rigidbody Body; public Vector3 Origin; public int Chunks; public AsteroidShell Shell; }

        public DensityField Field;
        public Part Asteroid;
        public bool Streaming = true, Momentum = true;
        public Action<Exception> Failed;
        /// <summary>Our colliders are in use and the game's are off.</summary>
        public bool Active { get; private set; }
        /// <summary>Something failed, but a vessel is so close that the game's closed colliders would hit it: no more digs, and what
        /// still works goes on.</summary>
        public bool Frozen;
        public int Chunks, ColliderCount, Triangles, SyncBuilds, Late, Commits;
        public long MeshBytes;
        public int Resyncs => _pose.Moves;
        public double LargestMove => _pose.LargestMove;
        public int WroteBack;
        public readonly List<double> MeshMs = new List<double>(), BakeMs = new List<double>(), AssignMs = new List<double>(), SyncMs = new List<double>();
        public double StreamMs, StreamMsMax;
        public long StreamSteps;

        private readonly Dictionary<ChunkCoord, Entry> _entries = new Dictionary<ChunkCoord, Entry>();
        private readonly Dictionary<ChunkCoord, Cell> _cells = new Dictionary<ChunkCoord, Cell>();
        private readonly Queue<Entry> _upload = new Queue<Entry>();
        private readonly Queue<Entry> _attach = new Queue<Entry>();
        private readonly HashSet<ChunkCoord> _anchors = new HashSet<ChunkCoord>();
        private readonly List<Collider> _stock = new List<Collider>();
        private MassShape _mass;
        public MassShape Mass { get => _mass; set => _mass = value; }
        private Collider _template;
        private Transform _root;
        private int _layer, _step;
        private bool _removed;
        [ThreadStatic] private static SurfaceNets _nets;

        public static AsteroidCollision Create(Part asteroid, DensityField field, MassShape mass, Collider template)
        {
            var c = asteroid.gameObject.AddComponent<AsteroidCollision>();
            c.Asteroid = asteroid; c.Field = field; c._mass = mass; c._template = template; c._layer = template.gameObject.layer;
            var root = new GameObject("VolumetricCollision") { layer = c._layer };
            c._root = root.transform;
            c._root.SetParent(asteroid.transform, false);
            GameEvents.onFloatingOriginShift.Add(c.OnShift);
            c.StartCoroutine(c.AfterPhysics());
            return c;
        }

        /// <summary>For a part with no vessel and no body (a copy of the rock shown elsewhere): colliders are on at once, nothing
        /// streams around craft, and only <see cref="Ensure"/> builds them.</summary>
        public void Still() { Streaming = false; Momentum = false; Active = true; SetEnabled(true); }

        /// <summary>Ends it. The game's own colliders come back unless told otherwise.</summary>
        public void Remove(bool restoreStock = true)
        {
            if (_removed) return;
            _removed = true;
            SweepOff();
            enabled = false;
            foreach (Entry e in _entries.Values) Drop(e);
            _entries.Clear();
            foreach (Collider s in _stock) if (s != null && restoreStock) s.enabled = true;
            Active = false;
            if (_root != null) Destroy(_root.gameObject);
            Destroy(this);
        }

        private void OnDestroy()
        {
            GameEvents.onFloatingOriginShift.Remove(OnShift);
            foreach (Entry e in _entries.Values) { e.Failed = true; if (e.Mesh != null) Destroy(e.Mesh); }
        }

        public IEnumerable<ChunkCoord> Loaded => _entries.Where(e => e.Value.Object != null).Select(e => e.Key);
        public IEnumerable<Collider> Colliders => _entries.Values.Where(e => e.Object != null).Select(e => (Collider)e.Collider);
        public ChunkMesh Surface(ChunkCoord c) => _entries.TryGetValue(c, out Entry e) ? e.Surface : null;
        /// <summary>The body that carries a place's chunks, or null.</summary>
        public Rigidbody ShellAt(Double3 p) => _cells.TryGetValue(CellOf(Field.ChunkAt(p)), out Cell c) ? c.Body : null;
        public int Shells => _cells.Count;

        public static Double3 D(Vector3 v) => new Double3(v.x, v.y, v.z);
        public static Vector3 V(Double3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);
        private static Turn T(Quaternion q) => new Turn(q.x, q.y, q.z, q.w);
        private static Quaternion Q(Turn q) => new Quaternion((float)q.X, (float)q.Y, (float)q.Z, (float)q.W);

        private double DistanceToChunk(ChunkCoord c, Double3 p)
        {
            double s = Field.ChunkSize;
            double dx = Math.Max(0, Math.Max(c.X * s - p.X, p.X - (c.X + 1) * s)), dy = Math.Max(0, Math.Max(c.Y * s - p.Y, p.Y - (c.Y + 1) * s)),
                dz = Math.Max(0, Math.Max(c.Z * s - p.Z, p.Z - (c.Z + 1) * s));
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // ---- building ----

        private ChunkCoord CellOf(ChunkCoord c)
        {
            int n = Math.Max(1, (int)(CellSize / Field.ChunkSize));
            return new ChunkCoord(Floor(c.X, n), Floor(c.Y, n), Floor(c.Z, n));
        }
        private static int Floor(int a, int n) => a >= 0 ? a / n : -((-a + n - 1) / n);

        private Cell CellFor(ChunkCoord c)
        {
            ChunkCoord k = CellOf(c);
            if (_cells.TryGetValue(k, out Cell cell)) return cell;
            double s = Math.Max(CellSize, Field.ChunkSize);
            var go = new GameObject("shell") { layer = _layer };
            go.transform.SetParent(_root, false);
            cell = new Cell { Origin = new Vector3((float)((k.X + 0.5) * s), (float)((k.Y + 0.5) * s), (float)((k.Z + 0.5) * s)) };
            go.transform.localPosition = cell.Origin;
            cell.Body = go.AddComponent<Rigidbody>();
            cell.Body.isKinematic = true;
            cell.Body.useGravity = false;
            cell.Body.mass = Asteroid.rb != null ? Asteroid.rb.mass : 1;
            cell.Shell = go.AddComponent<AsteroidShell>();
            cell.Shell.Owner = this;
            return _cells[k] = cell;
        }

        private static void MeshJob(Entry e, DensityField field, ChunkCoord c, List<double> times)
        {
            if (e.Failed) return;
            try
            {
                var w = Stopwatch.StartNew();
                if (_nets == null) _nets = new SurfaceNets();
                e.Surface = _nets.Build(field, c);
                if (e.Surface != null) lock (times) times.Add(w.Elapsed.TotalMilliseconds);
            }
            catch (Exception x) { e.Error = x.ToString(); }
            e.Meshed = true;
        }

        private void MakeMesh(Entry e)
        {
            var v = new float[e.Surface.Steps.Length];
            for (int i = 0; i < v.Length; i++) v[i] = e.Surface.Local(i);
            e.Mesh = NewMesh(v, e.Surface.Triangles);
            e.Id = PhysicsCompat.Id(e.Mesh);
            e.Uploaded = true;
        }

        private static Mesh NewMesh(float[] xyz, int[] tris)
        {
            var m = new Mesh();
            var v = new Vector3[xyz.Length / 3];
            for (int i = 0; i < v.Length; i++) v[i] = new Vector3(xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]);
            m.vertices = v;
            m.triangles = tris;
            return m;
        }

        private static void BakeJob(Entry e, List<double> times)
        {
            try
            {
                var w = Stopwatch.StartNew();
                PhysicsCompat.BakeMesh(e.Id, false);
                lock (times) times.Add(w.Elapsed.TotalMilliseconds);
            }
            catch (Exception x) { e.Error = x.ToString(); }
            e.Baked = true;
        }

        private void Attach(Entry e, ChunkCoord c)
        {
            var w = Stopwatch.StartNew();
            Cell cell = CellFor(c);
            double s = Field.ChunkSize;
            var go = new GameObject("chunk") { layer = _layer };
            go.SetActive(false);
            go.transform.SetParent(cell.Body.transform, false);
            go.transform.localPosition = new Vector3((float)(c.X * s - cell.Origin.x), (float)(c.Y * s - cell.Origin.y), (float)(c.Z * s - cell.Origin.z));
            MeshCollider mc = go.AddComponent<MeshCollider>();
            PhysicsCompat.CopyMaterial(_template, mc);
            mc.sharedMesh = e.Mesh;
            mc.enabled = Active;
            MeshBytes += e.Mesh.vertexCount * 12 + e.Mesh.GetIndexCount(0) * 2;
            Triangles += (int)e.Mesh.GetIndexCount(0) / 3;
            go.SetActive(true);
            e.Object = go; e.Collider = mc;
            Chunks++; ColliderCount++; cell.Chunks++;
            IgnoreOwnVessel(go);
            if (AssignMs.Count < 100000) AssignMs.Add(w.Elapsed.TotalMilliseconds);
        }

        /// <summary>The game sets collision ignores only when vessels change, so new colliders must be told about a docked ship.</summary>
        private void IgnoreOwnVessel(GameObject go)
        {
            if (Asteroid.vessel == null || Asteroid.vessel.parts.Count < 2) return;
            Collider[] mine = go.GetComponents<Collider>();
            foreach (Part p in Asteroid.vessel.parts)
                if (p != Asteroid)
                    foreach (Collider o in p.GetComponentsInChildren<Collider>(true))
                        foreach (Collider m in mine) Physics.IgnoreCollision(m, o, true);
        }

        private void Drop(Entry e)
        {
            e.Failed = true; // a running job's result is dropped
            if (e.Object != null)
            {
                ColliderCount--; Chunks--;
                e.Collider.enabled = false;
                MeshBytes -= e.Mesh.vertexCount * 12 + e.Mesh.GetIndexCount(0) * 2; Triangles -= (int)e.Mesh.GetIndexCount(0) / 3;
                ChunkCoord k = CellOf(e.Surface.Coord);
                Cell cell = _cells[k];
                Destroy(e.Object);
                if (--cell.Chunks == 0) { _cells.Remove(k); Destroy(cell.Body.gameObject); }
            }
            if (e.Mesh != null && (!e.Uploaded || e.Baked || e.Object != null)) Destroy(e.Mesh);
            else if (e.Mesh != null) _orphans.Add(e); // another thread may be baking it
            e.Object = null;
        }
        private readonly List<Entry> _orphans = new List<Entry>();

        private void BuildNow(Entry e, ChunkCoord c, DensityField field)
        {
            var w = Stopwatch.StartNew();
            if (!e.Meshed) MeshJob(e, field, c, MeshMs);
            if (e.Error != null) throw new InvalidOperationException(e.Error);
            if (e.Surface == null) return;
            if (!e.Uploaded) MakeMesh(e);
            else using (MainClock.Use("collision now wait", true)) while (!e.Baked) Thread.Sleep(0); // never assign a mesh that another thread is baking
            e.Baked = true;
            Attach(e, c); // bakes on the main thread if needed
            SyncBuilds++;
            if (SyncMs.Count < 100000) SyncMs.Add(w.Elapsed.TotalMilliseconds);
        }

        /// <summary>Builds a chunk again from a field, replacing its collider within the call.</summary>
        public void Rebuild(ChunkCoord c, DensityField field)
        {
            var fresh = new Entry();
            _entries.TryGetValue(c, out Entry old);
            _entries[c] = fresh;
            BuildNow(fresh, c, field);
            if (old != null) Drop(old);
        }

        public void Unload(ChunkCoord c)
        {
            if (!_entries.TryGetValue(c, out Entry e)) return;
            Drop(e);
            _entries.Remove(c);
            _anchors.Clear();
        }

        public void SetEnabled(bool on) { foreach (Collider c in Colliders) c.enabled = on; }

        /// <summary>Starts over with the same field; everything streams in again.</summary>
        public void UnloadAll() { foreach (ChunkCoord c in _entries.Keys.ToList()) Unload(c); }

        // ---- digging ----

        /// <summary>New colliders for dug chunks, made beside the old ones and put in their place in one go.</summary>
        public sealed class Batch
        {
            internal readonly Dictionary<ChunkCoord, object> New = new Dictionary<ChunkCoord, object>();
            internal readonly Queue<object> Upload = new Queue<object>();
            internal readonly List<object> Waiting = new List<object>();
            public bool Ready { get; internal set; }
            public int Count => New.Count;
        }

        /// <summary>The field was dug. Chunks that aren't loaded need nothing: they will be made from the new field.</summary>
        public Batch Begin(ChangedChunks changed, DensityField field)
        {
            var b = new Batch();
            var bodies = new List<Double3>();
            Bodies(rb => bodies.Add(Local(rb.transform.TransformPoint(rb.centerOfMass))));
            var list = new List<KeyValuePair<double, ChunkCoord>>();
            foreach (ChunkCoord c in _entries.Keys)
                if (changed.Contains(c))
                {
                    double d = double.MaxValue;
                    foreach (Double3 p in bodies) d = Math.Min(d, DistanceToChunk(c, p));
                    list.Add(new KeyValuePair<double, ChunkCoord>(d, c));
                }
            foreach (var k in list.OrderBy(x => x.Key))
            {
                var e = new Entry();
                ChunkCoord c = k.Value;
                b.New[c] = e;
                b.Upload.Enqueue(e);
                WorkQueue.Add(() => MeshJob(e, field, c, MeshMs), true);
            }
            b.Ready = b.Count == 0;
            return b;
        }

        /// <summary>Main-thread work on a batch while there is time.</summary>
        public void Work(Batch b)
        {
            if (b.Ready) return;
            while (b.Upload.Count > 0 && ((Entry)b.Upload.Peek()).Meshed && FrameBudget.Left)
            {
                var e = (Entry)b.Upload.Dequeue();
                if (e.Error != null) throw new InvalidOperationException(e.Error);
                if (e.Surface == null) continue;
                using (FrameBudget.Use()) MakeMesh(e);
                b.Waiting.Add(e);
                WorkQueue.Add(() => BakeJob(e, BakeMs), true);
            }
            if (b.Upload.Count > 0) return;
            foreach (Entry e in b.Waiting) { if (e.Error != null) throw new InvalidOperationException(e.Error); if (!e.Baked) return; }
            b.Ready = true;
        }

        /// <summary>Each new collider is in place before the old one goes.</summary>
        public void Commit(Batch b)
        {
            foreach (var k in b.New)
            {
                var e = (Entry)k.Value;
                if (!_entries.TryGetValue(k.Key, out Entry old)) { Drop(e); continue; } // streamed out meanwhile
                if (e.Surface != null) Attach(e, k.Key);
                _entries[k.Key] = e;
                Drop(old);
            }
            if (b.Count > 0) Commits++;
        }

        public void Cancel(Batch b) { foreach (Entry e in b.New.Values) Drop(e); }

        // ---- streaming ----

        private void FixedUpdate()
        {
            if (_removed || Asteroid == null || Asteroid.State == PartStates.DEAD || Asteroid.rb == null) return;
            try
            {
                var w = Stopwatch.StartNew();
                if (Streaming && Frozen) try { Stream(); } catch (Exception) { } // reported when it failed
                else if (Streaming) Stream();
                if (!Active) TryActivate(); else if (_step % 25 == 0) StockOff();
                Follow();
                double ms = w.Elapsed.TotalMilliseconds;
                MainClock.Add("collision", ms);
                StreamMs += ms; StreamMsMax = Math.Max(StreamMsMax, ms); StreamSteps++;
            }
            catch (Exception e) { if (Frozen) return; if (Failed == null) throw; Failed(e); }
        }

        // The game makes its colliders over several frames, and may make more later.
        private bool FindStock()
        {
            bool any = false;
            foreach (Collider c in Asteroid.GetComponentsInChildren<Collider>(true))
            {
                if (c.isTrigger || c.transform.IsChildOf(_root) || c.GetComponentInParent<Part>() != Asteroid) continue;
                any = true;
                if (!_stock.Contains(c) && c.enabled) _stock.Add(c);
            }
            return any;
        }

        private void StockOff() { FindStock(); foreach (Collider c in _stock) if (c != null && c.enabled) c.enabled = false; }

        private void TryActivate()
        {
            if (_step < 3 || !FindStock()) return;
            bool all = true;
            Bodies(rb => { if (all) all = Exists(Local(rb.transform.TransformPoint(rb.centerOfMass)), NearRange); });
            if (!all) return;
            // both within one step, so nothing is ever without a wall or between two
            Active = true;
            StockOff();
            SetEnabled(true);
        }

        private static void Bodies(Part except, Action<Rigidbody> act)
        {
            for (int v = 0; v < FlightGlobals.VesselsLoaded.Count; v++)
            {
                Vessel vessel = FlightGlobals.VesselsLoaded[v];
                for (int i = 0; i < vessel.parts.Count; i++)
                {
                    Part p = vessel.parts[i];
                    if (p != except && p.rb != null) act(p.rb);
                }
            }
            foreach (physicalObject o in FlightGlobals.physicalObjects) if (o != null && o.rb != null) act(o.rb);
        }
        private void Bodies(Action<Rigidbody> act) => Bodies(Asteroid, act);

        /// <summary>Whether a part of another vessel, or of one docked here, or a loose object is this close to the rock's centre.</summary>
        public bool AnyWithin(double reach)
        {
            bool any = false;
            Bodies(rb => any |= Local(rb.transform.TransformPoint(rb.centerOfMass)).Length < reach);
            return any;
        }

        private Double3 Local(Vector3 world) => D(Asteroid.transform.InverseTransformPoint(world));

        // A wall is a sheet without thickness: what moves further than its own size in a step would be behind it.
        private const float SweepSpeed = 15;
        private readonly Dictionary<Rigidbody, CollisionDetectionMode> _swept = new Dictionary<Rigidbody, CollisionDetectionMode>();

        private void Sweep()
        {
            Rigidbody rock = Asteroid.rb;
            if (rock == null) return;
            foreach (Rigidbody b in _swept.Keys.Where(x => x == null).ToList()) _swept.Remove(b);
            Bodies(rb =>
            {
                if (rb.isKinematic) return;
                float v = (rb.velocity - rock.GetPointVelocity(rb.worldCenterOfMass)).magnitude;
                if (!_swept.TryGetValue(rb, out CollisionDetectionMode was))
                {
                    // speculative: the only kind that sees kinematic bodies
                    if (v < SweepSpeed || rb.collisionDetectionMode != CollisionDetectionMode.Discrete || !Around(rb)) return;
                    _swept.Add(rb, rb.collisionDetectionMode);
                    rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
                }
                else if (v < SweepSpeed * 0.8f || !Around(rb))
                {
                    rb.collisionDetectionMode = was;
                    _swept.Remove(rb);
                }
            });
        }

        // within reach of any collider that is loaded
        private bool Around(Rigidbody rb)
        {
            Double3 p = Local(rb.worldCenterOfMass);
            foreach (ChunkCoord k in _entries.Keys) if (DistanceToChunk(k, p) < NearRange) return true;
            return false;
        }

        private void SweepOff()
        {
            foreach (var b in _swept) if (b.Key != null) b.Key.collisionDetectionMode = b.Value;
            _swept.Clear();
        }

        private void Stream()
        {
            _step++;
            if (Active) Sweep();
            for (int i = _orphans.Count - 1; i >= 0; i--) if (_orphans[i].Baked) { Destroy(_orphans[i].Mesh); _orphans.RemoveAt(i); }
            bool changed = false;
            var now = new HashSet<ChunkCoord>();
            Bodies(rb => Anchor(rb, now, ref changed));
            if (changed || now.Count != _anchors.Count)
            {
                _anchors.Clear(); _anchors.UnionWith(now);
                Request();
            }
            // main-thread half of finished jobs, a few per step
            for (int n = 0; n < 4 && _upload.Count > 0 && _upload.Peek().Meshed && FrameBudget.Left;)
            {
                Entry e = _upload.Dequeue();
                if (e.Failed || e.Object != null || e.Uploaded) continue;
                if (e.Error != null) throw new InvalidOperationException(e.Error);
                if (e.Surface == null) continue;
                using (FrameBudget.Use()) using (MainClock.Use("collision mesh", true)) MakeMesh(e);
                Entry job = e;
                WorkQueue.Add(() => BakeJob(job, BakeMs));
                _attach.Enqueue(e);
                n++;
            }
            for (int n = 0; n < 4 && _attach.Count > 0 && _attach.Peek().Baked && FrameBudget.Left; n++)
            {
                Entry e = _attach.Dequeue();
                if (e.Error != null && !e.Failed) throw new InvalidOperationException(e.Error);
                if (!e.Failed && e.Object == null) using (FrameBudget.Use()) using (MainClock.Use("collision attach", true)) Attach(e, e.Surface.Coord);
            }
        }

        private void Anchor(Rigidbody rb, HashSet<ChunkCoord> now, ref bool changed)
        {
            // Transforms, not rigidbody positions: after a frame shift those are one step behind.
            Vector3 world = rb.transform.TransformPoint(rb.centerOfMass);
            Double3 p = Local(world);
            Vector3 rel = Asteroid.transform.InverseTransformDirection(rb.velocity - Asteroid.rb.velocity
                - Vector3.Cross(Asteroid.rb.angularVelocity, world - Asteroid.transform.TransformPoint(Asteroid.rb.centerOfMass)));
            ChunkCoord c = Field.ChunkAt(p);
            if (now.Add(c) && !_anchors.Contains(c)) changed = true;
            ChunkCoord ahead = Field.ChunkAt(p + D(Vector3.ClampMagnitude(rel, 200))); // one second ahead
            if (now.Add(ahead) && !_anchors.Contains(ahead)) changed = true;
            // what it could touch within a few steps must exist now
            if (Active) Ensure(p, NearRange + Math.Min(rel.magnitude * 0.1f, 30));
        }

        private IEnumerable<ChunkCoord> Around(Double3 p, double reach)
        {
            ChunkCoord lo = Field.ChunkAt(p - new Double3(reach, reach, reach)), hi = Field.ChunkAt(p + new Double3(reach, reach, reach));
            for (int z = lo.Z; z <= hi.Z; z++)
                for (int y = lo.Y; y <= hi.Y; y++)
                    for (int x = lo.X; x <= hi.X; x++)
                        yield return new ChunkCoord(x, y, z);
        }

        /// <summary>Whether every wall this close has its collider.</summary>
        public bool Exists(Double3 p, double reach)
        {
            foreach (ChunkCoord k in Around(p, reach))
                if (DistanceToChunk(k, p) <= reach && Field.MayHaveSurface(k) && !(_entries.TryGetValue(k, out Entry e) && e.Settled)) return false;
            return true;
        }

        /// <summary>The field was set back here: what was made but has no collider yet is made again, also in the chunks next to it.</summary>
        public void Refresh(ChangedChunks changed)
        {
            var again = new List<ChunkCoord>();
            foreach (var k in _entries) if (k.Value.Object == null && changed.Touches(0, k.Key)) again.Add(k.Key);
            foreach (ChunkCoord k in again)
            {
                Drop(_entries[k]); _entries.Remove(k);
                var e = new Entry();
                _entries.Add(k, e);
                if (!Field.MayHaveSurface(k)) { e.Meshed = true; continue; }
                _upload.Enqueue(e);
                DensityField field = Field;
                WorkQueue.Add(() => MeshJob(e, field, k, MeshMs));
            }
        }

        /// <summary>Builds now what is missing this close.</summary>
        public void Ensure(Double3 p, double reach)
        {
            foreach (ChunkCoord k in Around(p, reach))
            {
                if (_entries.TryGetValue(k, out Entry e) && e.Settled) continue;
                if (DistanceToChunk(k, p) > reach || Frozen && e != null && e.Error != null) continue;
                if (e != null && !e.Meshed) e.Failed = true; // its job is still running: build afresh
                if (e == null || !e.Meshed) _entries[k] = e = new Entry();
                if (e.Uploaded && !e.Baked && e.Object == null && e.Surface != null)
                {
                    // its mesh waits to be baked in the background, maybe behind a long queue: a new mesh from the same surface is
                    // baked here instead, and the old one goes when its bake is done
                    var fresh = new Entry { Surface = e.Surface, Meshed = true };
                    e.Failed = true; _orphans.Add(e);
                    _entries[k] = e = fresh;
                }
                if (!Field.MayHaveSurface(k)) { e.Meshed = true; continue; }
                using (MainClock.Use("collision now", true)) BuildNow(e, k, Field);
                if (e.Object != null && DistanceToChunk(k, p) < 1.5) Late++;
            }
        }

        private void Request()
        {
            double s = Field.ChunkSize;
            int n = (int)Math.Ceiling(LoadRange / s);
            var wanted = new List<KeyValuePair<double, ChunkCoord>>();
            foreach (ChunkCoord a in _anchors)
            {
                var p = new Double3((a.X + 0.5) * s, (a.Y + 0.5) * s, (a.Z + 0.5) * s);
                for (int z = -n; z <= n; z++)
                    for (int y = -n; y <= n; y++)
                        for (int x = -n; x <= n; x++)
                        {
                            var k = new ChunkCoord(a.X + x, a.Y + y, a.Z + z);
                            double d = DistanceToChunk(k, p);
                            if (d > LoadRange || _entries.ContainsKey(k)) continue;
                            var e = new Entry();
                            _entries.Add(k, e);
                            if (!Field.MayHaveSurface(k)) { e.Meshed = true; continue; }
                            wanted.Add(new KeyValuePair<double, ChunkCoord>(d, k));
                        }
            }
            foreach (var k in wanted.OrderBy(x => x.Key))
            {
                Entry e = _entries[k.Value];
                ChunkCoord c = k.Value;
                _upload.Enqueue(e);
                DensityField field = Field;
                WorkQueue.Add(() => MeshJob(e, field, c, MeshMs));
            }
            List<ChunkCoord> gone = null;
            foreach (ChunkCoord k in _entries.Keys)
            {
                bool keep = false;
                foreach (ChunkCoord a in _anchors)
                    if (DistanceToChunk(k, new Double3((a.X + 0.5) * s, (a.Y + 0.5) * s, (a.Z + 0.5) * s)) < KeepRange) { keep = true; break; }
                if (!keep) (gone ?? (gone = new List<ChunkCoord>())).Add(k);
            }
            if (gone != null) foreach (ChunkCoord k in gone) { Drop(_entries[k]); _entries.Remove(k); }
        }

        // ---- the shells ----

        private readonly RockPose _pose = new RockPose();
        private Vector3 _lastVelocity, _lastSpin, _accel, _spinAccel;
        private bool _stepped;

        private void OnShift(Vector3d offset, Vector3d nonFrame)
        {
            if (_pose.Tracked) _pose.Shift(new Double3(offset.x, offset.y, offset.z));
        }

        /// <summary>Moves the centre of mass within the rock: nothing of the rock moves, and every point keeps its velocity.</summary>
        public void MoveCentre(Vector3 to)
        {
            Rigidbody a = Asteroid.rb;
            Double3 by = D(to) - D(a.centerOfMass);
            Vector3 v = a.velocity + Vector3.Cross(a.angularVelocity, Asteroid.transform.rotation * V(by));
            a.centerOfMass = to;
            a.velocity = v;
            if (!_pose.Tracked) return;
            _pose.MoveCentre(D(to) - D(_centre));
            _centre = to;
            _lastVelocity = v;
        }
        private Vector3 _centre;

        private Double3 FloatCentre(out Turn turn)
        {
            Transform t = Asteroid.transform;
            turn = T(t.rotation);
            return D(t.position) + turn * D(Asteroid.rb.centerOfMass);
        }

        private IEnumerator AfterPhysics()
        {
            var wait = new WaitForFixedUpdate();
            for (;;)
            {
                yield return wait;
                if (!_stepped || Asteroid == null || Asteroid.rb == null || !_pose.Tracked) continue;
                _stepped = false;
                Rigidbody a = Asteroid.rb;
                float dt = Time.fixedDeltaTime;
                Double3 c = FloatCentre(out Turn q);
                _pose.Step(c, q, D(a.velocity), D(a.angularVelocity), dt);
                // what forces did in this step, they will about do in the next
                _accel = Vector3.ClampMagnitude(a.velocity - _lastVelocity, 0.4f);
                _spinAccel = Vector3.ClampMagnitude(a.angularVelocity - _lastSpin, 0.001f);
            }
        }

        // Each step the shells head for where the asteroid will be, which gives contacts the wall's real velocity.
        private void Follow()
        {
            Rigidbody a = Asteroid.rb;
            float dt = Time.fixedDeltaTime;
            if (!a.isKinematic && _mass != null)
            {
                // the game writes the mass again and again, which resets the inertia to that of the real colliders
                Vector3 want = V(_mass.Moments) * a.mass;
                if ((a.inertiaTensor - want).sqrMagnitude > want.sqrMagnitude * 1e-8f) a.inertiaTensor = want;
                Quaternion axes = Q(_mass.Axes);
                if (Math.Abs(Quaternion.Dot(a.inertiaTensorRotation, axes)) < 0.99999f) a.inertiaTensorRotation = axes;
            }
            Double3 c = FloatCentre(out Turn q);
            if (a.isKinematic || !_pose.Tracked) { _pose.Reset(c, q); _centre = a.centerOfMass; _accel = _spinAccel = Vector3.zero; }
            else _pose.See(c, q);
            ApplyPushes();
            Physics.SyncTransforms(); // the rock's own move, still pending, would undo the shells' and leave walls without velocity
            if (!a.isKinematic && _pose.Behind)
            {
                Quaternion fq = Q(_pose.Rotation);
                Vector3 fp = V(_pose.World(D(a.centerOfMass) * -1));
                a.position = fp; a.rotation = fq;
                _pose.Wrote(D(fp) + T(fq) * D(a.centerOfMass), T(fq));
                WroteBack++;
            }
            Vector3 v = a.velocity + _accel, w = a.angularVelocity + _spinAccel;
            Double3 nextCentre = _pose.Centre + D(v) * dt;
            Turn nextTurn = Turn.About(D(w) * dt) * _pose.Rotation;
            Double3 com = D(a.centerOfMass);
            foreach (Cell cell in _cells.Values)
            {
                Double3 arm = D(cell.Origin) - com;
                cell.Body.position = V(_pose.World(arm));
                cell.Body.rotation = Q(_pose.Rotation);
                if (a.isKinematic) continue;
                cell.Body.MovePosition(V(nextCentre + nextTurn * arm));
                cell.Body.MoveRotation(Q(nextTurn));
            }
            _lastVelocity = a.velocity; _lastSpin = a.angularVelocity;
            _stepped = !a.isKinematic;
        }

        private sealed class Push { public object Key; public Vector3 Impulse, Point; public float Weight, Mass, Speed; public Vessel Vessel; public Rigidbody Body; }
        private readonly Dictionary<object, Push> _pushes = new Dictionary<object, Push>();

        // In a hard impact the engine reports also what it used to undo the overlap, so a vessel can't give more than its own
        // momentum against the rock; resting forces are far below that. The engine solved against an immovable wall: the
        // difference to what a wall of the rock's own mass would have done goes back to the vessel. Without that, a vessel
        // heavier than the rock would gain energy at every bounce.
        private void ApplyPushes()
        {
            Rigidbody a = Asteroid.rb;
            foreach (Push p in _pushes.Values)
            {
                if (p.Weight <= 0 || a.isKinematic) continue;
                if (p.Mass > a.mass * LightRock) continue; // not safe there: see Limit
                var bodies = new List<Rigidbody> { a };
                if (p.Vessel != null) { foreach (Part q in p.Vessel.parts) if (q.rb != null) bodies.Add(q.rb); }
                else if (p.Body != null) bodies.Add(p.Body);
                double before = _energy.TryGetValue(p.Key, out double stored) ? stored : -1;
                Vector3 j = Vector3.ClampMagnitude(p.Impulse, p.Mass * Math.Max(p.Speed, 0.1f));
                if (j.sqrMagnitude >= 1e-16f)
                {
                    Vector3 point = Asteroid.transform.TransformPoint(p.Point / p.Weight), n = j.normalized;
                    Vector3 turn = Vector3.Cross(point - Asteroid.transform.TransformPoint(a.centerOfMass), n);
                    Quaternion frame = Asteroid.transform.rotation * a.inertiaTensorRotation;
                    Vector3 t = Quaternion.Inverse(frame) * turn, i = a.inertiaTensor;
                    float rock = 1 / a.mass + t.x * t.x / i.x + t.y * t.y / i.y + t.z * t.z / i.z;
                    Vector3 given = j / (1 + p.Mass * rock);
                    // Set at once, not as a force: the shell's next move must already include it, or it hits the vessel again.
                    a.velocity += given / a.mass;
                    Vector3 spin = Quaternion.Inverse(frame) * Vector3.Cross(point - Asteroid.transform.TransformPoint(a.centerOfMass), given);
                    a.angularVelocity += frame * new Vector3(spin.x / i.x, spin.y / i.y, spin.z / i.z);
                    Vector3 back = (j - given) / p.Mass;
                    for (int k = 1; k < bodies.Count; k++) bodies[k].velocity += back;
                }
                if (p.Mass > a.mass * 0.02f && before >= 0) Limit(bodies, before, p);
            }
            _pushes.Clear();
            Remember(a);
        }

        private readonly Dictionary<object, double> _energy = new Dictionary<object, double>();
        public float LightRock = 0.2f; // no transfer to rocks under five times the vessel's mass
        public float ExtraAcceleration; // what a test itself adds to the vessels
        public int Limited; public double LeastScale = 1;

        // A wall that gives way cannot be had from a kinematic body: against a rock not much heavier than the vessel the
        // engine turns motion into spin, or stacks contacts, with more energy than the pair had. The pair's energy is that
        // about its common centre of mass, so it doesn't depend on the frame and the total momentum stays as it is.
        private void Limit(List<Rigidbody> bodies, double before, Push p)
        {
            double now = Energy(bodies, out Vector3 centre);
            double push = ExtraAcceleration * p.Mass, fastest = 0;
            if (p.Vessel != null)
                foreach (Part q in p.Vessel.parts)
                    foreach (ModuleEngines e in q.FindModulesImplementing<ModuleEngines>()) push += e.finalThrust;
            foreach (Rigidbody b in bodies) fastest = Math.Max(fastest, (b.velocity - centre).magnitude);
            double most = before + push * (fastest + push / p.Mass * Time.fixedDeltaTime) * Time.fixedDeltaTime; // what its own engines may have added
            if (now <= most || now <= 1e-12) return;
            float s = (float)Math.Sqrt(most / now);
            Limited++; LeastScale = Math.Min(LeastScale, s);
            foreach (Rigidbody b in bodies) { b.velocity = centre + (b.velocity - centre) * s; b.angularVelocity *= s; }
        }

        private static double Energy(List<Rigidbody> bodies, out Vector3 centre)
        {
            Vector3 sum = Vector3.zero; float mass = 0;
            foreach (Rigidbody b in bodies) { sum += (b.velocity - bodies[0].velocity) * b.mass; mass += b.mass; }
            centre = bodies[0].velocity + sum / mass;
            double e = 0;
            foreach (Rigidbody b in bodies)
            {
                Vector3 w = Quaternion.Inverse(b.transform.rotation * b.inertiaTensorRotation) * b.angularVelocity;
                e += 0.5 * b.mass * (b.velocity - centre).sqrMagnitude + 0.5 * Vector3.Dot(w, Vector3.Scale(w, b.inertiaTensor));
            }
            return e;
        }

        private void Remember(Rigidbody a)
        {
            _energy.Clear();
            if (!Momentum || a.isKinematic) return;
            var bodies = new List<Rigidbody>();
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == Asteroid.vessel || v.packed || v.GetTotalMass() < a.mass * 0.02) continue;
                bodies.Clear(); bodies.Add(a);
                foreach (Part q in v.parts) if (q.rb != null) bodies.Add(q.rb);
                _energy[v] = Energy(bodies, out _);
            }
        }

        /// <summary>A kinematic body isn't pushed, so what it took is given to the asteroid.</summary>
        public void Pass(Collision c)
        {
            if (!Momentum || Asteroid == null || Asteroid.rb == null || Asteroid.rb.isKinematic || c.contactCount == 0) return;
            Vector3 point = Vector3.zero, normal = Vector3.zero;
            for (int i = 0; i < c.contactCount; i++) { ContactPoint p = c.GetContact(i); point += p.point; normal += p.normal; }
            point /= c.contactCount;
            Vector3 j = c.impulse;
            if (Vector3.Dot(j, normal) < 0) j = -j; // the normal points at this body, and contacts only push
            Part other = c.collider.GetComponentInParent<Part>();
            object key = other != null && other.vessel != null ? (object)other.vessel : c.rigidbody;
            if (key == null) return;
            if (!_pushes.TryGetValue(key, out Push p0)) _pushes[key] = p0 = new Push { Key = key, Vessel = other != null ? other.vessel : null, Body = c.rigidbody, Mass = other != null && other.vessel != null ? other.vessel.parts.Sum(q => q.rb != null ? q.rb.mass : 0) : c.rigidbody.mass };
            p0.Impulse += j; p0.Point += Asteroid.transform.InverseTransformPoint(point) * j.magnitude; // local: the frame may shift before it is used
            p0.Weight += j.magnitude;
            p0.Speed = Math.Max(p0.Speed, c.relativeVelocity.magnitude);
        }
        }

    /// <summary>Collision messages of one kinematic body.</summary>
    public sealed class AsteroidShell : MonoBehaviour
    {
        public AsteroidCollision Owner;
        private void OnCollisionEnter(Collision c) { if (Owner != null) Owner.Pass(c); }
        private void OnCollisionStay(Collision c) { if (Owner != null) Owner.Pass(c); }
    }

    /// <summary>Main-thread time for uploading, shared by everything, per frame.</summary>
    public static class FrameBudget
    {
        private static int _frame = -1;
        private static double _used;
        public static double Worst;
        private static void Turn() { if (_frame != Time.frameCount) { _frame = Time.frameCount; _used = 0; } }
        public static bool Left { get { Turn(); return _used < Settings.UploadBudget; } }
        public static double Used { get { Turn(); return _used; } }
        public static void Add(double ms) { Turn(); _used += ms; Worst = Math.Max(Worst, _used); }
        public struct Span : IDisposable { internal long From; public void Dispose() => Add((Stopwatch.GetTimestamp() - From) * 1000.0 / Stopwatch.Frequency); }
        public static Span Use() => new Span { From = Stopwatch.GetTimestamp() };
    }
}

namespace VolumetricAsteroids
{
    /// <summary>The mod's main-thread time per frame, by step; frames where it was long are kept for the dev tests.</summary>
    public static class MainClock
    {
        public struct Slow { public int Frame; public double Ms; public string Steps; }
        public static readonly System.Collections.Generic.List<Slow> Log = new System.Collections.Generic.List<Slow>();
        private static readonly System.Collections.Generic.Dictionary<string, double> Now = new System.Collections.Generic.Dictionary<string, double>();
        private static int _frame = -1;
        private static double _total;
        public static double Keep = 8;

        private static void Turn()
        {
            int f = UnityEngine.Time.frameCount;
            if (f == _frame) return;
            if (_total >= Keep && Log.Count < 10000)
                Log.Add(new Slow { Frame = _frame, Ms = _total, Steps = string.Join(", ", System.Linq.Enumerable.Select(Now, kv => kv.Key + " " + kv.Value.ToString("0.0"))) });
            _frame = f; _total = 0; Now.Clear();
        }

        public static void Add(string step, double ms, bool detail = false)
        {
            Turn();
            Now.TryGetValue(step, out double was); Now[step] = was + ms;
            if (!detail) _total += ms;
        }

        public struct Span : System.IDisposable
        {
            internal string Step; internal long From; internal bool Detail;
            public void Dispose() => Add(Step, (System.Diagnostics.Stopwatch.GetTimestamp() - From) * 1000.0 / System.Diagnostics.Stopwatch.Frequency, Detail);
        }
        /// <summary>Times a step. A detail is a part of a step that is timed already: shown, not added again.</summary>
        public static Span Use(string step, bool detail = false) => new Span { Step = step, From = System.Diagnostics.Stopwatch.GetTimestamp(), Detail = detail };
    }
}
