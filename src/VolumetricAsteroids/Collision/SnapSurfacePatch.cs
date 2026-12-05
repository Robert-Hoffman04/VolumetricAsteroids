using HarmonyLib;
using UnityEngine;

[assembly: KSPAssemblyDependency("HarmonyKSP", 1, 0)]

namespace VolumetricAsteroids
{
    /// <summary>
    /// Stock EVA construction surface attach with angle snap on moves the part to a snapped bearing around the target part's axis,
    /// at a radius it finds by casting at the part's own model colliders (<c>EditorLogicBase.FindPartSurface</c>). Right for a round
    /// tank; on a volumetric rock the colliders are off and one 15 degree step can be a hundred metres of surface, so the part lands
    /// out of reach. On a volumetric rock only, the part stays where the cursor hits the real surface and only its orientation
    /// snaps: the surface normal's bearing around the rock's radial line through that point, in the same steps stock uses. Any other
    /// target part is left to stock.
    /// </summary>
    [HarmonyPatch(typeof(EVAConstructionModeEditor), "CheckAttach")]
    internal static class EvaSnapOnRock
    {
        // The cursor hit stock's snap branch measured from, caught on its way into FindPartSurface during this CheckAttach.
        private static Part _part;
        private static RaycastHit _hit;

        // stock's Attachment is internal
        private static readonly System.Type AttachmentType = AccessTools.TypeByName("Attachment");
        private static readonly System.Reflection.FieldInfo Parent = AccessTools.Field(AttachmentType, "potentialParent"),
            Position = AccessTools.Field(AttachmentType, "position"), Rotation = AccessTools.Field(AttachmentType, "rotation");

        private static void Prefix() { _part = null; }

        private static void Postfix(EVAConstructionModeEditor __instance, Part selPart, object __result)
        {
            Part rock = _part;
            _part = null;
            if (rock == null || __result == null || (Part)Parent.GetValue(__result) != rock || selPart == null || selPart.srfAttachNode == null) return;
            if (rock.FindModuleImplementing<ModuleVolumetricAsteroid>() == null) return;
            float step = GameSettings.Editor_fineTweak.GetKey() ? __instance.srfAttachAngleSnapFine : __instance.srfAttachAngleSnap;
            Vector3 normal = _hit.normal;
            Vector3 axis = (_hit.point - rock.transform.position).normalized;
            Vector3 flat = Vector3.ProjectOnPlane(normal, axis);
            if (step > 0 && axis.sqrMagnitude > 0.5f && flat.sqrMagnitude > 1e-8f)
            {
                Vector3 forward = Vector3.ProjectOnPlane(rock.transform.forward, axis);
                if (forward.sqrMagnitude < 1e-6f) forward = Vector3.ProjectOnPlane(rock.transform.up, axis);
                float bearing = KSPUtil.BearingDegrees(forward.normalized, flat.normalized, axis);
                float snapped = Mathf.Round(bearing / step) * step;
                normal = Quaternion.AngleAxis(snapped - bearing, axis) * normal;
            }
            // stock's own placement (its unsnapped branch), with the snapped normal
            Quaternion rotation = Quaternion.LookRotation(normal, rock.transform.rotation * Vector3.up) * Quaternion.LookRotation(selPart.srfAttachNode.orientation, Vector3.up);
            Rotation.SetValue(__result, rotation);
            Position.SetValue(__result, _hit.point - rotation * selPart.attRotation * selPart.srfAttachNode.position);
        }

        /// <summary>Stock calls this only in CheckAttach's snap branch, with the cursor hit; noted, then stock runs on.</summary>
        [HarmonyPatch(typeof(EditorLogicBase), "FindPartSurface",
            new[] { typeof(Part), typeof(Vector3), typeof(Vector3), typeof(Vector3), typeof(RaycastHit), typeof(Vector3), typeof(int) },
            new[] { ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Normal, ArgumentType.Out, ArgumentType.Normal })]
        internal static class Catch
        {
            private static void Prefix(EditorLogicBase __instance, Part p, RaycastHit hit)
            {
                if (__instance is EVAConstructionModeEditor) { _part = p; _hit = hit; }
            }
        }
    }

    /// <summary>Applies the mod's Harmony patches once, at startup.</summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class HarmonyPatcher : MonoBehaviour
    {
        private void Awake()
        {
            var h = new Harmony("VolumetricAsteroids");
            GiantClassPatches.Apply(h);
            RockShielding.Apply(h);
            PlanetSphere.Hook();
            try { h.PatchAll(typeof(HarmonyPatcher).Assembly); }
            catch (System.Exception e) { Debug.LogError("[VolumetricAsteroids] Harmony patches failed: " + e); }
        }
    }
}
