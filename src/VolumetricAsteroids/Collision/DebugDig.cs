using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>Digs where the mouse points, when the setting allows it.</summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class DebugDig : MonoBehaviour
    {
        private void Update()
        {
            if (!Settings.DebugDig || !Input.GetKeyDown(Settings.DebugDigKey) || FlightCamera.fetch == null || MapView.MapIsEnabled) return;
            At(FlightCamera.fetch.mainCamera.ScreenPointToRay(Input.mousePosition), Settings.DebugDigRadius);
        }

        public static bool At(Ray ray, double radius)
        {
            if (!Physics.Raycast(ray, out RaycastHit hit, 1000)) return false;
            var m = hit.collider.GetComponentInParent<ModuleVolumetricAsteroid>();
            return m != null && m.DigSphere(AsteroidCollision.D(m.part.transform.InverseTransformPoint(hit.point)), radius);
        }
    }
}
