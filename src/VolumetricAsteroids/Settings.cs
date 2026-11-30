using System.Globalization;

namespace VolumetricAsteroids
{
    /// <summary>Player settings, from the VOLUMETRIC_ASTEROIDS_SETTINGS node.</summary>
    public static class Settings
    {
        /// <summary>Draw full detail around every loaded craft, not only around the camera. Never affects collision.</summary>
        public static bool DetailAroundAllCraft;
        /// <summary>A piece of surface is refined nearer than this many times its size. Higher is sharper and slower.</summary>
        public static double DetailDistance = 3;
        /// <summary>Main-thread milliseconds per frame for uploading meshes.</summary>
        public static double UploadBudget = 2;
        /// <summary>Background threads; 0 chooses by processor.</summary>
        public static int Workers;

        public static void Load()
        {
            foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes("VOLUMETRIC_ASTEROIDS_SETTINGS"))
            {
                if (bool.TryParse(n.GetValue("detailAroundAllCraft"), out bool b)) DetailAroundAllCraft = b;
                DetailDistance = Number(n, "detailDistance", DetailDistance, 2, 20);
                UploadBudget = Number(n, "uploadBudget", UploadBudget, 0.1, 100);
                Workers = (int)Number(n, "workers", Workers, 0, 32);
            }
        }

        private static double Number(ConfigNode n, string key, double fallback, double lo, double hi) =>
            double.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= lo && v <= hi ? v : fallback;
    }
}
