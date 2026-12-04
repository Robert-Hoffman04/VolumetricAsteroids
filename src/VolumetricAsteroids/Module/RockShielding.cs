using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Rock as Kerbalism radiation shielding. Only with Kerbalism loaded and its radiation feature on, and only when
    /// <see cref="Settings.RockShielding"/> is on. Every few seconds each loaded crewed vessel near a rock casts rays from
    /// its crewed parts through the rocks' density fields; the share of radiation that gets through, exp(-k * rock metres)
    /// averaged over rays and parts, multiplies Kerbalism's habitat radiation. The last share is kept per vessel in the save.
    /// </summary>
    public static class RockShielding
    {
        /// <summary>Share of habitat radiation that reaches the crew, by vessel; a vessel not in it gets all of it.</summary>
        public static readonly Dictionary<Guid, double> Exposure = new Dictionary<Guid, double>();
        public static bool Patched { get; private set; }
        private static FieldInfo _featureRadiation, _nominal;

        /// <summary>Kerbalism is loaded, its radiation is on, and so is ours.</summary>
        public static bool Active
        {
            get
            {
                if (!Patched || !Settings.RockShielding) return false;
                try { return (bool)_featureRadiation.GetValue(null); } catch { return false; }
            }
        }

        /// <summary>Patches Kerbalism's Radiation.Compute if Kerbalism is there; nothing otherwise.</summary>
        public static void Apply(Harmony h)
        {
            Type radiation = AccessTools.TypeByName("KERBALISM.Radiation"), features = AccessTools.TypeByName("KERBALISM.Features");
            if (radiation == null || features == null) return;
            try
            {
                _featureRadiation = AccessTools.Field(features, "Radiation");
                _nominal = AccessTools.Field(radiation, "Nominal");
                MethodInfo compute = AccessTools.Method(radiation, "Compute");
                if (_featureRadiation == null || _nominal == null || compute == null) { Debug.LogWarning("[VolumetricAsteroids] Kerbalism found but its radiation code is not as expected; no rock shielding"); return; }
                h.Patch(compute, postfix: new HarmonyMethod(typeof(RockShielding), nameof(Postfix)));
                Patched = true;
                Debug.Log("[VolumetricAsteroids] Kerbalism found: rock shields habitat radiation" + (Settings.RockShielding ? "" : " (switched off in the settings)"));
            }
            catch (Exception e) { Debug.LogError("[VolumetricAsteroids] Kerbalism radiation patch failed: " + e); }
        }

        private static void Postfix(Vessel v, ref double shieldedRadiation)
        {
            if (v == null || !Settings.RockShielding || !Exposure.TryGetValue(v.id, out double f) || f >= 1) return;
            double nominal = (double)_nominal.GetValue(null);
            shieldedRadiation = Math.Max(shieldedRadiation * f, nominal);
        }

        private static Vector3[] _rays;
        private static Vector3[] Rays()
        {
            int n = Settings.RockShieldingRays;
            if (_rays != null && _rays.Length == n) return _rays;
            var r = new Vector3[n];
            double golden = Math.PI * (3 - Math.Sqrt(5));
            for (int i = 0; i < n; i++) // evenly over the sphere
            {
                double y = 1 - (i + 0.5) * 2 / n, ring = Math.Sqrt(1 - y * y), a = golden * i;
                r[i] = new Vector3((float)(Math.Cos(a) * ring), (float)y, (float)(Math.Sin(a) * ring));
            }
            return _rays = r;
        }

        /// <summary>Share of radiation reaching the vessel's crew through the given rocks, or 1 with no crew or no rock near.</summary>
        public static double Measure(Vessel v, List<ModuleVolumetricAsteroid> rocks)
        {
            double k = Math.Log(2) / Settings.RockShieldingHalving, kPart = Math.Log(2) / Settings.RockShieldingPartHalving, reach = Settings.RockShieldingRayLength, sum = 0;
            int parts = 0;
            Vector3[] rays = Rays();
            foreach (Part p in v.parts)
            {
                if (p.protoModuleCrew == null || p.protoModuleCrew.Count == 0) continue;
                Vector3 at = p.transform.position;
                var near = new List<ModuleVolumetricAsteroid>();
                foreach (ModuleVolumetricAsteroid m in rocks)
                    if ((m.part.transform.position - at).magnitude < m.Extent + reach) near.Add(m);
                if (near.Count == 0) continue;
                parts++;
                double through = 0;
                foreach (Vector3 dir in rays)
                {
                    double rock = 0;
                    foreach (ModuleVolumetricAsteroid m in near) rock += RockAlong(m, at, dir, reach);
                    double metal = Settings.RockShieldingParts ? PartsAlong(p, at, dir, (float)reach) : 0;
                    through += Math.Exp(-k * rock - kPart * metal);
                }
                sum += through / rays.Length;
            }
            return parts == 0 ? 1 : Math.Max(Settings.RockShieldingFloor, sum / parts);
        }

        private static readonly RaycastHit[] _hits = new RaycastHit[64];
        private static readonly List<Part> _seen = new List<Part>();

        // Kerbalism's aluminium-equivalent thickness of the vessel parts on a ray (m): each part once, not the crewed part
        // itself, not rocks (their field counts already).
        private static double PartsAlong(Part self, Vector3 from, Vector3 dir, float reach)
        {
            int n = Physics.RaycastNonAlloc(from, dir, _hits, reach, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            _seen.Clear();
            double t = 0;
            for (int i = 0; i < n; i++)
            {
                Part q = _hits[i].collider.gameObject.GetComponentUpwards<Part>();
                if (q == null || q == self || _seen.Contains(q) || q.FindModuleImplementing<ModuleVolumetricAsteroid>() != null || q.FindModuleImplementing<ModuleAsteroid>() != null) continue;
                _seen.Add(q);
                t += Math.Pow(Math.Max(0, q.mass + q.GetResourceMass()) * 1000 / 2699, 1.0 / 3);
            }
            return t;
        }

        // Metres of rock on a ray, from the field, within the rock's sphere and the ray's reach.
        private static double RockAlong(ModuleVolumetricAsteroid m, Vector3 worldFrom, Vector3 worldDir, double reach)
        {
            Transform t = m.part.transform;
            Vector3 o = t.InverseTransformPoint(worldFrom), d = t.InverseTransformDirection(worldDir).normalized;
            DensityField f = m.Field;
            double r = m.Extent + f.VoxelSize, b = Vector3.Dot(o, d), c = o.sqrMagnitude - r * r, disc = b * b - c;
            if (disc <= 0) return 0;
            double t0 = Math.Max(0, -b - Math.Sqrt(disc)), t1 = Math.Min(reach, -b + Math.Sqrt(disc));
            double step = Math.Max(0.25, f.VoxelSize), rock = 0;
            for (double s = t0 + step * 0.5; s < t1; s += step)
                if (f.Evaluate(new Double3(o.x + d.x * s, o.y + d.y * s, o.z + d.z * s)) > 0) rock += Math.Min(step, t1 - s + step * 0.5);
            return rock;
        }
    }

    /// <summary>Keeps rock shielding per vessel in the save, and measures it every few seconds in flight.</summary>
    [KSPScenario(ScenarioCreationOptions.AddToAllGames, GameScenes.FLIGHT, GameScenes.TRACKSTATION, GameScenes.SPACECENTER)]
    public class RockShieldingScenario : ScenarioModule
    {
        private float _next;
        private readonly List<ModuleVolumetricAsteroid> _rocks = new List<ModuleVolumetricAsteroid>();

        public override void OnLoad(ConfigNode node)
        {
            RockShielding.Exposure.Clear();
            foreach (ConfigNode n in node.GetNodes("SHIELDED"))
                if (Guid.TryParse(n.GetValue("id"), out Guid id) && double.TryParse(n.GetValue("exposure"), NumberStyles.Float, CultureInfo.InvariantCulture, out double f))
                    RockShielding.Exposure[id] = Math.Min(1, Math.Max(0, f));
        }

        public override void OnSave(ConfigNode node)
        {
            foreach (var e in RockShielding.Exposure)
            {
                if (FlightGlobals.fetch != null && FlightGlobals.FindVessel(e.Key) == null && HighLogic.CurrentGame?.flightState?.protoVessels.Find(p => p.vesselID == e.Key) == null) continue;
                ConfigNode n = node.AddNode("SHIELDED");
                n.AddValue("id", e.Key.ToString());
                n.AddValue("exposure", e.Value.ToString("R", CultureInfo.InvariantCulture));
            }
        }

        private void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || Time.realtimeSinceStartup < _next || !RockShielding.Active) return;
            _next = Time.realtimeSinceStartup + (float)Settings.RockShieldingInterval;
            _rocks.Clear();
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
                foreach (Part p in v.parts)
                {
                    var m = p.FindModuleImplementing<ModuleVolumetricAsteroid>();
                    if (m != null && m.Field != null && !m.HasFailed) _rocks.Add(m);
                }
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v.GetCrewCount() == 0) { RockShielding.Exposure.Remove(v.id); continue; }
                double f = _rocks.Count == 0 ? 1 : RockShielding.Measure(v, _rocks);
                if (f >= 1) RockShielding.Exposure.Remove(v.id); else RockShielding.Exposure[v.id] = f;
            }
        }
    }
}
