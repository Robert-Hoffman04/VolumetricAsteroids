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

        [KSPField(isPersistant = true)] public bool running;

        [KSPField(guiActive = true, guiName = "#VolAst_Drill_status")] public string status = "";

        private const float Interval = 0.25f; // seconds between digs
        private Transform _head;
        private float _owed;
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
            if (rock == null) { status = Localizer.Format("#VolAst_Drill_noRock"); return; }
            double want = ecRate * dt, got = part.RequestResource(PartResourceLibrary.ElectricityHashcode, want);
            if (got < want * 0.99) { status = Localizer.Format("#VolAst_Drill_noPower"); return; }
            // The capsule's front reaches depth + advance beyond the tip; its back sits inside the tunnel already cut.
            Vector3 back = tip + ahead * (depth - digRadius), front = tip + ahead * (depth + digSpeed * dt - digRadius);
            Transform t = rock.part.transform;
            if (!rock.DigCapsule(AsteroidCollision.D(t.InverseTransformPoint(back)), AsteroidCollision.D(t.InverseTransformPoint(front)), digRadius))
            { status = Localizer.Format("#VolAst_Drill_notReady"); return; }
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

        /// <summary>Distance along the axis from the tip to the first rock within reach, also across the cutter's width.</summary>
        private bool FirstRock(ModuleVolumetricAsteroid m, Vector3 tip, Vector3 ahead, out float depth)
        {
            Transform t = m.part.transform;
            Vector3 side = Vector3.Cross(ahead, Mathf.Abs(Vector3.Dot(ahead, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 side2 = Vector3.Cross(ahead, side);
            const float step = 0.05f;
            for (depth = -0.1f; depth <= reach; depth += step)
            {
                Vector3 c = tip + ahead * depth;
                if (Rock(m, t, c)) return true;
                // the rim of the cutter: half its radius out, four ways, rock there counts too once past the tip
                float r = digRadius * 0.5f;
                if (Rock(m, t, c + side * r) || Rock(m, t, c - side * r) || Rock(m, t, c + side2 * r) || Rock(m, t, c - side2 * r)) return true;
            }
            return false;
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
