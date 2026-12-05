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
        private static double _nominalValue; // Kerbalism's Radiation.Nominal, read once: reading it per call boxes a double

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
                _nominalValue = (double)_nominal.GetValue(null);
                h.Patch(compute, postfix: new HarmonyMethod(typeof(RockShielding), nameof(Postfix)));
                Patched = true;
                Debug.Log("[VolumetricAsteroids] Kerbalism found: rock shields habitat radiation" + (Settings.RockShielding ? "" : " (switched off in the settings)"));
            }
            catch (Exception e) { Debug.LogError("[VolumetricAsteroids] Kerbalism radiation patch failed: " + e); }
        }

        private static void Postfix(Vessel v, ref double shieldedRadiation)
        {
            if (v == null || !Settings.RockShielding || !Exposure.TryGetValue(v.id, out double f) || f >= 1) return;
            double nominal = _nominalValue;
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

        /// <summary>Share of radiation reaching the vessel's crew through the given rocks, or 1 with no crew or no rock near.
        /// All at once; the scenario spreads the same work over frames with <see cref="Pass"/>.</summary>
        public static double Measure(Vessel v, List<ModuleVolumetricAsteroid> rocks)
        {
            var pass = new Pass();
            pass.Begin(v, rocks);
            pass.Run(long.MaxValue);
            return pass.Result;
        }

        /// <summary>Longest single frame of shielding work in the scenario so far (ms), and passes completed; for tests.</summary>
        public static double SliceMaxMs;
        public static int PassesDone;

        /// <summary>One vessel's measurement, resumable ray by ray so it can be spread over frames. Allocates nothing once
        /// warmed up.</summary>
        public sealed class Pass
        {
            private Vessel _v;
            private List<ModuleVolumetricAsteroid> _rocks;
            private readonly List<ModuleVolumetricAsteroid> _near = new List<ModuleVolumetricAsteroid>();
            private int _part, _ray, _parts;
            private double _sum, _through;
            public Vessel Vessel => _v;
            public double Result { get; private set; }

            public void Begin(Vessel v, List<ModuleVolumetricAsteroid> rocks)
            {
                _v = v; _rocks = rocks; _part = -1; _ray = 0; _parts = 0; _sum = 0; _through = 0; _near.Clear();
            }

            /// <summary>Works until done (true, <see cref="Result"/> set) or until the stopwatch tick (false).</summary>
            public bool Run(long untilTicks)
            {
                double k = Math.Log(2) / Settings.RockShieldingHalving, kPart = Math.Log(2) / Settings.RockShieldingPartHalving, reach = Settings.RockShieldingRayLength;
                Vector3[] rays = Rays();
                List<Part> parts = _v.parts;
                while (true)
                {
                    if (_part < 0 || _ray >= rays.Length)
                    {
                        if (_part >= 0 && _near.Count > 0) { _parts++; _sum += _through / rays.Length; }
                        _near.Clear(); _through = 0; _ray = 0;
                        for (_part++; _part < parts.Count; _part++) // next crewed part with a rock in reach
                        {
                            Part p = parts[_part];
                            if (p == null || p.protoModuleCrew == null || p.protoModuleCrew.Count == 0) continue;
                            Vector3 at0 = p.transform.position;
                            foreach (ModuleVolumetricAsteroid m in _rocks)
                                if (m != null && m.Field != null && (m.part.transform.position - at0).magnitude < m.Extent + reach) _near.Add(m);
                            if (_near.Count > 0) break;
                        }
                        if (_part >= parts.Count)
                        {
                            Result = _parts == 0 ? 1 : Math.Max(Settings.RockShieldingFloor, _sum / _parts);
                            return true;
                        }
                    }
                    if (Clock.ElapsedTicks >= untilTicks) return false;
                    Part q = _part < parts.Count ? parts[_part] : null;
                    if (q == null) { _ray = rays.Length; continue; }
                    Vector3 at = q.transform.position, dir = rays[_ray++];
                    double rock = 0;
                    foreach (ModuleVolumetricAsteroid m in _near) if (m != null && m.Field != null) rock += RockAlong(m, at, dir, reach);
                    double metal = Settings.RockShieldingParts ? PartsAlong(q, at, dir, (float)reach) : 0;
                    _through += Math.Exp(-k * rock - kPart * metal);
                }
            }
        }

        internal static readonly System.Diagnostics.Stopwatch Clock = System.Diagnostics.Stopwatch.StartNew();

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

        private static readonly SampleBlock _block = new SampleBlock(), _corner = new SampleBlock();
        private static readonly sbyte[] _eight = new sbyte[8];

        // Metres of rock on a ray, from the field, within the rock's sphere and the ray's reach: one batch of samples every
        // half metre (or voxel), evaluated together.
        private static double RockAlong(ModuleVolumetricAsteroid m, Vector3 worldFrom, Vector3 worldDir, double reach)
        {
            Transform t = m.part.transform;
            Vector3 o = t.InverseTransformPoint(worldFrom), d = t.InverseTransformDirection(worldDir).normalized;
            DensityField f = m.Field;
            double r = m.Extent + f.VoxelSize, b = Vector3.Dot(o, d), c = o.sqrMagnitude - r * r, disc = b * b - c;
            if (disc <= 0) return 0;
            double t0 = Math.Max(0, -b - Math.Sqrt(disc)), t1 = Math.Min(reach, -b + Math.Sqrt(disc));
            if (t1 <= t0) return 0;
            double step = Math.Max(Step, f.VoxelSize);
            int n = (int)Math.Ceiling((t1 - t0) / step);
            double mid = (t0 + t1) * 0.5;
            _block.SetPoints(n, new Double3(o.x + d.x * mid, o.y + d.y * mid, o.z + d.z * mid), (t1 - t0) * 0.5 + step);
            double[] X = _block.X, Y = _block.Y, Z = _block.Z;
            for (int i = 0; i < n; i++)
            {
                double s = Math.Min(t0 + (i + 0.5) * step, t1);
                X[i] = o.x + d.x * s; Y[i] = o.y + d.y * s; Z[i] = o.z + d.z * s;
            }
            f.EvaluatePoints(_block, true, _corner, _eight);
            double[] D = _block.D;
            double rock = 0;
            for (int i = 0; i < n; i++)
                if (D[i] > 0) rock += Math.Min(step, t1 - (t0 + i * step));
            return rock;
        }

        /// <summary>Sampling step on a ray (m); the thickness goes into exp(-k L) with a 2 m halving, so half a metre is plenty.</summary>
        private const double Step = 0.5;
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

        /// <summary>Most shielding work done in one frame (ms); the rest waits for the next frame.</summary>
        private const double BudgetMs = 0.5;
        private readonly List<Vessel> _queue = new List<Vessel>();
        private readonly RockShielding.Pass _pass = new RockShielding.Pass();
        private int _at = -1; // vessel in _queue being measured, -1 with no pass going

        private void Update()
        {
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready || !RockShielding.Active) { _at = -1; return; }
            long start = RockShielding.Clock.ElapsedTicks;
            if (_at < 0)
            {
                if (Time.realtimeSinceStartup < _next) return;
                _next = Time.realtimeSinceStartup + (float)Settings.RockShieldingInterval;
                _rocks.Clear();
                _queue.Clear();
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                    foreach (Part p in v.parts)
                    {
                        var m = p.FindModuleImplementing<ModuleVolumetricAsteroid>();
                        if (m != null && m.Field != null && !m.HasFailed) _rocks.Add(m);
                    }
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                {
                    if (v.GetCrewCount() == 0 || _rocks.Count == 0) RockShielding.Exposure.Remove(v.id);
                    else _queue.Add(v);
                }
                if (_queue.Count == 0) return;
                _at = 0;
                _pass.Begin(_queue[0], _rocks);
            }
            long until = start + (long)(BudgetMs * System.Diagnostics.Stopwatch.Frequency / 1000);
            while (_at >= 0)
            {
                Vessel v = _queue[_at];
                bool gone = v == null || !v.loaded || v.parts == null;
                if (!gone && !_pass.Run(until)) break;
                if (!gone)
                {
                    double f = _pass.Result;
                    if (f >= 1) RockShielding.Exposure.Remove(v.id); else RockShielding.Exposure[v.id] = f;
                }
                if (++_at >= _queue.Count) { _at = -1; RockShielding.PassesDone++; }
                else _pass.Begin(_queue[_at], _rocks);
            }
            double ms = (RockShielding.Clock.ElapsedTicks - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (ms > RockShielding.SliceMaxMs) RockShielding.SliceMaxMs = ms;
        }
    }
}
