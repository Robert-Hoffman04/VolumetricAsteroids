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
    public sealed partial class PhysicsSpike : DevTest
    {
        public string Candidates = "AB";
        public string[] Only = new string[0];
        protected override bool Complete => _done;
        private bool _done;
        public int HoldSteps = 15000;  // less only to investigate
        public int HoldRepeats = 3;    // of the hold on the large asteroid
        public bool KeepSas;           // to show what SAS does to a craft on a turning wall
        public float Range; // for B; 0 = the plan's 30 m

        private const int Seed = 20015;            // class F of the survey
        private const float Voxel = 0.5f;
        private Vessel _ast, _craft, _observer, _impactor;
        private Part _rock;
        private AsteroidCollision _col;
        private string _tag;
        private float _throttle;
        private Vector3 _parking;                  // outside the rock
        private Vector3 _chamber;                  // centre of the test chamber, asteroid-local
        private Vector3 _mouth;                    // where the tunnel to it meets the surface

        private double _frameWith;
        // A destroyed active vessel pauses the game, which would stop the test.
        private void Update() { if (FlightDriver.Pause) FlightDriver.SetPause(false); }

        private bool Want(string name) => Only.Length == 0 || Only.Contains(name);
        private static string F(double v, string f = "F4") => v.ToString(f, System.Globalization.CultureInfo.InvariantCulture);
        private void Data(string key, string value) => Trace("DATA\t" + _tag + "\t" + key + "\t" + value);
        private static float _deadline = float.MaxValue;
        private void Budget()
        {
            if (_rock != null && _field != null && _budgetCalls++ % 25 == 0) _stockMax = Math.Max(_stockMax, StockOn());
            if (_badSpawn != null) { string b = _badSpawn; _badSpawn = null; throw new Exception("bad spawn: " + b); }
            if (Time.realtimeSinceStartup > _deadline) throw new TimeoutException("TOO SLOW: check not completed within its time budget");
        }
        private IEnumerator Steps(int n) { for (int i = 0; i < n; i++) { Budget(); yield return new WaitForFixedUpdate(); } }

        /// <summary>One check with a real-time limit; afterwards the rig is put back whatever happened.</summary>
        private IEnumerator Bounded(IEnumerator run, string what, float seconds = 900)
        {
            float began = Time.realtimeSinceStartup;
            _deadline = began + seconds;
            int stockBefore = StockOn(); _stockMax = 0;
            yield return Guarded(run, _tag + " " + what);
            int stockAfter = StockOn();
            Check(stockBefore + stockAfter + _stockMax == 0, _tag + " " + what + ": enabled colliders of the game on the rock: " + stockBefore + " at the start, at most " + _stockMax + " during, " + stockAfter + " at the end");
            _deadline = float.MaxValue;
            Data(what + " took", F(Time.realtimeSinceStartup - began, "F0") + " s real time");
            Throttle(0); _pitch = 0;
            Time.timeScale = 1; Time.maximumDeltaTime = _maxDelta;
            TimeWarp.SetRate(0, true, false);
            foreach (Tracker t in FindObjectsOfType<Tracker>()) Destroy(t.gameObject);
            if (_col != null) { _col.Momentum = true; _col.Streaming = true; _col.SetEnabled(true); }
            yield return null;
        }
        private float _maxDelta;

        // ---- vessels ----

        internal static ConfigNode[] Stack(params string[] names) // names[0] is the root; "up:" goes on the root's top, others below the last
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

        internal static void Link(ConfigNode part, string node, int other)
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

        // ---- where vessels may be ----

        private DensityField _field;               // the carved rock; null before there is one
        private Vector3 _outward = new Vector3(0, 0.6f, 0.8f);
        private string _badSpawn;

        /// <summary>The highest field value (positive is rock) over each part's whole collider volume, with the vessel moved by the given turn and shift.</summary>
        // The carved field stops at two voxels either way, so larger clearances are taken from the shape before carving (wide).
        private double Fullest(Vessel v, Vector3 oldRoot, Vector3 newRoot, Quaternion turn, bool wide = false)
        {
            if (_field == null) return -999;
            double worst = -999; int n = 0;
            foreach (Part p in v.parts)
                foreach (Collider c in p.GetComponentsInChildren<Collider>())
                {
                    if (!c.enabled || c.isTrigger || c.GetComponentInParent<Part>() != p) continue;
                    Vector3 mid, half;
                    if (c is BoxCollider b) { mid = b.center; half = b.size / 2; }
                    else if (c is SphereCollider s) { mid = s.center; half = Vector3.one * s.radius; }
                    else if (c is CapsuleCollider k) { mid = k.center; half = Vector3.one * k.radius; half[k.direction] = Math.Max(k.height / 2, k.radius); }
                    else if (c is MeshCollider m && m.sharedMesh != null) { mid = m.sharedMesh.bounds.center; half = m.sharedMesh.bounds.extents; }
                    else continue;
                    for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                    {
                        Vector3 w = c.transform.TransformPoint(mid + Vector3.Scale(half, new Vector3(x, y, z)));
                        w = newRoot + turn * (w - oldRoot);
                        Double3 at = AsteroidCollision.D(_rock.transform.InverseTransformPoint(w));
                        worst = Math.Max(worst, wide ? _field.Shape.Evaluate(at) : _field.Evaluate(at));
                        n++;
                    }
                }
            return n == 0 ? 999 : worst; // no colliders found is no pass
        }

        private double Fullest(Vessel v, bool wide = false) { Vector3 at = v.rootPart.transform.position; return Fullest(v, at, at, Quaternion.identity, wide); }

        private void NoteSpawn(Vessel v, string when, double margin)
        {
            if (_field == null) return;
            double f = Fullest(v, margin > 0.9);
            Trace("SPAWN " + v.vesselName + " " + when + ": at " + _rock.transform.InverseTransformPoint(v.rootPart.transform.position).ToString("F1") + " of the rock, rock at " + _rock.transform.position.ToString("F1")
                + " turned " + _rock.transform.rotation.eulerAngles.ToString("F1") + ", field at fullest collider point " + F(f, "F2"));
            if (f > -margin) throw new Exception("bad spawn: " + v.vesselName + " " + when + ", field " + F(f, "F2") + " m, needs under " + F(-margin, "F2"));
        }

        /// <summary>A distance along the orbit from the active vessel that the field says is outside the rock and away from other vessels.</summary>
        private double ClearAhead(double want)
        {
            if (_field == null) return want;
            Vector3 from = FlightGlobals.ActiveVessel.CoM, along = ((Vector3)FlightGlobals.ActiveVessel.obt_velocity).normalized;
            for (int i = 0; i < 80; i++)
            {
                double d = (i % 2 == 0 ? 1 : -1) * (40 + 10 * (i / 2));
                Vector3 w = from + along * (float)d;
                if (_field.Shape.Evaluate(AsteroidCollision.D(_rock.transform.InverseTransformPoint(w))) > -30) continue;
                if (FlightGlobals.VesselsLoaded.Any(v => v.rootPart != _rock && (v.CoM - (Vector3d)w).magnitude < 25)) continue;
                return d;
            }
            throw new Exception("bad spawn: no clear place along the orbit");
        }

        private IEnumerator Spawn(string name, VesselType type, double ahead, ConfigNode[] parts, Action<Vessel> got)
        {
            Vessel v = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode(name, type, Ahead(ClearAhead(ahead)), 0, parts)).vesselRef;
            Ranges(v);
            if (_field != null)
            {
                yield return Until(() => v != null && v.loaded && v.rootPart != null, 60, name + " to load");
                NoteSpawn(v, v.packed ? "loaded, packed" : "loaded, already unpacked", 10);
            }
            yield return Unpacked(v, name);
            NoteSpawn(v, "unpacked", 10);
            yield return Steps(1);
            NoteSpawn(v, "first step", 10);
            got(v);
        }

        private Vector3 World(Vector3 local) => _rock.transform.TransformPoint(local);
        private Vector3 WorldDir(Vector3 local) => _rock.transform.TransformDirection(local);

        private void Move(Vessel v, Vector3 pos, Quaternion turn, Vector3 localVelocity)
        {
            Vector3 old = v.rootPart.transform.position;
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

        /// <summary>
        /// Moves a whole vessel so that its root is at an asteroid-local place, moving with the rock plus a velocity. Used for
        /// exact starts after the vessel has flown in, and for parking. Refuses a place where any of it would be in rock, or
        /// where the colliders of the walls don't exist.
        /// </summary>
        private void Place(Vessel v, Vector3 local, Vector3 localUp, Vector3 localVelocity, double margin = 0.25)
        {
            Vector3 pos = World(local), old = v.rootPart.transform.position;
            Quaternion turn = Quaternion.FromToRotation(v.rootPart.transform.up, WorldDir(localUp));
            double f = Fullest(v, old, pos, turn, margin > 0.9);
            if (f > -margin) throw new Exception("bad spawn: " + v.vesselName + " at " + local.ToString("F1") + " would have field " + F(f, "F2") + " m, needs under " + F(-margin, "F2"));
            if (_col != null)
            {
                _col.Ensure(AsteroidCollision.D(local), 6);
                if (!_col.Exists(AsteroidCollision.D(local), 6)) throw new Exception("bad spawn: colliders missing around " + local.ToString("F1"));
            }
            Move(v, pos, turn, localVelocity);
            StartCoroutine(Confirm(v));
        }

        private IEnumerator Confirm(Vessel v)
        {
            yield return new WaitForFixedUpdate();
            if (v == null || v.rootPart == null || _field == null) yield break;
            double f = Fullest(v);
            if (f > 0.05) _badSpawn = v.vesselName + " at the first step after placing, field " + F(f, "F2");
        }

        /// <summary>Puts the nose this far off the wall of the chamber in +x, as the field has it.</summary>
        private void NoseAt(Vessel v, Vector3 offset, float gap, float speed = 0)
        {
            Quaternion turn = Quaternion.FromToRotation(v.rootPart.transform.up, WorldDir(Vector3.right));
            Vector3 old = v.rootPart.transform.position;
            float x = -3;
            while (Fullest(v, old, World(_chamber + offset + new Vector3(x + 0.05f, 0, 0)), turn) < -gap) x += 0.05f;
            Place(v, _chamber + offset + new Vector3(x, 0, 0), Vector3.right, new Vector3(speed, 0, 0));
        }

        /// <summary>From outside, through the mouth, into the chamber: by its own engine or a push at the start, then only coasting.</summary>
        private IEnumerator FlyIn(Vessel v, bool engine)
        {
            StillRock();
            Vector3 start = _mouth + _outward * 14;
            Place(v, start, -_outward, Vector3.zero, 5);
            v.ActionGroups.SetGroup(KSPActionGroup.SAS, engine);
            yield return Steps(100);
            Tracker t = Tracker.On(v, _rock, _field);
            double outside = Fullest(v, true);
            if (engine) { foreach (ModuleEngines e in v.parts.SelectMany(p => p.FindModulesImplementing<ModuleEngines>())) e.Activate(); _throttle = 1; }
            else v.rootPart.rb.AddForce(WorldDir(-_outward) * 3, ForceMode.VelocityChange);
            yield return Steps(3);
            int late = _col.Late, i = 0;
            double worst = -999, pace = 0;
            float way = (start - _chamber).magnitude;
            for (; i < 3000 && Vector3.Dot(t.LastLocal - _chamber, _outward) > 0.5f; i++)
            {
                yield return Steps(1);
                pace = t.Velocity.magnitude;
                if (_throttle > 0 && pace > 3) _throttle = 0;
                if (i % 10 == 0) worst = Math.Max(worst, Fullest(v));
                if (i == 25) yield return Shot("flyin-" + v.vesselName.Replace(' ', '-'), v);
                if (t.Steps == 0 && i > 5) break;
            }
            _throttle = 0;
            Check(outside < -5 && t.Real(i) && i > 100 && (t.LastLocal - _chamber).magnitude < 2 && worst < 0 && _col.Late == late,
                _tag + " " + v.vesselName + " flies in from outside (field " + F(outside, "F1") + ") through the mouth, " + F(way, "F1") + " m in " + F(i * 0.02, "F1") + " s at " + F(pace, "F2") + " m/s, " + (engine ? "on its engine" : "after a push")
                + ": ends " + F((t.LastLocal - _chamber).magnitude, "F2") + " m from the chamber's centre, fullest collider point on the way " + F(worst, "F2") + ", " + t.Sum);
            Destroy(t.gameObject);
            Move(v, v.rootPart.transform.position, Quaternion.identity, Vector3.zero); // stands in for braking
        }

        private void SpawnControl()
        {
            Transform r = _impactor.rootPart.transform;
            Vector3 was = r.position;
            Move(_impactor, World(_chamber - _outward * 12), Quaternion.identity, Vector3.zero);
            string said = "nothing";
            try { NoteSpawn(_impactor, "deliberate bad spawn", 0.25); } catch (Exception e) { said = e.Message; }
            Move(_impactor, was, Quaternion.identity, Vector3.zero); // same frame: physics never sees it
            string refused = "nothing";
            try { Place(_impactor, _chamber - _outward * 12, Vector3.up, Vector3.zero); } catch (Exception e) { refused = e.Message; }
            Check(said.StartsWith("bad spawn") && refused.StartsWith("bad spawn"), _tag + " spawn control: a vessel really put in rock is reported (" + said + "), and placing one there is refused (" + refused + ")");
        }

        /// <summary>What the first driver did: the collider volume at its places in its sealed chamber at the centre.</summary>
        private void AuditFirstLayout(Shape shape)
        {
            DensityField now = _field;
            var f = new DensityField(shape, Voxel);
            f.Dig(new DigCapsule(new Double3(-5, 0, 0), new Double3(5, 0, 0), 5));
            f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(0, 11, 0), 2.5));
            double wall = 5; while (f.Evaluate(new Double3(wall, 0, 0)) < 0) wall += 0.01;
            _field = f;
            foreach (Vessel v in new[] { _craft, _impactor })
            {
                string line = "";
                Quaternion turn = Quaternion.FromToRotation(v.rootPart.transform.up, WorldDir(Vector3.right));
                foreach (float x in new[] { 4f, -3f, -2f, 0f, (float)wall - 1.6f, (float)wall - 2.2f })
                    line += " x=" + F(x, "F2") + ": " + F(Fullest(v, v.rootPart.transform.position, World(new Vector3(x, 0, 0)), turn), "F2");
                foreach (float y in new[] { 30f, 40f })
                    line += " parked z=" + y + ": " + F(Fullest(v, v.rootPart.transform.position, World(new Vector3(0, 80, y)), turn, true), "F2");
                Trace("AUDIT first layout, fullest collider point of " + v.vesselName + ":" + line);
            }
            Vector3 along = _rock.transform.InverseTransformDirection(((Vector3)_ast.obt_velocity).normalized);
            foreach (float d in new[] { 60f, -60f }) // spawns along the orbit from a craft parked at (0, 80, 30), or still in the chamber
                Trace("AUDIT first layout, spawned " + d + " m from the parked craft: field " + F(shape.Evaluate(AsteroidCollision.D(new Vector3(0, 80, 30) + along * d)), "F1") + ", from one in the chamber: " + F(shape.Evaluate(AsteroidCollision.D(along * d)), "F1"));
            _field = now;
        }

        // ---- the game's own colliders and looks ----

        private int _stockMax, _budgetCalls;

        private int StockOn()
        {
            int n = 0;
            if (_rock != null)
                foreach (Transform child in _rock.transform)
                    if (child.name != "VolumetricCollision") n += child.GetComponentsInChildren<Collider>().Count(c => c.enabled);
            return n + (_rock == null ? 0 : _rock.GetComponents<Collider>().Count(c => c.enabled));
        }

        /// <summary>Draws the carved field in place of the stock mesh, so that what is seen is what is collided with.</summary>
        private IEnumerator Draw(float radius)
        {
            if (_view != null) Destroy(_view);
            foreach (Renderer r in _rock.GetComponentsInChildren<Renderer>()) r.enabled = false;
            _view = new GameObject("spike view");
            _view.transform.SetParent(_rock.transform, false);
            var light = new GameObject("lamp").AddComponent<Light>();
            light.transform.SetParent(_view.transform, false);
            light.transform.localPosition = _chamber;
            light.type = LightType.Point; light.range = 40; light.intensity = 1.2f;
            DensityField f = _field;
            Vector3 centre = radius > 100 ? Vector3.zero : _mouth;
            ChunkCoord c0 = f.ChunkAt(AsteroidCollision.D(centre));
            int n = (int)Math.Ceiling(Math.Min(radius, 110) / f.ChunkSize);
            var made = new List<ChunkMesh>();
            var job = new Thread(() =>
            {
                var nets = new SurfaceNets();
                for (int z = -n; z <= n; z++) for (int y = -n; y <= n; y++) for (int x = -n; x <= n; x++)
                {
                    var k = new ChunkCoord(c0.X + x, c0.Y + y, c0.Z + z);
                    ChunkMesh m = f.MayHaveSurface(k) ? nets.Build(f, k) : null;
                    if (m != null) made.Add(m);
                }
            });
            job.Start();
            yield return Until(() => !job.IsAlive, 60, "the debug view");
            var mat = new Material(Shader.Find("KSP/Diffuse")) { color = new Color(0.55f, 0.5f, 0.45f) };
            foreach (ChunkMesh m in made)
            {
                var v = new Vector3[m.VertexCount];
                for (int i = 0; i < v.Length; i++) v[i] = new Vector3(m.Local(3 * i), m.Local(3 * i + 1), m.Local(3 * i + 2));
                var mesh = new Mesh { vertices = v, triangles = m.Triangles };
                mesh.RecalculateNormals();
                var go = new GameObject("view chunk") { layer = _rock.gameObject.layer };
                go.transform.SetParent(_view.transform, false);
                go.transform.localPosition = new Vector3((float)(m.Coord.X * f.ChunkSize), (float)(m.Coord.Y * f.ChunkSize), (float)(m.Coord.Z * f.ChunkSize));
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
            }
            Data("drawn", made.Count + " chunks");
        }
        private GameObject _view;

        private IEnumerator Shot(string name, Vessel who = null, float near = 0)
        {
            if (_view == null || !_taken.Add(_tag + name)) yield break;
            // its own camera and light for this picture: inside the tunnel, or outside above the mouth
            Vessel v = who ?? _craft;
            bool inside = (v.CoM - (Vector3d)World(_chamber)).magnitude < 12;
            var eye = new GameObject("eye").AddComponent<Camera>();
            eye.CopyFrom(FlightCamera.fetch.mainCamera);
            eye.enabled = true; eye.depth = 5; eye.fieldOfView = 60; eye.nearClipPlane = 0.1f; eye.clearFlags = CameraClearFlags.SolidColor; eye.backgroundColor = new Color(0.1f, 0.15f, 0.3f);
            eye.transform.SetParent(_view.transform, false);
            eye.transform.localPosition = near > 0 ? _mouth + _outward * near + Vector3.Cross(_outward, Vector3.right).normalized * near * 0.4f : inside ? _chamber + _outward * 9 : _mouth + _outward * 26 + new Vector3(14, 0, 0);
            eye.transform.LookAt(near > 0 ? World(_mouth - _outward * 2) : inside ? (Vector3)v.CoM : (Vector3)v.CoM * 0.7f + World(_mouth) * 0.3f, WorldDir(Vector3.right));
            Light lamp = eye.gameObject.AddComponent<Light>();
            lamp.range = 120; lamp.intensity = 2; lamp.renderMode = LightRenderMode.ForcePixel;
            GameEvents.onHideUI.Fire();
            yield return null;
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + (_tag + "-" + name).Replace(' ', '-') + ".png");
            yield return null; yield return null; yield return null;
            Destroy(eye.gameObject);
            GameEvents.onShowUI.Fire();
        }
        private readonly HashSet<string> _taken = new HashSet<string>();

        private void StillRock() { _rock.rb.angularVelocity = Vector3.zero; }

        private void Throttle(float t)
        {
            _throttle = t;
            foreach (Part p in _craft.parts)
                foreach (ModuleEngines e in p.FindModulesImplementing<ModuleEngines>()) if (t > 0 && !e.EngineIgnited) e.Activate();
        }

        // The rock turns under the thrust. SAS would keep the old direction in space, and slide the craft along the wall for it.
        private void Free()
        {
            _craft.ActionGroups.SetGroup(KSPActionGroup.SAS, KeepSas);
            foreach (ModuleGimbal g in _craft.parts.SelectMany(p => p.FindModulesImplementing<ModuleGimbal>())) g.gimbalLock = !KeepSas;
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
            private Quaternion _first, _firstLocal;
            private Quaternion Local => Quaternion.Inverse(Rock.transform.rotation) * Part.transform.rotation;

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

            private readonly Queue<string> _log = new Queue<string>();
            private int _dumps, _quiet;

            // The last steps before something violent.
            private void Log(Vector3 world, Vector3 local)
            {
                double dv = _have ? (Velocity - _lastVel).magnitude : 0;
                AsteroidCollision col = Rock.GetComponent<AsteroidCollision>();
                _log.Enqueue("  step " + Steps + " speed " + F(Velocity.magnitude, "F4") + " dv " + F(dv, "F4") + " local " + local.ToString("F3") + " turned " + F(Quaternion.Angle(_firstLocal, Local), "F2")
                    + " origin " + F(world.magnitude, "F1") + " rock at " + F(Rock.transform.position.magnitude, "F1") + " v " + F(Rock.rb.velocity.magnitude, "F4") + " w " + F(Rock.rb.angularVelocity.magnitude, "F6") + " inertia " + Rock.rb.inertiaTensor.x.ToString("E2")
                    + (col == null ? "" : " moves " + col.Resyncs + " limited " + col.Limited)
                    + " contact " + Contact + " parts " + (Vessel == null ? 0 : Vessel.parts.Count) + " spins " + (Vessel == null ? "" : string.Join(" ", Vessel.parts.Select(p => p.rb == null ? "-" : F((p.rb.velocity - Part.rb.velocity).magnitude, "F2") + "/" + F(p.rb.angularVelocity.magnitude, "F2")).ToArray())));
                if (_log.Count > 12) _log.Dequeue();
                if (_quiet > 0) _quiet--;
                if (_dumps >= 4 || _quiet > 0 || Vessel == null || (Vessel.parts.Count == PartCount && dv < 5)) return;
                _dumps++; _quiet = 40;
                UnityEngine.Debug.Log("[VolumetricAsteroidsDev] VIOLENT " + string.Join("\n", _log.ToArray()));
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
                else { First = local; _first = Part.transform.rotation; _firstLocal = Local; }
                MaxSpeed = Math.Max(MaxSpeed, Velocity.magnitude);
                Log(world, local);
                if (Field != null)
                {
                    double f = Field.Evaluate(AsteroidCollision.D(local));
                    MaxField = Math.Max(MaxField, f); MinField = Math.Min(MinField, f);
                }
                LastLocal = local; _lastVel = Velocity; _have = true;
            }

            /// <summary>Forgets the last position, for a deliberate move by the test.</summary>
            public void Cut() { _have = false; }

            /// <summary>Whether at least this many physics steps were measured, all of them unpacked and dynamic.</summary>
            public bool Real(int steps) => Steps >= steps - 2 && Kinematic == 0;

            public string Sum => "steps " + Steps + ", contact " + ContactSteps + ", longest contact gap " + LostMax + " steps, max step move " + F(MaxStep, "F5")
                + " m, max step dv " + F(MaxDv, "F5") + " m/s, max speed " + F(MaxSpeed) + " m/s, moved up to " + F(MaxMove) + " m, parts " + (Vessel == null ? 0 : Vessel.parts.Count) + "/" + PartCount
                + (Part == null || Rock == null ? "" : ", turned " + F(Quaternion.Angle(_firstLocal, Local), "F2") + " deg on the rock, " + F(Quaternion.Angle(_first, Part.transform.rotation), "F2") + " in space")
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
        private IEnumerator Fast(int steps)
        {
            // Not the game's physics warp: the step stays 0.02 s, only more of them run per second.
            Time.timeScale = 4; Time.maximumDeltaTime = 0.1f;
            float next = Time.realtimeSinceStartup + 60;
            float started = Time.realtimeSinceStartup;
            for (int i = 0; i < steps; i++)
            {
                Budget();
                yield return new WaitForFixedUpdate();
                if (Time.realtimeSinceStartup > next) { next += 60; Trace("  " + _tag + " step " + i + "/" + steps); } // shows launch-test.sh it's alive
            }
            Time.timeScale = 1; Time.maximumDeltaTime = _maxDelta;
            Trace("  " + steps + " steps of " + F(Time.fixedDeltaTime, "F3") + " s took " + F(Time.realtimeSinceStartup - started, "F0") + " s");
        }

        // ---- set-up ----

        protected override IEnumerator Run()
        {
            _maxDelta = Time.maximumDeltaTime;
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
                _keepModule = false;
                yield return Guarded(c == 'D' ? Digging() : c == 'T' || c == 'U' ? Tunnel(c == 'U') : c == 'E' ? Edges() : c == 'X' ? Failure() : c == 'C' ? ClawDigs() : c == 'S' ? Saving() : c == 'M' ? MassTest() : c == 'R' ? ShapeOps() : c == 'G' ? DrillTunnel() : c == 'K' ? PushedDrill(): c == 'W' ? ScaledDrill(): c == 'H' ? BoreHead(): c == 'Q' ? DeepBore(): c == 'V' ? EditorCheck() : c == 'Y' ? SpawnAreas() : c == 'Z' ? RadiationShield() : c == 'P' ? RadiationCost() : Candidate(false), "candidate " + c);
                _deadline = float.MaxValue;
                _throttle = 0;
                Time.timeScale = 1;
                TimeWarp.SetRate(0, true);
                if (_col != null) { _col.Remove(false); _col = null; }
                _field = null;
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
            if (!_keepModule) _rock.FindModuleImplementing<ModuleVolumetricAsteroid>().Release(); // this test makes its own field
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
                    while (t.IsAlive) { yield return null; }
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
            f.Dig(new DigCapsule(AsteroidCollision.D(at + new Vector3(-5, 0, 0)), AsteroidCollision.D(at + new Vector3(5, 0, 0)), 5)); // a chamber
            f.Dig(new DigCapsule(AsteroidCollision.D(at), AsteroidCollision.D(at + new Vector3(0, 11, 0)), 2.5));                      // a dead-end gallery off it
            f.Dig(new DigCapsule(AsteroidCollision.D(at), AsteroidCollision.D(at + _outward * 32), 4));                                // the way in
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

        private void Locate(Shape s, float from, float to)
        {
            var f = new DensityField(s, Voxel);
            while (from < to && f.Evaluate(AsteroidCollision.D(_outward * from)) > 0) from += 0.05f;
            _mouth = _outward * from;
            _chamber = _outward * (from - 22);
        }

        private IEnumerator Candidate(bool convex)
        {
            Trace("=== candidate " + _tag + " ===");
            yield return SpawnRock(UntrackedObjectClass.F, Seed, 120);
            Collider template = _rock.GetComponentInChildren<PAsteroid>().GetComponentsInChildren<MeshCollider>(true).First();
            Data("asteroid", "mass " + F(_rock.mass, "F1") + " t, inertia " + _rock.rb.inertiaTensor.ToString("F0") + ", com " + _rock.rb.centerOfMass.ToString("F3") + ", layer " + template.gameObject.layer
                + ", stock colliders " + _rock.GetComponentsInChildren<MeshCollider>().Length);
            Shape shape = StockShape(StockMesh());
            Locate(shape, 10, 80);
            _parking = _outward * ((_mouth.magnitude) + 60);
            DensityField field = _field = Carve(shape, Voxel, _chamber);
            foreach (Vessel v in FlightGlobals.VesselsLoaded) if (v != _ast) NoteSpawn(v, "when the rock appears", 10);
            SpawnControl();
            AuditFirstLayout(shape);
            yield return Draw(110);
            Data("field", "edited chunks " + field.EditedChunkCount);
            _col = AsteroidCollision.Create(_rock, field, MassShape.Of(shape, 40), template);
            yield return Until(() => _col.Active, 20, "the mod's colliders to take over");
            StillRock();
            yield return Steps(20);
            Park(_impactor, 40);
            yield return FlyIn(_craft, true);
            Place(_craft, _chamber + new Vector3(4, 0, 0), Vector3.right, Vector3.zero);
            yield return Bounded(Costs(field), "costs", 300);
            bool slow = _frameWith > 100;
            if (slow) Check(false, _tag + " TOO SLOW at range " + F(_col.LoadRange, "F0") + " m: " + F(_frameWith, "F0") + " ms a frame, limit 100; only a short hold and impact follow if asked for");
            if (slow && !Only.Contains("anyway")) yield break;
            if (Want("raycast")) RayCheck(_tag + ": ");
            if (Want("hold")) yield return Bounded(Hold(HoldSteps, "hold", true), "hold");
            if (Want("impact")) yield return Bounded(Impacts("impact"), "impact");
            if (Want("momentum") || Only.Contains("momentumall")) yield return Bounded(MomentumCheck(), "momentum");
            if (Want("kerbal")) yield return Bounded(Kerbal(HoldSteps), "kerbal");
            if (Want("claw")) yield return Bounded(Claw(), "claw");
            if (Want("large")) yield return Bounded(Large(convex, template), "large");
        }

        /// <summary>The asteroid's own module, untouched: it takes over, is dug open, and a craft works inside.</summary>
        private IEnumerator Digging()
        {
            Trace("=== digging ===");
            _keepModule = true;
            yield return SpawnRock(UntrackedObjectClass.F, Seed, 120);
            var m = _rock.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => m.HasFailed || m.Collision != null && m.Collision.Active, 60, "the module to take over");
            Check(!m.HasFailed && StockOn() == 0 && m.Collision.Active && !m.StockRenderer.enabled, "module took over: colliders of the game on " + StockOn() + ", error " + m.Error);
            _col = m.Collision;
            Locate(m.Field.Shape, 10, 80);
            _parking = _outward * (_mouth.magnitude + 60);
            Func<Vector3, Double3> d = AsteroidCollision.D;
            Vector3 at = _chamber, o = new Vector3(5, 0, 0);
            bool same = true; int compared = 0; double field = 0;
            bool compare = true;
            m.Surface.Swapped = () =>
            {
                if (!compare) return; // it costs frame time
                var nets = new SurfaceNets();
                foreach (ChunkCoord c in _col.Loaded.Take(80)) { ChunkMesh x = nets.Build(m.Field, c); compared++; if (x == null || x.Hash() != _col.Surface(c).Hash()) same = false; }
            };
            bool asked = m.DigCapsule(d(at - o), d(at + o), 5) & m.DigCapsule(d(at), d(at + _outward * 32), 4);
            yield return Until(() => m.Surface.Digs >= 2, 60, "the digs");
            Data("cave", "dug in " + F(m.Surface.LastDigMs, "F0") + " ms, edited chunks " + m.Field.EditedChunkCount);
            Check(asked && m.Field.Evaluate(d(at)) < 0, "digs accepted and the chamber is open");
            _field = m.Field;
            StillRock();
            Park(_impactor, 40);
            yield return FlyIn(_craft, true);
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(100);
            RayCheck("dig: ");
            yield return Bounded(Hold(1500, "hold", false), "hold");
            if (_craft == null || _craft.parts.Count != 4) yield return WholeCraft();

            // a dig under a craft that thrusts against the wall
            for (int arm = 0; arm < 2; arm++)
            {
                StillRock();
                Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
                yield return Steps(60);
                Vector3 wall = Wall(Vector3.right);
                NoseAt(_craft, Vector3.zero, 0.3f);
                Free(); Throttle(1);
                Tracker t = Tracker.On(_craft, _rock, _field);
                yield return Steps(400);
                t.Clear(); yield return Steps(50);
                bool rested = t.Real(50) && t.ContactSteps > 45 && t.MaxSpeed < 0.1;
                double a = Thrust() / _craft.GetTotalMass();
                int commits = _col.Commits, digs = m.Surface.Digs;
                t.Clear();
                if (arm == 0) m.DigSphere(d(wall), 1.5);          // the support goes: it falls about 1.5 m
                else m.DigSphere(d(wall + new Vector3(0, 2.2f, 0)), 1.5); // beside the contact
                double worstFrame = 0;
                for (float f = Time.realtimeSinceStartup; m.Surface.Digs == digs && Time.realtimeSinceStartup - f < 10;) { yield return null; worstFrame = Math.Max(worstFrame, Time.unscaledDeltaTime); }
                int steps = t.Steps;
                double atSwap = t.MaxDv;
                yield return Steps(300);
                string sum = t.Sum; double top = t.MaxSpeed, deepest = t.MaxField; bool real = t.Real(300);
                t.Clear(); yield return Steps(100);
                double limit = arm == 0 ? Math.Sqrt(2 * a * 2.2) + 0.2 : 0.3;
                Check(rested && real && _col.Commits > commits && top < limit && deepest < 0 && _craft.parts.Count == 4 && t.ContactSteps > 80,
                    "dig " + (arm == 0 ? "under" : "beside") + " the contact: limit " + F(limit, "F2") + " m/s, thrust gives " + F(a, "F2") + " m/s2, swap after " + steps + " steps, contact afterwards " + t.ContactSteps + " of " + t.Steps + "; " + sum + ", worst frame " + F(worstFrame * 1000, "F1") + " ms, dig took " + F(m.Surface.LastDigMs, "F0") + " ms");
                Throttle(0);
                Destroy(t.gameObject);
            }

            // many digs in a row, frame times against quiet ones
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(100);
            compare = false;
            double quiet = 0, busy = 0;
            for (int i = 0; i < 120; i++) { yield return null; quiet = Math.Max(quiet, Time.unscaledDeltaTime); }
            FrameBudget.Worst = 0; m.Surface.WorstDigSwapMs = 0; m.Surface.WorstUploadMs = 0; _col.StreamMsMax = 0;
            int before = m.Surface.Digs;
            for (int i = 0; i < 180; i++)
            {
                if (i % 6 == 0 && i < 120) m.DigSphere(d(_chamber + new Vector3(0, 4 + i * 0.05f, 0)), 2);
                yield return null; busy = Math.Max(busy, Time.unscaledDeltaTime);
            }
            compare = true;
            yield return Until(() => !m.Surface.Busy, 30, "the last dig");
            m.Surface.Swapped();
            Data("20 digs in 2 s", "worst frame " + F(busy * 1000, "F1") + " ms, quiet " + F(quiet * 1000, "F1") + " ms, worst upload budget " + F(FrameBudget.Worst, "F2") + ", worst swap " + F(m.Surface.WorstDigSwapMs, "F2") + " ms, worst step " + F(_col.StreamMsMax, "F2") + " ms, last dig to swap " + F(m.Surface.LastDigMs, "F0") + " ms, late chunks " + _col.Late + ", synchronous builds " + _col.SyncBuilds);
            Check(m.Surface.Digs == before + 20 && same && compared > 0 && !m.HasFailed, "all 20 digs done; at every swap the loaded colliders were those of the field the picture shows (" + compared + " compared), error " + m.Error);
            yield return Steps(10);
            Check(StockOn() == 0, "colliders of the game stay off: " + StockOn());
            m.Surface.Swapped = null;
            yield return Shot("dug");
            _col = null;
            _keepModule = false;
        }
        private bool _keepModule;

        private void Park(Vessel v, float y) { if (v != null && v.rootPart != null) Place(v, _parking + new Vector3(y, 0, 0), Vector3.up, Vector3.zero, 20); }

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
            _frameWith = with;
            Data("frame", "range " + F(_col.LoadRange, "F0") + " m, with colliders " + F(with, "F2") + " ms, disabled " + F(without, "F2") + " ms");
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
            int want = 0, hit = 0, right = 0, up = 0, open = 0; double off = 0;
            var rng = new Rng(4);
            for (int i = 0; i < 300; i++)
            {
                Vector3 d = AsteroidCollision.V(rng.Direction());
                float at = 0; // where the field says the wall is
                while (at < 40 && _field.Evaluate(AsteroidCollision.D(_chamber + d * at)) < 0) at += 0.1f;
                if (at >= 40) { open++; continue; }
                if (!_col.Exists(AsteroidCollision.D(_chamber + d * at), 0.6)) continue; // beyond the streaming range
                want++;
                RaycastHit h = Physics.RaycastAll(World(_chamber), WorldDir(d), 45, 1 << 0).Where(x => x.collider.transform.IsChildOf(_rock.transform)).OrderBy(x => x.distance).FirstOrDefault();
                if (h.collider == null) continue;
                hit++; off = Math.Max(off, Math.Abs(h.distance - at));
                if (h.collider.GetComponentInParent<Part>() == _rock && h.collider.GetComponentInParent<ModuleAsteroid>() != null) right++;
                if (FlightGlobals.GetPartUpwardsCached(h.transform.gameObject) == _rock) up++; // what the claw does
            }
            return Check(want > 100 && hit == want && right == want && up == want && off < 2 * Voxel + 1, prefix + "raycasts from inside: " + hit + "/" + want + " hit (" + open + " more go out of the mouth), " + right + " find the part and ModuleAsteroid through parents, "
                + up + " through the claw's lookup, largest difference from the field's own distance " + F(off, "F2") + " m");
        }

        private Vector3 Wall(Vector3 localDir)
        {
            int on = 0, all = 0; float off = 0; string sample = "";
            foreach (Collider c in _col.Colliders)
            {
                all++; if (c.enabled && c.gameObject.activeInHierarchy) on++;
                Rigidbody b = c.attachedRigidbody;
                if (sample == "") sample = c.transform.localPosition + " in " + c.transform.parent.localPosition + ", bounds " + c.bounds + ", body " + (b == null ? "none" : b.position.ToString("F2") + " detect " + b.detectCollisions);
            }
            foreach (Rigidbody b in _rock.GetComponentsInChildren<Rigidbody>()) off = Math.Max(off, (b.position - b.transform.position).magnitude);
            Data("wall probe", on + " of " + all + " on, body against transform " + F(off) + ", rock " + _rock.transform.position.ToString("F2") + ", chamber " + World(_chamber).ToString("F2") + ", " + sample);
            RaycastHit h = Physics.RaycastAll(World(_chamber), WorldDir(localDir), 60, 1 << 0).Where(x => x.collider.transform.IsChildOf(_rock.transform)).OrderBy(x => x.distance).First();
            return _rock.transform.InverseTransformPoint(h.point);
        }

        // ---- craft held by thrust, and everything done to it meanwhile ----

        private IEnumerator Hold(int steps, string name, bool events)
        {
            yield return WholeCraft();
            StillRock();
            Throttle(0);
            if ((_craft.CoM - (Vector3d)World(_chamber)).magnitude > 12) yield return FlyIn(_craft, true);
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero); // exact starts from here on
            yield return Steps(60);
            Vector3 wall = Wall(Vector3.right);
            NoseAt(_craft, Vector3.zero, 0.3f);
            Free();
            Tracker t = Tracker.On(_craft, _rock, _col.Field);
            Throttle(1);
            yield return Steps(1500);
            yield return Shot(name);
            Check(Thrust() > 1 && _craft.parts.Count == 4 && _craft != _ast && _craft.parts.All(p => p.vessel == _craft), _tag + " " + name + ": thrusting " + F(Thrust(), "F2") + " kN on " + F(_craft.GetTotalMass(), "F2") + " t, still its own vessel");
            Data(name + " settled", t.Sum);
            t.Clear();
            yield return Fast(steps);
            double baseStep = t.MaxStep, baseDv = t.MaxDv;
            Check(t.Real(steps) && t.MaxMove < 0.1 && t.MaxSpeed < 0.1 && t.ContactSteps > t.Steps * 0.95 && t.PartCount == _craft.parts.Count && Thrust() > 1,
                _tag + " " + name + ": held by thrust for " + F(t.Steps * 0.02, "F0") + " s: " + t.Sum);
            Vector3 vel = _ast.rootPart.rb.velocity;
            Data(name + " shell", "moves taken over " + _col.Resyncs + ", largest " + F(_col.LargestMove, "F5") + " m, rock written back " + _col.WroteBack + ", shells " + _col.Shells + ", limited " + _col.Limited);
            if (!events) { yield return HoldControls(t, name, baseStep, baseDv); Destroy(t.gameObject); yield break; }

            if (steps < 15000) { _rock.rb.angularVelocity = WorldDir(Vector3.forward) * 0.0018f; yield return Steps(200); } // the spin 300 s of thrust gives it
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
            Func<bool> quiet = () => t.MaxStep <= limStep && t.MaxDv <= limDv && t.MaxMove < 0.05 && t.PartCount == _craft.parts.Count;
            Func<int, bool> calm = n => t.Real(n) && t.ContactSteps > t.Steps * 0.9 && quiet();

            if (Only.Contains("slide")) { yield return Slide(t); Destroy(t.gameObject); yield break; }

            // (a) camera and active vessel
            int chunks = _col.Chunks;
            yield return Rest(t, "camera");
            t.Clear();
            FlightCamera.fetch.SetDistance(5000);
            yield return Steps(150);
            Check(calm(150), _tag + " camera 5 km away: " + t.Sum);
            yield return Rest(t, "switch");
            ulong before = LoadedHash();
            t.Clear();
            FlightGlobals.ForceSetActiveVessel(_observer);
            yield return Steps(400);
            string atSwitch = t.Sum; double swStep = t.MaxStep, swDv = t.MaxDv; bool steady = t.Real(400) && t.ContactSteps > 360 && t.MaxMove < 0.05;
            t.Clear(); // the noise of resting this far from the origin, where positions are coarser
            yield return Steps(1500);
            Data("resting noise while not active", t.Sum + ", " + F(_craft.transform.position.magnitude, "F0") + " m from the origin, SAS " + _craft.ActionGroups[KSPActionGroup.SAS]);
            Check(steady && t.Real(1500) && swStep <= Math.Max(limStep, t.MaxStep * 1.25 + 5e-5) && swDv <= Math.Max(limDv, t.MaxDv * 1.25 + 5e-4) && t.PartCount == _craft.parts.Count && FlightGlobals.ActiveVessel == _observer && Thrust() > 1, _tag + " switched to the observer " + F((_observer.transform.position - _craft.transform.position).magnitude, "F0") + " m away: " + atSwitch);
            Check(before != 0 && LoadedHash() == before && _col.Chunks >= 1, _tag + " colliders around the craft are unchanged by camera and switch (" + chunks + " -> " + _col.Chunks + " chunks)");
            t.Clear();
            FlightGlobals.ForceSetActiveVessel(_craft);
            Trace("NOTE after switching back: SAS " + _craft.ActionGroups[KSPActionGroup.SAS] + ", asteroid turning at " + F(_rock.rb.angularVelocity.magnitude, "F6") + " rad/s");
            Free();
            yield return Steps(400);
            Check(calm(400) && FlightGlobals.ActiveVessel == _craft && Thrust() > 1, _tag + " switched back: " + t.Sum);
            FlightCamera.fetch.SetDistance(20);

            yield return Rest(t, "origin shift");
            // floating origin
            Vector3 shiftFrom = _craft.rootPart.transform.position;
            t.Clear();
            int resyncs = _col.Resyncs;
            FloatingOrigin.SetOffset(_craft.transform.position + new Vector3(300, -200, 100));
            float moved = (_craft.rootPart.transform.position - shiftFrom).magnitude;
            yield return Steps(150);
            Data("origin shift", "moves taken over " + _col.Resyncs + ", largest " + F(_col.LargestMove, "F5") + " m, rock written back " + _col.WroteBack + "; shell resyncs " + (_col.Resyncs - resyncs) + " in 150 steps, " + resyncs + " before; shell " + (Shell == null ? "none" : F((Shell.transform.position - _rock.transform.TransformPoint(Shell.transform.localPosition)).magnitude, "F5") + " m off, velocity against the rock " + F((Shell.velocity - _rock.rb.velocity).magnitude, "F5") + " m/s") + ", rock velocity " + F(_rock.rb.velocity.magnitude, "F4") + ", spin " + F(_rock.rb.angularVelocity.magnitude, "F5"));
            Check(calm(150) && moved > 300, _tag + " floating origin shifted by " + F(moved, "F0") + " m: " + t.Sum);

            yield return Rest(t, "rebuild");
            // (b) rebuild under the craft, then unload and reload neighbours
            Double3 nose = AsteroidCollision.D(wall);
            List<ChunkCoord> all = _col.Loaded.ToList();
            List<ChunkCoord> near = all.Where(c => Touches(c, nose, 2)).ToList(), others = all.Where(c => !Touches(c, nose, 2) && Touches(c, nose, 14)).ToList();
            before = LoadedHash();
            t.Clear();
            foreach (ChunkCoord c in near) _col.Rebuild(c, _col.Field);
            yield return Steps(150);
            Check(near.Count > 0 && before != 0 && calm(150) && LoadedHash() == before, _tag + " identical rebuild of the " + near.Count + " chunks in contact: " + t.Sum);
            t.Clear();
            yield return Rest(t, "unload");
            t.Clear();
            foreach (ChunkCoord c in others) _col.Unload(c);
            yield return Steps(3);
            int left = _col.Chunks;
            yield return Steps(150);
            Check(others.Count > 0 && left < all.Count && calm(150) && LoadedHash() == before, _tag + " " + others.Count + " neighbouring chunks unloaded and reloaded identically: " + t.Sum);

            yield return Rest(t, "half-resolution control");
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
            Check(t.Real(150) && _craft.parts.Count == 4 && !quiet(), _tag + " control, half-resolution collider swapped in, is detected: " + t.Sum);
            _col.UnloadAll();
            _col.Field = full; _col.Streaming = true;
            NoseAt(_craft, Vector3.zero, 0.3f);
            yield return Steps(750);

            yield return Rest(t, "physics warp");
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
            Check(t.Real(550) && t.ContactSteps > t.Steps / 2 && t.MaxMove < 0.15 && t.MaxSpeed < 0.5 && t.PartCount == _craft.parts.Count && step > 0.05f, _tag + " physics warp to 4x and back (step up to " + F(step, "F2") + " s): " + t.Sum);

            yield return HoldControls(t, name, baseStep, baseDv);
            Destroy(t.gameObject);
        }

        /// <summary>What makes a resting craft slide once the whole scene has a velocity: one thing changed at a time.</summary>
        private Rigidbody Shell => _col.ShellAt(AsteroidCollision.D(_rock.transform.InverseTransformPoint(_craft.rootPart.transform.position)));

        private IEnumerator Slide(Tracker t)
        {
            foreach (string arm in new[] { "as it is", "as it is, shift", "no transfer, shift" })
            {
                _col.Momentum = true;
                yield return Guarded(SlideArm(t, arm), arm);
            }
            _col.Momentum = true;
        }

        private IEnumerator SlideArm(Tracker t, string arm)
        {
            yield return Rest(t, arm);
            _col.Momentum = !arm.StartsWith("no");
            Vector3 v0 = _rock.rb.velocity;
            if (arm.EndsWith("shift")) FloatingOrigin.SetOffset(_craft.transform.position + new Vector3(300, -200, 100));
            t.Clear();
            int late = 0; double off = 0;
            for (int i = 0; i < 150; i++)
            {
                yield return Steps(1);
                double d = (Shell.GetPointVelocity(_rock.transform.position) - _rock.rb.velocity).magnitude;
                off = Math.Max(off, d); if (d > 0.01) late++;
            }
            Data("slide, " + arm, "rock velocity " + F(v0.magnitude) + " -> " + F(_rock.rb.velocity.magnitude) + ", shell's velocity differs by up to " + F(off) + " (" + late + " steps over 0.01), resyncs " + _col.Resyncs + ": " + t.Sum);
        }

        /// <summary>Every check starts from a whole craft measured at rest on the wall, put back there if the last check moved it.</summary>
        private IEnumerator Rest(Tracker t, string next)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (_craft.parts.Count != 4 || t.Part == null) break;
                t.Clear();
                yield return Steps(50);
                if (t.Real(50) && t.ContactSteps > 45 && t.MaxSpeed < 0.02 && Thrust() > 1 && _craft.parts.Count == 4) yield break;
                Trace("NOTE " + _tag + " craft not at rest before " + next + ", put back: " + t.Sum);
                StillRock();
                NoseAt(_craft, Vector3.zero, 0.3f);
                Free(); Throttle(1);
                yield return Steps(750);
            }
            throw new Exception(next + " not tested: the craft isn't whole and at rest (" + t.Sum + ")");
        }

        private IEnumerator HoldControls(Tracker t, string name, double baseStep, double baseDv)
        {
            yield return Rest(t, "colliders-off control");
            t.Clear();
            _col.Streaming = false; _col.SetEnabled(false);
            yield return Steps(250);
            Check(t.Real(250) && _craft.parts.Count == 4 && t.MaxMove > 2, _tag + " " + name + " control, colliders disabled: the craft goes through the wall: " + t.Sum + ", field " + F(t.MaxField, "F2"));
            Throttle(0);
            _col.SetEnabled(true); _col.Streaming = true; // no physics step before it is moved out of the rock
            Place(_craft, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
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
            Double3 p = AsteroidCollision.D(_rock.transform.InverseTransformPoint(_craft.rootPart.transform.position));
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
                yield return FlyIn(v, !single);
                Place(v, _chamber + new Vector3(-2, 0, 0), Vector3.right, Vector3.zero);
                yield return Shot(name, v);
                yield return Steps(60); // colliders load, as they would on the way in
                Vector3 wall = Wall(Vector3.right);
                Tracker t = Tracker.On(v, _rock, _col.Field);
                int late = _col.Late;
                Place(v, _chamber + new Vector3(-2, 0, 0), Vector3.right, new Vector3(10, 0, 0));
                yield return Steps(4);
                float vin = t.Velocity.magnitude;
                double worstOut = 0, worstPart = 0, furthest = -99; bool touched = false;
                Part[] pieces = v.parts.ToArray(); // debris counts too
                for (int i = 0; i < 150; i++)
                {
                    bool c = t.Contact;
                    yield return Steps(1);
                    touched |= c;
                    if (touched)
                    {
                        worstOut = Math.Max(worstOut, t.Velocity.magnitude);
                        foreach (Part p in pieces) if (p != null && p.rb != null) worstPart = Math.Max(worstPart, (p.rb.velocity - _rock.rb.GetPointVelocity(p.transform.position)).magnitude);
                    }
                    furthest = Math.Max(furthest, t.LastLocal.x);
                    if (v == null || v.rootPart == null) break;
                }
                yield return Steps(300);
                Check(v != null && v.parts.Count == t.PartCount && t.PartCount == (single ? 1 : 4) && t.Real(450) && Math.Abs(vin - 10) < 0.2 && touched && furthest < wall.x && t.MaxField < 0 && worstOut <= 10.2 && worstPart <= 15 && _col.Late == late,
                    _tag + " " + name + (single ? " (one part)" : " (4-part craft)") + " at " + F(vin, "F2") + " m/s: wall at " + F(wall.x, "F2") + " m, furthest centre " + F(furthest, "F2") + " m, deepest field value "
                    + F(t.MaxField, "F2") + " m, fastest after contact " + F(worstOut, "F2") + " m/s (any part " + F(worstPart, "F2") + "), speed now " + F(t.Velocity.magnitude, "F2") + " m/s, parts " + (v == null ? 0 : v.parts.Count) + "/" + t.PartCount);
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
            Check(n.Real(95) && _impactor.parts.Count == 1 && n.LastLocal.x > _chamber.x + 13 && n.MaxField > 0.4, _tag + " " + name + " control, colliders disabled: passes through to x = " + F(n.LastLocal.x, "F2") + " m, field up to " + F(n.MaxField, "F2"));
            Destroy(n.gameObject);
            Park(_impactor, 40);
            _col.SetEnabled(true); _col.Streaming = true;
        }

        // ---- momentum ----

        /// <summary>How much the rock's velocity against the observer changes in one step because gravity differs between the two.</summary>
        private Vector3 Tide()
        {
            CelestialBody b = _ast.mainBody;
            Vector3d r1 = (Vector3d)_rock.transform.position - b.position, r2 = (Vector3d)_observer.rootPart.transform.position - b.position;
            return (Vector3)((r2 / (r2.magnitude * r2.sqrMagnitude) - r1 / (r1.magnitude * r1.sqrMagnitude)) * (b.gravParameter * Time.fixedDeltaTime));
        }

        private struct Motion { public Vector3 Rock, Ship; public double Energy; }

        // Relative to the observer, which nothing touches; energy in the frame of the common centre of mass, spin included.
        private Motion Moves(Rigidbody[] ship)
        {
            Vector3 frame = _observer.rootPart.rb.velocity;
            Rigidbody[] all = ship.Where(b => b != null).Concat(new[] { _rock.rb }).ToArray();
            Vector3 total = Vector3.zero; float mass = 0;
            foreach (Rigidbody b in all) { total += (b.velocity - frame) * b.mass; mass += b.mass; }
            Vector3 centre = total / mass;
            double e = 0;
            foreach (Rigidbody b in all)
            {
                Vector3 w = Quaternion.Inverse(b.rotation * b.inertiaTensorRotation) * b.angularVelocity;
                e += 0.5 * b.mass * (b.velocity - frame - centre).sqrMagnitude + 0.5 * Vector3.Dot(w, Vector3.Scale(w, b.inertiaTensor));
            }
            Vector3 rock = (_rock.rb.velocity - frame) * _rock.rb.mass;
            return new Motion { Rock = rock, Ship = total - rock, Energy = e };
        }

        private IEnumerator RockMass(double mass)
        {
            _rock.FindModuleImplementing<ModuleAsteroidInfo>().currentMassVal = mass;
            yield return Steps(30);
            if (Math.Abs(_rock.rb.mass - mass) > mass * 0.05) throw new Exception("asteroid mass is " + _rock.rb.mass + " t, not " + mass);
        }

        /// <summary>Vessels thrown about in the cave. The common centre of mass is at rest, so nothing drifts off.</summary>
        private IEnumerator Thrown(string name, double rockMass, Vector3 velocity, int steps, bool control, params Vessel[] vessels)
        {
            yield return RockMass(rockMass);
            Throttle(0);
            Rigidbody[] ship = vessels.SelectMany(v => v.parts).Where(p => p.rb != null).Select(p => p.rb).ToArray();
            float m = ship.Sum(b => b.mass), M = _rock.rb.mass;
            StillRock();
            _rock.rb.velocity = _observer.rootPart.rb.velocity;
            foreach (Vessel v in vessels) v.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
            for (int i = 0; i < vessels.Length; i++) Place(vessels[i], _chamber + new Vector3(-6.5f * i, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(25);
            StillRock();
            _rock.rb.velocity = _observer.rootPart.rb.velocity - WorldDir(velocity) * (m / (m + M));
            for (int i = 0; i < vessels.Length; i++) Place(vessels[i], _chamber + new Vector3(-6.5f * i, 0, 0), Vector3.right, velocity);
            Tracker t = Tracker.On(vessels[0], _rock, _col.Field);
            yield return Steps(3);
            Vector3 tide = Vector3.zero;
            Motion a = Moves(ship), b = a;
            _col.Limited = 0; _col.LeastScale = 1;
            double top = a.Energy;
            for (int i = 0; i < steps; i++) { tide += Tide(); yield return Steps(1); b = Moves(ship); top = Math.Max(top, b.Energy); }
            Vector3 gave = a.Ship - b.Ship + tide * m, got = b.Rock - a.Rock - tide * M;
            double ratio = Vector3.Dot(got, gave.normalized) / gave.magnitude, lost = (got - gave).magnitude / gave.magnitude;
            string line = _tag + " momentum, " + name + ": vessels " + F(m, "F3") + " t, rock " + F(M, "F3") + " t, " + F(velocity.magnitude, "F1") + " m/s: gave " + F(gave.magnitude) + " t m/s, rock got ratio " + F(ratio, "F3")
                + ", total momentum error " + F(lost * 100, "F1") + " % of it; energy " + F(a.Energy, "F3") + " kJ, highest " + F(top, "F3") + ", at end " + F(b.Energy, "F3") + ", limited " + _col.Limited + " times, least factor " + F(_col.LeastScale, "F3") + "; " + t.Sum + ", deepest field value " + F(t.MaxField, "F2");
            bool real = t.Real(steps) && t.ContactSteps > 0;
            if (control) Check(real && ratio < 0.15 && t.MaxSpeed <= velocity.magnitude * 1.02, line + " (transfer off here: the rock must get nothing and the vessel never be faster than at the start)");
            else
            {
                Check(real && t.MaxField < 0 && lost < 0.2 && top < a.Energy * 1.02, line + " (limits: 20 % of the momentum, 2 % of the energy)");
            }
            Destroy(t.gameObject);
            foreach (Vessel v in vessels) Park(v, v == _craft ? 30 : 40);
            yield return Steps(5);
        }

        /// <summary>Vessels pressed against the wall with a steady acceleration of their own.</summary>
        private IEnumerator Pressed(string name, double rockMass, float push, params Vessel[] vessels)
        {
            yield return RockMass(rockMass);
            Throttle(0);
            StillRock();
            _rock.rb.velocity = _observer.rootPart.rb.velocity;
            for (int i = 0; i < vessels.Length; i++) Place(vessels[i], _chamber + new Vector3(-3, 2.5f * i, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            StillRock();
            for (int i = 0; i < vessels.Length; i++) NoseAt(vessels[i], new Vector3(0, 2.5f * i, 0), 0.3f);
            Rigidbody[] ship = vessels.SelectMany(v => v.parts).Where(p => p.rb != null).Select(p => p.rb).ToArray();
            float m = ship.Sum(b => b.mass), M = _rock.rb.mass;
            foreach (Vessel v in vessels) v.ActionGroups.SetGroup(KSPActionGroup.SAS, false);
            Tracker t = Tracker.On(vessels[0], _rock, _col.Field);
            Vector3 dir = WorldDir(Vector3.right);
            _col.ExtraAcceleration = push;
            for (int i = 0; i < 100; i++) { foreach (Rigidbody b in ship) if (b != null) b.AddForce(dir * push, ForceMode.Acceleration); yield return Steps(1); }
            t.Clear();
            Vector3 p0 = _rock.rb.velocity - _observer.rootPart.rb.velocity;
            for (int i = 0; i < 100; i++) { foreach (Rigidbody b in ship) if (b != null) b.AddForce(dir * push, ForceMode.Acceleration); yield return Steps(1); }
            float acc = Vector3.Dot(_rock.rb.velocity - _observer.rootPart.rb.velocity - p0, dir) / 2, want = push * m / (m + M);
            Check(t.Real(100) && acc / want > 0.85 && acc / want < 1.15 && t.MaxField < 0, _tag + " momentum, " + name + ": vessels " + F(m, "F3") + " t pressed at " + F(push, "F1") + " m/s2 accelerate the " + F(M, "F3") + " t rock at " + F(acc, "F4")
                + " m/s2, expected " + F(want, "F4") + ", ratio " + F(acc / want, "F3") + "; " + t.Sum);
            _col.ExtraAcceleration = 0;
            Destroy(t.gameObject);
            _rock.rb.velocity = _observer.rootPart.rb.velocity;
            foreach (Vessel v in vessels) Park(v, v == _craft ? 30 : 40);
            yield return Steps(5);
        }

        private IEnumerator MomentumCheck()
        {
            var info = _rock.FindModuleImplementing<ModuleAsteroidInfo>();
            double mass = info.currentMassVal;
            Vector3 parking = _parking;
            _parking = _outward * 300;
            Park(_craft, 30); Park(_impactor, 40);
            double craft = _craft.GetTotalMass();
            yield return Shot("momentum");
            Vector3 x = Vector3.right, slant = new Vector3(1, 0.7f, 0.3f).normalized;
            yield return Guarded(Thrown("4-part craft", 5, x * 5, 150, false, _craft), "momentum");
            yield return Guarded(Thrown("rattling 10 s, rock a third of the craft", craft / 3, slant * 3, 500, true, _craft), "momentum");
            yield return WholeCraft();
            if (Only.Contains("momentumall"))
            {
                yield return Guarded(Thrown("one part", 5, x * 10, 100, false, _impactor), "momentum");
                yield return Guarded(Thrown("one part, slow", 5, x, 550, false, _impactor), "momentum");
                yield return Guarded(Thrown("one part, glancing", 5, slant * 10, 100, false, _impactor), "momentum");
                yield return WholeCraft();
                yield return Guarded(Thrown("rock as heavy as the craft", craft, x * 5, 150, false, _craft), "momentum");
                yield return WholeCraft();
                yield return Guarded(Thrown("rock a fifth of the craft", craft / 5, x * 5, 150, false, _craft), "momentum");
                yield return WholeCraft();
                yield return Guarded(Thrown("rattling 20 s, one part", 5, slant * 5, 1000, false, _impactor), "momentum");
                yield return Guarded(Thrown("rattling 20 s, rock a third of the craft", craft / 3, slant * 3, 1000, false, _craft), "momentum");
                yield return WholeCraft();
                yield return Guarded(Thrown("rattling 20 s, two vessels, light rock", craft, slant * 3, 1000, false, _craft, _impactor), "momentum");
                yield return WholeCraft();
                yield return Guarded(Pressed("pressed", 5, 4, _craft), "momentum");
                yield return Guarded(Pressed("pressed hard, light rock", craft, 12, _craft), "momentum");
                yield return WholeCraft();
                yield return Guarded(Pressed("two vessels pressed", 5, 4, _craft, _impactor), "momentum");
                
                {
                    _col.Momentum = false;
                    yield return Guarded(Thrown("control, impulses not passed on", 5, x * 10, 100, true, _impactor), "momentum");
                    _col.Momentum = true;
                }
            }
            _parking = parking;
            Park(_craft, 30); Park(_impactor, 40);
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
            yield return FlyIn(k, false);
            Vector3 spin = WorldDir(new Vector3(0.3f, 0.2f, 1).normalized) * 0.06f;
            _rock.rb.angularVelocity = spin;
            Place(k, _chamber, Vector3.up, Vector3.zero);
            yield return Shot("kerbal", k);
            yield return Steps(25);
            Tracker t = Tracker.On(k, _rock, _col.Field);
            Place(k, _chamber, Vector3.up, new Vector3(0.5f, 0.3f, 0.2f));
            t.Cut();
            int late = _col.Late;
            float turned = 0; int states = 0, back = 0; string last = "";
            var seen = new HashSet<string>();
            double extent = 0;
            Vector3 lo = Vector3.one * 99, hi = -lo;
            Time.timeScale = 4; Time.maximumDeltaTime = 0.1f;
            float next = Time.realtimeSinceStartup + 60;
            for (int i = 0; i < steps && k != null; i++)
            {
                Budget();
                yield return new WaitForFixedUpdate();
                turned += _rock.rb.angularVelocity.magnitude * Time.fixedDeltaTime;
                lo = Vector3.Min(lo, t.LastLocal); hi = Vector3.Max(hi, t.LastLocal);
                string s = eva.fsm.currentStateName + (eva.isRagdoll ? " ragdoll" : "");
                if (s != last) { last = s; states++; seen.Add(s); }
                Vector3 away = t.LastLocal - _chamber;
                if (Vector3.Dot(away, _outward) > 12 && Vector3.Dot(t.Velocity, _outward) > 0) // drifting out of the mouth: back in, as with a jetpack
                { back++; k.rootPart.rb.AddForce(WorldDir(-_outward) * (Vector3.Dot(t.Velocity, _outward) + 0.3f), ForceMode.VelocityChange); }
                if (i % 3000 == 2999 && !eva.isRagdoll) // off the wall again, to show it isn't stuck and to reach another wall
                    k.rootPart.rb.AddForce(WorldDir((_chamber - t.LastLocal).normalized) * 0.6f, ForceMode.VelocityChange);
                if (Time.realtimeSinceStartup > next) { next += 60; Trace("  " + _tag + " kerbal step " + i + "/" + steps); }
            }
            Time.timeScale = 1; Time.maximumDeltaTime = _maxDelta;
            extent = (hi - lo).magnitude;
            Check(k != null && t.Real(steps - 18) && t.MaxField < 0.05 && t.MaxSpeed < 2 && t.ContactSteps > 100 && turned > 10 && extent > 5 && _col.Late == late,
                _tag + " kerbal floats inside for " + F(t.Steps * 0.02, "F0") + " s while the asteroid turns " + F(turned * Mathf.Rad2Deg, "F0") + " deg: ranged over " + F(extent, "F1") + " m, " + t.Sum
                + ", deepest field value " + F(t.MaxField, "F2") + " m, states " + string.Join("/", seen.ToArray()) + " (" + states + " changes), turned back in the tunnel " + back + " times");
            // not stuck: pushed off the wall it must leave
            t.Clear();
            Vector3 from = t.LastLocal;
            if (k != null) k.rootPart.rb.AddForce(WorldDir((_chamber - from).normalized) * 0.8f, ForceMode.VelocityChange);
            yield return Steps(150);
            Check(t.Real(150) && t.MaxMove > 1, _tag + " kerbal pushed off the wall leaves it: " + t.Sum);
            // control
            _col.Streaming = false; _col.SetEnabled(false);
            Place(k, _chamber, Vector3.up, new Vector3(0, 0, -2));
            t.Clear();
            yield return Steps(400);
            Check(t.Real(400) && t.MaxField > 0.4, _tag + " kerbal control, colliders disabled: drifts into rock, field up to " + F(t.MaxField, "F2"));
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
            yield return FlyIn(claw, true);
            Place(claw, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(60);
            Vector3 wall = Wall(Vector3.right);
            NoseAt(claw, Vector3.zero, 0.6f, 0.4f);
            yield return Shot("claw");
            int parts = claw.parts.Count;
            foreach (ModuleEngines e in claw.parts.SelectMany(p => p.FindModulesImplementing<ModuleEngines>())) e.Activate();
            _throttle = 0.2f;
            for (int i = 0; i < 600 && clawPart.vessel != _ast && _rock.vessel != clawPart.vessel; i++)
            {
                yield return Steps(1);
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
            if (_whileClawed != null) yield return Guarded(_whileClawed(ship, core), "claw digs");
            if (_tag == "S") yield break; // the ship was loaded anew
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
            Vector3 v0 = _rock.rb.velocity - _observer.rootPart.rb.velocity, tide = Vector3.zero;
            _throttle = 1;
            for (int i = 0; i < 500; i++) { tide += Tide(); yield return Steps(1); }
            float thrust = ship.SelectMany(p => p.FindModulesImplementing<ModuleEngines>()).Sum(e => e.finalThrust);
            float gained = (_rock.rb.velocity - _observer.rootPart.rb.velocity - v0 - tide).magnitude, fair = thrust * 10 / (float)whole.GetTotalMass();
            Check(thrust > 1 && t.Real(500) && gained > fair * 0.7 && gained < fair * 1.3 && t.ContactSteps == 0 && t.MaxMove < 0.3 && whole.parts.Count == parts + 1, _tag + " claw: thrust " + F(thrust, "F2") + " kN for 10 s without self-collision (rock gained " + F(gained, "F5") + " of " + F(fair, "F5") + " m/s): " + t.Sum);
            _throttle = 0;
            t.Clear();
            Vector3 w0 = _rock.rb.angularVelocity;
            _pitch = 1;
            yield return Steps(300);
            _pitch = 0;
            float turnedBy = (_rock.rb.angularVelocity - w0).magnitude;
            Check(t.Real(300) && turnedBy > 1e-6f && t.ContactSteps == 0 && t.MaxMove < 0.5 && whole.parts.Count == parts + 1, _tag + " claw: pitch command for 6 s without self-collision (rock spin changed " + F(turnedBy, "E1") + " rad/s): " + t.Sum);
            t.Clear();
            foreach (Part p in whole.parts) if (p.rb != null) { Vector3 w = WorldDir(Vector3.forward) * 0.05f; p.rb.angularVelocity = w; p.rb.velocity = _rock.rb.velocity + Vector3.Cross(w, p.rb.worldCenterOfMass - _rock.rb.worldCenterOfMass); }
            yield return Steps(500);
            Check(t.Real(500) && _rock.rb.angularVelocity.magnitude > 0.04f && t.ContactSteps == 0 && t.MaxMove < 0.5 && whole.parts.Count == parts + 1, _tag + " claw: whole vessel turning at " + F(_rock.rb.angularVelocity.magnitude, "F3") + " rad/s: " + t.Sum);
            t.Clear();
            TimeWarp.fetch.Mode = TimeWarp.Modes.LOW;
            TimeWarp.SetRate(3, true, false);
            yield return Steps(150);
            float bigStep = Time.fixedDeltaTime;
            TimeWarp.SetRate(0, true, false);
            yield return Steps(50);
            Check(t.Real(200) && bigStep > 0.05f && t.ContactSteps == 0 && t.MaxMove < 0.5 && whole.parts.Count == parts + 1, _tag + " claw: physics warp 4x: " + t.Sum);
            t.Clear();
            whole.ctrlState.mainThrottle = 0;
            TimeWarp.fetch.Mode = TimeWarp.Modes.HIGH;
            TimeWarp.SetRate(2, true, false);
            yield return new WaitForSecondsRealtime(3);
            bool packed = whole.packed;
            TimeWarp.SetRate(0, true, false);
            yield return Until(() => !whole.packed, 30, "end of warp");
            yield return Steps(150);
            Check(packed && t.Kinematic > 0 && t.Steps >= 148 && t.ContactSteps == 0 && t.MaxMove < 0.5 && t.MaxSpeed < 1 && whole.parts.Count == parts + 1, _tag + " claw: warp on rails: " + t.Sum);
            // released: it must collide again
            node.Release();
            yield return Steps(100);
            Vessel free = clawPart.vessel;
            _craft = free;
            _ast = _rock.vessel;
            bool apart = free != _rock.vessel;
            string after = ignored();
            Ranges(_ast); Ranges(free); // new vessels start with the game's short ranges
            Check(apart && after.Split(' ')[2] != "0" && after.Split(' ')[0] == after.Split(' ')[2], _tag + " claw released: rock and ship pairs that can collide again: " + after);
            if (apart)
            {
                // shows also that the contact probes above would have noticed
                StillRock();
                t.Vessel = free; t.Clear();
                Place(free, _chamber + new Vector3(-2, 0, 0), Vector3.left, new Vector3(2, 0, 0)); // tail first, or the claw grabs again
                yield return Steps(400);
                Check(t.ContactSteps > 0 && t.Real(400) && free.parts.Count == parts, _tag + " claw released: the ship now hits the wall: " + t.Sum);
            }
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
            _col.Remove(false);
            yield return Steps(5);
            _tag += " r2000";
            foreach (Vessel v in new[] { _ast, _craft, _observer, _impactor }) Ranges(v);
            Func<bool> ready = () => new[] { _ast, _craft, _observer, _impactor }.All(v => v != null && v.loaded && !v.packed && v.parts.All(p => p.rb != null && !p.rb.isKinematic));
            yield return Until(ready, 60, "everything to unpack for the large asteroid");
            Trace("NOTE large: " + string.Join(", ", new[] { _ast, _craft, _observer, _impactor }.Select(v => v.vesselName + " packed " + v.packed).ToArray()));
            var w = Stopwatch.StartNew();
            Shape s = ShapeRecipe.Parse(Noisy("large", R)).Build(new ShapeContext { Radius = R, Seed = 11 });
            Locate(s, 1980, 2020);
            _parking = _outward * 2100;
            DensityField field = _field = Carve(s, Voxel, _chamber);
            Data("field", "built and carved in " + F(w.Elapsed.TotalMilliseconds, "F0") + " ms, edited chunks " + field.EditedChunkCount);
            // the asteroid moves, so that its surface comes to the craft and the craft stays at the origin
            _ast.SetPosition(_ast.transform.position + _craft.transform.position - World(_mouth + _outward * 60));
            _rock.rb.position = _rock.transform.position;
            Physics.SyncTransforms();
            StillRock();
            Place(_observer, _outward * 2200, Vector3.up, Vector3.zero, 20); // nothing else may be where the rock now is
            Park(_impactor, 40); Park(_craft, 30);
            foreach (Vessel v in FlightGlobals.VesselsLoaded) if (v != _ast) NoteSpawn(v, "when the large rock appears", 20);
            yield return Draw(60);
            MassShape mass = MassShape.Of(s, R * 1.05);
            _col = AsteroidCollision.Create(_rock, field, mass, template);
            yield return Until(() => _col.Active, 20, "the mod's colliders to take over");
            yield return Steps(5);
            yield return FlyIn(_craft, true);
            Place(_craft, _chamber, Vector3.right, Vector3.zero);
            yield return Guarded(Costs(field), "large costs");
            Check(ready(), _tag + " everything is unpacked");
            Data("shell", "moves taken over " + _col.Resyncs + ", largest " + F(_col.LargestMove, "F5") + " m, rock written back " + _col.WroteBack + ", shells " + _col.Shells);
            Data("inertia in use", _rock.rb.inertiaTensor.ToString("E2"));
            Data("distance", F((_rock.transform.position - _craft.transform.position).magnitude, "F0") + " m from the asteroid's centre");
            RayCheck(_tag + ": ");
            for (int i = 1; i <= HoldRepeats; i++) yield return Guarded(Hold(3000, "hold" + (i > 1 ? i.ToString() : ""), false), "large hold " + i);
            Throttle(1);
            Free();
            Tracker t = Tracker.On(_craft, _rock, field);
            Vector3 wall = Wall(Vector3.right);
            NoseAt(_craft, Vector3.zero, 0.3f);
            yield return Steps(1500);
            t.Clear(); yield return Steps(400);
            Check(t.Real(400) && t.ContactSteps > 380 && t.MaxMove < 0.05, _tag + " resting before the shift: " + t.Sum);
            double limStep = t.MaxStep * 1.25 + 5e-5, limDv = t.MaxDv * 1.25 + 5e-4;
            t.Clear();
            Vector3 shiftFrom = _craft.rootPart.transform.position;
            FloatingOrigin.SetOffset(_craft.transform.position + new Vector3(300, -200, 100));
            float shifted = (_craft.rootPart.transform.position - shiftFrom).magnitude;
            yield return Steps(150);
            Check(limDv < 0.05 && shifted > 300 && t.Real(150) && t.ContactSteps > 135 && t.MaxMove < 0.05 && t.MaxStep <= limStep && t.MaxDv <= limDv, _tag + " floating origin shifted: " + t.Sum + " (limits " + F(limStep, "F5") + " m, " + F(limDv, "F5") + " m/s)");
            t.Clear();
            FlightGlobals.ForceSetActiveVessel(_observer);
            yield return Steps(400);
            bool held = t.Real(400) && t.ContactSteps > 360 && t.MaxMove < 0.05;
            string at = t.Sum; double ms = t.MaxStep, md = t.MaxDv;
            t.Clear(); yield return Steps(750);
            Data("resting noise while not active", t.Sum);
            Check(held && t.Real(750) && Thrust() > 1 && FlightGlobals.ActiveVessel == _observer && ms <= Math.Max(limStep, t.MaxStep * 1.25 + 5e-5) && md <= Math.Max(limDv, t.MaxDv * 1.25 + 5e-4), _tag + " switched to the observer " + F((_observer.transform.position - _craft.transform.position).magnitude, "F0") + " m away: " + at);
            FlightGlobals.ForceSetActiveVessel(_craft);
            yield return Steps(100);
            Destroy(t.gameObject);
            Throttle(0);
            yield return Guarded(Impacts("impact"), "large impact");
        }
    }
}
