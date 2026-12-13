using System;
using System.Collections.Generic;
using KSP.Localization;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// The digging drill: removes rock in front of its tip while it runs and electric charge lasts. It collects nothing; the
    /// asteroid's module takes the cut rock's share of mass and ore away. Works on any asteroid it touches, attached or not.
    /// </summary>
    public class ModuleAsteroidDigger : PartModule
    {
        [KSPField] public string headTransform = "DrillHead";
        [KSPField] public float digRadius = 1f;   // metres
        [KSPField] public float digSpeed = 0.2f;  // metres of advance per second
        [KSPField] public float ecRate = 6f;      // per second while cutting
        [KSPField] public float reach = 0.4f;     // metres beyond the tip
        [KSPField] public float bodyRadius = 0.625f; // metres: the widest part of the drill that must fit through what it cuts
        [KSPField] public float bitLength = 0.7f;    // metres from the tip back to where the bit is that wide

        // A cutting head that turns while the drill runs (optional): this transform turns about the part's axis, and its children named
        // rollerPrefix... roll on their own x axis (their axle) as they would against the rock while it cuts, without skidding.
        [KSPField] public string spinTransform = "";
        [KSPField] public string rollerPrefix = "";
        [KSPField] public float spinRpm = 8f;       // turns a minute at full speed
        [KSPField] public float spinUpTime = 3f;    // seconds from still to full speed
        [KSPField] public float restStep = 0f;      // degrees: when it stops, it stops on a multiple of this (its edges line up again)

        [KSPField(isPersistant = true)] public bool running;
        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#VolAst_Drill_oreMode")]
        [UI_Toggle(disabledText = "#VolAst_Drill_ignoreOre", enabledText = "#VolAst_Drill_preserveOre", scene = UI_Scene.All)]
        public bool preserveOre = false;

        [KSPField(guiActive = true, guiName = "#VolAst_Drill_status")] public string status = "";

        private const float Interval = 0.25f; // seconds between digs
        private Transform _head;
        private DigDustVfx _dust;
        private readonly float[] _colorBuf = new float[VolumetricAsteroids.Core.Pqs.PqsStack.Channels];
        private float _owed;
        // where the last cut reached on the axis, in the rock's own coordinates: the field shows a cut only after the rock has been rebuilt
        private object _lastRock;
        private Double3 _lastReach;
        private readonly List<ModuleVolumetricAsteroid> _rocks = new List<ModuleVolumetricAsteroid>();

        /// <summary>The last state, for tests: true when the last tick cut rock.</summary>
        public bool Cutting { get; private set; }
        public int Digs { get; private set; }
        /// <summary>Cumulative resource units deposited into the vessel's tanks by this drill in this flight.</summary>
        public double OreCollected { get; private set; }
        internal void AddCollected(double units) { OreCollected += units; }

        // the turning head and its rollers
        private Transform _spin;
        private Quaternion _spinRest;
        private Vector3 _spinAxis;                  // in the spin transform's parent
        private bool _driven;                       // running, and not out of power at the last check
        private Transform[] _rollers = new Transform[0];
        private Quaternion[] _rollerRest;
        private float[] _rollRatio, _rollAngle, _rollRate;
        /// <summary>For tests: the head's angle (degrees, 0 to 360) and speed (degrees a second), the rollers and their speeds.</summary>
        public float SpinAngle { get; private set; }
        public float SpinRate { get; private set; }
        public Transform SpinTransform => _spin;
        public Transform[] Rollers => _rollers;
        public float RollRate(int i) => _rollRate[i];

        public override void OnStart(StartState state)
        {
            _head = part.FindModelTransform(headTransform);
            if (_head == null) Debug.LogWarning("[VolumetricAsteroids] digging drill " + part.partInfo?.name + " has no transform " + headTransform);
            Events["StartCutting"].guiName = Localizer.Format("#VolAst_Drill_start");
            Events["StopCutting"].guiName = Localizer.Format("#VolAst_Drill_stop");
            Actions["ToggleAction"].guiName = Localizer.Format("#VolAst_Drill_toggle");
            UpdateEvents();
            if (!string.IsNullOrEmpty(spinTransform)) SetUpSpin();
            if (HighLogic.LoadedSceneIsFlight && _head != null) _dust = DigDustVfx.Attach(_head);
        }

        // How far the part's colliders reach ahead of the head transform. A drill whose head transform sits behind its colliders'
        // front (VABoreHead: about 1.5 m) cut nothing once the transform was clear of rock, and hung on the floor of its own hole.
        private float _tipAhead;
        private bool _tipMeasured;
        private static readonly System.Collections.Generic.HashSet<string> Logged = new System.Collections.Generic.HashSet<string>(); // once per part type

        private float TipAhead(Vector3 ahead)
        {
            float most = 0;
            // the colliders' world boxes along the axis (as the test measures them: the convex mesh's own vertices read 0 m in game)
            Vector3 a = new Vector3(Mathf.Abs(ahead.x), Mathf.Abs(ahead.y), Mathf.Abs(ahead.z));
            foreach (Collider c in part.GetComponentsInChildren<Collider>())
            {
                if (c == null || c.isTrigger || !c.enabled) continue;
                Bounds b = c.bounds;
                most = Mathf.Max(most, Vector3.Dot(b.center - _head.position, ahead) + Vector3.Dot(b.extents, a));
            }
            if (Logged.Add(part.partInfo?.name ?? "")) Debug.Log("[VolumetricAsteroids] " + part.partInfo?.name + ": colliders reach " + most.ToString("F2") + " m past the head transform; cutting from there");
            return most > 0.05f ? most : 0;
        }

        private void OnDestroy() { _dust?.Destroy(); _dust = null; }

        private void SetUpSpin()
        {
            _spin = part.FindModelTransform(spinTransform);
            if (_spin == null) { Debug.LogWarning("[VolumetricAsteroids] digging drill " + part.partInfo?.name + " has no transform " + spinTransform); return; }
            _spinRest = _spin.localRotation;
            _spinAxis = _spin.parent != null ? _spin.parent.InverseTransformDirection(part.transform.up) : part.transform.up;
            var list = new List<Transform>();
            if (!string.IsNullOrEmpty(rollerPrefix))
                foreach (Transform t in _spin.GetComponentsInChildren<Transform>(true))
                    if (t != _spin && t.name.StartsWith(rollerPrefix)) list.Add(t);
            _rollers = list.ToArray();
            int n = _rollers.Length;
            _rollerRest = new Quaternion[n]; _rollRatio = new float[n]; _rollAngle = new float[n]; _rollRate = new float[n];
            // Rolling without skidding: where a roller touches the rock (its radius out along its own y, which points at the rock), the
            // head's turning moves that point by axis x p; the roller's own turning about its axle x must move it back by as much.
            Vector3 axis = part.transform.up, o = _spin.position;
            for (int i = 0; i < n; i++)
            {
                Transform r = _rollers[i];
                _rollerRest[i] = r.localRotation;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                float radius = mf != null && mf.sharedMesh != null ? Mathf.Max(mf.sharedMesh.bounds.extents.y, mf.sharedMesh.bounds.extents.z) * r.lossyScale.y : 0;
                Vector3 x = r.right, toward = r.up, touch = r.position + toward * radius - o;
                _rollRatio[i] = radius > 0 ? -Vector3.Dot(Vector3.Cross(axis, touch), Vector3.Cross(x, toward)) / radius : 0;
            }
        }

        public void Update()
        {
            if (_spin == null || !HighLogic.LoadedSceneIsFlight || vessel == null || vessel.packed) return;
            float dt = Time.deltaTime, full = spinRpm * 6f, accel = full / Mathf.Max(0.1f, spinUpTime);
            float rate = SpinRate;
            if (_driven) rate = Mathf.MoveTowards(rate, full, accel * dt);
            else if (rate > 0)
            {
                // slow down to a crawl, then stop on the next multiple of restStep
                float crawl = full * 0.08f;
                if (restStep <= 0) rate = Mathf.MoveTowards(rate, 0, accel * dt);
                else if (rate > crawl) rate = Mathf.MoveTowards(rate, crawl, accel * dt);
                else
                {
                    float next = Mathf.Ceil(SpinAngle / restStep - 1e-4f) * restStep;
                    if (SpinAngle + rate * dt >= next) { rate = 0; SpinAngle = next % 360f; }
                }
            }
            SpinAngle = (SpinAngle + rate * dt) % 360f;
            SpinRate = rate;
            _spin.localRotation = Quaternion.AngleAxis(SpinAngle, _spinAxis) * _spinRest;
            for (int i = 0; i < _rollers.Length; i++)
            {
                // against the rock it rolls with the head; clear of it, it runs down by itself
                _rollRate[i] = Cutting && _driven ? _rollRatio[i] * rate : _rollRate[i] * Mathf.Exp(-dt / 1.5f);
                _rollAngle[i] = (_rollAngle[i] + _rollRate[i] * dt) % 360f;
                _rollers[i].localRotation = _rollerRest[i] * Quaternion.AngleAxis(_rollAngle[i], Vector3.right);
            }
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 5, guiName = "#VolAst_Drill_start")]
        public void StartCutting() { running = true; UpdateEvents(); }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 5, guiName = "#VolAst_Drill_stop")]
        public void StopCutting() { running = false; UpdateEvents(); }

        [KSPAction("#VolAst_Drill_toggle")]
        public void ToggleAction(KSPActionParam p) { if (running) StopCutting(); else StartCutting(); }

        private void UpdateEvents()
        {
            Events["StartCutting"].active = !running;
            Events["StopCutting"].active = running;
            if (!running) { status = Localizer.Format("#VolAst_Drill_off"); Cutting = false; }
        }

        public void FixedUpdate()
        {
            if (!running) _driven = false;
            if (!HighLogic.LoadedSceneIsFlight || !running || _head == null || vessel == null || vessel.packed) return;
            _owed += TimeWarp.fixedDeltaTime;
            if (_owed < Interval) return;
            float dt = _owed;
            _owed = 0;
            Cutting = false;
            Vector3 ahead = -part.transform.up;
            if (!_tipMeasured) { _tipMeasured = true; _tipAhead = TipAhead(ahead); }
            Vector3 tip = _head.position + ahead * _tipAhead;
            // what is dug: an asteroid's rock, else the ground of a replaced body; its field's frame and how to cut it
            object rock = null; float depth = 0;
            System.Func<Vector3, Double3> local = null; System.Func<Double3, Vector3> world = null; System.Func<Double3, Double3, double, bool> cut = null;
            foreach (ModuleVolumetricAsteroid m in Rocks(tip))
            {
                Transform t = m.part.transform;
                if (FirstRock(w => Rock(m, t, w), tip, ahead, out depth))
                { rock = m; local = w => AsteroidCollision.D(t.InverseTransformPoint(w)); world = d => t.TransformPoint(AsteroidCollision.V(d)); cut = (a, b, r) => m.DigCapsule(a, b, r, this); break; }
            }
            if (rock == null && PlanetDigs.Ground(vessel, out PlanetTerrain ground))
            {
                PlanetCollision c = ground.Collision; DensityField f = ground.Field;
                if (FirstRock(w => f.Evaluate(c.Local(w)) > 0, tip, ahead, out depth))
                { rock = ground; local = c.Local; world = c.WorldPoint; cut = (a, b, r) => PlanetDigs.DigCapsule(a, b, r, this); }
                else if (ClearParallaxBoulder(ground, tip, ahead, dt)) return;
            }
            float body = Mathf.Min(bodyRadius, digRadius * 0.95f);
            // a ball's front curves back off the axis: put it far enough ahead that it takes the rock across the drill's whole width
            float lag = digRadius - Mathf.Sqrt(digRadius * digRadius - body * body);
            if (rock == null) { status = Localizer.Format("#VolAst_Drill_noRock"); _lastRock = null; _driven = true; return; }
            if (preserveOre && !HasResourceSpace(rock as ModuleVolumetricAsteroid))
            { status = Localizer.Format("#VolAst_Drill_tanksFull"); _driven = false; return; }
            double want = ecRate * dt, got = part.RequestResource(PartResourceLibrary.ElectricityHashcode, want);
            if (got < want * 0.99) { status = Localizer.Format("#VolAst_Drill_noPower"); _driven = false; return; }
            _driven = true;
            // Everything within the drill's width up to depth + advance goes; on the axis the cut reaches a little further.
            float adv = digSpeed * dt, x = depth + adv + lag;
            if (rock == _lastRock)
            {
                float prev = Vector3.Dot(world(_lastReach) - tip, ahead);
                x = Mathf.Max(x, Mathf.Min(prev + adv, reach + lag + adv));
                // While the rock found is still inside the last cut's reach, the front moves at most digSpeed. Without this a craft
                // resting on the cut front (the tip at its colliders' front) sank as fast as each cut found rock again: 66 m in 40 s.
                if (depth < prev) x = Mathf.Min(x, prev + adv);
                // The tip is already past where the cuts were allowed to reach (a cut's ball rounds out to the rock's cells, and the
                // craft drops into all of it): wait for the allowed front to catch up instead of cutting again from the new tip.
                if (prev < 0)
                {
                    _lastReach = local(world(_lastReach) + ahead * adv);
                    Cutting = true;
                    status = Localizer.Format("#VolAst_Drill_cutting");
                    return;
                }
            }
            Vector3 front = tip + ahead * (x - digRadius), back = front - ahead * adv;
            if (!cut(local(back), local(front), digRadius))
            { status = Localizer.Format("#VolAst_Drill_notReady"); return; }
            _lastRock = rock; _lastReach = local(tip + ahead * x);
            Cutting = true; Digs++;
            status = Localizer.Format("#VolAst_Drill_cutting");
            EmitDust(rock, tip, -ahead, digRadius, Math.PI * digRadius * digRadius * adv);
        }

        private void EmitDust(object rock, Vector3 tip, Vector3 ejectDir, float radius, double volM3)
        {
            if (_dust == null) return;
            Color c = new Color(0.55f, 0.52f, 0.48f, 1f);
            if (rock is PlanetTerrain pt && pt.Stack != null && pt.Collision != null)
            {
                pt.Stack.Sample(pt.Collision.Local(tip), _colorBuf);
                c = new Color(_colorBuf[0], _colorBuf[1], _colorBuf[2], 1f);
            }
            _dust.Burst(tip, ejectDir, radius, volM3, c, vessel);
        }


        private bool HasResourceSpace(ModuleVolumetricAsteroid asteroid)
        {
            if (part == null) return false;
            if (asteroid != null && asteroid.part != null)
            {
                var resMods = asteroid.part.FindModulesImplementing<ModuleSpaceObjectResource>();
                bool any = false;
                if (resMods != null)
                    foreach (var r in resMods)
                    {
                        if (r == null || string.IsNullOrEmpty(r.resourceName) || !(r.abundance > 0)) continue;
                        any = true;
                        if (HasTankRoom(r.resourceName)) return true;
                    }
                if (any) return false;
            }
            return HasTankRoom("Ore");
        }

        private bool HasTankRoom(string resourceName)
        {
            PartResourceDefinition def = PartResourceLibrary.Instance?.GetDefinition(resourceName);
            if (def == null) return false;
            part.GetConnectedResourceTotals(def.id, out double amount, out double maxAmount);
            return maxAmount > 0 && maxAmount - amount > 1e-4;
        }

        private bool ClearParallaxBoulder(PlanetTerrain ground, Vector3 tip, Vector3 ahead, float dt)
        {
            if (ground.Stack == null || ground.Collision == null) return false;
            float r = Mathf.Max(bodyRadius, reach) + 0.5f;
            Collider hit = null;
            foreach (Collider col in Physics.OverlapSphere(tip + ahead * (reach * 0.5f), r))
                if (col != null && col.name.StartsWith("ParallaxCollider")) { hit = col; break; }
            if (hit == null) return false;
            double want = ecRate * dt, got = part.RequestResource(PartResourceLibrary.ElectricityHashcode, want);
            if (got < want * 0.99) { status = Localizer.Format("#VolAst_Drill_noPower"); _driven = false; return true; }
            _driven = true;
            Double3 p = ground.Collision.Local(hit.bounds.center);
            double l = p.Length;
            if (!(l > 0)) return false;
            Double3 u = p * (1.0 / l);
            double h = ground.Heights.Height(u);
            if (!PlanetDigs.DigCapsule(u * (h + 0.5), u * (h - 0.5), System.Math.Max(1.0, digRadius * 0.5)))
            { status = Localizer.Format("#VolAst_Drill_notReady"); return true; }
            Cutting = true; Digs++;
            status = Localizer.Format("#VolAst_Drill_cutting");
            EmitDust(ground, tip, -ahead, digRadius * 0.6f, Math.PI * digRadius * digRadius * 0.25);
            return true;
        }

        private List<ModuleVolumetricAsteroid> Rocks(Vector3 tip)
        {
            _rocks.Clear();
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v.packed) continue;
                foreach (Part p in v.parts)
                {
                    var m = p.FindModuleImplementing<ModuleVolumetricAsteroid>();
                    if (m == null || !m.Shown || m.Field == null) continue;
                    if ((p.transform.position - tip).magnitude > m.Extent + reach + digRadius) continue;
                    _rocks.Add(m);
                }
            }
            return _rocks;
        }

        /// <summary>
        /// How far ahead of the tip the nearest rock is anywhere across the drill's width (negative: beside the bit, behind the tip).
        /// Each line starts at the bit's surface: further back the further it is from the axis.
        /// </summary>
        private bool FirstRock(System.Func<Vector3, bool> rock, Vector3 tip, Vector3 ahead, out float depth)
        {
            Vector3 side = Vector3.Cross(ahead, Mathf.Abs(Vector3.Dot(ahead, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 side2 = Vector3.Cross(ahead, side);
            float body = Mathf.Min(bodyRadius, digRadius * 0.95f), step = Mathf.Max(0.02f, body * 0.06f);
            depth = float.MaxValue;
            foreach (float k in new[] { 0f, 0.35f, 0.7f, 1f })
            {
                int ways = k == 0 ? 1 : 8;
                for (int w = 0; w < ways; w++)
                {
                    float a = w * Mathf.PI * 2 / ways;
                    Vector3 off = (side * Mathf.Cos(a) + side2 * Mathf.Sin(a)) * (body * k);
                    for (float x = -bitLength * k - step; x <= reach && x < depth; x += step)
                        if (rock(tip + off + ahead * x)) { depth = x; break; }
                }
            }
            return depth != float.MaxValue;
        }

        private static bool Rock(ModuleVolumetricAsteroid m, Transform t, Vector3 world) => m.Field.Evaluate(AsteroidCollision.D(t.InverseTransformPoint(world))) > 0;

        public override string GetInfo() =>
            Localizer.Format("#VolAst_Drill_info", (2 * digRadius).ToString("0.##"), digSpeed.ToString("0.##"), reach.ToString("0.##"))
            + "\n\n<b><color=#99ff00>" + Localizer.Format("#VolAst_Drill_requires") + "</color></b>\n- "
            + PartResourceLibrary.Instance.GetDefinition(PartResourceLibrary.ElectricityHashcode).displayName + ": "
            + Localizer.Format("#VolAst_Drill_ec", ecRate.ToString("0.##"));

        public override string GetModuleDisplayName() => Localizer.Format("#VolAst_Drill_module");
    }
}
