using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using VolumetricAsteroids.Core.Pqs;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroids
{
    /// <summary>
    /// In flight a replaced body's PQS sphere never starts, activates or builds a quad: every way in (PSystemSetup's ForceStart and
    /// ResetAndWait, PQSMod_CelestialBodyTransform's ActivateSphere, rebuilds) is turned away. The component stays, with its mods set up
    /// once (their parameters are what we port and what KSP reads: radiusMax, minLevel...). Outside flight stock runs as before.
    /// </summary>
    public static class PlanetSphere
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly MethodInfo SetupMods = typeof(PQS).GetMethod("SetupMods", Any);
        private static readonly MethodInfo SetupDelegates = typeof(PQS).GetMethod("SetupBuildDelegates", Any);
        private static readonly FieldInfo ModsField = typeof(PQS).GetField("mods", Any);

        /// <summary>Port per sphere, kept for the session: null if the body keeps its terrain.</summary>
        private static readonly Dictionary<PQS, PqsStack> Ported = new Dictionary<PQS, PqsStack>();
        private static readonly Dictionary<PQS, string> Why = new Dictionary<PQS, string>();
        private static readonly Dictionary<PQS, PqsStack> Oceans = new Dictionary<PQS, PqsStack>();
        private static readonly Dictionary<PQS, string> OceanWhy = new Dictionary<PQS, string>();
        public static readonly Dictionary<PQS, double> PortMs = new Dictionary<PQS, double>();

        /// <summary>From the moment the flight scene is asked for until another scene is.</summary>
        public static bool Flight { get; private set; }
        public static long Refused, Resets;

        public static void Hook()
        {
            GameEvents.onGameSceneLoadRequested.Add(s => { Flight = s == GameScenes.FLIGHT; if (Flight) ShutSoon(); });
            GameEvents.onLevelWasLoaded.Add(s => Flight = s == GameScenes.FLIGHT);
        }

        /// <summary>Whether this sphere is ours now: in flight, planets on, the body replaced and its mods ported.</summary>
        public static bool Off(PQS pqs)
        {
            if (pqs == null || !Flight || !Settings.Planets) return false;
            if (Ported.TryGetValue(pqs, out PqsStack s)) { if (s != null) return true; }
            // not ported yet: off if it is a body's terrain sphere we replace. Its port (hundreds of ms on the big maps) is made when
            // the body is first needed (Build), not for every body at the first flight scene; until then stock still never starts.
            else if (Pending(pqs)) return true;
            // a child sphere (an ocean) of a replaced body stays off too
            Transform up = pqs.transform.parent;
            PQS parent = up != null ? up.GetComponentInParent<PQS>() : null;
            return parent != null && Off(parent);
        }

        /// <summary>A body's terrain sphere that is replaced (not exempt) and has not been ported yet.</summary>
        private static bool Pending(PQS pqs)
        {
            if (Ported.ContainsKey(pqs)) return false;
            CelestialBody b = pqs.GetComponentInParent<CelestialBody>();
            return b != null && b.pqsController == pqs && Planets.Exempt(b) == null;
        }

        /// <summary>Whether the sphere has been ported (or found not portable) this session, without porting it.</summary>
        public static bool Known(PQS pqs, out PqsStack s, out string why)
        {
            why = null;
            if (!Ported.TryGetValue(pqs, out s)) return false;
            Why.TryGetValue(pqs, out why);
            return true;
        }

        /// <summary>The body's ported stack, made once per session (parameters read once); null and why if it keeps its terrain.</summary>
        public static PqsStack Stack(PQS pqs, out string why)
        {
            if (Ported.TryGetValue(pqs, out PqsStack s)) { Why.TryGetValue(pqs, out why); return s; }
            // a port already running on a worker: wait for it (only a scene load asks before it is done, behind its loading picture)
            if (Porting.TryGetValue(pqs, out PortJob job))
            {
                using (MainClock.Use("port wait", true)) while (!job.Done) System.Threading.Thread.Sleep(1);
                if (Adopt(pqs, job)) { Why.TryGetValue(pqs, out why); return Ported[pqs]; }
            }
            CelestialBody b = pqs.GetComponentInParent<CelestialBody>();
            why = b != null && b.pqsController != pqs ? "not the body's terrain sphere" : Planets.Exempt(b);
            if (why == null)
            {
                Prepare(pqs);
                var w = Stopwatch.StartNew();
                using (MainClock.Use("port", true)) s = PlanetPort.Port(pqs, out why);
                PortMs[pqs] = w.Elapsed.TotalMilliseconds;
            }
            Record(pqs, s, why, "main thread");
            return s;
        }

        /// <summary>Tests: ports made on the main thread at the SOI change (the old way), and forgetting a port.</summary>
        public static bool TestSyncPorts;
        public static void TestForget(PQS pqs) { Ported.Remove(pqs); Why.Remove(pqs); PortMs.Remove(pqs); PlanetPort.Forget(); }

        private sealed class PortJob { public PqsStack S; public string Why; public double Ms; public Exception Error; public volatile bool Done; }
        private static readonly Dictionary<PQS, PortJob> Porting = new Dictionary<PQS, PortJob>();

        /// <summary>Whether a port is running on a worker now.</summary>
        public static bool PortBusy { get { foreach (var j in Porting.Values) if (!j.Done) return true; return false; } }

        /// <summary>Whether the sphere's port is known (made, or found impossible); takes a finished worker port. Main thread.</summary>
        public static bool Ready(PQS pqs)
        {
            if (pqs == null || Ported.ContainsKey(pqs)) return true;
            return Porting.TryGetValue(pqs, out PortJob job) && job.Done && Adopt(pqs, job);
        }

        /// <summary>
        /// Ports a replaced body's terrain sphere on a worker, ahead of its first visit (an SOI change would otherwise port it on the
        /// main thread, hundreds of ms in flight). The main thread sets the mods up and loads their maps (cheap); the worker reads
        /// the maps' pixels and samples the height bound. False if there is nothing to do or a port is already running.
        /// </summary>
        public static bool PortAhead(CelestialBody b)
        {
            if (b == null || b.pqsController == null || Planets.Exempt(b) != null) return false;
            PQS pqs = b.pqsController;
            if (Ported.ContainsKey(pqs) || Porting.ContainsKey(pqs)) return false;
            var w = Stopwatch.StartNew();
            using (MainClock.Use("port touch", true))
            {
                try { Prepare(pqs); PlanetPort.Touch(pqs); }
                catch (Exception e) { Debug.LogException(e); return false; }
            }
            double touch = w.Elapsed.TotalMilliseconds;
            var job = new PortJob();
            Porting[pqs] = job;
            WorkQueue.Add(() =>
            {
                var t = Stopwatch.StartNew();
                PlanetPort.OnWorker = true;
                try { job.S = PlanetPort.Port(pqs, out job.Why); }
                catch (Exception e) { job.Error = e; }
                finally { PlanetPort.OnWorker = false; job.Ms = t.Elapsed.TotalMilliseconds; job.Done = true; }
            });
            Debug.Log("[VolumetricAsteroids] sphere " + pqs.name + ": port started on a worker (main thread " + touch.ToString("F1") + " ms)");
            return true;
        }

        /// <summary>Takes a finished worker port; one that failed on a Unity call ports on the main thread instead (false).</summary>
        private static bool Adopt(PQS pqs, PortJob job)
        {
            Porting.Remove(pqs);
            if (job.Error != null)
            {
                Debug.Log("[VolumetricAsteroids] sphere " + pqs.name + ": worker port failed (" + job.Error.GetType().Name + ": " + job.Error.Message + "), ported on the main thread");
                return false;
            }
            PortMs[pqs] = job.Ms;
            Record(pqs, job.S, job.Why, "a worker");
            return true;
        }

        private static void Record(PQS pqs, PqsStack s, string why, string where)
        {
            bool wasOff = Flight && Settings.Planets && Pending(pqs);
            Ported[pqs] = s; Why[pqs] = why;
            // shut while it waited for its port, which failed: the body keeps stock's terrain, so its sphere may start again
            if (s == null && wasOff) { pqs.isDisabled = false; Debug.Log("[VolumetricAsteroids] sphere " + pqs.name + ": port failed, stock terrain allowed to start"); }
            Debug.Log("[VolumetricAsteroids] sphere " + pqs.name + (s != null ? ": ours, stock PQS stays off in flight" : ": stock (" + why + ")") + (PortMs.TryGetValue(pqs, out double pm) ? ", ported in " + pm.ToString("F0") + " ms on " + where : ""));
        }

        /// <summary>Puts stock's loading picture up in flight (a body entered before its port is done); taken down by
        /// <see cref="ReleaseMask"/> once <see cref="Holding"/> lets it.</summary>
        public static bool ShowMask()
        {
            var inst = typeof(LoadingBufferMask).GetField("Instance", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            MethodInfo show = typeof(LoadingBufferMask).GetMethod("Show", Any, null, Type.EmptyTypes, null);
            if (inst == null || show == null) return false;
            show.Invoke(inst, null);
            return true;
        }

        /// <summary>A body's ocean (a child sphere of its terrain sphere): its mods set up and ported, never started; null and why if
        /// it can't be. Kept for the session.</summary>
        public static PqsStack OceanStack(PQS ocean, out string why)
        {
            if (Oceans.TryGetValue(ocean, out PqsStack s)) { OceanWhy.TryGetValue(ocean, out why); return s; }
            Prepare(ocean);
            s = PlanetPort.Port(ocean, out why);
            Oceans[ocean] = s; OceanWhy[ocean] = why;
            Debug.Log("[VolumetricAsteroids] ocean " + ocean.name + (s != null ? ": ours, radius " + ocean.radius.ToString("F0") + " m, mods " + string.Join(", ", Array.ConvertAll(PlanetStack.Mods(ocean), m => m.GetType().Name)) : ": not drawn (" + why + ")"));
            return s;
        }

        /// <summary>Reads the mods' parameters the way StartSphere does, without its quads: the mod list and each mod's OnSetup,
        /// then the build requirements and radii. Only when the sphere has never been set up.</summary>
        private static void Prepare(PQS pqs)
        {
            if (ModsField.GetValue(pqs) != null) return;
            pqs.minLevel = Mathf.Max(Mathf.Min(pqs.minLevel, pqs.maxLevel - 1), 2);
            pqs.maxLevel = Mathf.Max(pqs.maxLevel, pqs.minLevel + 1);
            SetupMods.Invoke(pqs, null);
            SetupDelegates.Invoke(pqs, new object[] { false });
            Debug.Log("[VolumetricAsteroids] sphere " + pqs.name + ": mods set up without starting it");
        }

        /// <summary>
        /// <see cref="ShutAll"/> once the loading picture has been drawn. The request comes in the frame of the click (launch, fly):
        /// stock's loading picture is switched on in that frame but drawn only at its end.
        /// </summary>
        private static void ShutSoon() => new GameObject("VolumetricAsteroids shut spheres").AddComponent<ShutLater>();

        private sealed class ShutLater : MonoBehaviour
        {
            private System.Collections.IEnumerator Start()
            {
                DontDestroyOnLoad(gameObject);
                yield return new WaitForEndOfFrame();
                yield return null;
                if (Flight) ShutAll();
                Destroy(gameObject);
            }
        }

        /// <summary>Every replaced body's sphere, at once (the flight scene is asked for: the loading picture is up). Nothing is
        /// ported here: a body not ported yet is shut as replaced.</summary>
        public static void ShutAll()
        {
            if (!Settings.Planets || FlightGlobals.Bodies == null) return;
            var w = Stopwatch.StartNew();
            using (MainClock.Use("shut spheres"))
                foreach (CelestialBody b in FlightGlobals.Bodies)
                    if (b != null && b.pqsController != null && Off(b.pqsController)) Shut(b.pqsController);
            Debug.Log("[VolumetricAsteroids] spheres shut for the flight scene in " + w.Elapsed.TotalMilliseconds.ToString("F0") + " ms");
        }

        /// <summary>Takes down what an earlier scene built (its quads) and keeps the sphere from building again.</summary>
        public static void Shut(PQS pqs)
        {
            pqs.isDisabled = true;
            if (pqs.isStarted || pqs.isAlive || pqs.quads != null) { pqs.ResetSphere(); Resets++; }
            pqs.isActive = false;
        }

        private static bool Refuse(PQS pqs)
        {
            if (!Off(pqs)) return true;
            Refused++;
            Shut(pqs);
            return false;
        }

        [HarmonyPatch(typeof(PQS), "StartSphere")]
        public static class StartSpherePatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), nameof(PQS.ForceStart))]
        public static class ForceStartPatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), nameof(PQS.StartUpSphere))]
        public static class StartUpPatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), nameof(PQS.ResetAndWait))]
        public static class ResetAndWaitPatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), nameof(PQS.RebuildSphere))]
        public static class RebuildPatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), nameof(PQS.ActivateSphere))]
        public static class ActivatePatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), nameof(PQS.EnableSphere))]
        public static class EnablePatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        [HarmonyPatch(typeof(PQS), "UpdateQuadsInit")]
        public static class QuadsInitPatch { public static bool Prefix(PQS __instance) => Refuse(__instance); }

        /// <summary>The flight scene's loading picture stays until our surface and colliders around the vessels are there.</summary>
        public static Func<bool> Holding;

        [HarmonyPatch(typeof(LoadingBufferMask), "Hide")]
        public static class MaskPatch
        {
            public static bool Prefix() => !(Flight && HighLogic.LoadedSceneIsFlight && Holding != null && Holding());
        }

        /// <summary>Stock's maneuver tool refreshes its panel's top data every frame; when the app was set up while the loading
        /// picture was held its input panel's fields are never filled and the refresh throws (AppUIInputPanel.RefreshUI) on
        /// every frame. Only that exception, only there, is dropped: nothing else of the tool depends on the refresh.</summary>
        [HarmonyPatch(typeof(TransferTypeSimple), "UpdateTopData")]
        public static class ManeuverToolPatch
        {
            public static Exception Finalizer(Exception __exception) => __exception is NullReferenceException ? null : __exception;
        }

        public static void ReleaseMask()
        {
            var inst = typeof(LoadingBufferMask).GetField("Instance", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            if (inst != null) typeof(LoadingBufferMask).GetMethod("Hide", Any).Invoke(inst, null);
        }
    }
}
