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
            public EditTree Edits;         // what was saved, or null
            public DigPacker Packer;
            public DigBytes Bytes;           // the file, if it could be used
            public bool Same;              // the rock is the one that was dug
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
        private string _digs, _unreadable;                // names of dig files; one that couldn't be read is kept for good
        private DigBytes _bytes;                          // the content of _digs, if known
        private string _folder;                           // the game's save folder when _digs was read
        private string _there;                            // the save folder that has _digs for sure
        private DigPacker _packer;
        private bool _ready;                              // what is below is known
        private EditTree _edits = EditTree.Empty;         // only digs that are shown
        private bool _stale;                              // _digs is older than _edits
        private int _change;                              // counts changes of _edits
        private volatile Tuple<int, DigBytes, double, Exception> _encoded; // packed in the background, for a change
        private bool _encoding;
        private float _changed, _packed;
        private float _holdSince = -1;
        /// <summary>For testing.</summary>
        public static bool NoHold;
        public const string DigsKey = "digs", UnreadableKey = "unreadableDigs";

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
            string digs = node.GetValue(DigsKey);
            if (digs != null) { _digs = digs; _folder = HighLogic.SaveFolder; }
            _unreadable = node.GetValue(UnreadableKey) ?? _unreadable;
            Read(node, "voxelSize", ref _voxel);
            // a rock that loads within unpacking range would unpack before its first Update
            if (_digs != null && HighLogic.LoadedSceneIsFlight && !NoHold) OrbitPhysicsManager.HoldVesselUnpack(3);
            Read(node, "shapeRadius", ref _radius);
        }

        private static void Read(ConfigNode n, string key, ref double v)
        {
            if (double.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0) v = d;
        }

        public override void OnSave(ConfigNode node)
        {
            try { UpdateDigs(); } catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] digs couldn't be saved: " + e.Message); }
            if (_digs != null) node.AddValue(DigsKey, _digs);
            if (_unreadable != null) node.AddValue(UnreadableKey, _unreadable);
            if (_saved == null || !(_voxel > 0)) return;
            node.AddNode(_saved.CreateCopy());
            node.AddValue("voxelSize", _voxel.ToString("G17", CultureInfo.InvariantCulture));
            node.AddValue("shapeRadius", _radius.ToString("G17", CultureInfo.InvariantCulture));
        }

        /// <summary>Chunks that a save made now would hold. Digs in progress aren't in it. For testing.</summary>
        public EditTree Edits => _ready ? _edits : null;
        public double EncodeMs { get; private set; }
        public long SavedLength => _bytes?.Length ?? 0;
        public string DigsName => _digs;
        public DigBytes DigsBytes => _bytes;
        /// <summary>Saves that had to wait for the data because the last digs were too recent.</summary>
        public int SyncEncodes { get; private set; }
        public int FilesWritten { get; private set; }
        public bool EncodePending => _stale;

        private static DigFolder Folder(string save) => DigFolder.Of(KSPUtil.ApplicationRootPath + "saves", save);

        // While nothing is dug the data is packed in the background, so that a save needn't wait for it.
        private void EncodeAhead()
        {
            if (_encoded != null) TakeEncoded();
            if (!_ready || !_stale || _encoding || Time.realtimeSinceStartup - _changed < 0.5f && Time.realtimeSinceStartup - _packed < 2) return;
            _packed = Time.realtimeSinceStartup;
            EditTree now = _edits;
            DigPacker packer = _packer;
            int change = _change;
            _encoding = true;
            WorkQueue.Add(() =>
            {
                DigBytes b = null; Exception error = null;
                var w = System.Diagnostics.Stopwatch.StartNew();
                try { b = packer.Pack(now, true); } catch (Exception e) { error = e; } // the save itself tries again and reports
                _encoded = Tuple.Create(change, b, w.Elapsed.TotalMilliseconds, error);
            });
        }

        private void TakeEncoded()
        {
            Tuple<int, DigBytes, double, Exception> e = _encoded;
            if (e == null) return;
            _encoded = null; _encoding = false;
            if (e.Item4 != null || e.Item1 != _change) { _changed = Time.realtimeSinceStartup; return; }
            Take(e.Item2, e.Item3);
        }

        private void Take(DigBytes bytes, double ms)
        {
            _stale = false; EncodeMs = ms;
            if (bytes == null) return; // nothing was lowered
            // digs on an asteroid whose own couldn't be read
            if (_bytes == null && _digs != null) _unreadable = _digs;
            _bytes = bytes;
            _digs = DigFolder.NameOf(part.persistentId, bytes);
            _there = null;
        }

        // The file must be there before a save names it.
        private void UpdateDigs()
        {
            if (_ready && _stale)
            {
                TakeEncoded();
                if (_stale)
                {
                    SyncEncodes++;
                    var w = System.Diagnostics.Stopwatch.StartNew();
                    Take(_packer.Pack(_edits), w.Elapsed.TotalMilliseconds);
                }
            }
            if (_digs == null || _bytes == null) return;
            string save = HighLogic.SaveFolder;
            DigFolder f = Folder(save);
            if (f == null) throw new InvalidOperationException("strange save folder name");
            if (_there == save && f.Has(_digs)) return;
            if (f.Write(_digs, _bytes)) FilesWritten++;
            _there = save;
        }

        private bool Opening => _digs != null && (_phase == Phase.WaitForStock || _phase == Phase.Building || _phase == Phase.Surfacing || _phase == Phase.Shown && !(Collision != null && Collision.Active));

        // Craft may be in a tunnel, which the game's closed colliders don't have, so nothing near gets physics before ours are in use.
        private void HoldCraft()
        {
            if (NoHold || !Opening || !NearOpening()) { _holdSince = -1; return; }
            if (_holdSince < 0) _holdSince = Time.realtimeSinceStartup;
            if (Time.realtimeSinceStartup - _holdSince < 60) OrbitPhysicsManager.HoldVesselUnpack(3);
        }

        private bool NearOpening()
        {
            // how far a recipe's rock reaches isn't known before it is built
            bool unknown = !(Extent > 0) && _saved != null && _saved.GetValue("name") != ShapeRecipe.Default.Name;
            float reach = unknown ? float.MaxValue : (float)Math.Max(Extent, _radius * 3) + 100;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
                if (v == vessel ? v.parts.Count > 1 : (v.GetWorldPos3D() - part.transform.position).magnitude < reach) return true;
            return false;
        }

        public override void OnStart(StartState state)
        {
            if (!HighLogic.LoadedSceneIsFlight) return;
            if (TestCentre.HasValue) part.CoMOffset = TestCentre.Value;
            KeepCentre();
            TimingManager.FixedUpdateAdd(TimingManager.TimingStage.ObscenelyEarly, KeepCentre);
            _phase = Phase.WaitForStock;
            _since = Time.realtimeSinceStartup;
            HoldCraft();
        }

        // Both games take the centre of a packed vessel from its bodies (VesselPrecalculate.CalculatePhysicsStats), and put the vessel where
        // that centre is on its orbit (OrbitDriver.updateFromParameters, with Vessel.localCoM). An asteroid's packed body has the centre of its
        // collider, 11.6 m off in a class F; with physics it has CoMOffset, and that is what the orbit was saved for. Retooled's engine also
        // takes the centre from the collider again in every step, after the body's was set. So before the game places the vessel, give it
        // the centre it will have with physics.
        /// <summary>For testing.</summary>
        public int CentreSets, KeepCentreCalls;
        public static Vector3? TestCentre;
        private void KeepCentre()
        {
            if (vessel == null || part == null || part.rb == null) return;
            KeepCentreCalls++;
            if ((part.rb.centerOfMass - part.CoMOffset).sqrMagnitude > 1e-8f) { part.rb.centerOfMass = part.CoMOffset; CentreSets++; }
            if (!vessel.packed || !vessel.loaded) return;
            // always all of the sum: an amount added in every step would add up
            Vector3d sum = Vector3d.zero;
            double mass = 0;
            foreach (Part p in vessel.parts)
            {
                if (p == null || p.rb == null) continue;
                bool ours = p == part || p.FindModuleImplementing<ModuleVolumetricAsteroid>() != null;
                sum += (Vector3d)p.transform.TransformPoint(ours ? p.CoMOffset : p.rb.centerOfMass) * p.physicsMass;
                mass += p.physicsMass;
            }
            if (mass > 0) vessel.localCoM = vessel.vesselTransform.InverseTransformPoint(sum / mass);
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
            string digs = _digs;
            DigFolder folder = digs != null ? Folder(_folder) : null;
            _phase = Phase.Building;
            WorkQueue.Add(() => _plan = Make(digs, folder, saved, () => ShapeRecipe.Select(all, size, type, seed), v, tris, radius, voxel, seed));
        }

        // In the background.
        private static Plan Make(string digs, DigFolder folder, ShapeNode saved, Func<ShapeRecipe> select, Vector3[] v, int[] tris, double radius, double voxel, long seed)
        {
            var plan = new Plan();
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                HeightField heights = null;
                Shape Fresh() => (saved != null ? ShapeRecipe.Parse(saved) : select()).Build(new ShapeContext { Radius = radius, Seed = seed, Stock = Stock });
                HeightField Stock()
                {
                    if (heights != null) return heights;
                    var xyz = new double[v.Length * 3];
                    for (int i = 0; i < v.Length; i++) { xyz[3 * i] = v[i].x; xyz[3 * i + 1] = v[i].y; xyz[3 * i + 2] = v[i].z; }
                    return heights = HeightField.FromMesh(xyz, tris, 128);
                }
                Shape shape = Fresh();
                plan.Resolved = shape.Resolved;
                plan.Extent = ShapeExtent.Outer(shape, radius);
                if (!(voxel > 0)) voxel = plan.Extent < 9 ? 0.25 : plan.Extent < 500 ? 0.5 : 1;
                var field = new DensityField(shape, voxel);
                plan.Packer = new DigPacker(shape, voxel);
                if (digs != null)
                    try
                    {
                        DigFile file;
                        using (System.IO.Stream stream = DigFolder.IsName(digs) ? folder?.Open(digs) : throw new SaveException("not a file name"))
                            file = DigFile.Read(stream ?? throw new SaveException("the file isn't there"));
                        plan.Edits = plan.Packer.Unpack(file, out plan.Same);
                        plan.Bytes = file.Bytes;
                        field.Edits = plan.Edits;
                    }
                    catch (Exception e) { plan.Unreadable = e.Message; plan.Edits = null; plan.Packer = new DigPacker(shape, voxel); }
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
                Debug.LogWarning("[VolumetricAsteroids] " + vessel.vesselName + " has saved digs that can't be used (" + _digs + ": " + plan.Unreadable + "); it starts undug, and the save keeps naming them");
            else if (plan.Edits != null && !plan.Same)
                Debug.LogWarning("[VolumetricAsteroids] " + vessel.vesselName + " isn't the shape it was when dug; its digs are used as they are");
            if (plan.Edits != null) { _edits = plan.Edits; _bytes = plan.Bytes; _there = _folder; }
            _packer = plan.Packer;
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
                if (!(_radius > 0)) _radius = Math.Pow(part.GetComponentInChildren<PAsteroid>().volume / 4.1887902047863905, 1.0 / 3);
                _ready = true;
            };
            Surface.Dug = edits =>
            {
                _edits = edits;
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
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.ObscenelyEarly, KeepCentre);
            if (_made != null) Destroy(_made);
        }
    }
}
