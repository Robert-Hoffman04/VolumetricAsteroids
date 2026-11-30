using System.IO;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// The rock's material: the mod's own shader if a bundle that works in this game is installed, else stock's asteroid material,
    /// whose shader is triplanar in both games.
    /// </summary>
    public static class RockMaterial
    {
        private static bool _tried;
        private static Shader _shader;

        private static Shader Own()
        {
            if (_tried) return _shader;
            _tried = true;
            string dir = KSPUtil.ApplicationRootPath + "GameData/VolumetricAsteroids/Shaders/";
            foreach (string name in new[] { "volasteroids-6000", "volasteroids-2019.4" })
            {
                if (!File.Exists(dir + name)) continue;
                AssetBundle b = AssetBundle.LoadFromFile(dir + name); // null if this engine can't read it
                if (b == null) continue;
                foreach (Shader s in b.LoadAllAssets<Shader>())
                    if (s.isSupported) _shader = s;
                b.Unload(_shader == null);
                if (_shader != null) return _shader;
            }
            Debug.LogWarning("[VolumetricAsteroids] no usable shader bundle; using the game's asteroid material");
            return null;
        }

        /// <summary>The material for an asteroid's surface. Made means the caller must destroy it.</summary>
        public static Material For(Renderer stock, double extent, out bool made)
        {
            Material m = stock.sharedMaterial;
            Shader own = Own();
            made = own != null || extent > 100;
            if (!made) return m;
            if (own == null)
            {
                // Stock's shader places textures by direction, so they would stretch with the rock's size.
                var big = new Material(m);
                float k = Mathf.Round((float)extent / 30);
                foreach (string t in new[] { "_lowNearTiling", "_lowMultiFactor", "_steepNearTiling", "_steepTiling", "_midNearTiling", "_midMultiFactor", "_highNearTiling", "_highMultiFactor" })
                    // far off, finer textures would change too much between detail levels
                    if (big.HasProperty(t)) big.SetFloat(t, big.GetFloat(t) * (t.Contains("Near") ? k : Mathf.Max(1, Mathf.Round(k / 8))));
                return big;
            }
            // property names are the same as stock's, so textures and colours carry over
            return new Material(m) { shader = own };
        }
    }
}
