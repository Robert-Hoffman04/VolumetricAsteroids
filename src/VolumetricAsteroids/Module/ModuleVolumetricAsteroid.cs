using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Replaces the asteroid's picture by a surface made from its density field. and its collision by one
    /// that follows caves. On any failure stock's own picture and colliders stay or come back.
    /// </summary>
    public class ModuleVolumetricAsteroid : PartModule
    {
        private sealed class Plan
        {
            public LodSurface Surface;
            public ShapeNode Resolved;
            public double Extent, Ms;
            public MassShape Mass;
            public AsteroidSave Save;      // what was saved, or null
            public HeightField Heights;
            public readonly AsteroidSave.PackCache Packs = new AsteroidSave.PackCache();
            public string Unreadable;      // why what was saved can't be used
            public Exception Error;
        }

        private enum Phase { Off, WaitForStock, Building, Surfacing, Shown, Failing, Failed }

        private Phase _phase;
        private float _since;
        private Renderer _stock;
        private Material _made;
        private volatile Plan _plan;
        private MassShape _mass;
        private bool _destroyed;
        // saved
        private ConfigNode _saved;
        private double _voxel, _radius;
        private string _data, _unreadable;                // text as saved; text that couldn't be read is kept for good
        private HeightField _heights;
        private bool _ready;                              // what is below is known
        private readonly Dictionary<ChunkCoord, sbyte[]> _edits = new Dictionary<ChunkCoord, sbyte[]>(); // only digs that are shown
        private bool _stale;                              // _data is older than _edits
        private int _change;                              // counts changes of _edits
        private volatile Tuple<int, string, double> _encoded; // made in the background, for a change
        private bool _encoding;
        private AsteroidSave.PackCache _packs = new AsteroidSave.PackCache();
        private float _changed;
        private float _holdSince = -1;
        private bool _warned;
        /// <summary>For testing.</summary>
        public static bool NoHold;
        public const string DataKey = "asteroidData", UnreadableKey = "unreadableData";

        public AsteroidSurface Surface { get; private set; }
        public AsteroidCollision Collision { get; private set; }
        public DensityField Field { get; private set; }
        public string RecipeName { get; private set; }
        public string Error { get; private set; }
        public bool Shown => _phase == Phase.Shown;
        public bool HasFailed => _phase == Phase.Failed;
        public double BuildMs { get; private set; }
        public double Extent { get; private set; }
        public Renderer StockRenderer => _stock;

        public override void OnLoad(ConfigNode node)
        {
            _saved = node.GetNode(ShapeRecipe.NodeName) ?? _saved;
            _data = node.GetValue(DataKey) ?? _data;
            _unreadable = node.GetValue(UnreadableKey) ?? _unreadable;
            Read(node, "voxelSize", ref _voxel);
            Read(node, "shapeRadius", ref _radius);
        }

        private static void Read(ConfigNode n, string key, ref double v)
        {
            if (double.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0) v = d;
        }

        public override void OnSave(ConfigNode node)
        {
            try { UpdateData(); } catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] digs couldn't be saved: " + e.Message); }
            if (_data != null) node.AddValue(DataKey, _data);
            if (_unreadable != null) node.AddValue(UnreadableKey, _unreadable);
            if (_saved == null || !(_voxel > 0)) return;
            node.AddNode(_saved.CreateCopy());
            node.AddValue("voxelSize", _voxel.ToString("G17", CultureInfo.InvariantCulture));
            node.AddValue("shapeRadius", _radius.ToString("G17", CultureInfo.InvariantCulture));
        }

        /// <summary>What a save made now would hold, or null. Digs in progress aren't in it.</summary>
        public AsteroidSave Current => !_ready ? null : new AsteroidSave { VoxelSize = _voxel, Radius = _radius, Recipe = ConfigNodeAdapter.ToShapeNode(_saved), Heights = _heights, Chunks = _edits };
        public double EncodeMs { get; private set; }
        public int SavedLength => _data?.Length ?? 0;

        /// <summary>Saves that had to wait for the data because the last digs were too recent.</summary>
        public int SyncEncodes { get; private set; }
        public bool EncodePending => _stale;

        // While nothing is dug the data is made ahead in the background, so that a save needn't wait for it.
        private void EncodeAhead()
        {
            if (_encoded != null) TakeEncoded();
            if (!_ready || !_stale || _encoding || Time.realtimeSinceStartup - _changed < 0.5f) return;
            AsteroidSave now = Current;
            now.Chunks = new Dictionary<ChunkCoord, sbyte[]>(_edits); // the arrays never change
            int change = _change;
            AsteroidSave.PackCache packs = _packs;
            _encoding = true;
            WorkQueue.Add(() =>
            {
                string text = null;
                var w = System.Diagnostics.Stopwatch.StartNew();
                try { text = now.ToText(packs); } catch (Exception) { } // the save itself tries again and reports
                _encoded = Tuple.Create(change, text, w.Elapsed.TotalMilliseconds);
            });
        }

        private void TakeEncoded()
        {
            Tuple<int, string, double> e = _encoded;
            if (e == null) return;
            _encoded = null; _encoding = false;
            if (e.Item2 == null || e.Item1 != _change) { _changed = Time.realtimeSinceStartup; return; }
            _data = e.Item2; _stale = false; EncodeMs = e.Item3;
            Warn();
        }

        private void UpdateData()
        {
            if (!_ready || !_stale) return;
            TakeEncoded();
            if (!_stale) { return; }
            SyncEncodes++;
            var w = System.Diagnostics.Stopwatch.StartNew();
            _data = Current.ToText(_packs);
            _stale = false;
            EncodeMs = w.Elapsed.TotalMilliseconds;
            Warn();
        }

        private void Warn()
        {
            if (_data.Length <= AsteroidSave.Budget || _warned) return;
            _warned = true;
            Debug.LogWarning("[VolumetricAsteroids] " + vessel?.vesselName + " takes " + _data.Length / 1024 + " kB in the save");
        }

        private bool Opening => _data != null && (_phase == Phase.WaitForStock || _phase == Phase.Building || _phase == Phase.Surfacing || _phase == Phase.Shown && !(Collision != null && Collision.Active));

        // Craft may be in a tunnel, which the game's closed colliders don't have, so nothing near gets physics before ours are in use.
        private void HoldCraft()
        {
            if (NoHold || !Opening || !NearOpening()) { _holdSince = -1; return; }
            if (_holdSince < 0) _holdSince = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - _holdSince < 60) OrbitPhysicsManager.HoldVesselUnpack(3);
        }

        private bool NearOpening()
        {
            float reach = (float)Math.Max(Extent, _radius * 3) + 100;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
                if (v == vessel ? v.parts.Count > 1 : (v.GetWorldPos3D() - part.transform.position).magnitude < reach) return true;
            return false;
        }

        public override void OnStart(StartState state)
        {
            if (!HighLogic.LoadedSceneIsFlight) return;
            KeepCentre();
            _phase = Phase.WaitForStock;
            _since = Time.realtimeSinceStartup;
        }

        // Stock KSP (1.12) takes a packed asteroid's centre from its collider, 11.6 m off in a class F, and puts the rock there for it. After
        // unpacking it is CoMOffset again, as it was when the orbit was saved. So use that all the time, or craft aren't where they were.
        private void KeepCentre()
        {
            if (vessel != null && vessel.packed && part.rb != null && (part.rb.centerOfMass - part.CoMOffset).sqrMagnitude > 1e-8f) part.rb.centerOfMass = part.CoMOffset;
        }

        private void FixedUpdate()
        {
            if (_phase != Phase.Off && _phase != Phase.Failed) KeepCentre();
        }

        private void Update()
        {
            if (_phase == Phase.Off || _phase == Phase.Failed) return;
            try
            {
                HoldCraft();
                EncodeAhead();
                if (_phase == Phase.Failing && !NearRock()) { _phase = Phase.Failed; Clear(); }
                else if (_phase == Phase.WaitForStock) WaitForStock();
                else if (_phase == Phase.Building && _plan != null) StartSurface(_plan);
                // something else may switch stock's renderer on again
                else if (_phase == Phase.Shown)
                {
                    if (_stock != null && _stock.enabled) _stock.enabled = false;
                    if (Collision == null) StartCollision();
                }
            }
            catch (Exception e) { Fail(e); }
        }

        private void WaitForStock()
        {
            PAsteroid pa = part.GetComponentInChildren<PAsteroid>();
            Renderer r = pa != null ? pa.VisualRenderer : null;
            MeshFilter f = r != null ? r.GetComponent<MeshFilter>() : null;
            var stock = part.FindModuleImplementing<ModuleAsteroid>();
            if (f == null || f.sharedMesh == null || stock == null || pa.volume <= 0)
            {
                if (Time.realtimeSinceStartup - _since > 30) throw new InvalidOperationException("stock made no asteroid");
                return;
            }
            _stock = r;
            Mesh mesh = f.sharedMesh;
            if (!mesh.isReadable) throw new InvalidOperationException("stock's mesh can't be read");
            Vector3[] v = mesh.vertices;
            int[] tris = mesh.triangles;
            if (v.Length == 0 || tris.Length == 0) throw new InvalidOperationException("stock's mesh is empty");
            // Stock's volume is that of a sphere with the mean vertex height.
            double radius = _radius > 0 ? _radius : Math.Pow(pa.volume / 4.1887902047863905, 1.0 / 3), voxel = _voxel;
            string url = stock.prefabBaseURL ?? "", type = stock.currentState == 2 ? "secondary" : "primary";
            string size = url.LastIndexOf('_') is int u && u >= 0 ? url.Substring(u + 1) : "";
            long seed = stock.seed;
            ShapeNode saved = _saved != null ? ConfigNodeAdapter.ToShapeNode(_saved) : null;
            List<ShapeRecipe> all = Recipes.All;
            string data = _data;
            _phase = Phase.Building;
            WorkQueue.Add(() => _plan = Make(data, saved, () => ShapeRecipe.Select(all, size, type, seed), v, tris, radius, voxel, seed));
        }

        // In the background.
        private static Plan Make(string data, ShapeNode saved, Func<ShapeRecipe> select, Vector3[] v, int[] tris, double radius, double voxel, long seed)
        {
            var plan = new Plan();
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                HeightField heights = null;
                Shape BuildSaved()
                {
                    AsteroidSave read = AsteroidSave.FromText(data, plan.Packs);
                    heights = read.Heights;
                    Shape built = ShapeRecipe.Parse(read.Recipe).Build(new ShapeContext { Radius = read.Radius, Seed = seed, Stock = Stock });
                    radius = read.Radius; voxel = read.VoxelSize;
                    plan.Save = read;
                    return built;
                }
                Shape Fresh() => (saved != null ? ShapeRecipe.Parse(saved) : select()).Build(new ShapeContext { Radius = radius, Seed = seed, Stock = Stock });
                HeightField Stock()
                {
                    if (heights != null) return heights;
                    var xyz = new double[v.Length * 3];
                    for (int i = 0; i < v.Length; i++) { xyz[3 * i] = v[i].x; xyz[3 * i + 1] = v[i].y; xyz[3 * i + 2] = v[i].z; }
                    return heights = HeightField.FromMesh(xyz, tris, 128);
                }
                Shape shape = null;
                if (data != null)
                    try { shape = BuildSaved(); }
                    catch (SaveException e) { plan.Unreadable = e.Message; heights = null; }
                if (shape == null)
                    try { shape = Fresh(); }
                    catch (ShapeException) when (plan.Unreadable != null) { saved = null; shape = Fresh(); } // the recipe beside it is damaged too
                plan.Heights = heights; // set only if the recipe uses it
                plan.Resolved = shape.Resolved;
                plan.Extent = ShapeExtent.Outer(shape, radius);
                if (!(voxel > 0)) voxel = plan.Extent < 9 ? 0.25 : plan.Extent < 500 ? 0.5 : 1;
                var field = new DensityField(shape, voxel);
                if (plan.Save != null) field.Load(plan.Save.Chunks);
                var s = new LodSurface { Field = field, OriginStep = plan.Extent < 8000 ? 0 : 1000 };
                if (shape.Resolved.Nodes.Count == 1 && shape.Resolved.Nodes[0].Get("type") == "stock" && shape.Resolved.Nodes[0].Values.Count == 1)
                {
                    // the same heights as stock's mesh, so that the colours are the same
                    s.LowestRadius = double.MaxValue;
                    foreach (Vector3 p in v)
                    {
                        s.LowestRadius = Math.Min(s.LowestRadius, p.magnitude);
                        s.HighestRadius = Math.Max(s.HighestRadius, p.magnitude);
                    }
                }
                else ShapeExtent.Heights(shape, plan.Extent, 1000, out s.LowestRadius, out s.HighestRadius);
                plan.Mass = MassShape.Of(shape, plan.Extent);
                plan.Surface = s;
                plan.Ms = watch.Elapsed.TotalMilliseconds;
            }
            catch (Exception e) { plan.Error = e; }
            return plan;
        }

        private void StartSurface(Plan plan)
        {
            if (plan.Error != null) throw plan.Error;
            if (_stock == null) throw new InvalidOperationException("stock's asteroid is gone");
            RecipeName = plan.Resolved.Get("name");
            if (plan.Unreadable != null)
            {
                Debug.LogWarning("[VolumetricAsteroids] " + vessel.vesselName + " has saved digs that can't be used (" + plan.Unreadable + "); it starts undug, and the data stays in the save");
                _unreadable = _data; _data = null;
            }
            if (plan.Save != null) foreach (var c in plan.Save.Chunks) _edits[c.Key] = c.Value;
            _packs = plan.Packs;
            Field = plan.Surface.Field; Extent = plan.Extent; BuildMs = plan.Ms;
            Material m = RockMaterial.For(_stock, plan.Extent, out bool made);
            if (made) _made = m;
            Surface = AsteroidSurface.Create(_stock.transform, plan.Surface, plan.Extent, _stock, m, RockMaterial.Cut(_stock), part);
            Surface.Failed = Fail;
            Surface.First = () =>
            {
                _stock.enabled = false;
                _phase = Phase.Shown;
                _saved = ConfigNodeAdapter.ToConfigNode(plan.Resolved);
                _voxel = Field.VoxelSize;
                _heights = plan.Heights;
                if (plan.Save != null) _radius = plan.Save.Radius;
                if (!(_radius > 0)) _radius = Math.Pow(part.GetComponentInChildren<PAsteroid>().volume / 4.1887902047863905, 1.0 / 3);
                _ready = true;
                if (_data == null) _stale = true;
            };
            AsteroidSave.PackCache packs = _packs;
            Surface.Dug = chunks =>
            {
                foreach (ChunkCoord c in chunks) 
                {
                    sbyte[] e = Field.Edited(c);
                    if (e == null) continue;
                    _edits[c] = e;
                    ChunkCoord at = c;
                    // packed ahead, so that a save while digging is quick
                    WorkQueue.Add(() => { try { packs.Chunk(at, e); } catch (Exception) { } });
                }
                _stale = true; _change++; _changed = Time.realtimeSinceStartup;
            };
            _mass = plan.Mass;
            _phase = Phase.Surfacing;
        }

        private void StartCollision()
        {
            Collider template = null;
            foreach (Collider c in part.GetComponentInChildren<PAsteroid>().GetComponentsInChildren<Collider>(true)) if (!c.isTrigger) { template = c; break; }
            if (template == null || part.rb == null) return; // the game is still making them
            Collision = AsteroidCollision.Create(part, Field, _mass, template);
            Collision.Failed = Fail;
            Surface.Collision = Collision;
        }

        /// <summary>Removes a ball of rock; place in the asteroid's own coordinates. False if there is nothing to dig in yet.</summary>
        public bool DigSphere(Double3 centre, double radius) => DigCapsule(centre, centre, radius);

        /// <summary>Removes a capsule of rock. Rock held by a claw stays.</summary>
        public bool DigCapsule(Double3 from, Double3 to, double radius)
        {
            if (_phase != Phase.Shown || Surface == null || Collision == null || !Collision.Active || !(radius > 0)) return false;
            IDigShape dig = new DigCapsule(from, to, radius);
            Double3[] grips = Grips();
            if (grips.Length > 0) dig = new DigExcept(dig, grips, Settings.GripRadius);
            Surface.Dig(dig);
            return true;
        }

        /// <summary>Where claws hold this asteroid, in its own coordinates.</summary>
        public Double3[] Grips()
        {
            var list = new List<Double3>();
            foreach (Part p in vessel.parts)
            {
                if (p == part || p.parent != part && part.parent != p) continue;
                var claw = p.FindModuleImplementing<ModuleGrappleNode>();
                Transform t = claw != null && claw.nodeTransform != null ? claw.nodeTransform : p.transform;
                list.Add(AsteroidCollision.D(part.transform.InverseTransformPoint(t.position)));
            }
            return list.ToArray();
        }

        /// <summary>Gives the asteroid back to the game.</summary>
        public void Release()
        {
            if (_phase == Phase.Off) return;
            if (_phase != Phase.Failed) Clear();
            _phase = Phase.Off;
        }

        private void Clear()
        {
            if (Surface != null) Destroy(Surface.gameObject);
            Surface = null;
            if (Collision != null) Collision.Remove();
            Collision = null;
            if (_stock != null) _stock.enabled = true;
        }

        // Nothing left there may touch either surface: the game's reaches at most as far as its own mesh.
        private bool NearRock()
        {
            double stock = _stock != null ? _stock.GetComponent<MeshFilter>().sharedMesh.bounds.extents.magnitude : 0;
            return Collision.AnyWithin(Math.Max(Extent, stock) + 30);
        }

        private void Fail(Exception e)
        {
            if (_phase == Phase.Failed || _phase == Phase.Failing) return;
            // the game's closed colliders would push a craft out of a cave, or destroy it
            bool keep = !_destroyed && Collision != null && Collision.Active && NearRock();
            _phase = keep ? Phase.Failing : Phase.Failed;
            Exception inner = e;
            while (inner.InnerException != null) inner = inner.InnerException;
            Error = inner.Message;
            if (keep) { Collision.Frozen = true; if (Surface != null) Surface.Stop(); }
            else Clear();
            if (!_destroyed) Debug.LogWarning("[VolumetricAsteroids] " + (vessel != null ? vessel.vesselName : "asteroid")
                + (keep ? " gets its stock surface when no vessel is near: " : " keeps its stock surface: ") + Error.Replace('\n', ' '));
        }

        private void OnDestroy()
        {
            _destroyed = true;
            if (_made != null) Destroy(_made);
        }
    }
}
