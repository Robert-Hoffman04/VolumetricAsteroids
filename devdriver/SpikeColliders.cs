using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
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

    /// <summary>The physics spike's two collision candidates, streamed around every loaded rigidbody.</summary>
    [DefaultExecutionOrder(9000)] // after the game has moved its frame of reference
    public class SpikeColliders : MonoBehaviour
    {
        public const float NearRange = 6;
        public float LoadRange = 30, KeepRange = 45;

        private sealed class Entry
        {
            public ChunkMesh Surface;                 // null: no surface
            public List<SlabBuilder.Slab> Slabs;
            public GameObject Object;
            public Mesh[] Meshes;
            public object[] Ids;
            public volatile bool Meshed, Baked;
            public bool Requested, Uploaded, Failed;
            public string Error;
        }

        public DensityField Field;
        public bool Convex;                           // B
        public Part Asteroid;
        public bool Streaming = true, Momentum = true;
        public int Chunks, ColliderCount, Triangles, SyncBuilds, Late;
        public long MeshBytes;
        public int Resyncs; // steps in which the shell had to be put back onto the asteroid
        public readonly List<double> MeshMs = new List<double>(), BakeMs = new List<double>(), AssignMs = new List<double>(), SyncMs = new List<double>();
        public double StreamMs, StreamMsMax;
        public long StreamSteps;
        public Rigidbody Shell { get; private set; }

        private readonly Dictionary<ChunkCoord, Entry> _entries = new Dictionary<ChunkCoord, Entry>();
        private readonly Queue<Entry> _upload = new Queue<Entry>();
        private readonly Queue<Entry> _attach = new Queue<Entry>();
        private readonly HashSet<ChunkCoord> _anchors = new HashSet<ChunkCoord>();
        private Collider _template;
        private Transform _root;
        private int _layer, _step;
        [ThreadStatic] private static SurfaceNets _nets;

        public void Setup(Part asteroid, DensityField field, bool convex, Collider template)
        {
            Asteroid = asteroid; Field = field; Convex = convex; _template = template; _layer = template.gameObject.layer;
            var root = new GameObject("spike colliders");
            _root = root.transform;
            _root.SetParent(asteroid.transform, false);
            root.layer = _layer;
            if (convex) return;
            GameEvents.onFloatingOriginShift.Add(OnShift);
            Shell = root.AddComponent<Rigidbody>();
            Shell.isKinematic = true;
            Shell.useGravity = false;
            Shell.mass = asteroid.rb.mass;
            root.AddComponent<SpikeShell>().Owner = this;
        }

        public void Remove()
        {
            foreach (Entry e in _entries.Values) Drop(e);
            _entries.Clear();
            Destroy(_root.gameObject);
            Destroy(this);
        }

        public IEnumerable<ChunkCoord> Loaded => _entries.Where(e => e.Value.Object != null).Select(e => e.Key);
        public IEnumerable<Collider> Colliders => _entries.Values.Where(e => e.Object != null).SelectMany(e => e.Object.GetComponents<Collider>());
        public ChunkMesh Surface(ChunkCoord c) => _entries.TryGetValue(c, out Entry e) ? e.Surface : null;

        public static Double3 D(Vector3 v) => new Double3(v.x, v.y, v.z);
        public static Vector3 V(Double3 v) => new Vector3((float)v.X, (float)v.Y, (float)v.Z);

        private Vector3 Corner(ChunkCoord c)
        {
            double s = Field.ChunkSize;
            return new Vector3((float)(c.X * s), (float)(c.Y * s), (float)(c.Z * s));
        }

        private double DistanceToChunk(ChunkCoord c, Double3 p)
        {
            double s = Field.ChunkSize;
            double dx = Math.Max(0, Math.Max(c.X * s - p.X, p.X - (c.X + 1) * s)), dy = Math.Max(0, Math.Max(c.Y * s - p.Y, p.Y - (c.Y + 1) * s)),
                dz = Math.Max(0, Math.Max(c.Z * s - p.Z, p.Z - (c.Z + 1) * s));
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        // ---- building ----

        private static void MeshJob(Entry e, DensityField field, ChunkCoord c, bool convex, List<double> times)
        {
            try
            {
                var w = Stopwatch.StartNew();
                if (_nets == null) _nets = new SurfaceNets();
                e.Surface = _nets.Build(field, c);
                if (e.Surface != null && convex) e.Slabs = SlabBuilder.Build(e.Surface);
                if (e.Surface != null) lock (times) times.Add(w.Elapsed.TotalMilliseconds);
            }
            catch (Exception x) { e.Error = x.ToString(); }
            e.Meshed = true;
        }

        private void MakeMeshes(Entry e)
        {
            if (e.Slabs != null)
                e.Meshes = e.Slabs.Select(s => NewMesh(s.Vertices, s.Triangles)).ToArray();
            else
            {
                var v = new float[e.Surface.Steps.Length];
                for (int i = 0; i < v.Length; i++) v[i] = e.Surface.Local(i);
                e.Meshes = new[] { NewMesh(v, e.Surface.Triangles) };
            }
            e.Ids = e.Meshes.Select(PhysicsCompat.Id).ToArray();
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

        private static void BakeJob(Entry e, bool convex, List<double> times)
        {
            try
            {
                var w = Stopwatch.StartNew();
                foreach (object id in e.Ids) PhysicsCompat.BakeMesh(id, convex);
                lock (times) times.Add(w.Elapsed.TotalMilliseconds);
            }
            catch (Exception x) { e.Error = x.ToString(); }
            e.Baked = true;
        }

        private void Attach(Entry e, ChunkCoord c)
        {
            var w = Stopwatch.StartNew();
            var go = new GameObject("chunk");
            go.layer = _layer;
            go.SetActive(false);
            go.transform.SetParent(_root, false);
            go.transform.localPosition = Corner(c) - _anchor;
            foreach (Mesh m in e.Meshes)
            {
                MeshCollider mc = go.AddComponent<MeshCollider>();
                mc.convex = Convex;
                PhysicsCompat.CopyMaterial(_template, mc);
                mc.sharedMesh = m;
                MeshBytes += m.vertexCount * 12 + m.GetIndexCount(0) * 2;
                Triangles += (int)m.GetIndexCount(0) / 3;
            }
            go.SetActive(true);
            e.Object = go;
            Chunks++;
            ColliderCount += e.Meshes.Length;
            IgnoreOwnVessel(go);
            AssignMs.Add(w.Elapsed.TotalMilliseconds);
        }

        /// <summary>The game sets collision ignores only when vessels change, so new colliders must be told about a docked ship.</summary>
        private void IgnoreOwnVessel(GameObject go)
        {
            if (Asteroid.vessel.parts.Count < 2) return;
            Collider[] mine = go.GetComponents<Collider>();
            foreach (Part p in Asteroid.vessel.parts)
                if (p != Asteroid)
                    foreach (Collider o in p.GetComponentsInChildren<Collider>(true))
                        foreach (Collider m in mine) Physics.IgnoreCollision(m, o, true);
        }

        private void Drop(Entry e)
        {
            if (e.Object != null)
            {
                foreach (MeshCollider mc in e.Object.GetComponents<MeshCollider>()) { ColliderCount--; mc.enabled = false; }
                Chunks--;
                foreach (Mesh m in e.Meshes) { MeshBytes -= m.vertexCount * 12 + m.GetIndexCount(0) * 2; Triangles -= (int)m.GetIndexCount(0) / 3; }
                Destroy(e.Object);
            }
            if (e.Meshes != null) foreach (Mesh m in e.Meshes) Destroy(m);
            e.Object = null;
            e.Failed = true; // a running job's result is dropped
        }

        private void BuildNow(Entry e, ChunkCoord c, DensityField field)
        {
            var w = Stopwatch.StartNew();
            if (e.Surface == null || !e.Meshed) { MeshJob(e, field, c, Convex, MeshMs); }
            if (e.Error != null) throw new Exception(e.Error);
            if (e.Surface == null) return;
            if (!e.Uploaded) MakeMeshes(e);
            else while (!e.Baked) Thread.Sleep(0); // never assign a mesh that another thread is baking
            Attach(e, c); // bakes on the main thread if needed
            SyncBuilds++;
            SyncMs.Add(w.Elapsed.TotalMilliseconds);
        }

        /// <summary>Builds a chunk again from a field, replacing its collider within the call.</summary>
        public void Rebuild(ChunkCoord c, DensityField field)
        {
            var fresh = new Entry { Requested = true };
            if (_entries.TryGetValue(c, out Entry old)) Drop(old);
            _entries[c] = fresh;
            BuildNow(fresh, c, field);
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

        // ---- streaming ----

        private void FixedUpdate()
        {
            if (Asteroid == null || Asteroid.State == PartStates.DEAD) return;
            var w = Stopwatch.StartNew();
            if (Streaming) Stream();
            if (Shell != null) { ApplyPushes(); Follow(); }
            double ms = w.Elapsed.TotalMilliseconds;
            StreamMs += ms; StreamMsMax = Math.Max(StreamMsMax, ms); StreamSteps++;
        }

        private void Stream()
        {
            _step++;
            bool changed = false;
            var now = new HashSet<ChunkCoord>();
            for (int v = 0; v < FlightGlobals.VesselsLoaded.Count; v++)
            {
                Vessel vessel = FlightGlobals.VesselsLoaded[v];
                for (int i = 0; i < vessel.parts.Count; i++)
                {
                    Part p = vessel.parts[i];
                    if (p == Asteroid || p.rb == null) continue;
                    Anchor(p.rb, now, ref changed);
                }
            }
            foreach (physicalObject o in FlightGlobals.physicalObjects) if (o != null && o.rb != null) Anchor(o.rb, now, ref changed);
            if (changed || now.Count != _anchors.Count)
            {
                _anchors.Clear(); _anchors.UnionWith(now);
                Request();
            }
            // main-thread half of finished jobs, a few per step
            for (int n = 0; n < 4 && _upload.Count > 0 && _upload.Peek().Meshed;)
            {
                Entry e = _upload.Dequeue();
                if (e.Failed || e.Object != null) continue;
                if (e.Error != null) throw new Exception(e.Error);
                if (e.Surface == null) continue;
                if (!e.Uploaded) MakeMeshes(e);
                Entry job = e;
                ThreadPool.QueueUserWorkItem(_ => BakeJob(job, Convex, BakeMs));
                _attach.Enqueue(e);
                n++;
            }
            for (int n = 0; n < 4 && _attach.Count > 0 && _attach.Peek().Baked; n++)
            {
                Entry e = _attach.Dequeue();
                if (!e.Failed && e.Object == null) Attach(e, e.Surface.Coord);
            }
        }

        private void Anchor(Rigidbody rb, HashSet<ChunkCoord> now, ref bool changed)
        {
            // Transforms, not rigidbody positions: after a frame shift those are one step behind.
            Vector3 world = rb.transform.TransformPoint(rb.centerOfMass);
            Double3 p = D(Asteroid.transform.InverseTransformPoint(world));
            Vector3 rel = Asteroid.transform.InverseTransformDirection(rb.velocity - Asteroid.rb.velocity
                - Vector3.Cross(Asteroid.rb.angularVelocity, world - Asteroid.transform.TransformPoint(Asteroid.rb.centerOfMass)));
            ChunkCoord c = Field.ChunkAt(p);
            if (now.Add(c) && !_anchors.Contains(c)) changed = true;
            ChunkCoord ahead = Field.ChunkAt(p + D(rel)); // one second ahead
            if (now.Add(ahead) && !_anchors.Contains(ahead)) changed = true;
            // what it could touch within a few steps must exist now
            double reach = NearRange + rel.magnitude * 0.1;
            Ensure(p, reach);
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
                if (DistanceToChunk(k, p) <= reach && Field.MayHaveSurface(k) && !(_entries.TryGetValue(k, out Entry e) && (e.Object != null || (e.Meshed && e.Surface == null)))) return false;
            return true;
        }

        /// <summary>Builds now what is missing this close.</summary>
        public void Ensure(Double3 p, double reach)
        {
            foreach (ChunkCoord k in Around(p, reach))
            {
                if (_entries.TryGetValue(k, out Entry e) && (e.Object != null || (e.Meshed && e.Surface == null))) continue;
                if (DistanceToChunk(k, p) > reach) continue;
                if (e != null && e.Requested && !e.Meshed) e.Failed = true; // its job is still running: build afresh
                if (e == null || !e.Meshed) _entries[k] = e = new Entry { Requested = true };
                if (!Field.MayHaveSurface(k)) { e.Meshed = true; continue; }
                BuildNow(e, k, Field);
                if (DistanceToChunk(k, p) < 1.5) Late++;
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
                            var e = new Entry { Requested = true };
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
                ThreadPool.QueueUserWorkItem(_ => MeshJob(e, Field, c, Convex, MeshMs));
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

        // ---- A: the shell ----

        // The shell is a child, so the game's frame shifts move it too. Each step it heads for where the asteroid will be, which
        // gives contacts the wall's real velocity.
        public bool SyncFirst = true, ExactPose; // the diagnosis switches these off and on
        public float Inertia;
        private void Follow()
        {
            Rigidbody a = Asteroid.rb;
            Transform t = Asteroid.transform;
            if (a.isKinematic) { _tracked = false; }
            if (Moved()) Reanchor();
            Vector3 ideal = t.TransformPoint(_anchor);
            if (_tracked)
            {
                // Positions lose the offset. Only shifts well above the rock's own coarseness can prove it.
                if (_shift.sqrMagnitude > 0.25f) { Vector3 off = _pos - _shift - ideal; if (off.magnitude < 0.02f) ShiftsProved++; else ShiftsWrong++; }
                _pos -= _shift;
            }
            else _pos = ideal;
            _shift = Vector3.zero;
            // Far from the rock's centre its own pose is coarse (0.1 mm at 2 km, and it moves in those steps), which as a wall
            // velocity would be centimetres per second. So the shell keeps its own pose near the craft, moves by the rock's
            // velocity, and is only drawn slowly to where the rock says it is.
            float angle = Angle(_turn, t.rotation);
            if (!_tracked || (_pos - ideal).sqrMagnitude > 1e-4f || angle * 50 > 0.02f)
            {
                if (_tracked) Resyncs++;
                _pos = ideal; _turn = t.rotation; _tracked = true;
            }
            if (SyncFirst) Physics.SyncTransforms(); // the rock's own move, still pending, would undo the shell's and leave a wall without velocity
            Shell.position = _pos;
            Shell.rotation = _turn;
            if (a.isKinematic) return;
            if (ExactPose) { Shell.MovePosition(t.position); Shell.MoveRotation(t.rotation); _tracked = false; return; }
            Shell.mass = a.mass;
            float dt = Time.fixedDeltaTime;
            Vector3 w = a.angularVelocity;
            float turned = w.magnitude * dt;
            Quaternion turn = turned > 1e-9f ? Small(w * dt) : Quaternion.identity;
            Vector3 com = t.TransformPoint(a.centerOfMass), arm = _pos - com;
            Vector3 chord = Vector3.Cross(w, arm) * dt + Vector3.Cross(w * dt, Vector3.Cross(w * dt, arm)) * 0.5f;
            _pos += a.velocity * dt + chord + (ideal - _pos) * 0.02f;
            _turn = Quaternion.Slerp(Norm(turn * _turn), Norm(turn * t.rotation), 0.02f);
            Shell.MovePosition(_pos);
            Shell.MoveRotation(_turn);
        }

        // Quaternion.Angle is zero under 0.16 degrees and AngleAxis loses small angles.
        private static float Angle(Quaternion a, Quaternion b) { Quaternion d = Quaternion.Inverse(a) * b; return 2 * new Vector3(d.x, d.y, d.z).magnitude; }
        private static Quaternion Small(Vector3 r) => Norm(new Quaternion(r.x / 2, r.y / 2, r.z / 2, 1 - r.sqrMagnitude / 8));
        private static Quaternion Norm(Quaternion q) { float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w); return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m); }

        private Vector3 _anchor, _pos, _shift;
        private Quaternion _turn;
        private bool _tracked;
        private void OnShift(Vector3d offset, Vector3d nonFrame) { _shift += (Vector3)offset; }
        private void OnDestroy() { GameEvents.onFloatingOriginShift.Remove(OnShift); }

        /// <summary>The vessel nearest a wall has gone far from where the shell's origin is. One shell for all is enough for the spike.</summary>
        private bool Moved()
        {
            double best = double.MinValue, own = double.MinValue;
            Vessel who = null;
            Vector3 at = Vector3.zero;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == Asteroid.vessel || v.rootPart == null) continue;
                Vector3 p = Asteroid.transform.InverseTransformPoint(v.rootPart.transform.position);
                double f = Field.Evaluate(D(p));
                if (v == _anchorVessel) { own = f; at = p; }
                if (f > best) { best = f; who = v; _want = p; }
            }
            if (who == null) return false;
            // Moving the origin resets the shell's own pose, so two vessels must not take turns.
            if (own > double.MinValue && best < own + 10) _want = at; else _anchorVessel = who;
            return (_want - _anchor).sqrMagnitude > 64 * 64;
        }
        private Vessel _anchorVessel;
        private Vector3 _want;

        private void Reanchor()
        {
            Reanchors++;
            _anchor = new Vector3(Mathf.Round(_want.x / 8) * 8, Mathf.Round(_want.y / 8) * 8, Mathf.Round(_want.z / 8) * 8);
            foreach (var k in _entries) if (k.Value.Object != null) k.Value.Object.transform.localPosition = Corner(k.Key) - _anchor;
            _tracked = false;
        }
        public int Reanchors, ShiftsProved, ShiftsWrong;

        private sealed class Push { public object Key; public Vector3 Impulse, Point; public float Weight, Mass, Speed; public Vessel Vessel; public Rigidbody Body; }
        private readonly Dictionary<object, Push> _pushes = new Dictionary<object, Push>();

        // In a hard impact the engine reports also what it used to undo the overlap, so a vessel can't give more than its own
        // momentum against the rock; resting forces are far below that. The engine solved against an immovable wall: the
        // difference to what a wall of the rock's own mass would have done goes back to the vessel. Without that, a vessel
        // heavier than the rock would gain energy at every bounce.
        private void ApplyPushes()
        {
            Rigidbody a = Asteroid.rb;
            if (Inertia > 0) a.inertiaTensor = Vector3.one * Inertia; // the game writes the mass again and again, which resets it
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
        public float ExtraAcceleration; // what the driver itself adds to the vessels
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

    /// <summary>Collision messages of the kinematic shell.</summary>
    public class SpikeShell : MonoBehaviour
    {
        public SpikeColliders Owner;
        private void OnCollisionEnter(Collision c) => Owner.Pass(c);
        private void OnCollisionStay(Collision c) => Owner.Pass(c);
    }
}
