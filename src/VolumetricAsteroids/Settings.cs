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
        /// <summary>Rocks with no more triangles than this at full detail are drawn at full detail everywhere, without detail levels.</summary>
        public static double FullDetailTriangles = 300000;
        /// <summary>Main-thread milliseconds per frame for uploading meshes.</summary>
        public static double UploadBudget = 2;
        /// <summary>Background threads; 0 chooses by processor.</summary>
        public static int Workers;
        /// <summary>A key that digs where the mouse points. For development.</summary>
        public static bool DebugDig =
#if DEBUG
            true;
#else
            false;
#endif
        public static UnityEngine.KeyCode DebugDigKey = UnityEngine.KeyCode.Backslash;
        public static double DebugDigRadius = 2;
        /// <summary>A key that writes every rock surface piece's state to the log, with a screenshot. None = off. For finding drawing faults.</summary>
        public static UnityEngine.KeyCode ReportKey = UnityEngine.KeyCode.None;
        /// <summary>Rock this close to a claw's grip can't be dug.</summary>
        public const double GripRadius = 1.5;

        /// <summary>Spawn class L and M asteroids around Dres.</summary>
        public static bool DresGiants = true;
        /// <summary>At most this many at a time, tracked or not.</summary>
        public static int DresGiantsMax = 3;
        /// <summary>Real seconds between tries, and the chance of a spawn at each.</summary>
        public static double DresGiantsInterval = 60, DresGiantsOdds = 0.25;
        /// <summary>Share of class M among them; the others are class L.</summary>
        public static double DresGiantsMChance = 0.3;
        /// <summary>Semi-major axis around Dres, km.</summary>
        public static double DresGiantsMinOrbit = 1500, DresGiantsMaxOrbit = 12000;
        /// <summary>Days before an untracked one is gone.</summary>
        public static double DresGiantsMinDays = 5, DresGiantsMaxDays = 20;

        public static void Load()
        {
            foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes("VOLUMETRIC_ASTEROIDS_SETTINGS"))
            {
                if (bool.TryParse(n.GetValue("detailAroundAllCraft"), out bool b)) DetailAroundAllCraft = b;
                DetailDistance = Number(n, "detailDistance", DetailDistance, 2, 20);
                FullDetailTriangles = Number(n, "fullDetailTriangles", FullDetailTriangles, 0, 1e8);
                UploadBudget = Number(n, "uploadBudget", UploadBudget, 0.1, 100);
                if (bool.TryParse(n.GetValue("debugDig"), out bool dig)) DebugDig = dig;
                if (System.Enum.TryParse(n.GetValue("debugDigKey"), true, out UnityEngine.KeyCode key)) DebugDigKey = key;
                DebugDigRadius = Number(n, "debugDigRadius", DebugDigRadius, 0.25, 20);
                if (System.Enum.TryParse(n.GetValue("reportKey"), true, out UnityEngine.KeyCode report)) ReportKey = report;
                Workers = (int)Number(n, "workers", Workers, 0, 32);
                if (bool.TryParse(n.GetValue("dresGiants"), out bool giants)) DresGiants = giants;
                DresGiantsMax = (int)Number(n, "dresGiantsMax", DresGiantsMax, 0, 50);
                DresGiantsInterval = Number(n, "dresGiantsInterval", DresGiantsInterval, 1, 1e6);
                DresGiantsOdds = Number(n, "dresGiantsOdds", DresGiantsOdds, 0, 1);
                DresGiantsMChance = Number(n, "dresGiantsMChance", DresGiantsMChance, 0, 1);
                DresGiantsMinOrbit = Number(n, "dresGiantsMinOrbit", DresGiantsMinOrbit, 0, 1e6);
                DresGiantsMaxOrbit = Number(n, "dresGiantsMaxOrbit", DresGiantsMaxOrbit, 0, 1e6);
                DresGiantsMinDays = Number(n, "dresGiantsMinDays", DresGiantsMinDays, 0.01, 1e5);
                DresGiantsMaxDays = Number(n, "dresGiantsMaxDays", DresGiantsMaxDays, 0.01, 1e5);
            }
        }

        private static double Number(ConfigNode n, string key, double fallback, double lo, double hi) =>
            double.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= lo && v <= hi ? v : fallback;
    }
}
