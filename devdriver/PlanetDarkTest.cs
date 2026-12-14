using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// A copy of a player's save (saves/va-user) taken through what they did before the ground went black: cheat menu jumps on
    /// Vall and from Kerbin. After each the ground's brightness is measured as it is and with the sun's shadows off. Word: planetdark.
    /// </summary>
    public class PlanetDarkTest : PlanetJumpTest
    {
        private const double Lat = 3.490, Lon = -156.254, Ut = 2872300;

        private IEnumerator Both(string what, float pitch, float hdg, float dist)
        {
            yield return Shot("dark-" + what, pitch, hdg, dist);
            yield return Light(what);
            float lit = _bright;
            Light sun = FindObjectsOfType<Light>().Where(l => l.type == LightType.Directional && (l.cullingMask & (1 << 15)) != 0).OrderByDescending(l => l.intensity).FirstOrDefault();
            LightShadows was = sun != null ? sun.shadows : LightShadows.None;
            if (sun != null) sun.shadows = LightShadows.None;
            yield return null;
            yield return Shot("dark-" + what + "-noshadows", pitch, hdg, dist);
            yield return Light(what + " noshadows");
            if (sun != null) sun.shadows = was;
            PlanetTerrain t = PlanetTerrain.Instance; Vector3 eye = FlightCamera.fetch.mainCamera.transform.position;
            Trace(what + ": camera altitude " + S(Math.Round(t.Body.GetAltitude(eye), 1)) + ", distance " + S(Math.Round((eye - (Vector3)FlightGlobals.ActiveVessel.CoMD).magnitude, 1)) + ", rock density there " + S(Math.Round(t.Field.Evaluate(t.Collision.Local(eye)), 2)));
            Check(lit > 25, what + ": the ground is lit (" + S(Math.Round(lit, 1)) + ", without shadows " + S(Math.Round(_bright, 1)) + ")");
        }

        private IEnumerator Go(CelestialBody k, double lat, double lon, double above, string what)
        {
            MapView.ExitMapView();
            FlightGlobals.fetch.SetVesselPosition(FlightGlobals.Bodies.IndexOf(k), lat, lon, above, Vector3.zero, true, true, 0.1);
            FloatingOrigin.ResetTerrainShaderOffset();
            yield return new WaitForSecondsRealtime(3);
            yield return Until(() => PlanetTerrain.Instance != null && PlanetTerrain.Instance.Body == k && PlanetTerrain.Instance.ShownAt >= 0, 120, what);
            yield return new WaitForSecondsRealtime(15);
        }

        protected override IEnumerator Jump()
        {
            CelestialBody vall = FlightGlobals.Bodies.First(b => b.bodyName == "Vall"), home = FlightGlobals.GetHomeBody();
            CheatOptions.NoCrashDamage = CheatOptions.UnbreakableJoints = true;
            Game u = GamePersistence.LoadGame("persistent", "va-user", true, false);
            if (!Check(u != null, "the copied save loads")) yield break;
            HighLogic.CurrentGame = u; HighLogic.SaveFolder = "va-user";
            u.flightState.universalTime = Ut;
            FlightDriver.StartAndFocusVessel(u, u.flightState.activeVesselIdx);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("user");
            yield return Go(home, -0.0486, -74.73, 20, "Kerbin");
            yield return Go(vall, Lat, Lon, 20, "Vall 1");
            yield return Both("1-jump", 0.6f, 0.6f, 40);
            yield return Go(vall, Lat, Lon + 0.002, 20, "Vall 2");
            yield return Both("2-again", 0.6f, 0.6f, 40);
            yield return Go(home, -0.0486, -74.73, 20, "Kerbin again"); yield return Go(vall, Lat, Lon, 20, "Vall 3"); yield return Both("3-from-kerbin", 0.6f, 0.6f, 40); yield return Both("4-wide", 0.2f, 2.2f, 300);
        }
    }
}
