using System;
using KSP.Localization;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Placeable EVA demolition charge (VADynamite). Carves a large configurable volume (Sphere crater, directional Tunnel,
    /// or tapered Cone excavation) into an asteroid or replaced planet in a single detonation, via timed fuse or remote trigger.
    /// </summary>
    public class ModuleExplosiveCharge : PartModule
    {
        public const int ShapeSphere = 0;
        public const int ShapeTunnel = 1;
        public const int ShapeCone = 2;

        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#VolAst_Charge_shape")]
        [UI_ChooseOption(options = new[] { "Sphere", "Tunnel", "Cone" }, scene = UI_Scene.All)]
        public string blastShape = "Sphere";

        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#VolAst_Charge_radius", guiUnits = " m", guiFormat = "F1")]
        [UI_FloatRange(minValue = 2f, maxValue = 10f, stepIncrement = 0.5f, scene = UI_Scene.All)]
        public float blastRadius = 4f;

        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#VolAst_Charge_depth", guiUnits = " m", guiFormat = "F1")]
        [UI_FloatRange(minValue = 3f, maxValue = 16f, stepIncrement = 1f, scene = UI_Scene.All)]
        public float blastDepth = 8f;

        [KSPField(isPersistant = true, guiActive = true, guiActiveEditor = true, guiName = "#VolAst_Charge_fuse", guiUnits = " s", guiFormat = "F0")]
        [UI_FloatRange(minValue = 0f, maxValue = 15f, stepIncrement = 1f, scene = UI_Scene.All)]
        public float fuseSeconds = 5f;

        [KSPField(isPersistant = true)] public bool armed;
        [KSPField(isPersistant = true)] public float remaining;
        [KSPField(guiActive = true, guiName = "#VolAst_Charge_status")] public string status = "";

        public bool Detonated { get; private set; }

        public override void OnStart(StartState state)
        {
            Events["ArmFuse"].guiName = Localizer.Format("#VolAst_Charge_arm");
            Events["DisarmFuse"].guiName = Localizer.Format("#VolAst_Charge_disarm");
            Events["DetonateNow"].guiName = Localizer.Format("#VolAst_Charge_detonate");
            Actions["DetonateAction"].guiName = Localizer.Format("#VolAst_Charge_detonate");
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 50f, externalToEVAOnly = false, guiName = "#VolAst_Charge_arm")]
        public void ArmFuse()
        {
            if (Detonated) return;
            if (fuseSeconds <= 0.01f) { Detonate(); return; }
            armed = true;
            remaining = fuseSeconds;
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 50f, externalToEVAOnly = false, guiName = "#VolAst_Charge_disarm")]
        public void DisarmFuse()
        {
            armed = false;
            remaining = 0f;
            UpdateEvents();
        }

        [KSPEvent(guiActive = true, guiActiveUnfocused = true, unfocusedRange = 50f, externalToEVAOnly = false, guiName = "#VolAst_Charge_detonate")]
        public void DetonateNow()
        {
            if (!Detonated) Detonate();
        }

        [KSPAction("#VolAst_Charge_detonate")]
        public void DetonateAction(KSPActionParam p)
        {
            if (!Detonated) Detonate();
        }

        private void UpdateEvents()
        {
            Events["ArmFuse"].active = !armed && !Detonated;
            Events["DisarmFuse"].active = armed && !Detonated;
            Events["DetonateNow"].active = !Detonated;
            if (!armed && !Detonated) status = Localizer.Format("#VolAst_Charge_ready");
        }

        public void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || !armed || Detonated || vessel == null || vessel.packed) return;
            remaining -= Time.deltaTime;
            status = Localizer.Format("#VolAst_Charge_countdown", Mathf.Max(0f, remaining).ToString("F1"));
            if (remaining <= 0f) Detonate();
        }

        /// <summary>Executes the shaped volumetric blast on the nearest asteroid or replaced planet and destroys the spent charge.</summary>
        public bool Detonate()
        {
            if (Detonated || part == null || vessel == null) return false;
            Detonated = true;
            armed = false;

            Vector3 pos = part.transform.position;
            // Charge base is mounted against the rock; blast into the rock along -part.transform.up (or straight down on a planet if upright)
            Vector3 into = -part.transform.up;
            Func<Vector3, Double3> local = null;
            Func<Double3, Double3, double, bool> cut = null;
            PlanetTerrain planet = null;

            ModuleVolumetricAsteroid rock = FindNearestAsteroid(pos, blastRadius + blastDepth + 5f);
            if (rock != null)
            {
                Transform t = rock.part.transform;
                local = w => AsteroidCollision.D(t.InverseTransformPoint(w));
                cut = (a, b, r) => rock.DigCapsule(a, b, r);
            }
            else if (PlanetDigs.Ground(vessel, out PlanetTerrain ground))
            {
                planet = ground;
                local = ground.Collision.Local;
                cut = (a, b, r) => PlanetDigs.DigCapsule(a, b, r);
                // If placed upright on the ground, aim downward into the terrain
                Vector3 down = (ground.Body.position - pos).normalized;
                if (Vector3.Dot(into, down) < 0.25f) into = down;
            }

            bool dug = false;
            if (cut != null && local != null)
            {
                if (string.Equals(blastShape, "Tunnel", StringComparison.OrdinalIgnoreCase))
                {
                    Vector3 start = pos + into * (blastRadius * 0.35f);
                    Vector3 end = pos + into * blastDepth;
                    dug = cut(local(start), local(end), blastRadius);
                }
                else if (string.Equals(blastShape, "Cone", StringComparison.OrdinalIgnoreCase))
                {
                    // Stepped tapered excavation: wide mouth at surface narrowing down to blastDepth
                    int steps = 3;
                    for (int i = 0; i < steps; i++)
                    {
                        float t0 = (float)i / steps;
                        float t1 = (float)(i + 1) / steps;
                        float r = Mathf.Lerp(blastRadius, Math.Max(1.2f, blastRadius * 0.35f), t0);
                        Vector3 p0 = pos + into * (blastDepth * t0);
                        Vector3 p1 = pos + into * (blastDepth * t1);
                        dug |= cut(local(p0), local(p1), r);
                    }
                }
                else // Sphere
                {
                    Vector3 center = pos + into * (blastRadius * 0.35f);
                    Double3 c = local(center);
                    dug = cut(c, c, blastRadius);
                }
            }

            // Spawn a one-shot blast dust plume detached from the charge (so it survives part.explode())
            SpawnBlastVfx(pos, -into, planet);
            FXMonger.Explode(part, pos, Math.Min(1.5, 0.25 * blastRadius));
            part.explode();
            return dug;
        }

        private void SpawnBlastVfx(Vector3 pos, Vector3 ejectDir, PlanetTerrain planet)
        {
            var holder = new GameObject("VABlastDustHolder");
            holder.transform.position = pos;
            DigDustVfx vfx = DigDustVfx.Attach(holder.transform);
            if (vfx != null)
            {
                Color c = new Color(0.55f, 0.50f, 0.45f, 1f);
                if (planet != null && planet.Stack != null && planet.Collision != null)
                {
                    var buf = new float[VolumetricAsteroids.Core.Pqs.PqsStack.Channels];
                    planet.Stack.Sample(planet.Collision.Local(pos), buf);
                    c = new Color(buf[0], buf[1], buf[2], 1f);
                }
                double vol = (4.0 / 3.0) * Math.PI * blastRadius * blastRadius * blastRadius;
                vfx.Burst(pos, ejectDir, blastRadius, vol, c, vessel);
            }
            Destroy(holder, 5f);
        }

        private static ModuleVolumetricAsteroid FindNearestAsteroid(Vector3 pos, float maxDist)
        {
            ModuleVolumetricAsteroid best = null;
            float bestD = float.MaxValue;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v.packed) continue;
                foreach (Part p in v.parts)
                {
                    var m = p.FindModuleImplementing<ModuleVolumetricAsteroid>();
                    if (m == null || !m.Shown || m.Field == null) continue;
                    float d = (p.transform.position - pos).magnitude - (float)m.Extent;
                    if (d < maxDist && d < bestD) { bestD = d; best = m; }
                }
            }
            return best;
        }
    }
}
