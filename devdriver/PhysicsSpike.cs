using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// M1 physics spike: every check of the plan's physics section on a real asteroid vessel with caves cut by this test, for
    /// both collision candidates. Every verdict comes from measured positions and velocities.
    /// </summary>
    public class PhysicsSpike : DevTest
    {
        public string Candidates = "AB";
        public string[] Only = new string[0];
        protected override bool Complete => _done;
        private bool _done;
        public float Range; // for B; 0 = the plan's 30 m

        private const int Seed = 20015;            // class F of the survey
        private const float Voxel = 0.5f;
        private Vessel _ast, _craft, _observer, _impactor;
        private Part _rock;
        private SpikeColliders _col;
        private string _tag;
        private float _throttle;
        private Vector3 _parking = new Vector3(0, 80, 0); // outside the rock
        private Vector3 _chamber;                  // centre of the test chamber, asteroid-local

        private bool Want(string name) => Only.Length == 0 || Only.Contains(name);
        private static string F(double v, string f = "F4") => v.ToString(f, System.Globalization.CultureInfo.InvariantCulture);
        private void Data(string key, string value) => Trace("DATA\t" + _tag + "\t" + key + "\t" + value);
        private static IEnumerator Steps(int n) { for (int i = 0; i < n; i++) yield return new WaitForFixedUpdate(); }

        // ---- vessels ----

        private static ConfigNode[] Stack(params string[] names) // names[0] is the root; "up:" goes on the root's top, others below the last
        {
            var nodes = new List<ConfigNode>();
            var prefabs = new List<Part>();
            var pos = new List<Vector3>();
            int below = 0;
            foreach (string raw in names)
            {
                bool up = raw.StartsWith("up:");
                string name = (up ? raw.Substring(3) : raw).Replace('_', '.');
                Part pf = PartLoader.getPartInfoByName(name).partPrefab;
                ConfigNode n = ProtoVessel.CreatePartNode(name, NewPartId());
                int me = nodes.Count;
                Vector3 p = Vector3.zero;
                if (me > 0)
                {
                    int parent = up ? 0 : below;
                    string pn = up ? "top" : "bottom", cn = up && pf.FindAttachNode("bottom") != null ? "bottom" : "top";
                    p = pos[parent] + prefabs[parent].FindAttachNode(pn).position - pf.FindAttachNode(cn).position;
                    n.SetValue("parent", parent);
                    n.SetValue("position", KSPUtil.WriteVector(p));
                    Link(n, cn, parent);
                    Link(nodes[parent], pn, me);
                    if (!up) below = me;
                }
                if (name == "GrapplingDevice") n.AddNode("MODULE").AddValue("name", "ModuleGrappleNode"); // it sets itself up only when loaded from a save
                nodes.Add(n); prefabs.Add(pf); pos.Add(p);
            }
            return nodes.ToArray();
        }

        private static void Link(ConfigNode part, string node, int other)
        {
            string[] v = part.GetValues("attN");
            part.RemoveValues("attN");
            foreach (string s in v) part.AddValue("attN", s.StartsWith(node + ",") ? node + ", " + other : s);
        }

        private static void Ranges(Vessel v)
        {
            VesselRanges.Situation s = v.vesselRanges.orbit;
            s.load = 6000; s.unload = 7000; s.pack = 5500; s.unpack = 5000;
        }

        private IEnumerator Unpacked(Vessel v, string what)
        {
            Ranges(v);
            yield return Until(() => v != null && v.loaded && !v.packed && v.rootPart != null && v.rootPart.started && v.parts.All(p => p.rb != null && !p.rb.isKinematic), 60, what + " to unpack");
            foreach (Part p in v.parts) foreach (PartResource r in p.Resources) r.amount = r.maxAmount;
            v.OnFlyByWire += s => { if (v == _craft) { s.mainThrottle = _throttle; s.pitch = _pitch; } };
        }
        private float _pitch;

        private IEnumerator Spawn(string name, VesselType type, double ahead, ConfigNode[] parts, Action<Vessel> got)
        {
            Vessel v = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode(name, type, Ahead(ahead), 0, parts)).vesselRef;
            yield return Unpacked(v, name);
            got(v);
        }

        private Vector3 World(Vector3 local) => _rock.transform.TransformPoint(local);
        private Vector3 WorldDir(Vector3 local) => _rock.transform.TransformDirection(local);

        /// <summary>Moves a whole vessel so that its root is at an asteroid-local place, moving with the rock plus a velocity.</summary>
        private void Place(Vessel v, Vector3 local, Vector3 localUp, Vector3 localVelocity)
        {
            Transform root = v.rootPart.transform;
            Vector3 pos = World(local);
            Quaternion turn = Quaternion.FromToRotation(root.up, WorldDir(localUp));
            Vector3 old = root.position;
            Quaternion oldRot = root.rotation;
            foreach (Part p in v.parts)
            {
                if (p.rb == null) continue;
                Vector3 np = pos + turn * (p.transform.position - old);
                Quaternion nr = turn * p.transform.rotation;
                p.transform.SetPositionAndRotation(np, nr);
                p.rb.position = np; p.rb.rotation = nr;
                p.rb.velocity = _rock.rb.GetPointVelocity(pos) + WorldDir(localVelocity);
                p.rb.angularVelocity = Vector3.zero;
            }
            Physics.SyncTransforms();
            v.IgnoreGForces(20);
        }

        private void StillRock() { _rock.rb.angularVelocity = Vector3.zero; }

        private void Throttle(float t)
        {
            _throttle = t;
            foreach (Part p in _craft.parts)
                foreach (ModuleEngines e in p.FindModulesImplementing<ModuleEngines>()) if (t > 0 && !e.EngineIgnited) e.Activate();
        }

        private float Thrust() => _craft.parts.SelectMany(p => p.FindModulesImplementing<ModuleEngines>()).Sum(e => e.finalThrust);

        // ---- measuring ----

        /// <summary>Records one vessel against the asteroid, every physics step.</summary>
        [DefaultExecutionOrder(10000)]
        private sealed class Tracker : MonoBehaviour
        {
            public Part Rock, Part;
            public Vessel Vessel;
            public int Steps, ContactSteps, LostRun, LostMax, Kinematic;
            public double MaxStep, MaxDv, MaxSpeed, MaxField = -99, MaxMove, MinField = 99;
            public Vector3 First, LastLocal, Velocity;
            public bool Contact;
            public int PartCount;
            public DensityField Field;
            public readonly List<double> StepDv = new List<double>();
            private bool _have;
            private Vector3 _lastVel;

            public void Clear()
            {
                Steps = ContactSteps = LostRun = LostMax = Kinematic = 0;
                MaxStep = MaxDv = MaxSpeed = MaxMove = 0; MaxField = -99; MinField = 99; _have = false;
                StepDv.Clear();
                if (Vessel != null) PartCount = Vessel.parts.Count;
            }

            public static Tracker On(Vessel v, Part rock, DensityField field)
            {
                var t = new GameObject("tracker").AddComponent<Tracker>();
                t.Vessel = v; t.Part = v.rootPart; t.Rock = rock; t.Field = field;
                foreach (Part p in v.parts) { var c = p.gameObject.GetComponent<ContactProbe>() ?? p.gameObject.AddComponent<ContactProbe>(); c.Owner = t; }
                t.Clear();
                return t;
            }

            private void FixedUpdate()
            {
                if (Part == null || Part.rb == null || Rock == null || Rock.rb == null) return;
                if (Part.rb.isKinematic || Rock.rb.isKinematic) { Kinematic++; _have = false; Contact = false; return; }
                Vector3 world = Part.transform.TransformPoint(Part.rb.centerOfMass);
                Vector3 local = Rock.transform.InverseTransformPoint(world);
                Velocity = Rock.transform.InverseTransformDirection(Part.rb.velocity - Rock.rb.velocity
                    - Vector3.Cross(Rock.rb.angularVelocity, world - Rock.transform.TransformPoint(Rock.rb.centerOfMass)));
                Steps++;
                if (Contact) { ContactSteps++; LostRun = 0; } else LostMax = Math.Max(LostMax, ++LostRun);
                Contact = false;
                if (_have)
                {
                    MaxStep = Math.Max(MaxStep, (local - LastLocal).magnitude);
                    double dv = (Velocity - _lastVel).magnitude;
                    MaxDv = Math.Max(MaxDv, dv);
                    StepDv.Add(dv);
                    MaxMove = Math.Max(MaxMove, (local - First).magnitude);
                }
                else First = local;
                MaxSpeed = Math.Max(MaxSpeed, Velocity.magnitude);
                if (Field != null)
                {
                    double f = Field.Evaluate(SpikeColliders.D(local));
                    MaxField = Math.Max(MaxField, f); MinField = Math.Min(MinField, f);
                }
                LastLocal = local; _lastVel = Velocity; _have = true;
            }

            /// <summary>Forgets the last position, for a deliberate move by the test.</summary>
            public void Cut() { _have = false; }

            public string Sum => "steps " + Steps + ", contact " + ContactSteps + ", longest contact gap " + LostMax + " steps, max step move " + F(MaxStep, "F5")
                + " m, max step dv " + F(MaxDv, "F5") + " m/s, max speed " + F(MaxSpeed) + " m/s, moved up to " + F(MaxMove) + " m, parts " + (Vessel == null ? 0 : Vessel.parts.Count) + "/" + PartCount
                + (Kinematic > 0 ? ", kinematic steps " + Kinematic : "");
        }

        private sealed class ContactProbe : MonoBehaviour
        {
            public Tracker Owner;
            private void Hit(Collision c) { if (Owner != null && Owner.Rock != null && c.collider != null && c.collider.transform.IsChildOf(Owner.Rock.transform)) Owner.Contact = true; }
            private void OnCollisionStay(Collision c) => Hit(c);
            private void OnCollisionEnter(Collision c) => Hit(c);
        }

        /// <summary>Runs physics at normal step size, faster than real time where the machine can.</summary>
        private IEnumerator Fast(int steps, Func<string> progress)
        {
            // Not the game's physics warp: the step stays 0.02 s, only more of them run per second.
            Time.timeScale = 4; float old = Time.maximumDeltaTime; Time.maximumDeltaTime = 0.1f;
            float next = Time.realtimeSinceStartup + 15;
            float started = Time.realtimeSinceStartup;
            for (int i = 0; i < steps; i++)
            {
                yield return new WaitForFixedUpdate();
                if (Time.realtimeSinceStartup > next) { next += 15; Trace("  " + _tag + " step " + i + "/" + steps + " " + progress()); }
            }
            Time.timeScale = 1; Time.maximumDeltaTime = old;
            Trace("  " + steps + " steps of " + F(Time.fixedDeltaTime, "F3") + " s took " + F(Time.realtimeSinceStartup - started, "F0") + " s");
        }

        // ---- set-up ----

        protected override IEnumerator Run()
        {
            SpikeColliders.Log = Trace;
            CheatOptions.InfinitePropellant = true;
            CheatOptions.InfiniteElectricity = true;
            yield return EnterFlight("hold craft", () => Stack("probeCoreHex_v2", "up:trussPiece1x", "fuelTankSmallFlat", "microEngine_v2"));
            Check(GoldenShape.Hash() == GoldenShape.Expected, "Core builds the unit tests' golden shape bit for bit (" + GoldenShape.Hash() + ")");
            AdapterCheck();
            yield return BakeQuestion();
            _craft = FlightGlobals.ActiveVessel;
            yield return Unpacked(_craft, "craft");
            Check(_craft.parts.Count == 4, "hold craft has its 4 parts, mass " + F(_craft.GetTotalMass()) + " t");
            yield return Spawn("observer", VesselType.Probe, -150, Stack("probeCoreOcto2_v2"), v => _observer = v);
            yield return Spawn("impactor", VesselType.Probe, -100, Stack("trussPiece1x"), v => _impactor = v);
            if (Want("silhouette")) yield return Guarded(Silhouettes(), "silhouette");
            foreach (char c in Candidates)
            {
                _tag = c.ToString();
                yield return Guarded(Candidate(c == 'B'), "candidate " + c);
                _throttle = 0;
                Time.timeScale = 1;
                TimeWarp.SetRate(0, true);
                if (_col != null) { _col.Remove(); _col = null; }
                if (_ast != null && _ast != FlightGlobals.ActiveVessel) _ast.Die();
                yield return Steps(50);
            }
            _done = true;
        }

        private void AdapterCheck()
        {
            ConfigNode n = ConfigNode.Parse("name = fromConfig\nOP\n{\n type = ellipsoid\n size = 0.8-1.2, 0.7-1.0, 1.0\n}\nOP\n{\n type = noise\n kind = ridged\n amplitude = 0.05-0.15\n wavelength = 0.5\n}\n");
            n.name = ShapeRecipe.NodeName;
            Shape s = ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n)).Build(new ShapeContext { Radius = 10, Seed = 5 });
            Shape again = ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(ConfigNodeAdapter.ToConfigNode(s.Resolved))).Build(new ShapeContext { Radius = 10, Seed = 5 });
            var p = new Double3(7, 3, 2);
            Check(s.Evaluate(p) == again.Evaluate(p), "recipe read from a ConfigNode, and its resolved form gives the same density (" + F(s.Evaluate(p), "R") + ")");
        }

        /// <summary>Does BakeMesh off the main thread do the work, and what does the int overload do where EntityId exists?</summary>
        private IEnumerator BakeQuestion()
        {
            _tag = "bake";
            Data("route", PhysicsCompat.BakeRoute);
            var field = new DensityField(ShapeRecipe.Parse(Noisy("bakeTest", 60)).Build(new ShapeContext { Radius = 60, Seed = 1 }), 0.5);
            var surfaces = new List<ChunkMesh>();
            var nets = new SurfaceNets();
            ChunkCoord c0 = field.ChunkAt(new Double3(60, 0, 0));
            for (int y = -8; y <= 8 && surfaces.Count < 120; y++) for (int z = -8; z <= 8; z++) for (int x = -3; x <= 1; x++)
            {
                ChunkMesh m = nets.Build(field, new ChunkCoord(c0.X + x, y, z));
                if (m != null && m.Triangles.Length > 300) surfaces.Add(m);
            }
            string result = "";
            double[] avg = new double[3];
            for (int mode = 0; mode < 3; mode++) // 0 none, 1 our route off-thread, 2 int overload
            {
                var meshes = new List<Mesh>();
                foreach (ChunkMesh s in surfaces.Skip(mode * 40).Take(40))
                {
                    var v = new Vector3[s.VertexCount];
                    for (int i = 0; i < v.Length; i++) v[i] = new Vector3(s.Local(3 * i), s.Local(3 * i + 1), s.Local(3 * i + 2));
                    meshes.Add(new Mesh { vertices = v, triangles = s.Triangles });
                }
                double bake = 0;
                string error = "";
                if (mode == 1)
                {
                    object[] ids = meshes.Select(PhysicsCompat.Id).ToArray();
                    bool done = false;
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        var w = Stopwatch.StartNew();
                        try { foreach (object id in ids) PhysicsCompat.BakeMesh(id, false); } catch (Exception e) { error = e.InnerException == null ? e.Message : e.InnerException.Message; }
                        bake = w.Elapsed.TotalMilliseconds; done = true;
                    });
                    yield return Until(() => done, 20, "bake");
                }
                else if (mode == 2)
                {
                    var w = Stopwatch.StartNew();
                    try { foreach (Mesh m in meshes) PhysicsCompat.IntBake.Invoke(null, new object[] { m.GetInstanceID(), false }); }
                    catch (Exception e) { error = e.InnerException == null ? e.Message : e.InnerException.Message; }
                    bake = w.Elapsed.TotalMilliseconds;
                }
                var go = new GameObject("bake test");
                go.transform.position = new Vector3(0, 0, 30000);
                var assign = Stopwatch.StartNew();
                foreach (Mesh m in meshes) go.AddComponent<MeshCollider>().sharedMesh = m;
                avg[mode] = assign.Elapsed.TotalMilliseconds / meshes.Count;
                result += (mode == 0 ? "no bake" : mode == 1 ? "off-thread " + PhysicsCompat.BakeRoute : "int overload with GetInstanceID") + ": bake " + F(bake / meshes.Count, "F3")
                    + " ms, then assign " + F(avg[mode], "F3") + " ms per chunk" + (error == "" ? "" : " (" + error + ")") + "; ";
                Destroy(go);
                foreach (Mesh m in meshes) Destroy(m);
                yield return null;
            }
            Data("result", result);
            Check(avg[1] < avg[0] * 0.5, "off-thread bake by the " + PhysicsCompat.BakeRoute + " route is used by the collider (assign " + F(avg[1], "F3") + " ms against " + F(avg[0], "F3") + " ms unbaked)");
            Trace("NOTE int overload with GetInstanceID " + (avg[2] < avg[0] * 0.5 ? "is used by the collider" : "bakes nothing the collider uses") + " (assign " + F(avg[2], "F3") + " ms)");
        }

        private static ShapeNode Noisy(string name, double radius) => new ShapeNode(ShapeRecipe.NodeName).Add("name", name)
            .Add(new ShapeNode("OP").Add("type", "sphere"))
            .Add(new ShapeNode("OP").Add("type", "noise").Add("amplitude", "2m").Add("wavelength", "25m").Add("octaves", "3"));

        private IEnumerator SpawnRock(UntrackedObjectClass c, int seed, double ahead)
        {
            _ast = SpawnAsteroid("rock " + c, c, seed, ahead);
            Ranges(_ast);
            yield return Until(() => _ast.loaded && !_ast.packed && _ast.rootPart != null && _ast.rootPart.started && _ast.rootPart.GetComponentInChildren<PAsteroid>() != null
                && _ast.rootPart.rb != null && !_ast.rootPart.rb.isKinematic, 60, "asteroid to unpack");
            yield return new WaitForSecondsRealtime(4); // its collider coroutine
            _rock = _ast.rootPart;
        }

        private Mesh StockMesh() => _rock.GetComponentInChildren<PAsteroid>().VisualRenderer.GetComponent<MeshFilter>().sharedMesh;

        private static HeightField Bake(Mesh m)
        {
            Vector3[] v = m.vertices;
            var xyz = new double[v.Length * 3];
            for (int i = 0; i < v.Length; i++) { xyz[3 * i] = v[i].x; xyz[3 * i + 1] = v[i].y; xyz[3 * i + 2] = v[i].z; }
            return HeightField.FromMesh(xyz, m.triangles, 128);
        }

        private Shape StockShape(Mesh m)
        {
            HeightField h = Bake(m);
            return ShapeRecipe.Default.Build(new ShapeContext { Radius = m.vertices.Average(x => x.magnitude), Seed = Seed, Stock = () => h });
        }

        // ---- stock shape comparison ----

        private IEnumerator Silhouettes()
        {
            foreach (var c in new[] { UntrackedObjectClass.A, UntrackedObjectClass.C, UntrackedObjectClass.E, UntrackedObjectClass.F })
            {
                _tag = "shape " + c;
                yield return SpawnRock(c, 20010 + (int)c, 600);
                Mesh m = StockMesh();
                var w = Stopwatch.StartNew();
                Shape shape = StockShape(m);
                double bake = w.Elapsed.TotalMilliseconds;
                float high = m.vertices.Max(v => v.magnitude);
                foreach (double voxel in c == UntrackedObjectClass.A ? new[] { 0.25, 0.5 } : new[] { 0.25, 0.5, 1 })
                {
                    string line = null;
                    Exception error = null;
                    Vector3[] mv = m.vertices; int[] mt = m.triangles;
                    var t = new Thread(() => { try { line = Compare(shape, voxel, mv, mt, high); } catch (Exception e) { error = e; } });
                    t.Start();
                    float next = Time.realtimeSinceStartup + 15;
                    while (t.IsAlive) { if (Time.realtimeSinceStartup > next) { next += 15; Trace("  comparing " + c + " at " + voxel); } yield return null; }
                    if (error != null) throw error;
                    Data("voxel " + S(voxel), line + ", height bake " + F(bake, "F0") + " ms");
                    Check(double.Parse(line.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture) < Math.Max(voxel, high * 0.04), c + " at " + S(voxel) + " m: largest deviation from the stock mesh is under a voxel or 4 % of its radius (" + line + ")");
                }
                _ast.Die();
                yield return Steps(20);
            }
        }

        // Both ways: our vertices to stock's surface, stock's vertices and triangle centres to ours.
        private static string Compare(Shape shape, double voxel, Vector3[] mv, int[] mt, float high)
        {
            var f = new DensityField(shape, voxel);
            var nets = new SurfaceNets();
            int n = (int)Math.Ceiling(high / f.ChunkSize) + 1, chunks = 0, tris = 0;
            var ours = new List<Vector3>();
            var ourTris = new List<int>();
            var w = Stopwatch.StartNew();
            ulong hash = 0;
            for (int z = -n; z < n; z++) for (int y = -n; y < n; y++) for (int x = -n; x < n; x++)
            {
                ChunkMesh m = nets.Build(f, new ChunkCoord(x, y, z));
                if (m == null) continue;
                chunks++; tris += m.Triangles.Length / 3;
                hash = unchecked(hash * 31 + m.Hash());
                int b = ours.Count;
                for (int i = 0; i < m.VertexCount; i++)
                    ours.Add(new Vector3((float)(x * f.ChunkSize + m.Local(3 * i)), (float)(y * f.ChunkSize + m.Local(3 * i + 1)), (float)(z * f.ChunkSize + m.Local(3 * i + 2))));
                foreach (int t in m.Triangles) ourTris.Add(b + t);
            }
            double ms = w.Elapsed.TotalMilliseconds, max = 0, sum = 0;
            int count = 0;
            void Probe(Vector3 p, Vector3[] v, int[] t)
            {
                float best = float.MaxValue;
                for (int i = 0; i < t.Length; i += 3)
                {
                    Vector3 a = v[t[i]];
                    if ((a - p).sqrMagnitude > 144) continue; // no triangle here is longer than 12 m less the result
                    best = Math.Min(best, (Closest(p, a, v[t[i + 1]], v[t[i + 2]]) - p).sqrMagnitude);
                }
                double d = Math.Sqrt(best);
                max = Math.Max(max, d); sum += d; count++;
            }
            int skip = Math.Max(1, ours.Count / 3000);
            for (int i = 0; i < ours.Count; i += skip) Probe(ours[i], mv, mt);
            Vector3[] oa = ours.ToArray(); int[] ot = ourTris.ToArray();
            int tskip = Math.Max(1, mt.Length / 3 / 500);
            for (int i = 0; i < mt.Length; i += 3 * tskip) { Probe(mv[mt[i]], oa, ot); Probe((mv[mt[i]] + mv[mt[i + 1]] + mv[mt[i + 2]]) / 3, oa, ot); }
            return "max " + F(max, "F3") + " m, mean " + F(sum / count, "F3") + " m over " + count + " points, stock radius " + F(high, "F1") + " m, " + chunks + " chunks, " + tris + " triangles, "
                + F(ms / chunks, "F2") + " ms per chunk, mesh hash " + hash;
        }

        private static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
            float k = 1 / (va + vb + vc);
            return a + ab * (vb * k) + ac * (vc * k);
        }

        // ---- one candidate ----

        private DensityField Carve(Shape s, double voxel, Vector3 at)
        {
            var f = new DensityField(s, voxel);
            f.Dig(new DigCapsule(SpikeColliders.D(at + new Vector3(-5, 0, 0)), SpikeColliders.D(at + new Vector3(5, 0, 0)), 5)); // a closed chamber
            f.Dig(new DigCapsule(SpikeColliders.D(at), SpikeColliders.D(at + new Vector3(0, 11, 0)), 2.5));                      // a dead-end gallery off it
            return f;
        }

        /// <summary>A new hold craft if the last check broke the old one, so that checks don't depend on each other.</summary>
        private IEnumerator WholeCraft()
        {
            if (_craft != null && _craft.parts.Count == 4) yield break;
            Trace("NOTE the hold craft has " + (_craft == null ? 0 : _craft.parts.Count) + " parts; replaced by a new one");
            Vessel old = _craft, fresh = null;
            yield return Spawn("hold craft", VesselType.Probe, -60, Stack("probeCoreHex_v2", "up:trussPiece1x", "fuelTankSmallFlat", "microEngine_v2"), v => fresh = v);
            _craft = fresh;
            FlightGlobals.ForceSetActiveVessel(fresh);
            yield return Steps(50);
            foreach (Vessel v in FlightGlobals.VesselsLoaded.ToList()) // and its debris
                if (v == old || (v != _craft && v != _ast && v != _observer && v != _impactor && !v.isEVA)) v.Die();
            yield return Steps(20);
        }

        private IEnumerator Candidate(bool convex)
        {
            Trace("=== candidate " + _tag + " ===");
            yield return SpawnRock(UntrackedObjectClass.F, Seed, 120);
            Collider template = _rock.GetComponentInChildren<PAsteroid>().GetComponentsInChildren<MeshCollider>(true).First();
            Data("asteroid", "mass " + F(_rock.mass, "F1") + " t, inertia " + _rock.rb.inertiaTensor.ToString("F0") + ", com " + _rock.rb.centerOfMass.ToString("F3") + ", layer " + template.gameObject.layer
                + ", stock colliders " + _rock.GetComponentsInChildren<MeshCollider>().Length);
            Shape shape = StockShape(StockMesh());
            foreach (Collider c in _rock.GetComponentsInChildren<Collider>(true)) c.enabled = false;
            _chamber = Vector3.zero; _parking = new Vector3(0, 80, 0);
            DensityField field = Carve(shape, Voxel, _chamber);
            Data("field", "edited chunks " + field.EditedChunkCount);
            _col = _rock.gameObject.AddComponent<SpikeColliders>();
            if (Range > 0 && convex) { _col.LoadRange = Range; _col.KeepRange = Range * 1.5f; }
            _col.Setup(_rock, field, convex, template);
            StillRock();
            yield return Steps(20);
            Place(_craft, new Vector3(4, 0, 0), Vector3.right, Vector3.zero);
            yield return Costs(field);
            if (Want("raycast")) RayCheck(_tag + ": ");
            if (Want("hold")) { yield return Guarded(Hold(15000, "hold", true), "hold"); }
            if (Want("impact")) { yield return Guarded(Impacts("impact"), "impact"); }
            if (Want("momentum")) { yield return Guarded(MomentumCheck(), "momentum"); }
            if (Want("kerbal")) { yield return Guarded(Kerbal(15000), "kerbal"); }
            if (Want("claw")) { yield return Guarded(Claw(), "claw"); }
            if (Want("large")) { yield return Guarded(Large(convex, template), "large"); }
        }

        private void Park(Vessel v, float y) { if (v != null && v.rootPart != null) Place(v, _parking + new Vector3(0, 0, y), Vector3.up, Vector3.zero); }

        private IEnumerator Costs(DensityField field)
        {
            yield return new WaitForSecondsRealtime(3);
            double ms = 0, worst = 0;
            foreach (double d in _col.AssignMs) { ms += d; worst = Math.Max(worst, d); }
            Func<List<double>, string> sum = l => { lock (l) return l.Count == 0 ? "none" : "mean " + F(l.Average(), "F2") + " max " + F(l.Max(), "F2") + " ms (" + l.Count + ")"; };
            Data("chunks with colliders", _col.Chunks + ", colliders " + _col.ColliderCount + ", triangles " + _col.Triangles + ", mesh data " + F(_col.MeshBytes / 1048576.0, "F2") + " MB");
            Data("time", "sample+mesh off-thread " + sum(_col.MeshMs) + "; bake off-thread " + sum(_col.BakeMs) + "; attach main thread " + sum(_col.AssignMs) + "; whole chunk synchronous on main thread " + sum(_col.SyncMs));
            // the same chunks with everything on the main thread
            var one = new List<double>();
            foreach (ChunkCoord c in _col.Loaded.Take(20).ToList()) { var w = Stopwatch.StartNew(); _col.Rebuild(c, field); one.Add(w.Elapsed.TotalMilliseconds); }
            Data("rebuild on main thread", sum(one));
            Data("memory before dropping colliders", Memory());
            _col.StreamMs = 0; _col.StreamSteps = 0; _col.StreamMsMax = 0;
            double with = 0; yield return FrameTime(v => with = v);
            Data("streaming per physics step", "mean " + F(_col.StreamMs / Math.Max(1, _col.StreamSteps), "F3") + " ms, max " + F(_col.StreamMsMax, "F2") + " ms");
            _col.Streaming = false; _col.SetEnabled(false);
            double without = 0; yield return FrameTime(v => without = v);
            _col.UnloadAll();
            yield return new WaitForSecondsRealtime(2);
            Data("memory without colliders", Memory());
            _col.Streaming = true;
            Data("frame", "with colliders " + F(with, "F2") + " ms, disabled " + F(without, "F2") + " ms");
            yield return new WaitForSecondsRealtime(3);
            Data("inertia", _rock.rb.inertiaTensor.ToString("F0") + ", com " + _rock.rb.centerOfMass.ToString("F3"));
        }

        private static string Memory() { GC.Collect(); return "managed " + F(GC.GetTotalMemory(true) / 1048576.0, "F1") + " MB, Unity allocated " + F(UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / 1048576.0, "F1") + " MB"; }

        private static IEnumerator FrameTime(Action<double> got)
        {
            int f = Time.frameCount; float t = Time.realtimeSinceStartup;
            yield return new WaitForSecondsRealtime(4);
            got((Time.realtimeSinceStartup - t) * 1000.0 / Math.Max(1, Time.frameCount - f));
        }

        private bool RayCheck(string prefix)
        {
            int hit = 0, right = 0, up = 0;
            var rng = new Rng(4);
            for (int i = 0; i < 200; i++)
            {
                Double3 d = rng.Direction();
                RaycastHit h;
                Vector3 dir = WorldDir(SpikeColliders.V(d));
                RaycastHit[] all = Physics.RaycastAll(World(_chamber), dir, 40, 1 << 0);
                h = all.Where(x => x.collider.transform.IsChildOf(_rock.transform)).OrderBy(x => x.distance).FirstOrDefault();
                if (h.collider == null) continue;
                hit++;
                if (h.collider.GetComponentInParent<Part>() == _rock && h.collider.GetComponentInParent<ModuleAsteroid>() != null) right++;
                if (FlightGlobals.GetPartUpwardsCached(h.transform.gameObject) == _rock) up++; // what the claw does
            }
            return Check(hit == 200 && right == 200 && up == 200, prefix + "raycasts from inside: " + hit + "/200 hit, " + right + " find the part and ModuleAsteroid through parents, " + up + " through the claw's lookup");
        }

        private Vector3 Wall(Vector3 localDir)
        {
            RaycastHit h = Physics.RaycastAll(World(_chamber), WorldDir(localDir), 60, 1 << 0).Where(x => x.collider.transform.IsChildOf(_rock.transform)).OrderBy(x => x.distance).First();
            return _rock.transform.InverseTransformPoint(h.point);
        }

        // ---- craft held by thrust, and everything done to it meanwhile ----

        private IEnumerator Hold(int steps, string name, bool events)
        {
            yield return WholeCraft();
            StillRock();
            Throttle(0);
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            Vector3 wall = Wall(Vector3.right);
            Place(_craft, wall + new Vector3(-1.6f, 0, 0), Vector3.right, Vector3.zero);
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            Tracker t = Tracker.On(_craft, _rock, _col.Field);
            Throttle(1);
            yield return Steps(1500);
            Check(Thrust() > 1 && _craft.parts.Count == 4 && _craft != _ast && _craft.parts.All(p => p.vessel == _craft), _tag + " " + name + ": thrusting " + F(Thrust(), "F2") + " kN on " + F(_craft.GetTotalMass(), "F2") + " t, still its own vessel");
            Data(name + " settled", t.Sum);
            t.Clear();
            yield return Fast(steps, () => t.Sum);
            double baseStep = t.MaxStep, baseDv = t.MaxDv;
            Check(t.Steps >= steps - 5 && t.Kinematic == 0 && t.MaxMove < 0.1 && t.MaxSpeed < 0.1 && t.ContactSteps > t.Steps * 0.95 && t.PartCount == _craft.parts.Count && Thrust() > 1,
                _tag + " " + name + ": held by thrust for " + F(t.Steps * 0.02, "F0") + " s: " + t.Sum);
            Vector3 vel = _ast.rootPart.rb.velocity;
            if (!events) { yield return HoldControls(t, name, baseStep, baseDv); Destroy(t.gameObject); yield break; }

            // noise in windows as long as the events'
            var noiseStep = new List<double>(); var noiseDv = new List<double>(); int noiseGap = 0;
            for (int i = 0; i < 12; i++)
            {
                t.Clear(); yield return Steps(150);
                noiseStep.Add(t.MaxStep); noiseDv.Add(t.MaxDv); noiseGap = Math.Max(noiseGap, t.LostMax);
            }
            double limStep = Math.Max(noiseStep.Max(), baseStep) * 1.25 + 5e-5, limDv = Math.Max(noiseDv.Max(), baseDv) * 1.25 + 5e-4;
            Data("resting noise", "max step move " + F(Math.Max(noiseStep.Max(), baseStep), "F5") + " m, max step dv " + F(Math.Max(noiseDv.Max(), baseDv), "F5") + " m/s, longest contact gap " + noiseGap
                + " -> limits " + F(limStep, "F5") + " m, " + F(limDv, "F5") + " m/s");
            Func<bool> calm = () => t.MaxStep <= limStep && t.MaxDv <= limDv && t.MaxMove < 0.05 && t.PartCount == _craft.parts.Count;

            // (a) camera and active vessel
            int chunks = _col.Chunks;
            t.Clear();
            FlightCamera.fetch.SetDistance(5000);
            yield return Steps(150);
            Check(calm(), _tag + " camera 5 km away: " + t.Sum);
            ulong before = LoadedHash();
            t.Clear();
            FlightGlobals.ForceSetActiveVessel(_observer);
            yield return Steps(400);
            string atSwitch = t.Sum; double swStep = t.MaxStep, swDv = t.MaxDv; bool steady = t.MaxMove < 0.05;
            t.Clear(); // the noise of resting this far from the origin, where positions are coarser
            yield return Steps(1500);
            Data("resting noise while not active", t.Sum + ", " + F(_craft.transform.position.magnitude, "F0") + " m from the origin, SAS " + _craft.ActionGroups[KSPActionGroup.SAS]);
            Check(steady && swStep <= Math.Max(limStep, t.MaxStep * 1.25 + 5e-5) && swDv <= Math.Max(limDv, t.MaxDv * 1.25 + 5e-4) && t.PartCount == _craft.parts.Count && FlightGlobals.ActiveVessel == _observer && Thrust() > 1, _tag + " switched to the observer " + F((_observer.transform.position - _craft.transform.position).magnitude, "F0") + " m away: " + atSwitch);
            Check(LoadedHash() == before && _col.Chunks >= 1, _tag + " colliders around the craft are unchanged by camera and switch (" + chunks + " -> " + _col.Chunks + " chunks)");
            t.Clear();
            FlightGlobals.ForceSetActiveVessel(_craft);
            Trace("NOTE after switching back: SAS " + _craft.ActionGroups[KSPActionGroup.SAS] + ", asteroid turning at " + F(_rock.rb.angularVelocity.magnitude, "F6") + " rad/s");
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            yield return Steps(400);
            Check(calm() && FlightGlobals.ActiveVessel == _craft && Thrust() > 1, _tag + " switched back: " + t.Sum);
            FlightCamera.fetch.SetDistance(20);

            // floating origin
            Vector3 shiftFrom = _craft.rootPart.transform.position;
            t.Clear();
            FloatingOrigin.SetOffset(_craft.transform.position + new Vector3(300, -200, 100));
            float moved = (_craft.rootPart.transform.position - shiftFrom).magnitude;
            yield return Steps(150);
            Check(calm() && moved > 300, _tag + " floating origin shifted by " + F(moved, "F0") + " m: " + t.Sum);

            // (b) rebuild under the craft, then unload and reload neighbours
            Double3 nose = SpikeColliders.D(wall);
            List<ChunkCoord> all = _col.Loaded.ToList();
            List<ChunkCoord> near = all.Where(c => Touches(c, nose, 2)).ToList(), others = all.Where(c => !Touches(c, nose, 2) && Touches(c, nose, 14)).ToList();
            before = LoadedHash();
            t.Clear();
            foreach (ChunkCoord c in near) _col.Rebuild(c, _col.Field);
            yield return Steps(150);
            Check(calm() && LoadedHash() == before, _tag + " identical rebuild of the " + near.Count + " chunks in contact: " + t.Sum);
            t.Clear();
            foreach (ChunkCoord c in others) _col.Unload(c);
            yield return Steps(3);
            int left = _col.Chunks;
            yield return Steps(150);
            Check(calm() && LoadedHash() == before, _tag + " " + others.Count + " neighbouring chunks unloaded and reloaded identically: " + t.Sum);

            // control: half resolution must be noticed
            t.Clear();
            DensityField half = Carve(_col.Field.Shape, Voxel * 2, _chamber);
            foreach (ChunkCoord c in all) _col.Unload(c);
            _col.Streaming = false;
            DensityField full = _col.Field;
            _col.Field = half;
            ChunkCoord hc = half.ChunkAt(nose);
            for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) _col.Rebuild(new ChunkCoord(hc.X + x, hc.Y + y, hc.Z + z), half);
            yield return Steps(150);
            Check(!calm(), _tag + " control, half-resolution collider swapped in, is detected: " + t.Sum);
            _col.UnloadAll();
            _col.Field = full; _col.Streaming = true;
            Place(_craft, wall + new Vector3(-1.6f, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(750);

            // game warps
            t.Clear();
            TimeWarp.fetch.Mode = TimeWarp.Modes.LOW;
            GameSettings.SHOW_PWARP_WARNING = false;
            for (int i = 1; i <= 3; i++)
            {
                TimeWarp.SetRate(i, true, false);
                yield return Steps(150);
                Data("physics warp", Time.timeScale + "x, step " + F(Time.fixedDeltaTime, "F3") + " s: " + t.Sum);
            }
            float step = Time.fixedDeltaTime;
            TimeWarp.SetRate(0, true, false);
            yield return Steps(100);
            Check(t.MaxMove < 0.15 && t.MaxSpeed < 0.5 && t.PartCount == _craft.parts.Count && step > 0.05f, _tag + " physics warp to 4x and back (step up to " + F(step, "F2") + " s): " + t.Sum);

            // warp on rails, engine off
            Throttle(0);
            yield return Steps(100);
            Vector3 was = t.LastLocal;
            t.Clear();
            TimeWarp.fetch.Mode = TimeWarp.Modes.HIGH;
            TimeWarp.SetRate(2, true, false);
            double ut = Planetarium.GetUniversalTime();
            yield return new WaitForSecondsRealtime(3);
            bool packed = _craft.packed && _ast.packed;
            TimeWarp.SetRate(0, true, false);
            yield return Until(() => !_craft.packed && !_ast.packed, 30, "end of warp");
            ut = Planetarium.GetUniversalTime() - ut;
            yield return Steps(10);
            Vector3 offset = t.LastLocal - was;
            double speed = t.MaxSpeed;
            yield return Steps(200);
            Check(packed && ut > 10 && t.MaxSpeed < 0.5 && t.PartCount == _craft.parts.Count && t.MaxField < 0.1,
                _tag + " warp on rails for " + F(ut, "F0") + " s: position after " + F(offset.magnitude, "F3") + " m from before, speed on return up to " + F(speed) + " m/s, " + t.Sum + ", deepest field value " + F(t.MaxField, "F2"));
            Throttle(1);
            StillRock();
            yield return Steps(750);
            t.Clear();
            yield return Steps(150);
            Check(t.ContactSteps > 100 && t.MaxSpeed < 0.1, _tag + " contact again after the warp: " + t.Sum);
            yield return HoldControls(t, name, baseStep, baseDv);
            Destroy(t.gameObject);
        }

        private IEnumerator HoldControls(Tracker t, string name, double baseStep, double baseDv)
        {
            t.Clear();
            _col.Streaming = false; _col.SetEnabled(false);
            yield return Steps(250);
            Check(t.MaxMove > 2, _tag + " " + name + " control, colliders disabled: the craft goes through the wall: " + t.Sum + ", field " + F(t.MaxField, "F2"));
            Throttle(0);
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            _col.SetEnabled(true); _col.Streaming = true;
            yield return Steps(10);
        }

        private bool Touches(ChunkCoord c, Double3 p, double r)
        {
            double s = _col.Field.ChunkSize;
            double dx = Math.Max(0, Math.Max(c.X * s - p.X, p.X - (c.X + 1) * s)), dy = Math.Max(0, Math.Max(c.Y * s - p.Y, p.Y - (c.Y + 1) * s)), dz = Math.Max(0, Math.Max(c.Z * s - p.Z, p.Z - (c.Z + 1) * s));
            return dx * dx + dy * dy + dz * dz < r * r;
        }

        /// <summary>Hash of the colliders near the craft, in a fixed order.</summary>
        private ulong LoadedHash()
        {
            ulong h = 0;
            Double3 p = SpikeColliders.D(_rock.transform.InverseTransformPoint(_craft.rootPart.transform.position));
            foreach (ChunkCoord c in _col.Loaded.Where(c => Touches(c, p, 14)).OrderBy(c => c.X).ThenBy(c => c.Y).ThenBy(c => c.Z)) h = unchecked(h * 31 + _col.Surface(c).Hash());
            return h;
        }

        // ---- impact ----

        private IEnumerator Impacts(string name)
        {
            yield return WholeCraft();
            Throttle(0);
            StillRock();
            Park(_craft, 30);
            foreach (Vessel v in new[] { _impactor, _craft })
            {
                bool single = v == _impactor;
                if (!single) Park(_impactor, 40);
                Place(v, _chamber + new Vector3(-2, 0, 0), Vector3.right, Vector3.zero);
                yield return Steps(60); // colliders load, as they would on the way in
                Vector3 wall = Wall(Vector3.right);
                Tracker t = Tracker.On(v, _rock, _col.Field);
                int late = _col.Late;
                Place(v, _chamber + new Vector3(-2, 0, 0), Vector3.right, new Vector3(10, 0, 0));
                yield return Steps(4);
                float vin = t.Velocity.magnitude;
                double worstOut = 0, furthest = -99; bool touched = false;
                for (int i = 0; i < 150; i++)
                {
                    bool c = t.Contact;
                    yield return Steps(1);
                    touched |= c;
                    if (touched) worstOut = Math.Max(worstOut, t.Velocity.magnitude);
                    furthest = Math.Max(furthest, t.LastLocal.x);
                    if (v == null || v.rootPart == null) break;
                }
                yield return Steps(300);
                Check(v != null && Math.Abs(vin - 10) < 0.2 && touched && furthest < wall.x && t.MaxField < 0 && worstOut <= 10.2 && _col.Late == late,
                    _tag + " " + name + (single ? " (one part)" : " (4-part craft)") + " at " + F(vin, "F2") + " m/s: wall at " + F(wall.x, "F2") + " m, furthest centre " + F(furthest, "F2") + " m, deepest field value "
                    + F(t.MaxField, "F2") + " m, fastest after contact " + F(worstOut, "F2") + " m/s, speed now " + F(t.Velocity.magnitude, "F2") + " m/s, parts " + (v == null ? 0 : v.parts.Count) + "/" + t.PartCount);
                Destroy(t.gameObject);
            }
            Park(_craft, 30);
            // control
            Place(_impactor, _chamber + new Vector3(-2, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(25);
            _col.Streaming = false; _col.SetEnabled(false);
            Tracker n = Tracker.On(_impactor, _rock, _col.Field);
            Place(_impactor, _chamber + new Vector3(-2, 0, 0), Vector3.right, new Vector3(10, 0, 0));
            yield return Steps(100);
            Check(n.LastLocal.x > _chamber.x + 13 && n.MaxField > 0.4, _tag + " " + name + " control, colliders disabled: passes through to x = " + F(n.LastLocal.x, "F2") + " m, field up to " + F(n.MaxField, "F2"));
            Destroy(n.gameObject);
            Park(_impactor, 40);
            _col.SetEnabled(true); _col.Streaming = true;
        }

        private IEnumerator MomentumCheck()
        {
            // A light asteroid, so that the push is measurable.
            var info = _rock.FindModuleImplementing<ModuleAsteroidInfo>();
            double mass = info.currentMassVal;
            info.currentMassVal = 5;
            yield return Steps(30);
            Throttle(0); Park(_craft, 30);
            foreach (bool on in new[] { true, false })
            {
                if (!on && _col.Convex) continue;
                _col.Momentum = on;
                StillRock();
                Place(_impactor, _chamber + new Vector3(0, 0, 0), Vector3.right, Vector3.zero);
                yield return Steps(25);
                StillRock();
                Place(_impactor, _chamber + new Vector3(0, 0, 0), Vector3.right, new Vector3(10, 0, 0));
                _col.LogImpulses = 12;
                yield return Steps(3);
                Vector3 a0 = _rock.rb.velocity - _observer.rootPart.rb.velocity, i0 = _impactor.rootPart.rb.velocity - _observer.rootPart.rb.velocity;
                yield return Steps(100);
                Vector3 a1 = _rock.rb.velocity - _observer.rootPart.rb.velocity, i1 = _impactor.rootPart.rb.velocity - _observer.rootPart.rb.velocity;
                float gave = (i1 - i0).magnitude * _impactor.rootPart.rb.mass, got = (a1 - a0).magnitude * _rock.rb.mass;
                string line = "asteroid " + F(_rock.rb.mass, "F2") + " t, impactor gave " + F(gave) + " t m/s, asteroid got " + F(got) + " t m/s, ratio " + F(got / gave, "F3");
                if (on) Check(gave > 0.3 && got / gave > 0.85 && got / gave < 1.15, _tag + " momentum: " + line);
                else Check(got / gave < 0.15, _tag + " momentum control, impulses not passed on: " + line);
                Park(_impactor, 40);
            }
            _col.Momentum = true;
            // a steady push: rock and craft must accelerate together
            yield return WholeCraft();
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            StillRock();
            Place(_craft, Wall(Vector3.right) + new Vector3(-1.6f, 0, 0), Vector3.right, Vector3.zero);
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            Throttle(1);
            Tracker pt = Tracker.On(_craft, _rock, _col.Field);
            yield return Steps(250);
            pt.Clear();
            Vector3 p0 = _rock.rb.velocity - _observer.rootPart.rb.velocity;
            yield return Steps(150);
            float acc = (_rock.rb.velocity - _observer.rootPart.rb.velocity - p0).magnitude / 3, want = Thrust() / (_rock.rb.mass + (float)_craft.GetTotalMass());
            Check(acc / want > 0.85 && acc / want < 1.15, _tag + " momentum: steady push of " + F(Thrust(), "F2") + " kN accelerates the 5 t rock at " + F(acc) + " m/s2, expected " + F(want) + ", ratio " + F(acc / want, "F3") + "; " + pt.Sum);
            Destroy(pt.gameObject);
            Throttle(0);
            info.currentMassVal = mass;
            yield return Steps(30);
            StillRock();
        }

        // ---- kerbal ----

        private IEnumerator Kerbal(int steps)
        {
            Throttle(0); Park(_craft, 30); Park(_impactor, 40);
            ProtoCrewMember crew = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            crew.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            string part = crew.gender == ProtoCrewMember.Gender.Female ? "kerbalEVAfemale" : "kerbalEVA";
            Vessel k = null;
            yield return Spawn(crew.name, VesselType.EVA, 60, new[] { ProtoVessel.CreatePartNode(part, NewPartId(), crew) }, v => k = v);
            FlightGlobals.ForceSetActiveVessel(k);
            yield return Steps(150);
            KerbalEVA eva = k.FindPartModuleImplementing<KerbalEVA>();
            Check(k.isEVA && eva != null, _tag + " kerbal on EVA, state " + eva.fsm.currentStateName);
            Vector3 spin = WorldDir(new Vector3(0.3f, 0.2f, 1).normalized) * 0.06f;
            _rock.rb.angularVelocity = spin;
            Place(k, _chamber, Vector3.up, Vector3.zero);
            yield return Steps(25);
            Tracker t = Tracker.On(k, _rock, _col.Field);
            Place(k, _chamber, Vector3.up, new Vector3(0.5f, 0.3f, 0.2f));
            t.Cut();
            int late = _col.Late;
            float turned = 0; int states = 0; string last = "";
            var seen = new HashSet<string>();
            double extent = 0;
            Vector3 lo = Vector3.one * 99, hi = -lo;
            Time.timeScale = 4; Time.maximumDeltaTime = 0.1f;
            float next = Time.realtimeSinceStartup + 15;
            for (int i = 0; i < steps && k != null; i++)
            {
                yield return new WaitForFixedUpdate();
                turned += _rock.rb.angularVelocity.magnitude * Time.fixedDeltaTime;
                lo = Vector3.Min(lo, t.LastLocal); hi = Vector3.Max(hi, t.LastLocal);
                string s = eva.fsm.currentStateName + (eva.isRagdoll ? " ragdoll" : "");
                if (s != last) { last = s; states++; seen.Add(s); }
                if (i % 3000 == 2999 && !eva.isRagdoll) // off the wall again, to show it isn't stuck and to reach another wall
                    k.rootPart.rb.AddForce(WorldDir((_chamber - t.LastLocal).normalized) * 0.6f, ForceMode.VelocityChange);
                if (Time.realtimeSinceStartup > next) { next += 15; Trace("  " + _tag + " kerbal step " + i + " at " + t.LastLocal.ToString("F2") + " " + s + " " + t.Sum); }
            }
            Time.timeScale = 1;
            extent = (hi - lo).magnitude;
            Check(k != null && t.Steps > steps - 20 && t.Kinematic == 0 && t.MaxField < 0.05 && t.MaxSpeed < 2 && t.ContactSteps > 100 && turned > 10 && extent > 5 && _col.Late == late,
                _tag + " kerbal floats inside for " + F(t.Steps * 0.02, "F0") + " s while the asteroid turns " + F(turned * Mathf.Rad2Deg, "F0") + " deg: ranged over " + F(extent, "F1") + " m, " + t.Sum
                + ", deepest field value " + F(t.MaxField, "F2") + " m, states " + string.Join("/", seen.ToArray()) + " (" + states + " changes)");
            // not stuck: pushed off the wall it must leave
            t.Clear();
            Vector3 from = t.LastLocal;
            if (k != null) k.rootPart.rb.AddForce(WorldDir((_chamber - from).normalized) * 0.8f, ForceMode.VelocityChange);
            yield return Steps(150);
            Check(t.MaxMove > 1, _tag + " kerbal pushed off the wall leaves it: " + t.Sum);
            // control
            _col.Streaming = false; _col.SetEnabled(false);
            Place(k, _chamber, Vector3.up, new Vector3(0, 0, 2));
            t.Clear();
            yield return Steps(400);
            Check(t.MaxField > 0.4, _tag + " kerbal control, colliders disabled: drifts into rock, field up to " + F(t.MaxField, "F2"));
            Destroy(t.gameObject);
            FlightGlobals.ForceSetActiveVessel(_craft);
            yield return Steps(50);
            k.Die();
            StillRock();
            _col.SetEnabled(true); _col.Streaming = true;
            yield return Steps(50);
        }

        // ---- claw ----

        private IEnumerator Claw()
        {
            Throttle(0); Park(_impactor, 40); Park(_craft, 30);
            Vessel old = _craft, claw = null;
            yield return Spawn("claw craft", VesselType.Probe, 60, Stack("probeCoreHex_v2", "up:GrapplingDevice", "fuelTankSmallFlat", "microEngine_v2"), v => claw = v);
            ModuleGrappleNode node = claw.FindPartModuleImplementing<ModuleGrappleNode>();
            Part clawPart = node.part;
            clawPart.FindModuleImplementing<ModuleAnimateGeneric>().Toggle();
            FlightGlobals.ForceSetActiveVessel(claw);
            _craft = claw;
            claw.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            yield return new WaitForSecondsRealtime(6);
            StillRock();
            Place(claw, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            Vector3 wall = Wall(Vector3.right);
            Place(claw, wall + new Vector3(-2.2f, 0, 0), Vector3.right, new Vector3(0.4f, 0, 0));
            int parts = claw.parts.Count;
            foreach (ModuleEngines e in claw.parts.SelectMany(p => p.FindModulesImplementing<ModuleEngines>())) e.Activate();
            _throttle = 0.2f;
            for (int i = 0; i < 600 && clawPart.vessel != _ast && _rock.vessel != clawPart.vessel; i++)
            {
                yield return Steps(1);
                if (i % 100 == 99)
                {
                    Transform nt = clawPart.FindModelTransform(node.nodeTransformName) ?? clawPart.transform;
                    RaycastHit h; bool hit = Physics.Raycast(nt.position, nt.forward, out h, 5, LayerUtil.DefaultEquivalent);
                    Trace("  claw opened " + F(clawPart.FindModuleImplementing<ModuleAnimateGeneric>().animTime, "F2") + ", ray " + (hit ? F(h.distance, "F3") + " m to " + h.transform.name + ", facing " + F(Vector3.Dot(nt.forward, -h.normal), "F2") : "hits nothing"));
                }
                if (i % 100 == 99) Trace("  claw " + node.state + ", core at " + _rock.transform.InverseTransformPoint(claw.rootPart.transform.position).ToString("F2"));
            }
            bool joined = clawPart.vessel == _rock.vessel;
            _throttle = 0;
            Check(joined, _tag + " claw grabs the wall from inside by its own raycast (state " + node.state + ")");
            if (!joined) { _craft = old; FlightGlobals.ForceSetActiveVessel(old); yield return Steps(50); claw.Die(); yield break; }
            Vessel whole = _rock.vessel;
            _ast = whole;
            Part core = clawPart.children.Concat(new[] { clawPart.parent }).FirstOrDefault(p => p != null && p != _rock) ?? clawPart;
            Part[] ship = whole.parts.Where(p => p != _rock).ToArray();
            _craft = whole;
            Ranges(whole);
            whole.OnFlyByWire += s => { s.mainThrottle = _throttle; s.pitch = _pitch; };
            yield return Steps(100);
            Func<string> ignored = () =>
            {
                int bad = 0, all = 0;
                foreach (Collider a in _col.Colliders) foreach (Part p in ship) foreach (Collider b in p.GetComponentsInChildren<Collider>())
                    if (b.enabled && b.gameObject.activeInHierarchy && !b.isTrigger) { all++; if (!Physics.GetIgnoreCollision(a, b)) bad++; }
                return bad + " of " + all;
            };
            string pairs = ignored();
            Check(pairs.StartsWith("0 of ") && !pairs.EndsWith(" 0"), _tag + " same-vessel pairs of rock and ship colliders that could collide: " + pairs);
            _col.UnloadAll();
            yield return Steps(100);
            pairs = ignored();
            Check(pairs.StartsWith("0 of ") && !pairs.EndsWith(" 0"), _tag + " the same after all chunks were rebuilt: " + pairs);
            Tracker t = new GameObject("tracker").AddComponent<Tracker>();
            t.Vessel = whole; t.Part = core; t.Rock = _rock; t.Field = null;
            foreach (Part p in ship) { var c = p.gameObject.GetComponent<ContactProbe>() ?? p.gameObject.AddComponent<ContactProbe>(); c.Owner = t; }
            yield return Steps(200);
            t.Clear();
            foreach (Part p in ship) foreach (ModuleEngines e in p.FindModulesImplementing<ModuleEngines>()) e.Activate();
            Vector3 v0 = _rock.rb.velocity - _observer.rootPart.rb.velocity;
            float moment = Time.fixedTime;
            _throttle = 1;
            yield return Steps(500);
            float thrust = ship.SelectMany(p => p.FindModulesImplementing<ModuleEngines>()).Sum(e => e.finalThrust);
            Check(thrust > 1 && t.ContactSteps == 0 && t.MaxMove < 0.3 && whole.parts.Count == parts + 1, _tag + " claw: thrust " + F(thrust, "F2") + " kN for 10 s without self-collision: " + t.Sum);
            _throttle = 0;
            t.Clear();
            _pitch = 1;
            yield return Steps(300);
            _pitch = 0;
            Check(t.ContactSteps == 0 && t.MaxMove < 0.5 && whole.parts.Count == parts + 1, _tag + " claw: pitch command for 6 s without self-collision: " + t.Sum);
            t.Clear();
            foreach (Part p in whole.parts) if (p.rb != null) { Vector3 w = WorldDir(Vector3.forward) * 0.05f; p.rb.angularVelocity = w; p.rb.velocity = _rock.rb.velocity + Vector3.Cross(w, p.rb.worldCenterOfMass - _rock.rb.worldCenterOfMass); }
            yield return Steps(500);
            Check(t.ContactSteps == 0 && t.MaxMove < 0.5 && whole.parts.Count == parts + 1, _tag + " claw: whole vessel turning at " + F(_rock.rb.angularVelocity.magnitude, "F3") + " rad/s: " + t.Sum);
            t.Clear();
            TimeWarp.fetch.Mode = TimeWarp.Modes.LOW;
            TimeWarp.SetRate(3, true, false);
            yield return Steps(150);
            TimeWarp.SetRate(0, true, false);
            yield return Steps(50);
            Check(t.ContactSteps == 0 && t.MaxMove < 0.5 && whole.parts.Count == parts + 1, _tag + " claw: physics warp 4x: " + t.Sum);
            t.Clear();
            whole.ctrlState.mainThrottle = 0;
            TimeWarp.fetch.Mode = TimeWarp.Modes.HIGH;
            TimeWarp.SetRate(2, true, false);
            yield return new WaitForSecondsRealtime(3);
            bool packed = whole.packed;
            TimeWarp.SetRate(0, true, false);
            yield return Until(() => !whole.packed, 30, "end of warp");
            yield return Steps(150);
            Check(packed && t.ContactSteps == 0 && t.MaxMove < 0.5 && t.MaxSpeed < 1 && whole.parts.Count == parts + 1, _tag + " claw: warp on rails: " + t.Sum);
            // released: it must collide again
            node.Release();
            yield return Steps(100);
            Vessel free = clawPart.vessel;
            _craft = free;
            _ast = _rock.vessel;
            bool apart = free != _rock.vessel;
            string after = ignored();
            Check(apart && after.Split(' ')[0] == after.Split(' ')[2], _tag + " claw released: rock and ship pairs that can collide again: " + after);
            Destroy(t.gameObject);
            FlightGlobals.ForceSetActiveVessel(old);
            _craft = old;
            yield return Steps(50);
            free.Die();
            StillRock();
            yield return Steps(50);
        }

        // ---- size ----

        private IEnumerator Large(bool convex, Collider template)
        {
            const double R = 2000;
            Throttle(0);
            StillRock();
            _col.Remove();
            yield return Steps(5);
            _tag += " r2000";
            var w = Stopwatch.StartNew();
            Shape s = ShapeRecipe.Parse(Noisy("large", R)).Build(new ShapeContext { Radius = R, Seed = 11 });
            _chamber = new Vector3(1980 * 0.6f, 0, 1980 * 0.8f);
            _parking = _chamber.normalized * 2080;
            DensityField field = Carve(s, Voxel, _chamber);
            Data("field", "built and carved in " + F(w.Elapsed.TotalMilliseconds, "F0") + " ms, edited chunks " + field.EditedChunkCount);
            // the asteroid moves, so that its surface comes to the craft and the craft stays at the origin
            _ast.SetPosition(_ast.transform.position + _craft.transform.position - World(_chamber + new Vector3(0, 0, 60)));
            _rock.rb.position = _rock.transform.position;
            Physics.SyncTransforms();
            _col = _rock.gameObject.AddComponent<SpikeColliders>();
            if (Range > 0 && convex) { _col.LoadRange = Range; _col.KeepRange = Range * 1.5f; }
            _col.Setup(_rock, field, convex, template);
            yield return Steps(5);
            Place(_craft, _chamber, Vector3.right, Vector3.zero);
            yield return Costs(field);
            Data("distance", F((_rock.transform.position - _craft.transform.position).magnitude, "F0") + " m from the asteroid's centre");
            RayCheck(_tag + ": ");
            yield return Guarded(Hold(3000, "hold", false), "large hold");
            Throttle(1);
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            Tracker t = Tracker.On(_craft, _rock, field);
            Vector3 wall = Wall(Vector3.right);
            Place(_craft, wall + new Vector3(-1.6f, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(1500);
            t.Clear(); yield return Steps(400);
            double limStep = t.MaxStep * 1.25 + 5e-5, limDv = t.MaxDv * 1.25 + 5e-4;
            t.Clear();
            FloatingOrigin.SetOffset(_craft.transform.position + new Vector3(300, -200, 100));
            yield return Steps(150);
            Check(t.MaxStep <= limStep && t.MaxDv <= limDv, _tag + " floating origin shifted: " + t.Sum + " (limits " + F(limStep, "F5") + " m, " + F(limDv, "F5") + " m/s)");
            t.Clear();
            FlightGlobals.ForceSetActiveVessel(_observer);
            yield return Steps(400);
            string at = t.Sum; double ms = t.MaxStep, md = t.MaxDv;
            t.Clear(); yield return Steps(750);
            Data("resting noise while not active", t.Sum);
            Check(ms <= Math.Max(limStep, t.MaxStep * 1.25 + 5e-5) && md <= Math.Max(limDv, t.MaxDv * 1.25 + 5e-4), _tag + " switched to the observer " + F((_observer.transform.position - _craft.transform.position).magnitude, "F0") + " m away: " + at);
            FlightGlobals.ForceSetActiveVessel(_craft);
            yield return Steps(100);
            Destroy(t.gameObject);
            Throttle(0);
            yield return Guarded(Impacts("impact"), "large impact");
        }
    }
}
