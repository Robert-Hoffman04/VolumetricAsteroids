using System;
using System.Linq;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Size classes beyond stock's E, on stock's ladder: each class is 5/3 the radius of the one before (A 3.24 m to E 25 m).
    /// The game has no such class; a giant is a class E rock to the game, with its class kept by <see cref="AsteroidSpawn"/>.
    /// </summary>
    public static class GiantClasses
    {
        /// <summary>The prefab radius of a class after E (F 41.7 m, L 893 m, M 1488 m, and on with no upper limit), or 0 for stock's A to E.</summary>
        public static double Radius(string sizeClass)
        {
            if (sizeClass == null || sizeClass.Length != 1 || !char.IsLetter(sizeClass[0])) return 0;
            int steps = char.ToUpperInvariant(sizeClass[0]) - 'E';
            return steps >= 1 ? 25 * Math.Pow(5.0 / 3, steps) : 0;
        }
    }

    /// <summary>
    /// Spawns class L and M asteroids on orbits around Dres, a few at a time. Like stock's untracked asteroids they start unknown,
    /// can be tracked in the Tracking Station, and are removed by the game when their time runs out untracked.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.AllGameScenes, false)]
    public class DresGiantSpawner : MonoBehaviour
    {
        private float _next;

        private void Start() => _next = Time.realtimeSinceStartup + (float)Settings.DresGiantsInterval;

        private void Update()
        {
            if (Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + (float)Settings.DresGiantsInterval;
            if (!Settings.DresGiants || HighLogic.CurrentGame == null || FlightGlobals.Vessels == null) return;
            if (HighLogic.LoadedScene != GameScenes.FLIGHT && HighLogic.LoadedScene != GameScenes.TRACKSTATION && HighLogic.LoadedScene != GameScenes.SPACECENTER) return;
            try
            {
                if (Count() >= Settings.DresGiantsMax || UnityEngine.Random.value >= Settings.DresGiantsOdds) return;
                SpawnRandom(UnityEngine.Random.value < Settings.DresGiantsMChance ? "M" : "L");
            }
            catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] Dres giant spawner: " + e); }
        }

        /// <summary>Giants in the game now, tracked or not.</summary>
        public static int Count() => FlightGlobals.Vessels.Count(v => v != null && AsteroidSpawn.ClassOf(v) != null);

        /// <summary>A giant on a random orbit around Dres, as set in the settings.</summary>
        public static Vessel SpawnRandom(string sizeClass)
        {
            CelestialBody dres = FlightGlobals.GetBodyByName("Dres");
            if (dres == null) return null;
            double lo = Math.Max(Settings.DresGiantsMinOrbit * 1000, dres.Radius * 2), hi = Math.Min(Math.Max(Settings.DresGiantsMaxOrbit * 1000, lo), dres.sphereOfInfluence * 0.8);
            double sma = lo + (hi - lo) * UnityEngine.Random.value, ecc = UnityEngine.Random.Range(0f, 0.1f);
            var orbit = new Orbit(UnityEngine.Random.Range(0f, 10f), ecc, sma, UnityEngine.Random.Range(0f, 360f), UnityEngine.Random.Range(0f, 360f),
                UnityEngine.Random.Range(0f, (float)(2 * Math.PI)), Planetarium.GetUniversalTime(), dres);
            return Spawn(sizeClass, orbit, UnityEngine.Random.Range(0, int.MaxValue), false);
        }

        /// <summary>A giant of class L or M on this orbit, unknown to the player unless <paramref name="known"/>.</summary>
        public static Vessel Spawn(string sizeClass, Orbit orbit, int seed, bool known)
        {
            if (!(GiantClasses.Radius(sizeClass) > 0)) throw new ArgumentException("not a giant class: " + sizeClass);
            ConfigNode part = ProtoVessel.CreatePartNode("PotatoRoid", ShipConstruction.GetUniqueFlightID(HighLogic.CurrentGame.flightState));
            ConfigNode module = part.AddNode("MODULE");
            module.AddValue("name", "ModuleAsteroid");
            module.AddValue("isEnabled", "True");
            module.AddValue("seed", seed);
            module.AddValue("currentState", 1);
            double day = KSPUtil.dateTimeFormatter.Day;
            double life = day * UnityEngine.Random.Range((float)Settings.DresGiantsMinDays, (float)Math.Max(Settings.DresGiantsMinDays, Settings.DresGiantsMaxDays));
            ConfigNode discovery = ProtoVessel.CreateDiscoveryNode(known ? DiscoveryLevels.Owned : DiscoveryLevels.Presence, UntrackedObjectClass.E, life, life);
            string name = DiscoverableObjectsUtil.GenerateAsteroidName() + " (Class " + sizeClass + ")";
            ConfigNode vessel = ProtoVessel.CreateVesselNode(name, VesselType.SpaceObject, orbit, 0, new[] { part }, new ConfigNode("ACTIONGROUPS"), discovery);
            ConfigNode modules = vessel.GetNode("VESSELMODULES") ?? vessel.AddNode("VESSELMODULES");
            ConfigNode spawn = modules.AddNode(nameof(AsteroidSpawn));
            spawn.AddValue("spawnBody", orbit.referenceBody.bodyName);
            spawn.AddValue(AsteroidSpawn.ClassKey, sizeClass);
            Vessel v = HighLogic.CurrentGame.AddVessel(vessel).vesselRef;
            Debug.Log("[VolumetricAsteroids] spawned " + name + " around " + orbit.referenceBody.bodyName + ", seed " + seed + ", orbit " + (orbit.semiMajorAxis / 1000).ToString("F0") + " km, "
                + (life / day).ToString("F1") + " days untracked");
            return v;
        }
    }
}
