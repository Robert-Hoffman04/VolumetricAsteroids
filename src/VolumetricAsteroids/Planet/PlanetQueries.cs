using System.Collections.Generic;
using HarmonyLib;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroids
{
    /// <summary>
    /// The terrain height KSP asks a replaced body's PQS for (CelestialBody.TerrainAltitude, Vessel.PQSAltitude, landed altitude
    /// correction, FlightGlobals, contracts and missions all go through PQS.GetSurfaceHeight) comes from our ported stack, so
    /// none of these runs the stock mods.
    /// </summary>
    public static class PlanetQueries
    {
        private static readonly Dictionary<PQS, PqsStack> Stacks = new Dictionary<PQS, PqsStack>();
        public static long Answered;

        public static void Register(PQS pqs, PqsStack stack) { if (pqs != null) Stacks[pqs] = stack; }
        public static void Unregister(PQS pqs) { if (pqs != null) Stacks.Remove(pqs); }
        public static bool TryGet(PQS pqs, out PqsStack stack) => Stacks.TryGetValue(pqs, out stack);

        [HarmonyPatch(typeof(PQS), nameof(PQS.GetSurfaceHeight), new[] { typeof(Vector3d), typeof(bool) })]
        public static class GetSurfaceHeightPatch
        {
            public static bool Prefix(PQS __instance, Vector3d radialVector, ref double __result)
            {
                if (Stacks.Count == 0 || !Stacks.TryGetValue(__instance, out PqsStack s)) return true;
                __result = s.Height(new Double3(radialVector.x, radialVector.y, radialVector.z));
                Answered++;
                return false;
            }
        }
    }
}
