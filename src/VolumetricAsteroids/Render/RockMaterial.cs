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

        /// <summary>Metres that the texture on dug surfaces covers.</summary>
        public const float CutPeriod = 8;
        private static Material _cut;
        /// <summary>Main-thread time it took to make, once per game session.</summary>
        public static double CutMs { get; private set; }

        /// <summary>
        /// Dug surfaces, with planar texture coordinates: stock's shader would stretch its textures along the depth. The picture is
        /// made once from stock's rock texture, which holds three masks rather than a colour.
        /// </summary>
        public static Material Cut(Renderer stock)
        {
            if (_cut != null) return _cut;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Material m = stock.sharedMaterial;
            Texture rock = m.GetTexture(m.HasProperty("_midTex") && m.GetTexture("_midTex") != null ? "_midTex" : "_lowTex");
            _cut = new Material(Shader.Find(m.HasProperty("_BumpMap") && m.GetTexture("_BumpMap") != null ? "KSP/Bumped" : "KSP/Diffuse"));
            _cut.SetTexture("_MainTex", Grey(rock));
            if (_cut.HasProperty("_BumpMap")) _cut.SetTexture("_BumpMap", m.GetTexture("_BumpMap"));
            _cut.SetColor("_Color", new Color(1.25f, 1.22f, 1.17f)); // bright enough for the game's weak lamps
            CutMs = watch.Elapsed.TotalMilliseconds;
            return _cut;
        }

        private static Texture2D Grey(Texture source)
        {
            int w = source.width, h = source.height;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32), was = RenderTexture.active;
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            var t = new Texture2D(w, h, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "VolumetricAsteroids rock" };
            t.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            RenderTexture.active = was;
            RenderTexture.ReleaseTemporary(rt);
            Color32[] p = t.GetPixels32();
            double sum = 0;
            foreach (Color32 c in p) sum += c.g;
            float mean = Mathf.Max(1, (float)(sum / p.Length));
            for (int i = 0; i < p.Length; i++)
            {
                var g = (byte)Mathf.Clamp(150 * (1 + 1.2f * (p[i].g / mean - 1)), 8, 255);
                p[i] = new Color32(g, g, g, 255);
            }
            t.SetPixels32(p);
            t.Apply(true, true);
            return t;
        }
    }
}
