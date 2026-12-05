using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids.Core;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroids
{
    /// <summary>Which bodies get diggable rock for terrain, and how their heights are taken from the game.</summary>
    public static class Planets
    {
        /// <summary>Edge of a planet voxel, metres; also the spacing of the finest height samples.</summary>
        public const double Voxel = 1;
        /// <summary>Cells along a height patch's edge, patches (each twice as wide), and cube map cells per face edge.</summary>
        public const int PatchCells = 256, PatchLevels = 13, GlobalCells = 128;

        /// <summary>Why a body keeps the game's terrain; null if it is replaced. By what the body is, never by its name, but for the
        /// player's blacklist.</summary>
        public static string Exempt(CelestialBody b)
        {
            if (b == null) return "no body";
            if (b.isStar) return "star";
            if (b.pqsController == null) return "no terrain (no PQS)";
            if (!b.hasSolidSurface) return "no solid surface";
            if (Settings.PlanetBlacklist.Contains(b.bodyName)) return "blacklisted";
            double top = b.pqsController.radiusMax > b.Radius ? b.pqsController.radiusMax : b.Radius * 1.1;
            string fit = PlanetShape.Fits(top, Voxel);
            return fit;
        }

        /// <summary>Every body of the live system and its verdict, for the log.</summary>
        public static List<KeyValuePair<CelestialBody, string>> Survey() =>
            FlightGlobals.Bodies.Select(b => new KeyValuePair<CelestialBody, string>(b, Exempt(b))).ToList();

        public static string Describe(List<KeyValuePair<CelestialBody, string>> survey) =>
            "replaced: " + string.Join(", ", survey.Where(v => v.Value == null).Select(v => v.Key.bodyName).ToArray())
            + "; kept: " + string.Join(", ", survey.Where(v => v.Value != null).Select(v => v.Key.bodyName + " (" + v.Value + ")").ToArray());

        /// <summary>The terrain's own height (distance from the centre) along a direction of the PQS's frame. Main thread only:
        /// PQS mods keep state while they build a vertex.</summary>
        public static double Height(PQS pqs, Double3 d) => pqs.GetSurfaceHeight(new Vector3d(d.X, d.Y, d.Z));

        /// <summary>
        /// Samples the body's terrain around a direction of its PQS frame, on this (the main) thread. Heights are taken once and then
        /// only read, from any thread: the PQS stack is not thread-safe, so the field never calls it.
        /// </summary>
        public static PlanetHeights Bake(CelestialBody b, Double3 around)
        {
            PQS pqs = b.pqsController;
            return PlanetHeights.Bake(d => Height(pqs, d), b.Radius, around, Voxel, PatchCells, PatchLevels, GlobalCells);
        }
    }

    /// <summary>In flight: the rock of the body the active vessel is at, drawn near the camera with the body's terrain material.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class PlanetTerrain : MonoBehaviour
    {
        public static PlanetTerrain Instance { get; private set; }

        public CelestialBody Body { get; private set; }
        public PlanetHeights Heights { get; private set; }
        public DensityField Field { get; private set; }
        public AsteroidSurface Surface { get; private set; }
        /// <summary>The place heights were sampled around, a unit direction of the PQS frame.</summary>
        public Double3 Around { get; private set; }
        public double BakeMs { get; private set; }

        private void Awake() { Instance = this; }

        private IEnumerator Start()
        {
            var survey = new List<KeyValuePair<CelestialBody, string>>();
            while (!FlightGlobals.ready || FlightGlobals.ActiveVessel == null) yield return null;
            if (!Settings.Planets) { Debug.Log("[VolumetricAsteroids] planets off in the settings: no body changed"); yield break; }
            Debug.Log("[VolumetricAsteroids] planets " + Planets.Describe(Planets.Survey()));
            GameEvents.onDominantBodyChange.Add(OnBody);
            Build(FlightGlobals.ActiveVessel.mainBody);
        }

        private void OnBody(GameEvents.FromToAction<CelestialBody, CelestialBody> a) => Build(a.to);

        /// <summary>Samples the body around the active vessel and starts drawing it; clears what was there. False if it is exempt.</summary>
        public bool Build(CelestialBody b)
        {
            Clear();
            string why = Planets.Exempt(b);
            if (why != null) { Debug.Log("[VolumetricAsteroids] planet " + (b != null ? b.bodyName : "none") + " keeps its terrain: " + why); return false; }
            PQS pqs = b.pqsController;
            Vessel v = FlightGlobals.ActiveVessel;
            Vector3 local = pqs.transform.InverseTransformPoint(v != null ? v.transform.position : b.transform.position + Vector3.up);
            Around = new Double3(local.x, local.y, local.z).Normalized;
            var watch = Stopwatch.StartNew();
            try { Heights = Planets.Bake(b, Around); }
            catch (Exception e) { Debug.LogError("[VolumetricAsteroids] planet " + b.bodyName + ": " + e.Message); return false; }
            BakeMs = watch.Elapsed.TotalMilliseconds;
            Body = b;
            Field = new DensityField(PlanetShape.Of(Heights), Planets.Voxel);
            var lod = new LodSurface { Field = Field, LowestRadius = Heights.Min, HighestRadius = Heights.Max, OriginStep = 1000 };
            Surface = AsteroidSurface.CreatePlanet(pqs.transform, lod, Heights.Max + 4 * Planets.Voxel, 15, pqs.surfaceMaterial);
            Surface.Failed = e => Debug.LogException(e);
            Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + ": heights " + Heights.Min.ToString("F0") + " to " + Heights.Max.ToString("F0")
                + " m from the centre, sampled in " + BakeMs.ToString("F0") + " ms, material " + (pqs.surfaceMaterial != null ? pqs.surfaceMaterial.shader.name : "none"));
            return true;
        }

        public void Clear()
        {
            if (Surface != null) { Surface.Stop(); Destroy(Surface.gameObject); }
            Surface = null; Field = null; Heights = null; Body = null;
        }

        private void OnDestroy()
        {
            GameEvents.onDominantBodyChange.Remove(OnBody);
            Clear();
            if (Instance == this) Instance = null;
        }
    }
}
