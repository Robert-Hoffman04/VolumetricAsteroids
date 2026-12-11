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

        /// <summary>With Kerbalism: rock around crew cuts their habitat radiation. Off: no rays, no effect.</summary>
        public static bool RockShielding = true;
        /// <summary>Metres of rock that halve the radiation, the share that always gets through, rays per crewed part,
        /// how far a ray looks for rock (m), and real seconds between measurements.</summary>
        public static double RockShieldingHalving = 2, RockShieldingFloor = 0.02, RockShieldingRayLength = 300, RockShieldingInterval = 5;
        public static int RockShieldingRays = 26;
        /// <summary>Vessel parts on a ray shield too, as Kerbalism counts them: each part is a cube of aluminium of its mass
        /// (wet), cbrt(kg / 2699) m thick; this many metres of that halve the radiation. Off: rock only.</summary>
        public static bool RockShieldingParts = true;
        public static double RockShieldingPartHalving = 1;

        /// <summary>Replace rocky planets' terrain with diggable rock. Off: planets are left to the game entirely.</summary>
        public static bool Planets = true;
        /// <summary>The first build behind the loading picture: levels up to this one (2^n m cells) are drawn only near the camera,
        /// full detail follows in the background once the picture is gone. 0: full detail at once.</summary>
        public static int PlanetFirstFloor = 10;
        /// <summary>Metres around the camera where the first build still has full detail (graded outward). Negative: none, which
        /// leaves the camera on kilometre cells whose chords can pass above it and the craft (seen from below: no ground). 0: the
        /// tree's own graded minimum, full-detail pieces within two chunks of each viewpoint.</summary>
        public static double PlanetFirstRadius = 0;
        /// <summary>Metric tons per cubic metre of planetary rock, multiplied by planetary Ore abundance when digging planets.</summary>
        public static double PlanetRockDensity = 2.5;
        /// <summary>Bodies, by name, whose terrain is never replaced.</summary>
        public static readonly System.Collections.Generic.HashSet<string> PlanetBlacklist =
            new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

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
                if (bool.TryParse(n.GetValue("rockShielding"), out bool shield)) RockShielding = shield;
                RockShieldingHalving = Number(n, "rockShieldingHalving", RockShieldingHalving, 0.01, 1000);
                RockShieldingFloor = Number(n, "rockShieldingFloor", RockShieldingFloor, 0, 1);
                RockShieldingRays = (int)Number(n, "rockShieldingRays", RockShieldingRays, 6, 500);
                RockShieldingRayLength = Number(n, "rockShieldingRayLength", RockShieldingRayLength, 1, 5000);
                if (bool.TryParse(n.GetValue("rockShieldingParts"), out bool sp)) RockShieldingParts = sp;
                RockShieldingPartHalving = Number(n, "rockShieldingPartHalving", RockShieldingPartHalving, 0.001, 1000);
                RockShieldingInterval = Number(n, "rockShieldingInterval", RockShieldingInterval, 0.5, 600);
                if (bool.TryParse(n.GetValue("planets"), out bool planets)) Planets = planets;
                PlanetFirstFloor = (int)Number(n, "planetFirstFloor", PlanetFirstFloor, 0, 20);
                PlanetFirstRadius = Number(n, "planetFirstRadius", PlanetFirstRadius, -1, 1e6);
                PlanetRockDensity = Number(n, "planetRockDensity", PlanetRockDensity, 0, 100);
                if (n.HasValue("planetBlacklist"))
                {
                    PlanetBlacklist.Clear();
                    foreach (string name in n.GetValue("planetBlacklist").Split(','))
                        if (name.Trim().Length > 0) PlanetBlacklist.Add(name.Trim());
                }
            }
        }

        private static double Number(ConfigNode n, string key, double fallback, double lo, double hi) =>
            double.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v >= lo && v <= hi ? v : fallback;
    }
}
