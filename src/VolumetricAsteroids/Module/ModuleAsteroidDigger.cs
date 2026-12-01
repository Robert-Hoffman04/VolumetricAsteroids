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

        [KSPField(isPersistant = true)] public bool running;

        [KSPField(guiActive = true, guiName = "#VolAst_Drill_status")] public string status = "";

        private const float Interval = 0.25f; // seconds between digs
        private Transform _head;
        private float _owed;
        // where the last cut reached on the axis, in the rock's own coordinates: the field shows a cut only after the rock has been rebuilt
        private ModuleVolumetricAsteroid _lastRock;
        private Vector3 _lastReach;
        private readonly List<ModuleVolumetricAsteroid> _rocks = new List<ModuleVolumetricAsteroid>();

        /// <summary>The last state, for tests: true when the last tick cut rock.</summary>
        public bool Cutting { get; private set; }
        public int Digs { get; private set; }

        public override void OnStart(StartState state)
        {
            _head = part.FindModelTransform(headTransform);
            if (_head == null) Debug.LogWarning("[VolumetricAsteroids] digging drill " + part.partInfo?.name + " has no transform " + headTransform);
            Events["StartCutting"].guiName = Localizer.Format("#VolAst_Drill_start");
            Events["StopCutting"].guiName = Localizer.Format("#VolAst_Drill_stop");
            Actions["ToggleAction"].guiName = Localizer.Format("#VolAst_Drill_toggle");
            UpdateEvents();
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
            if (!HighLogic.LoadedSceneIsFlight || !running || _head == null || vessel == null || vessel.packed) return;
            _owed += TimeWarp.fixedDeltaTime;
            if (_owed < Interval) return;
            float dt = _owed;
            _owed = 0;
            Cutting = false;
            Vector3 tip = _head.position, ahead = -part.transform.up;
            ModuleVolumetricAsteroid rock = null; float depth = 0;
            foreach (ModuleVolumetricAsteroid m in Rocks(tip))
                if (FirstRock(m, tip, ahead, out depth)) { rock = m; break; }
            float body = Mathf.Min(bodyRadius, digRadius * 0.95f);
            // a ball's front curves back off the axis: put it far enough ahead that it takes the rock across the drill's whole width
            float lag = digRadius - Mathf.Sqrt(digRadius * digRadius - body * body);
            if (rock == null) { status = Localizer.Format("#VolAst_Drill_noRock"); _lastRock = null; return; }
            double want = ecRate * dt, got = part.RequestResource(PartResourceLibrary.ElectricityHashcode, want);
            if (got < want * 0.99) { status = Localizer.Format("#VolAst_Drill_noPower"); return; }
            // Everything within the drill's width up to depth + advance goes; on the axis the cut reaches a little further.
            Transform t = rock.part.transform;
            float adv = digSpeed * dt, x = depth + adv + lag;
            if (rock == _lastRock) x = Mathf.Max(x, Mathf.Min(Vector3.Dot(t.TransformPoint(_lastReach) - tip, ahead) + adv, reach + lag + adv));
            Vector3 front = tip + ahead * (x - digRadius), back = front - ahead * adv;
            if (!rock.DigCapsule(AsteroidCollision.D(t.InverseTransformPoint(back)), AsteroidCollision.D(t.InverseTransformPoint(front)), digRadius))
            { status = Localizer.Format("#VolAst_Drill_notReady"); return; }
            _lastRock = rock; _lastReach = t.InverseTransformPoint(tip + ahead * x);
            Cutting = true; Digs++;
            status = Localizer.Format("#VolAst_Drill_cutting");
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
        private bool FirstRock(ModuleVolumetricAsteroid m, Vector3 tip, Vector3 ahead, out float depth)
        {
            Transform t = m.part.transform;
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
                        if (Rock(m, t, tip + off + ahead * x)) { depth = x; break; }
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
