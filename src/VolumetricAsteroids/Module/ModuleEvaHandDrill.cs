using System;
using System.Collections.Generic;
using KSP.Localization;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Attached to EVA Kerbals via ModuleManager. Activates when the Kerbal carries a VAHandDrill in their EVA inventory,
    /// letting them bore personal tunnels and holes into both volumetric asteroids and replaced planets in the direction
    /// they are facing (or aiming with the camera).
    /// </summary>
    public class ModuleEvaHandDrill : PartModule
    {
        [KSPField] public string requiredPart = "VAHandDrill";
        [KSPField] public float digRadius = 0.85f;
        [KSPField] public float digSpeed = 0.35f;
        [KSPField] public float reach = 2.4f;

        [KSPField(isPersistant = true)] public bool running;
        [KSPField(guiActive = true, guiName = "#VolAst_HandDrill_status")] public string status = "";

        private const float Interval = 0.25f;
        private float _owed;
        private bool _hasTool;
        private ModuleInventoryPart _inv;
        private DigDustVfx _dust;
        private readonly float[] _colorBuf = new float[VolumetricAsteroids.Core.Pqs.PqsStack.Channels];
        private readonly List<ModuleVolumetricAsteroid> _rocks = new List<ModuleVolumetricAsteroid>();

        public bool Cutting { get; private set; }
        public int Digs { get; private set; }

        public override void OnStart(StartState state)
        {
            _inv = part.FindModuleImplementing<ModuleInventoryPart>();
            Events["StartHandDrill"].guiName = Localizer.Format("#VolAst_HandDrill_start");
            Events["StopHandDrill"].guiName = Localizer.Format("#VolAst_HandDrill_stop");
            RefreshToolPresence();
            if (HighLogic.LoadedSceneIsFlight) _dust = DigDustVfx.Attach(part.transform);
        }

        private void OnDestroy() { _dust?.Destroy(); _dust = null; }

        [KSPEvent(guiActive = true, guiName = "#VolAst_HandDrill_start")]
        public void StartHandDrill() { if (!HasTool()) return; running = true; UpdateEvents(); }

        [KSPEvent(guiActive = true, guiName = "#VolAst_HandDrill_stop")]
        public void StopHandDrill() { running = false; UpdateEvents(); }

        public bool HasTool()
        {
            if (_inv == null) _inv = part.FindModuleImplementing<ModuleInventoryPart>();
            if (_inv == null || _inv.storedParts == null) return false;
            int count = _inv.storedParts.Count;
            for (int i = 0; i < count; i++)
            {
                StoredPart sp = _inv.storedParts.At(i);
                if (sp != null && sp.quantity > 0 && string.Equals(sp.partName, requiredPart, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private void RefreshToolPresence()
        {
            bool has = HasTool();
            if (has != _hasTool)
            {
                _hasTool = has;
                if (!has) running = false;
                UpdateEvents();
            }
        }

        private void UpdateEvents()
        {
            Events["StartHandDrill"].active = _hasTool && !running;
            Events["StopHandDrill"].active = _hasTool && running;
            Fields["status"].guiActive = _hasTool;
            if (!running) { status = Localizer.Format("#VolAst_Drill_off"); Cutting = false; }
        }

        public void FixedUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || vessel.packed) return;
            _owed += TimeWarp.fixedDeltaTime;
            if (_owed < Interval) return;
            float dt = _owed;
            _owed = 0f;

            RefreshToolPresence();
            if (!_hasTool || !running) { Cutting = false; return; }

            Cutting = false;
            Vector3 origin = part.transform.position + part.transform.up * 0.25f;
            Vector3 aim = part.transform.forward;
            // When this Kerbal is the active vessel, aim where the player's camera is looking so they can dig up, down, or ahead
            if (vessel == FlightGlobals.ActiveVessel && FlightCamera.fetch != null && FlightCamera.fetch.mainCamera != null)
            {
                Vector3 camFwd = FlightCamera.fetch.mainCamera.transform.forward;
                if (Vector3.Dot(camFwd, part.transform.forward) > -0.25f) aim = camFwd.normalized;
            }

            object rock = null;
            float depth = 0f;
            Func<Vector3, Double3> local = null;
            Func<Double3, Double3, double, bool> cut = null;

            foreach (ModuleVolumetricAsteroid m in Rocks(origin))
            {
                Transform t = m.part.transform;
                if (FindFirstRock(w => m.Field.Evaluate(AsteroidCollision.D(t.InverseTransformPoint(w))) > 0, origin, aim, out depth))
                {
                    rock = m;
                    local = w => AsteroidCollision.D(t.InverseTransformPoint(w));
                    cut = (a, b, r) => m.DigCapsule(a, b, r);
                    break;
                }
            }
            if (rock == null && PlanetDigs.Ground(vessel, out PlanetTerrain ground))
            {
                PlanetCollision c = ground.Collision;
                DensityField f = ground.Field;
                if (FindFirstRock(w => f.Evaluate(c.Local(w)) > 0, origin, aim, out depth))
                {
                    rock = ground;
                    local = c.Local;
                    cut = (a, b, r) => PlanetDigs.DigCapsule(a, b, r);
                }
                else if (ClearParallaxBoulder(ground, origin, aim))
                {
                    return;
                }
            }

            if (rock == null) { status = Localizer.Format("#VolAst_Drill_noRock"); return; }

            float adv = digSpeed * dt;
            Vector3 front = origin + aim * (depth + adv);
            Vector3 back = origin + aim * Math.Max(0.25f, depth - 0.15f);
            if (!cut(local(back), local(front), digRadius))
            {
                status = Localizer.Format("#VolAst_Drill_notReady");
                return;
            }
            Cutting = true;
            Digs++;
            status = Localizer.Format("#VolAst_Drill_cutting");
            EmitDust(rock, origin + aim * depth, -aim, digRadius, Math.PI * digRadius * digRadius * adv);
        }

        private bool FindFirstRock(Func<Vector3, bool> isRock, Vector3 origin, Vector3 dir, out float depth)
        {
            depth = float.MaxValue;
            const float step = 0.12f;
            for (float d = 0.2f; d <= reach; d += step)
            {
                if (isRock(origin + dir * d)) { depth = d; return true; }
            }
            return false;
        }

        private bool ClearParallaxBoulder(PlanetTerrain ground, Vector3 origin, Vector3 aim)
        {
            if (ground.Stack == null || ground.Collision == null) return false;
            Collider hit = null;
            foreach (Collider col in Physics.OverlapSphere(origin + aim * (reach * 0.5f), reach * 0.6f))
                if (col != null && col.name.StartsWith("ParallaxCollider")) { hit = col; break; }
            if (hit == null) return false;
            Double3 p = ground.Collision.Local(hit.bounds.center);
            double l = p.Length;
            if (!(l > 0)) return false;
            Double3 u = p * (1.0 / l);
            double h = ground.Heights.Height(u);
            if (!PlanetDigs.DigCapsule(u * (h + 0.5), u * (h - 0.5), Math.Max(1.0, digRadius))) return false;
            Cutting = true;
            Digs++;
            status = Localizer.Format("#VolAst_Drill_cutting");
            EmitDust(ground, hit.bounds.center, -aim, digRadius, 0.5);
            return true;
        }

        private void EmitDust(object rock, Vector3 at, Vector3 ejectDir, float radius, double volM3)
        {
            if (_dust == null) return;
            Color c = new Color(0.55f, 0.52f, 0.48f, 1f);
            if (rock is PlanetTerrain pt && pt.Stack != null && pt.Collision != null)
            {
                pt.Stack.Sample(pt.Collision.Local(at), _colorBuf);
                c = new Color(_colorBuf[0], _colorBuf[1], _colorBuf[2], 1f);
            }
            _dust.Burst(at, ejectDir, radius, volM3, c, vessel);
        }

        private List<ModuleVolumetricAsteroid> Rocks(Vector3 origin)
        {
            _rocks.Clear();
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v.packed) continue;
                foreach (Part p in v.parts)
                {
                    var m = p.FindModuleImplementing<ModuleVolumetricAsteroid>();
                    if (m == null || !m.Shown || m.Field == null) continue;
                    if ((p.transform.position - origin).magnitude > m.Extent + reach + digRadius) continue;
                    _rocks.Add(m);
                }
            }
            return _rocks;
        }
    }
}
