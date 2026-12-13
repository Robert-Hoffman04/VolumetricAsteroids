using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using KSP.UI.Screens.DebugToolbar.Screens.Cheats;
using UnityEngine;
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
        private static readonly Dictionary<PQS, PlanetHeight> Stacks = new Dictionary<PQS, PlanetHeight>();
        public static long Answered;

        public static void Register(PQS pqs, PlanetHeight stack) { if (pqs != null) Stacks[pqs] = stack; }
        public static void Unregister(PQS pqs) { if (pqs != null) Stacks.Remove(pqs); }
        public static bool TryGet(PQS pqs, out PlanetHeight stack) => Stacks.TryGetValue(pqs, out stack);

        /// <summary>Intersects a world-space ray with a replaced planet's surface (first checking local layer-15 colliders, then
        /// marching and bisecting against the ported height stack out to the horizon).</summary>
        public static bool RaycastSurface(PlanetTerrain t, Ray ray, out Vector3 worldHit)
        {
            worldHit = Vector3.zero;
            if (t == null || t.Stack == null || t.Collision == null) return false;
            if (Physics.Raycast(ray.origin, ray.direction, out RaycastHit hit, 32768f, 1 << 15))
            {
                worldHit = hit.point;
                return true;
            }
            Double3 o = t.Collision.Local(ray.origin);
            Double3 d = (t.Collision.Local(ray.origin + ray.direction * 10f) - o).Normalized;
            double top = t.Heights.Max + 10.0;
            double b = Double3.Dot(o, d);
            double c = o.LengthSquared - top * top;
            double disc = b * b - c;
            if (disc < 0) return false;
            double sq = Math.Sqrt(disc);
            double tMin = Math.Max(0.1, -b - sq);
            double tMax = -b + sq;
            if (tMax <= tMin) return false;
            // Clamp to a reasonable horizon distance
            double minR = Math.Max(1.0, t.Heights.Min - 10.0);
            double horizon = o.Length > minR ? Math.Sqrt(o.LengthSquared - minR * minR) + 20000.0 : tMax;
            tMax = Math.Min(tMax, Math.Min(horizon, 500000.0));

            double prevT = tMin;
            double prevVal = SignedHeight(t, o + d * prevT);
            if (prevVal <= 0) { worldHit = t.Collision.WorldPoint(o + d * prevT); return true; }
            double curT = prevT;
            while (curT < tMax)
            {
                double step = Math.Max(2.0, Math.Min(500.0, 0.005 * curT + prevVal * 0.25));
                curT = Math.Min(tMax, curT + step);
                double val = SignedHeight(t, o + d * curT);
                if (val <= 0)
                {
                    double lo = prevT, hi = curT;
                    for (int i = 0; i < 20; i++)
                    {
                        double mid = 0.5 * (lo + hi);
                        if (SignedHeight(t, o + d * mid) <= 0) hi = mid; else lo = mid;
                    }
                    worldHit = t.Collision.WorldPoint(o + d * hi);
                    return true;
                }
                prevT = curT;
                prevVal = val;
            }
            return false;
        }

        private static double SignedHeight(PlanetTerrain t, Double3 p)
        {
            double l = p.Length;
            if (!(l > 0)) return -1;
            Double3 dir = p * (1.0 / l);
            double h = t.Heights.Height(dir);
            if (t.Field != null && !t.Field.Edits.IsEmpty) h = PlanetDigs.Lower(t.Field, dir, h);
            return l - h;
        }

        [HarmonyPatch(typeof(PQS), nameof(PQS.GetSurfaceHeight), new[] { typeof(Vector3d), typeof(bool) })]
        public static class GetSurfaceHeightPatch
        {
            public static bool Prefix(PQS __instance, Vector3d radialVector, ref double __result)
            {
                if (Stacks.Count == 0 || !Stacks.TryGetValue(__instance, out PlanetHeight s)) return true;
                var dir = new Double3(radialVector.x, radialVector.y, radialVector.z);
                __result = s.Height(dir);
                PlanetTerrain t = PlanetTerrain.Instance;
                if (t != null && t.Field != null && t.Body != null && t.Body.pqsController == __instance) __result = PlanetDigs.Lower(t.Field, dir, __result);
                Answered++;
                return false;
            }
        }

        /// <summary>
        /// Stock's CelestialBody.TerrainAltitude subtracts the PQS radius, while every vessel altitude (and Vessel.PQSAltitude,
        /// CheckGroundCollision) counts from CelestialBody.Radius. A recipe OCEAN moves Radius (sea level) and keeps the PQS radius, so
        /// stock's answer would be off by the sea-level shift: a craft placed at TerrainAltitude would hang that far above the ground
        /// and never get ground contact. On a replaced body, measure from Radius like the rest of KSP.
        /// </summary>
        [HarmonyPatch(typeof(CelestialBody), nameof(CelestialBody.TerrainAltitude), new[] { typeof(double), typeof(double), typeof(bool) })]
        public static class TerrainAltitudePatch
        {
            public static bool Prefix(CelestialBody __instance, double latitude, double longitude, bool allowNegative, ref double __result)
            {
                PQS pqs = __instance.pqsController;
                if (pqs == null || Stacks.Count == 0 || !Stacks.ContainsKey(pqs)) return true;
                double h = pqs.GetSurfaceHeight(__instance.GetRelSurfaceNVector(latitude, longitude)) - __instance.Radius;
                __result = !allowNegative && h < 0 ? 0 : h;
                return false;
            }
        }

        /// <summary>
        /// Stock's Cheat "Set Position" middle-click in flight view raycasts Local Scenery MeshColliders, which on replaced bodies
        /// only exist within our collision bubble around loaded vessels. Intersect our planet surface directly so middle-click works
        /// anywhere out to the horizon.
        /// </summary>
        [HarmonyPatch(typeof(SetPosition), "Update")]
        public static class CheatSetPositionPatch
        {
            private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            private static readonly MethodInfo M_ResetError = typeof(SetPosition).GetMethod("ResetErrorMsg", Any);
            private static readonly MethodInfo M_SuggestedAlt = typeof(SetPosition).GetMethod("GetSugestedAltitude", Any);
            private static readonly MethodInfo M_BodyIndex = typeof(SetPosition).GetMethod("GetSelectedBodyIndex", Any);
            private static readonly MethodInfo M_BodyText = typeof(SetPosition).GetMethod("SetSelectedBodyText", Any);
            private static readonly MethodInfo M_SetValues = typeof(SetPosition).GetMethod("SetPositionValues", Any);

            public static bool Prefix(SetPosition __instance)
            {
                if (!CheatOptions.MiddleMouseClickSetPosition || !Input.GetMouseButtonDown(2) || MapView.MapIsEnabled) return true;
                if (FlightGlobals.fetch == null || FlightGlobals.ActiveVessel == null || Camera.main == null) return true;
                PlanetTerrain t = PlanetTerrain.Instance;
                CelestialBody body = FlightGlobals.ActiveVessel.mainBody;
                if (t == null || t.Body != body || t.Stack == null || t.Collision == null) return true;
                if (M_SetValues == null || M_SuggestedAlt == null) return true;

                M_ResetError?.Invoke(__instance, new object[] { string.Empty });
                Ray ray = Camera.main.ScreenPointToRay(Input.mousePosition);
                if (!RaycastSurface(t, ray, out Vector3 worldHit)) return false;

                double alt = (double)M_SuggestedAlt.Invoke(__instance, new object[] { FlightGlobals.ActiveVessel });
                body.GetLatLonAlt(worldHit, out double lat, out double lon, out _);
                M_BodyIndex?.Invoke(__instance, new object[] { body });
                M_BodyText?.Invoke(__instance, null);
                M_SetValues.Invoke(__instance, new object[] { lat, lon, alt });
                return false;
            }
        }

        /// <summary>
        /// Stock's Vessel.CheckGroundCollision() casts a ray from 500 m above the surface straight downward whenever a landed
        /// vessel unpacks (exiting rails time warp, loading a quicksave, or returning from another scene). Under a dug overhang
        /// or side tunnel that ray hits the cave roof and teleports the vessel up onto the surface. Skip the sky-down raycast
        /// whenever the vessel sits beneath solid rock in a dug cavity, keeping its exact 3D underground position.
        /// </summary>
        [HarmonyPatch(typeof(Vessel), nameof(Vessel.CheckGroundCollision))]
        public static class OverhangGroundCollisionPatch
        {
            public static bool Prefix(Vessel __instance, ref bool __result)
            {
                if (__instance == null || __instance.skipGroundPositioning || __instance.mainBody == null) return true;
                PlanetTerrain t = PlanetTerrain.Instance;
                if (t == null || t.Body != __instance.mainBody || t.Field == null || !t.MayHaveCaves || t.Stack == null || t.Collision == null) return true;
                Double3 p = t.Collision.Local(__instance.vesselTransform.position);
                double r = p.Length;
                if (!(r > 0)) return true;
                Double3 dir = p * (1.0 / r);
                double roof = t.Heights.Height(dir);
                if (r >= roof - 0.5) return true;
                // Below the 2D ground in a dug column (an open hole or under an overhang): stock's sky-down ray would hit the
                // rim or wall (or the 2D ground) and lift the craft out of its hole, so keep the saved position.
                bool dug = false;
                for (double d = r - 1.0; d <= roof - 0.25; d += 0.5)
                    if (t.Field.Evaluate(dir * d) <= 0) { dug = true; break; }
                if (!dug) return true;
                t.Collision.Ensure(p, t.Collision.NearRange);
                Debug.Log("[VolumetricAsteroids] " + __instance.vesselName + " is down a dug column (" + (roof - r).ToString("F1") + " m below surface): keeping underground position on unpack");
                __result = true;
                return false;
            }
        }

        /// <summary>
        /// Stock's Vessel.CheckKill() explodes any non-landed vessel whose altitude drops below terrainAltitude (the 2D PQS height).
        /// Inside a dug cave or side tunnel, terrainAltitude is the rock roof overhead, so jumping, flying, or dropping off a ledge
        /// inside a cave would instantly explode the vessel. Skip CheckKill whenever the vessel is in open dug air.
        /// </summary>
        [HarmonyPatch(typeof(Vessel), nameof(Vessel.CheckKill))]
        public static class OverhangCheckKillPatch
        {
            public static bool Prefix(Vessel __instance)
            {
                if (__instance == null || __instance.mainBody == null) return true;
                PlanetTerrain t = PlanetTerrain.Instance;
                if (t == null || t.Body != __instance.mainBody || t.Field == null || !t.MayHaveCaves || t.Collision == null) return true;
                // Packed craft too: PlanetTerrain holds vessels packed until the ground is built (minutes on a recipe body), and stock
                // kills a packed craft below the 2D ground. Landed/splashed too: underground (a recipe cave, or water in a subsurface
                // ocean) the 2D ground stock compares against is the rock overhead. The field exists before the colliders are ready.
                // Open air in our volumetric field (inside a dug shaft, cave, or tunnel, including touching its floor): never a "crashed through terrain" kill
                if (InDugAir(t, __instance.vesselTransform.position)) return false;
                if (__instance.altitude < __instance.terrainAltitude && Logged.Add(__instance.id))
                    Debug.Log("[VolumetricAsteroids] " + __instance.vesselName + " below the ground and not in dug air: stock may kill it (packed " + __instance.packed + ", " + __instance.situation
                        + ", altitude " + __instance.altitude.ToString("F1") + ", terrain " + __instance.terrainAltitude.ToString("F1") + ", srf speed " + __instance.srfSpeed.ToString("F2") + ")");
                return true;
            }
            private static readonly HashSet<Guid> Logged = new HashSet<Guid>();
        }

        /// <summary>True if <paramref name="world"/> is in open dug air, or down a dug column: the craft's origin can sit a little
        /// into its hole's floor, so any dug air in the column above it, up to the 2D ground (at most 30 m), counts.</summary>
        public static bool InDugAir(PlanetTerrain t, Vector3 world)
        {
            if (t == null || t.Field == null || t.Collision == null) return false;
            Double3 p = t.Collision.Local(world);
            double l = p.Length;
            if (!(l > 0)) return false;
            Double3 u = p * (1.0 / l);
            if (t.Field.Evaluate(p) <= 0 || t.Field.Evaluate(p + u * 1.5) <= 0) return true;
            if (t.Heights == null || t.Field.Edits.IsEmpty) return false;
            double top = Math.Min(t.Heights.Height(u), l + 30);
            for (double d = l - 1; d <= top; d += 0.5) if (t.Field.Evaluate(u * d) <= 0) return true;
            return false;
        }

        /// <summary>
        /// A craft resting on a dug floor below the 2D ground can be FLYING or SUB_ORBITAL to stock (it measures from that ground). Saved so it
        /// comes back on rails and falls along its orbit through the ground while the scene is held. Save a slow craft that touches
        /// the ground in a dug column LANDED, at its spot.
        /// </summary>
        [HarmonyPatch(typeof(ProtoVessel), MethodType.Constructor, new[] { typeof(Vessel), typeof(bool) })]
        public static class DugLandedSavePatch
        {
            public static void Postfix(ProtoVessel __instance, Vessel VesselRef)
            {
                Vessel v = VesselRef;
                if (v == null || !v.loaded || v.packed || v.LandedOrSplashed || (__instance.situation != Vessel.Situations.FLYING && __instance.situation != Vessel.Situations.SUB_ORBITAL) || v.srfSpeed > 0.5) return;
                PlanetTerrain t = PlanetTerrain.Instance;
                if (t == null || t.Body != v.mainBody || t.Field == null || t.Field.Edits.IsEmpty) return;
                bool touching = false;
                for (int j = 0; j < v.parts.Count; j++) if (v.parts[j].GroundContact) { touching = true; break; }
                if (!touching || !InDugAir(t, v.vesselTransform.position)) return;
                __instance.situation = Vessel.Situations.LANDED;
                __instance.landed = true;
                Debug.Log("[VolumetricAsteroids] " + v.vesselName + " rests in a dug hole (srf speed " + v.srfSpeed.ToString("F2") + ", altitude " + v.altitude.ToString("F1") + "): saved LANDED");
            }
        }

        /// <summary>
        /// Stock's Vessel.getCorrectedLandedAltitude() clamps a loaded landed vessel's altitude up to Math.Max(alt, pqsHeight)
        /// during scene/quicksave load, before PlanetTerrain has even built the cave colliders. On a body with saved digs, preserve
        /// the vessel's exact saved 3D altitude so vessels parked inside caves or side tunnels aren't snapped onto the roof.
        /// </summary>
        [HarmonyPatch(typeof(Vessel), "getCorrectedLandedAltitude")]
        public static class OverhangLandedAltitudePatch
        {
            public static bool Prefix(double alt, CelestialBody body, ref double __result)
            {
                if (body == null || !Settings.Planets || !(PlanetDigs.HasDigs(body.bodyName) || PlanetRecipes.For(body.bodyName) != null)) return true;
                __result = alt;
                return false;
            }
        }

        /// <summary>
        /// When a vessel is underground inside a dug cave or shaft, stock's radarAltitude subtracts the 2D PQS roof height
        /// (yielding a negative readout). Measure distance straight down to the cave floor instead.
        /// </summary>
        [HarmonyPatch(typeof(Vessel), nameof(Vessel.UpdatePosVel))]
        public static class OverhangRadarAltitudePatch
        {
            public static void Postfix(Vessel __instance)
            {
                if (__instance == null || __instance.packed || __instance.mainBody == null) return;
                PlanetTerrain t = PlanetTerrain.Instance;
                if (t == null || t.Body != __instance.mainBody || t.Field == null || t.Field.Edits.IsEmpty || t.Stack == null || t.Collision == null) return;
                Double3 p = t.Collision.Local(__instance.CoM);
                double r = p.Length;
                if (!(r > 0)) return;
                Double3 dir = p * (1.0 / r);
                if (r >= t.Heights.Height(dir) - 0.5) return;
                Vector3 up = (__instance.CoM - __instance.mainBody.position).normalized;
                if (Physics.Raycast(__instance.CoM, -up, out RaycastHit hit, 500f, 1 << 15))
                {
                    __instance.heightFromTerrain = hit.distance;
                    __instance.radarAltitude = hit.distance;
                    return;
                }
                double step = t.Field.VoxelSize * 0.5;
                for (double d = step; d <= 300.0; d += step)
                {
                    if (t.Field.Evaluate(dir * (r - d)) > 0)
                    {
                        __instance.heightFromTerrain = (float)d;
                        __instance.radarAltitude = d;
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// Prevents the flight camera from clipping through cave ceilings or tunnel walls when the active vessel is underground
        /// (or when the camera itself lands inside solid dug rock).
        /// </summary>
        [HarmonyPatch(typeof(FlightCamera), "UpdateCameraTransform")]
        public static class CaveCameraClipPatch
        {
            public static void Postfix(FlightCamera __instance)
            {
                if (__instance == null || MapView.MapIsEnabled) return;
                Vessel v = FlightGlobals.ActiveVessel;
                PlanetTerrain t = PlanetTerrain.Instance;
                if (v == null || t == null || t.Body != v.mainBody || t.Field == null || t.Field.Edits.IsEmpty || t.Stack == null || t.Collision == null) return;
                Transform pivotTr = __instance.transform.parent;
                Vector3 pivot = pivotTr != null ? pivotTr.position : v.CoM;
                Vector3 camPos = __instance.transform.position;
                Vector3 delta = camPos - pivot;
                float dist = delta.magnitude;
                if (dist < 0.6f) return;

                Double3 pLocal = t.Collision.Local(pivot);
                double pr = pLocal.Length;
                bool pivotUnder = pr > 0 && pr < t.Heights.Height(pLocal * (1.0 / pr)) - 0.5;
                if (!pivotUnder && t.Field.Evaluate(t.Collision.Local(camPos)) <= 0) return;

                Vector3 dir = delta / dist;
                if (Physics.SphereCast(pivot, 0.35f, dir, out RaycastHit hit, dist, 1 << 15))
                {
                    float safe = Mathf.Max(0.5f, hit.distance - 0.15f);
                    __instance.transform.position = pivot + dir * safe;
                }
            }
        }
    }
}
