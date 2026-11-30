using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>Logs which game the mod is running on, and loads the settings.</summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class Startup : MonoBehaviour
    {
        private void Awake()
        {
            Debug.Log("[VolumetricAsteroids] loaded " + typeof(Startup).Assembly.GetName().Version
                + " on KSP " + Versioning.GetVersionString() + ", Unity " + Application.unityVersion);
        }
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class SettingsLoader : MonoBehaviour
    {
        private void Awake() { Settings.Load(); }
    }
}
