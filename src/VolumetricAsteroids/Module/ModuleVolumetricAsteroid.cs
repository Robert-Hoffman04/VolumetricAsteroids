using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
            public DugVolume Volume;
            public double StartScale = 1;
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
        private DugVolume _volume;
        private readonly DigYield _yield = new DigYield();
        private double _share = 1;                        // remaining part of the rock that the mass already includes
        private RockMoments _rest, _restGoal;             // per unit volume; the first follows the second
        private bool _restSet, _restMoving;
        private Vector3 _centre, _centreGoal;
        private bool _hasCentre, _hasGoal;
        private string _startMass;                        // saved: null not known, pending, done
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
        private string _size;
        private string _savedTemplate, _savedVein;
        private double _savedVeinFrac;
        private Double3 _lastCutCenter;
        private float _nextSplitCheck;
        private volatile bool _splitChecking;
        private volatile RockSplitResult _pendingSplit;
        /// <summary>For testing.</summary>
        public static bool NoHold;
        public const string DigsKey = "digs", UnreadableKey = "unreadableDigs";

        public AsteroidSurface Surface { get; private set; }
        public AsteroidCollision Collision { get; private set; }
        public DensityField Field { get; private set; }
        public string RecipeName { get; private set; }
        public VeinField Template { get; private set; }
        public string Error { get; private set; }
        public bool Shown => _phase == Phase.Shown;
        public bool HasFailed => _phase == Phase.Failed;
        public double BuildMs { get; private set; }
        public double Extent { get; private set; }
        public Renderer StockRenderer => _stock;
        public DugVolume Volume => _volume;
        public double Share => _share;
        public bool CentreSettled => !_hasGoal || (_centreGoal - part.CoMOffset).sqrMagnitude < 1e-8f;
        public Vector3 CentreGoal => _centreGoal;

        public override void OnLoad(ConfigNode node)
        {
            _saved = node.GetNode(ShapeRecipe.NodeName) ?? _saved;
            string digs = node.GetValue(DigsKey);
            if (digs != null) { _digs = digs; _folder = HighLogic.SaveFolder; }
            _unreadable = node.GetValue(UnreadableKey) ?? _unreadable;
            Read(node, "voxelSize", ref _voxel);
            _startMass = node.GetValue("startMass") ?? _startMass;
            if (node.HasValue("centreOfMass"))
            {
                // only full numbers give the same place in every load
                string[] c = node.GetValue("centreOfMass").Split(',');
                if (c.Length == 3 && Num(c[0], out _centre.x) && Num(c[1], out _centre.y) && Num(c[2], out _centre.z)) _hasCentre = true;
                else _centre = Vector3.zero;
            }
            // a rock that loads within unpacking range would unpack before its first Update
            if (_digs != null && HighLogic.LoadedSceneIsFlight && !NoHold) OrbitPhysicsManager.HoldVesselUnpack(3);
            Read(node, "shapeRadius", ref _radius);
            _savedTemplate = node.GetValue("resourceTemplate") ?? _savedTemplate;
            _savedVein = node.GetValue("veinTemplate") ?? _savedVein;
            Read(node, "veinFraction", ref _savedVeinFrac);
        }

        private static void Read(ConfigNode n, string key, ref double v)
        {
            if (double.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d > 0) v = d;
        }

        private static bool Num(string s, out float f) =>
            float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out f) && !float.IsNaN(f) && !float.IsInfinity(f);

        public override void OnSave(ConfigNode node)
        {
            try { UpdateDigs(); } catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] digs couldn't be saved: " + e.Message); }
            if (_startMass != null) node.AddValue("startMass", _startMass);
            if (_hasCentre)
                node.AddValue("centreOfMass", string.Join(",", new[] { _centre.x, _centre.y, _centre.z }.Select(x => x.ToString("G9", CultureInfo.InvariantCulture)).ToArray()));
            if (_digs != null) node.AddValue(DigsKey, _digs);
            if (_unreadable != null) node.AddValue(UnreadableKey, _unreadable);
            if (_saved == null || !(_voxel > 0)) return;
            node.AddNode(_saved.CreateCopy());
            node.AddValue("voxelSize", _voxel.ToString("G17", CultureInfo.InvariantCulture));
            node.AddValue("shapeRadius", _radius.ToString("G17", CultureInfo.InvariantCulture));
            if (Template != null && Template.Primary != null && !string.IsNullOrEmpty(Template.Primary.Name))
                node.AddValue("resourceTemplate", Template.Primary.Name);
            if (Template != null && Template.Secondary != null && !string.IsNullOrEmpty(Template.Secondary.Name))
            {
                node.AddValue("veinTemplate", Template.Secondary.Name);
                node.AddValue("veinFraction", Template.Fraction.ToString("G17", CultureInfo.InvariantCulture));
            }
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
            if (_startMass == null) _startMass = HadMass() ? "done" : "pending";
            if (_hasCentre) part.CoMOffset = _centre;
            if (TestCentre.HasValue) part.CoMOffset = TestCentre.Value;
            KeepCentre();
            TimingManager.FixedUpdateAdd(TimingManager.TimingStage.ObscenelyEarly, KeepCentre);
            TimingManager.FixedUpdateAdd(TimingManager.TimingStage.Earlyish, MoveCentre);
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

        // A rock from a save made without the mod keeps the mass that is saved there.
        private bool HadMass()
        {
            if (_saved != null) return true;
            ProtoPartSnapshot p = part.protoPartSnapshot;
            if (p == null) return false;
            foreach (ProtoPartModuleSnapshot m in p.modules)
                if ((m.moduleName == "ModuleAsteroidInfo" || m.moduleName == "ModuleCometInfo") && double.TryParse(m.moduleValues.GetValue("massThreshold"), NumberStyles.Float, CultureInfo.InvariantCulture, out double t) && t > 0) return true;
            return false;
        }

        // The game takes the part's mass from its own module in every frame.
        private void ScaleMass(double factor)
        {
            var info = part.FindModuleImplementing<ModuleSpaceObjectInfo>();
            if (info == null || factor == 1) return;
            info.currentMassVal *= factor;
            info.massThresholdVal *= factor;
        }

        private void TakeShare(EditTree edits)
        {
            double now = _volume.Remaining(edits);
            double factor = RockMass.Factor(_share, now);
            double removedOreTons = 0;
            var info = part.FindModuleImplementing<ModuleSpaceObjectInfo>();
            if (info != null && factor < 1)
                removedOreTons = Math.Max(0, info.currentMassVal - info.massThresholdVal) * (1.0 - factor);
            ScaleMass(factor);
            if (removedOreTons > 0) _yield.DepositAsteroid(this, removedOreTons, _lastCutCenter);
            else _yield.Clear();
            _share = now;
            AimAt(edits);
        }

        private void AimAt(EditTree edits)
        {
            _restGoal = _volume.Rest(edits).Unit;
            if (!_restSet) { _rest = _restGoal; _restSet = true; }
            _centreGoal = AsteroidCollision.V(_restGoal.Centre);
            _hasGoal = !TestCentre.HasValue;
            _restMoving = true;
        }

        // A little in every step and only with physics: see docs/MASS.md.
        private void MoveCentre()
        {
            if (!_hasGoal || vessel == null || vessel.packed || part.rb == null || part.rb.isKinematic || Collision == null || !Collision.Active || _phase != Phase.Shown) return;
            float dt = Time.fixedDeltaTime;
            if (part.CoMOffset != _centreGoal)
            {
                Vector3 to = AsteroidCollision.V(RockMass.StepCentre(AsteroidCollision.D(part.CoMOffset), AsteroidCollision.D(_centreGoal), dt));
                Collision.MoveCentre(to);
                part.CoMOffset = _centre = to;
                _hasCentre = true;
            }
            if (!_restMoving) return;
            _rest = _rest + (_restGoal - _rest) * Math.Min(1, dt * 0.5);
            _restMoving = Math.Abs(_rest.XX - _restGoal.XX) + Math.Abs(_rest.YY - _restGoal.YY) + Math.Abs(_rest.ZZ - _restGoal.ZZ) > 1e-6 * (_restGoal.XX + _restGoal.YY + _restGoal.ZZ);
            if (!_restMoving) _rest = _restGoal;
            Collision.Mass = MassShape.Of(_rest);
        }

        private void Update()
        {
            if (_phase == Phase.Off || _phase == Phase.Failed) return;
            using (MainClock.Use("module"))
            try
            {
                HoldCraft();
                EncodeAhead();
                ApplyPendingSplit();
                if (_phase == Phase.Failing && !NearRock()) { _phase = Phase.Failed; Clear(); }
                else if (_phase == Phase.WaitForStock) WaitForStock();
                else if (_phase == Phase.Building && _plan != null && (_plan.Error != null || _stock == null || RockMaterial.Warm(_stock.sharedMaterial))) using (MainClock.Use("module start surface", true)) StartSurface(_plan);
                // something else may switch stock's renderer on again
                else if (_phase == Phase.Shown && Collision == null) using (MainClock.Use("module start collision", true)) StartCollision();
                // stock's model stays hidden while ours builds; Clear shows it again if building fails
                if ((_phase == Phase.Building || _phase == Phase.Surfacing || _phase == Phase.Shown) && _stock != null && _stock.enabled) _stock.enabled = false;
            }
            catch (Exception e) { Fail(e); }
        }

        private void WaitForStock()
        {
            PSpaceObject pa = part.GetComponentInChildren<PSpaceObject>();
            Renderer r = pa != null ? pa.VisualRenderer : null;
            MeshFilter f = r != null ? r.GetComponent<MeshFilter>() : null;
            var stock = part.FindModuleImplementing<ModuleAsteroid>();
            var comet = stock == null ? part.FindModuleImplementing<ModuleComet>() : null;
            if (f == null || f.sharedMesh == null || (stock == null && comet == null) || pa.volume <= 0)
            {
                if (Time.realtimeSinceStartup - _since > 30) throw new InvalidOperationException("stock made no asteroid or comet");
                return;
            }
            _stock = r;
            r.enabled = false; // never show stock's rock while ours loads
            Mesh mesh = f.sharedMesh;
            if (!mesh.isReadable) throw new InvalidOperationException("stock's mesh can't be read");
            Vector3[] v = mesh.vertices;
            int[] tris = mesh.triangles;
            if (v.Length == 0 || tris.Length == 0) throw new InvalidOperationException("stock's mesh is empty");
            // Stock's volume is that of a sphere with the mean vertex height.
            double radius = _radius > 0 ? _radius : Math.Pow(pa.volume / 4.1887902047863905, 1.0 / 3), voxel = _voxel;
            string url = stock != null ? (stock.prefabBaseURL ?? "") : (comet.prefabBaseURL ?? "");
            string type = stock != null ? (stock.currentState == 2 ? "secondary" : "primary") : "comet";
            string size = url.LastIndexOf('_') is int u && u >= 0 ? url.Substring(u + 1) : "";
            long seed = stock != null ? stock.seed : comet.seed;
            // A class beyond stock's (DresGiants) is a stock prefab underneath; its size and mass come from the class here.
            string giant = AsteroidSpawn.ClassOf(vessel);
            double giantRadius = GiantClasses.Radius(giant), stockVolume = 0;
            if (giantRadius > 0 && stock != null)
            {
                size = giant;
                stockVolume = pa.volume;
                if (!(_radius > 0))
                {
                    UnityEngine.Random.State was = UnityEngine.Random.state;
                    UnityEngine.Random.InitState(unchecked((int)stock.seed));
                    _radius = giantRadius * UnityEngine.Random.Range(stock.minRadiusMultiplier, stock.maxRadiusMultiplier); // as ModuleAsteroid does
                    UnityEngine.Random.state = was;
                }
                radius = _radius;
                // stock's mesh is the prefab's size; a recipe built on it (the "stock" shape) still follows the class
                double mean = 0;
                foreach (Vector3 p in v) mean += p.magnitude;
                mean /= v.Length;
                if (mean > 0) { float k = (float)(radius / mean); v = v.Select(p => p * k).ToArray(); }
            }
            _size = size;
            string group = AsteroidSpawn.GroupOf(vessel), body = AsteroidSpawn.BodyOf(vessel);
            ShapeNode saved = _saved != null ? ConfigNodeAdapter.ToShapeNode(_saved) : null;
            List<ShapeRecipe> all = Recipes.All;
            string digs = _digs;
            DigFolder folder = digs != null ? Folder(_folder) : null;
            bool scale = _startMass == "pending";
            _phase = Phase.Building;
            WorkQueue.Add(() => _plan = Make(digs, folder, saved, () => ShapeRecipe.Select(all, size, type, seed, group, body), v, tris, radius, voxel, seed, scale, stockVolume));
        }

        // In the background.
        private static Plan Make(string digs, DigFolder folder, ShapeNode saved, Func<ShapeRecipe> select, Vector3[] v, int[] tris, double radius, double voxel, long seed, bool scale, double stockVolume = 0, bool view = false)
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
                // every piece's origin is the centre: stock's shader places textures by direction from the mesh origin (origins near the surface gave stripes)
                var s = new LodSurface { Field = field, OriginStep = 0 };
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
                if (view) { plan.Surface = s; plan.Ms = watch.Elapsed.TotalMilliseconds; return plan; }
                plan.Volume = new DugVolume(field, plan.Extent);
                plan.Volume.Removed(field.Edits);
                // a giant class: stock's rule, volume x 0.03, for the rock as built; the game made the prefab's mass
                if (scale && stockVolume > 0) plan.StartScale = plan.Volume.Original.V / stockVolume;
                else if (scale && shape.Resolved.Get("name") != ShapeRecipe.Default.Name)
                {
                    Shape plain = ShapeRecipe.Default.Build(new ShapeContext { Radius = radius, Seed = seed, Stock = Stock });
                    plan.StartScale = plan.Volume.Original.V / RockMoments.Of(plain, ShapeExtent.Outer(plain, radius)).V;
                }
                plan.Surface = s;
                plan.Ms = watch.Elapsed.TotalMilliseconds;
            }
            catch (Exception e) { plan.Error = e; }
            return plan;
        }

        /// <summary>
        /// The surface of an unloaded giant as its part would build it, from what its vessel saved: recipe, radius, voxel size and
        /// digs. Main thread; the returned function runs in the background and gives the surface and extent, or throws.
        /// Null if the vessel has nothing to build from.
        /// </summary>
        internal static Func<Tuple<LodSurface, double>> ViewOf(Vessel vessel)
        {
            ProtoPartSnapshot p = vessel?.protoVessel?.protoPartSnapshots?.FirstOrDefault();
            string giant = AsteroidSpawn.ClassOf(vessel);
            if (p == null || !(GiantClasses.Radius(giant) > 0)) return null;
            ConfigNode mine = p.modules.FirstOrDefault(m => m.moduleName == nameof(ModuleVolumetricAsteroid))?.moduleValues;
            ConfigNode rock = p.modules.FirstOrDefault(m => m.moduleName == "ModuleAsteroid")?.moduleValues;
            var prefab = p.partInfo?.partPrefab?.FindModuleImplementing<ModuleAsteroid>();
            if (rock == null || prefab == null || !long.TryParse(rock.GetValue("seed"), out long seed)) return null;
            string type = rock.GetValue("currentState") == "2" ? "secondary" : "primary";
            double radius = 0, voxel = 0;
            ConfigNode savedNode = mine?.GetNode(ShapeRecipe.NodeName);
            string digs = mine?.GetValue(DigsKey);
            if (mine != null) { Read(mine, "shapeRadius", ref radius); Read(mine, "voxelSize", ref voxel); }
            if (!(radius > 0))
            {
                UnityEngine.Random.State was = UnityEngine.Random.state;
                UnityEngine.Random.InitState(unchecked((int)seed));
                radius = GiantClasses.Radius(giant) * UnityEngine.Random.Range(prefab.minRadiusMultiplier, prefab.maxRadiusMultiplier); // as WaitForStock
                UnityEngine.Random.state = was;
            }
            string group = AsteroidSpawn.GroupOf(vessel), body = AsteroidSpawn.BodyOf(vessel);
            ShapeNode saved = savedNode != null ? ConfigNodeAdapter.ToShapeNode(savedNode) : null;
            List<ShapeRecipe> all = Recipes.All;
            DigFolder folder = digs != null ? Folder(HighLogic.SaveFolder) : null;
            return () =>
            {
                // giant recipes don't use stock's mesh; one that did fails here and is not shown
                Plan plan = Make(digs, folder, saved, () => ShapeRecipe.Select(all, giant, type, seed, group, body), new Vector3[0], new int[0], radius, voxel, seed, false, 0, true);
                if (plan.Error != null) throw plan.Error;
                return Tuple.Create(plan.Surface, plan.Extent);
            };
        }

        private void StartSurface(Plan plan)
        {
            if (plan.Error != null) throw plan.Error;
            if (_stock == null) throw new InvalidOperationException("stock's asteroid is gone");
            RecipeName = plan.Resolved.Get("name");
            if (_saved == null)
                Debug.Log("[VolumetricAsteroids] " + vessel.vesselName + " (class " + _size + ", group " + (AsteroidSpawn.GroupOf(vessel) ?? "none")
                    + ", body " + AsteroidSpawn.BodyOf(vessel) + ") takes shape recipe " + RecipeName);
            if (plan.Unreadable != null)
                Debug.LogWarning("[VolumetricAsteroids] " + vessel.vesselName + " has saved digs that can't be used (" + _digs + ": " + plan.Unreadable + "); it starts undug, and the save keeps naming them");
            else if (plan.Edits != null && !plan.Same)
                Debug.LogWarning("[VolumetricAsteroids] " + vessel.vesselName + " isn't the shape it was when dug; its digs are used as they are");
            if (plan.Edits != null) { _edits = plan.Edits; _bytes = plan.Bytes; _there = _folder; }
            _packer = plan.Packer;
            // the saved mass already includes these digs
            _volume = plan.Volume;
            _share = _volume.Remaining(plan.Surface.Field.Edits);
            Field = plan.Surface.Field; Extent = plan.Extent; BuildMs = plan.Ms;
            Reach();
            int seed = part.FindModuleImplementing<ModuleAsteroid>()?.seed ?? part.FindModuleImplementing<ModuleComet>()?.seed ?? 0;
            string bodyName = vessel?.orbit?.referenceBody?.bodyName ?? "";
            Template = AsteroidTemplates.Resolve(_savedTemplate, _savedVein, _savedVeinFrac, plan.Resolved, bodyName, _size, RecipeName, seed, plan.Extent);
            Material m = RockMaterial.For(_stock, plan.Extent, out bool made);
            if (Template != null) m = AsteroidTemplates.ApplyMaterial(m, Template.Primary, ref made);
            if (made) _made = m;
            Surface = AsteroidSurface.Create(_stock.transform, plan.Surface, plan.Extent, _stock, m, part);
            if (Template != null && (Template.Primary.HasColoring || (Template.Secondary != null && Template.Secondary.HasColoring)))
            {
                VeinField vf = Template;
                Surface.AsteroidTint = (pos, relH) => AsteroidTemplates.ColorAt(vf, pos, relH);
            }
            Surface.Failed = Fail;
            Surface.First = () =>
            {
                _stock.enabled = false;
                _phase = Phase.Shown;
                _saved = ConfigNodeAdapter.ToConfigNode(plan.Resolved);
                _voxel = Field.VoxelSize;
                if (!(_radius > 0)) _radius = Math.Pow(part.GetComponentInChildren<PSpaceObject>().volume / 4.1887902047863905, 1.0 / 3);
                _ready = true;
                if (_startMass == "pending") { ScaleMass(plan.StartScale); _startMass = "done"; }
            };
            Surface.Measure = edits => plan.Volume.Removed(edits);
            Surface.Dug = edits =>
            {
                TakeShare(edits);
                _edits = edits;
                _stale = true; _change++; _changed = Time.realtimeSinceStartup;
                ScheduleSplitCheck();
            };
            _restSet = false;
            AimAt(plan.Surface.Field.Edits);
            _mass = MassShape.Of(_rest);
            // at once only where nothing would notice; otherwise MoveCentre takes it there
            if (!_hasCentre && !TestCentre.HasValue && vessel.packed && !NearOpening())
            {
                part.CoMOffset = _centre = _centreGoal;
                _hasCentre = true;
            }
            _phase = Phase.Surfacing;
        }

        private void ScheduleSplitCheck()
        {
            if (_splitChecking || _pendingSplit != null || _phase != Phase.Shown || Field == null || _share > 0.97) return;
            if (Time.realtimeSinceStartup < _nextSplitCheck) return;
            _nextSplitCheck = Time.realtimeSinceStartup + 1.5f;
            _splitChecking = true;
            DensityField f = Field;
            double ext = Extent;
            WorkQueue.Add(() =>
            {
                try { _pendingSplit = RockSplitter.Analyze(f, ext); }
                catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] split analysis failed: " + e.Message); }
                finally { _splitChecking = false; }
            });
        }

        private void ApplyPendingSplit()
        {
            RockSplitResult split = _pendingSplit;
            if (split == null) return;
            _pendingSplit = null;
            if (_phase != Phase.Shown || split.Components.Count < 2) return;
            AsteroidSplitter.Apply(this, split, _saved, _voxel, _radius, _size);
        }

        private bool _reached;
        // The game loads and unpacks a vessel by the distance to its position, the rock's centre; a craft must get that near the surface.
        private void Reach()
        {
            if (_reached || vessel == null || !(Extent > 0)) return;
            _reached = true;
            AsteroidSpawn.Reach(vessel, Extent, "built");
        }

        private void StartCollision()
        {
            Collider template = null;
            foreach (Collider c in part.GetComponentInChildren<PSpaceObject>().GetComponentsInChildren<Collider>(true)) if (!c.isTrigger) { template = c; break; }
            if (template == null || part.rb == null) return; // the game is still making them
            Collision = AsteroidCollision.Create(part, Field, _mass, template);
            Collision.Failed = Fail;
            Surface.Collision = Collision;
        }

        /// <summary>
        /// Shows this rock, as it is now, on another part of the same rock that has no vessel (KSPShipyard's design view): a
        /// surface and colliders of its own on that part, made by this mod from this rock's field (shared, read only there). The
        /// surface's detail follows <paramref name="eyes"/> (world points); colliders are built only by
        /// <see cref="AsteroidCollision.Ensure"/>. Null while this rock isn't shown yet. Removing is destroying what it returns.
        /// </summary>
        public AsteroidSurface ShowOn(Part other, Func<IEnumerable<Vector3>> eyes, out AsteroidCollision collision)
        {
            collision = null;
            if (_phase != Phase.Shown || Surface == null || Field == null || other == null) return null;
            PSpaceObject pa = other.GetComponentInChildren<PSpaceObject>();
            Renderer stock = pa != null ? pa.VisualRenderer : null;
            if (stock == null) return null;
            LodSurface mine = Surface.Lod;
            var lod = new LodSurface { Field = Field, OriginStep = mine.OriginStep, LowestRadius = mine.LowestRadius, HighestRadius = mine.HighestRadius, DarkDepth = mine.DarkDepth };
            Material m = RockMaterial.For(stock, Extent, out bool _);
            AsteroidSurface s = AsteroidSurface.Create(stock.transform, lod, Extent, stock, m, other);
            s.EyesFrom = eyes;
            s.First = () => { if (stock != null) stock.enabled = false; };
            Collider template = null;
            foreach (Collider c in pa.GetComponentsInChildren<Collider>(true)) if (!c.isTrigger) { template = c; break; }
            if (template != null)
            {
                collision = AsteroidCollision.Create(other, Field, _mass, template);
                collision.Still();
            }
            return s;
        }

        /// <summary>Removes a ball of rock; place in the asteroid's own coordinates. False if there is nothing to dig in yet.</summary>
        public bool DigSphere(Double3 centre, double radius) => DigCapsule(centre, centre, radius);

        /// <summary>Removes a capsule of rock. Rock held by a claw stays.</summary>
        public bool DigCapsule(Double3 from, Double3 to, double radius, ModuleAsteroidDigger digger = null)
        {
            if (_phase != Phase.Shown || Surface == null || Collision == null || !Collision.Active || !(radius > 0)) return false;
            IDigShape dig = new DigCapsule(from, to, radius);
            Double3[] grips = Grips();
            if (grips.Length > 0) dig = new DigExcept(dig, grips, Settings.GripRadius);
            if (!Field.CanDig(dig)) return false; // wholly outside the edit range: Field.Dig would throw
            if (digger != null) { _yield.Add(digger, radius * radius); _lastCutCenter = (from + to) * 0.5; }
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
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.Earlyish, MoveCentre);
            if (_made != null) Destroy(_made);
        }
    }
}
