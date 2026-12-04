using System;
using System.Reflection;
using HarmonyLib;
using KSP.UI.Screens;
using KSP.UI.Screens.Mapview;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Shows a giant's own size class where the game shows a size class: the map caption of an unknown object and the Tracking
    /// Station's object info. The game itself keeps class E (DiscoveryInfo.size), which its own code parses as a stock class.
    /// Each patch is applied on its own, so one the game lacks only loses that text.
    /// </summary>
    public static class GiantClassPatches
    {
        /// <summary>The size text for a class (as stock's "E (Huge)").</summary>
        public static string Sizes(string c) => c + " (Giant)";

        /// <summary>The description for a class (as stock's "Class E Objects are ...").</summary>
        public static string Description(string c) =>
            "Class " + c + " Objects are giants, rocks about " + (GiantClasses.Radius(c) / 1000).ToString("0.0") + " km in radius.";

        public static void Apply(Harmony h)
        {
            Patch(h, typeof(OrbitRendererBase), "objectNode_OnUpdateCaption", nameof(CaptionPostfix));
            Patch(h, typeof(KbApp_UnownedInfo), "CreateUnownedTrackingInfoList", nameof(InfoPostfix));
            Patch(h, typeof(KbApp_UnownedInfo), "UpdateTrackingInfoList", nameof(InfoPostfix));
        }

        private static void Patch(Harmony h, Type t, string method, string postfix)
        {
            try
            {
                MethodInfo m = AccessTools.Method(t, method);
                if (m == null) { Debug.LogWarning("[VolumetricAsteroids] no " + t.Name + "." + method + ": giants show class E there"); return; }
                h.Patch(m, postfix: new HarmonyMethod(typeof(GiantClassPatches), postfix));
            }
            catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] patching " + t.Name + "." + method + ": " + e.Message); }
        }

        private static void CaptionPostfix(OrbitRendererBase __instance, MapNode.CaptionData data)
        {
            string c = AsteroidSpawn.ClassOf(__instance.vessel);
            if (c == null || data == null || __instance.discoveryInfo == null) return;
            string stock = __instance.discoveryInfo.size.Caption + DiscoveryInfo.GetSizeClassSizes(__instance.discoveryInfo.objectSize);
            if (data.captionLine2 == stock) data.captionLine2 = __instance.discoveryInfo.size.Caption + Sizes(c);
        }

        // the fields are TextMeshProUGUI, set through their text property so this mod needn't reference Unity's UI assembly
        private static void InfoPostfix(IDiscoverable o, Component ___update_objSize, Component ___update_obText)
        {
            string c = AsteroidSpawn.ClassOf(o as Vessel);
            if (c == null) return;
            if (___update_obText != null) Traverse.Create(___update_obText).Property("text").SetValue(Description(c));
            if (___update_objSize != null && o.DiscoveryInfo.HaveKnowledgeAbout(DiscoveryLevels.Presence))
                Traverse.Create(___update_objSize).Property("text").SetValue("<color=#c8d782>" + Sizes(c) + "</color>");
        }
    }
}
