using System;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// A recipe's OCEAN moves sea level. KSP puts sea level at altitude 0 = CelestialBody.Radius (buoyancy, splashdown, underwater fog,
    /// every altitude readout, landed/splashed positions in saves), so, as Kopernicus does when it builds a body, the Radius is set once at
    /// the main menu, before any game, vessel or orbit is loaded, and never changes afterwards. Changing it when the flight scene builds
    /// the terrain moved every loaded vessel by the difference and left landed ones packed. The body's ocean fields (ocean, oceanFog*,
    /// oceanDensity...) are copied from the material body. The terrain PQS keeps its own radius, so the ground stays where it was.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class RecipeSeaLevels : MonoBehaviour
    {
        private void Start()
        {
            if (!Settings.Planets) return;
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (b.pqsController == null || Planets.Exempt(b) != null) continue;
                PlanetOcean o;
                try { o = PlanetRecipes.For(b.bodyName)?.Ocean; } catch (Exception e) { Debug.LogException(e); continue; }
                if (o == null) continue;
                CelestialBody m = FlightGlobals.Bodies.FirstOrDefault(c => c.bodyName == o.Material);
                if (m == null) { Debug.LogWarning("[VolumetricAsteroids] planet " + b.bodyName + " ocean: no body " + o.Material); continue; }
                if (m != b)
                    foreach (System.Reflection.FieldInfo f in typeof(CelestialBody).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                        if (f.Name.StartsWith("ocean", StringComparison.Ordinal) && !f.IsInitOnly) f.SetValue(b, f.GetValue(m));
                b.ocean = true;
                double old = b.Radius;
                b.Radius = b.pqsController.radius + o.Altitude;
                Debug.Log("[VolumetricAsteroids] planet " + b.bodyName + " sea level: radius " + old.ToString("F0") + " -> " + b.Radius.ToString("F0") + " m");
            }
        }
    }
}
