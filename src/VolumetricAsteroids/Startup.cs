using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>Logs which game the mod is running on, and loads the settings.</summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class Startup : MonoBehaviour
    {
        private void Awake()
        {
            Profile.MainThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            Debug.Log("[VolumetricAsteroids] loaded " + typeof(Startup).Assembly.GetName().Version
                + " on KSP " + Versioning.GetVersionString() + ", Unity " + Application.unityVersion);
        }
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class SettingsLoader : MonoBehaviour
    {
        private void Awake() { Settings.Load(); }
    }

    /// <summary>
    /// Deletes dig files that no save uses any more, when a game is loaded from the main menu. Only then: later, states the game can
    /// revert to are in memory and may use files that no save names.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class DigCleaner : MonoBehaviour
    {
        private void Awake()
        {
            DontDestroyOnLoad(this);
            GameEvents.onGameSceneSwitchRequested.Add(OnSwitch);
        }

        private void OnSwitch(GameEvents.FromToAction<GameScenes, GameScenes> a)
        {
            if (a.from != GameScenes.MAINMENU || a.to == GameScenes.MAINMENU || HighLogic.CurrentGame == null) return;
            var w = System.Diagnostics.Stopwatch.StartNew();
            string line = DigFolder.Of(KSPUtil.ApplicationRootPath + "saves", HighLogic.SaveFolder)?.Clean();
            if (line != null) Debug.Log("[VolumetricAsteroids] " + line + ", " + w.ElapsedMilliseconds + " ms");
        }
    }
}
