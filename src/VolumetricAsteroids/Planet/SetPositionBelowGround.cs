using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// The cheat menu's Set Position takes the altitude over the ground, and stock FlightGlobals.SetVesselPosition makes it
    /// positive (Math.Abs), so a negative altitude put the craft above the ground instead of into a dug tunnel or a subsurface
    /// ocean. This keeps the sign. The menu's own check still refuses an altitude under the craft's size unless "Override safety
    /// check" is on.
    /// </summary>
    [HarmonyPatch(typeof(FlightGlobals), nameof(FlightGlobals.SetVesselPosition),
        new[] { typeof(int), typeof(double), typeof(double), typeof(double), typeof(Vector3), typeof(bool), typeof(bool), typeof(double) })]
    public static class SetPositionBelowGroundPatch
    {
        private static double Keep(double altitude) => altitude;

        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code)
        {
            MethodInfo abs = AccessTools.Method(typeof(Math), nameof(Math.Abs), new[] { typeof(double) });
            MethodInfo keep = AccessTools.Method(typeof(SetPositionBelowGroundPatch), nameof(Keep));
            int n = 0;
            foreach (CodeInstruction i in code)
            {
                if (n == 0 && i.Calls(abs)) { n++; yield return new CodeInstruction(OpCodes.Call, keep) { labels = i.labels, blocks = i.blocks }; continue; }
                yield return i;
            }
            if (n == 0) Debug.LogWarning("[VolumetricAsteroids] Set Position: no Math.Abs of the altitude found; negative altitudes stay positive");
        }
    }
}
