using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// What a player does to look at a subsurface ocean: a craft on Kerbin's launch site, then the cheat menu's Set Position to Vall in the
    /// same flight scene (the other planet tests load straight onto the body). At a site and time with the sun high and nothing in
    /// front of it: the ground must be lit. Then into the shell: the water's surface, the ceiling and the floor. Word: planetjump.
    /// </summary>
    public class PlanetJumpTest : PlanetShapeTest
    {
        private const double Lat = 1.585, Lon = -158.151, Ut = 2873681;
        private bool _end;
        protected override bool Complete => _end;

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX, GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(3);
            yield return Guarded(Jump(), "jump");
            _end = true;
        }

        protected IEnumerator Place(CelestialBody k, double lat, double lon, double ut)
        {
            double gnd = k.pqsController.GetSurfaceHeight(k.GetRelSurfaceNVector(lat, lon)) - k.Radius;
            Orbit o = new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, ut, k);
            ConfigNode n = ProtoVessel.CreateVesselNode("jumper", VesselType.Probe, o, 0, PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini", "SmallTank"));
            n.SetValue("sit", "LANDED"); n.SetValue("landed", "True"); n.SetValue("splashed", "False");
            n.SetValue("lat", S(lat)); n.SetValue("lon", S(lon)); n.SetValue("alt", S(gnd + 2)); n.SetValue("hgt", S(2), true);
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(lat, lon)))), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.universalTime = ut;
            g.flightState.protoVessels.Clear();
            g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready(k.bodyName);
        }

        /// <summary>Everything that could keep the sun off the ground, and how bright the middle of the picture is.</summary>
        protected float _bright;
        protected IEnumerator Light(string what)
        {
            Vessel v = FlightGlobals.ActiveVessel; CelestialBody k = v.mainBody;
            Vector3d at = v.CoMD, to = Planetarium.fetch.Sun.position - at;
            string shade = string.Join(",", FlightGlobals.Bodies.Where(o => o != k && o != Planetarium.fetch.Sun).Where(o => { double f = Vector3d.Dot(o.position - at, to) / to.sqrMagnitude; return f > 0 && f < 1 && (at + to * f - o.position).magnitude < o.Radius; }).Select(o => o.bodyName).ToArray());
            Trace(what + ": UT " + S(Math.Round(Planetarium.GetUniversalTime())) + " on " + k.bodyName + " alt " + S(Math.Round(v.altitude)) + " sun " + S(Math.Round(SunElevation(k, v.latitude, v.longitude), 1)) + " deg up, eclipsed by [" + shade + "], shadowDistance " + S(QualitySettings.shadowDistance)
                + ", ambient " + RenderSettings.ambientMode + " " + RenderSettings.ambientLight + " x" + S(RenderSettings.ambientIntensity) + ", fog " + RenderSettings.fog + ", path " + FlightCamera.fetch.mainCamera.actualRenderingPath);
            foreach (Light l in Resources.FindObjectsOfTypeAll<Light>().Where(l => l.type == LightType.Directional && l.gameObject.scene.IsValid()))
                Trace(what + " light " + l.name + " on " + l.isActiveAndEnabled + " intensity " + S(l.intensity) + " colour " + l.color + " mask " + l.cullingMask + " shadows " + l.shadows + " " + S(l.shadowStrength) + " angle to sun " + S(Math.Round(Vector3.Angle(-l.transform.forward, (Vector3)to.normalized), 1)));
            Renderer near = PlanetTerrain.Instance.Surface.GetComponentsInChildren<MeshRenderer>().Where(r => r.enabled && r.bounds.SqrDistance(at) < 4).FirstOrDefault();
            if (near != null) foreach (Material m in near.sharedMaterials)
                Trace(what + " ground: layer " + near.gameObject.layer + " receives " + near.receiveShadows + " casts " + near.shadowCastingMode + " material " + m.name + " " + m.shader.name + " queue " + m.renderQueue + " opacity " + (m.HasProperty("_PlanetOpacity") ? S(m.GetFloat("_PlanetOpacity")) : "-") + " keywords " + string.Join(" ", m.shaderKeywords));
            GameEvents.onHideUI.Fire();
            yield return new WaitForEndOfFrame();
            var t = new Texture2D(Screen.width / 2, Screen.height / 4, TextureFormat.RGB24, false);
            t.ReadPixels(new Rect(Screen.width / 4, 0, t.width, t.height), 0, 0); t.Apply();
            _bright = t.GetPixels32().Average(c => (c.r + c.g + c.b) / 3f);
            Destroy(t);
            GameEvents.onShowUI.Fire();
            Trace(what + ": ground brightness " + S(Math.Round(_bright, 1)) + " of 255");
        }

        protected static string Off() => S(Math.Round(FloatingOrigin.TerrainShaderOffset.magnitude));

        /// <summary>The cheat menu's OnSetPositionClick: the jump, then the shader offset's reset.</summary>
        private IEnumerator Menu(CelestialBody k, string what)
        {
            MapView.ExitMapView();
            FlightGlobals.fetch.SetVesselPosition(FlightGlobals.Bodies.IndexOf(k), Lat, Lon, 5, Vector3.zero, true, true, 0.1);
            FloatingOrigin.ResetTerrainShaderOffset();
            for (int i = 0; i < 6; i++) { Trace(what + ": shader offset " + Off() + " m, frame " + i); yield return null; }
            yield return new WaitForSecondsRealtime(3);
            yield return Until(() => PlanetTerrain.Instance != null && PlanetTerrain.Instance.Body == k && PlanetTerrain.Instance.ShownAt >= 0, 120, k.bodyName + "'s ground after the jump");
            yield return new WaitForSecondsRealtime(20);
            Trace(what + ": shader offset " + Off() + " m after 20 s");
        }

        protected IEnumerator Sea(CelestialBody k, double alt, string name, float pitch, float dist)
        {
            Orbit o = new Orbit(0, 0, k.Radius + 100000, 0, 0, 0, Ut, k);
            ConfigNode n = ProtoVessel.CreateVesselNode("diver", VesselType.Probe, o, 0, PhysicsSpike.Stack("probeCoreOcto2_v2", "batteryBankMini", "SmallTank"));
            n.SetValue("sit", "SPLASHED"); n.SetValue("landed", "False"); n.SetValue("splashed", "True");
            n.SetValue("lat", S(Lat)); n.SetValue("lon", S(Lon)); n.SetValue("alt", S(alt)); n.SetValue("hgt", S(-1), true);
            n.SetValue("rot", KSPUtil.WriteQuaternion(Quaternion.FromToRotation(Vector3.up, k.bodyTransform.InverseTransformDirection((Vector3)k.GetSurfaceNVector(Lat, Lon)))), true);
            Game g = HighLogic.CurrentGame.Updated();
            g.flightState.universalTime = Ut; g.flightState.protoVessels.Clear(); g.flightState.protoVessels.Add(new ProtoVessel(n, g));
            GamePersistence.SaveGame(g, "persistent", Save, SaveMode.OVERWRITE);
            FlightDriver.StartAndFocusVessel(GamePersistence.LoadGame("persistent", Save, true, false), 0);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready(name);
            var lamp = new GameObject("test lamp").AddComponent<Light>(); // the shell has no light of its own
            lamp.type = LightType.Point; lamp.range = 8000; lamp.intensity = 1.5f; lamp.cullingMask = ~0;
            FlightCamera fc = FlightCamera.fetch; fc.SetDistance(dist); fc.camPitch = pitch; fc.camHdg = 0.6f;
            yield return new WaitForSecondsRealtime(2);
            lamp.transform.SetParent(fc.mainCamera.transform, false); lamp.transform.localPosition = Vector3.zero;
            yield return Shot("jump-" + name, pitch, 0.6f, dist);
            Trace("shell " + name + ": craft altitude " + S(Math.Round(FlightGlobals.ship_altitude)) + ", camera altitude " + S(Math.Round(k.GetAltitude(fc.transform.position))) + ", rock density there " + S(Math.Round(PlanetTerrain.Instance.Shape.Shape.Evaluate(PlanetTerrain.Instance.Collision.Local(fc.transform.position)), 1)));
            Destroy(lamp.gameObject);
        }

        protected virtual IEnumerator Jump()
        {
            CelestialBody vall = FlightGlobals.Bodies.First(b => b.bodyName == "Vall"), home = FlightGlobals.GetHomeBody();
            CheatOptions.NoCrashDamage = CheatOptions.UnbreakableJoints = true;
            yield return Place(home, -0.0486, -74.73, Ut);
            yield return Menu(vall, "menu");
            yield return Shot("jump-menu", 0.5f, 0.6f, 25);
            yield return Light("menu");
            yield return Shot("jump-menu-wide", 0.2f, 2.2f, 300);
            Check(FloatingOrigin.TerrainShaderOffset.magnitude < 1e6, "jump: the ground textures' offset stays small (" + Off() + " m)");
            Check(_bright > 25, "jump: Vall's ground is lit after the cheat menu's jump (" + S(Math.Round(_bright, 1)) + ")");
            yield return Sea(vall, -480, "ceiling", -0.25f, 40);
            yield return Sea(vall, -4600, "floor", 0.3f, 80);

            yield return UserSea();
        }

        /// <summary>A copy of the player's save, when the instance has one: their craft afloat in their own bore.</summary>
        protected IEnumerator UserSea()
        {
            if (!System.IO.File.Exists(KSPUtil.ApplicationRootPath + "saves/va-user/persistent.sfs")) yield break;
            Game u = GamePersistence.LoadGame("persistent", "va-user", true, false);
            if (!Check(u != null, "user: the save loads")) yield break;
            HighLogic.CurrentGame = u; HighLogic.SaveFolder = "va-user";
            FlightDriver.StartAndFocusVessel(u, u.flightState.activeVesselIdx);
            yield return new WaitForSecondsRealtime(2);
            yield return Ready("user");
            yield return new WaitForSecondsRealtime(20);
            Vessel v = FlightGlobals.ActiveVessel;
            Trace("user: " + v.vesselName + " " + v.situation + " altitude " + S(Math.Round(v.altitude, 1)) + " offset " + Off());
            yield return Shot("user-a", 0.9f, 0.6f, 40); yield return Light("user");
            yield return Shot("user-b", 0.3f, 2.2f, 25);
            yield return Shot("user-c", -0.3f, 0.6f, 40);
            PlanetTerrain t = PlanetTerrain.Instance;
            if (Check(t.Ocean != null, "user: the sea is drawn")) { t.Surface.ShowPieces(false); yield return Shot("user-sea-only", 0.5f, 0.6f, 60); t.Surface.ShowPieces(true); }
        }
    }
}
