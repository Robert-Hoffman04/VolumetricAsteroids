using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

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
        public static Material For(Renderer stock, double extent, out bool made) => For(stock.sharedMaterial, extent, out made);

        /// <summary>The material for an asteroid's surface, from stock's material for it. Made means the caller must destroy it.</summary>
        public static Material For(Material m, double extent, out bool made)
        {
            Shader own = Own();
            made = own != null || extent > 100;
            if (!made) return m;
            if (own == null)
            {
                // Stock's shader places textures by direction, so they would stretch with the rock's size.
                var big = new Material(m);
                float k = Mathf.Round((float)extent / 30);
                foreach (string t in new[] { "_lowNearTiling", "_lowMultiFactor", "_steepNearTiling", "_steepTiling", "_midNearTiling", "_midMultiFactor", "_highNearTiling", "_highMultiFactor" })
                    // near textures keep stock's size in metres; far ones keep stock's tiling, so from afar a giant looks like a stock
                    // rock seen from proportionally far (finer far tiling averages away to flat grey on giants)
                    if (big.HasProperty(t) && t.Contains("Near")) big.SetFloat(t, big.GetFloat(t) * k);
                return big;
            }
            // property names are the same as stock's, so textures and colours carry over
            return new Material(m) { shader = own };
        }

        /// <summary>Metres that the texture on dug surfaces covers.</summary>
        public const float CutPeriod = 8;
        /// <summary>Relative heights that <see cref="Cut.Tint"/> holds colours for, evenly from the first to the last.</summary>
        public const float TintLow = 0.3f, TintHigh = 1f;
        public const int TintSteps = 8;

        /// <summary>
        /// The material of dug rock, and per relative height the vertex colour that makes it look as the outside does there.
        /// </summary>
        public sealed class Cut
        {
            public Material Material;
            public Color[] Tint;
            public double Ms;

            /// <summary>The vertex colour at a relative height. Safe on any thread.</summary>
            public Color32 At(float height)
            {
                float f = Mathf.Clamp01((height - TintLow) / (TintHigh - TintLow)) * (TintSteps - 1);
                int i = Mathf.Min((int)f, TintSteps - 2);
                return Color.Lerp(Tint[i], Tint[i + 1], f - i);
            }
        }

        private static readonly Dictionary<Texture, Texture2D> _details = new Dictionary<Texture, Texture2D>();
        private static readonly Dictionary<Material, Cut> _cuts = new Dictionary<Material, Cut>();

        /// <summary>
        /// Dug surfaces: flat texture coordinates, since the outside's shader places its texture by direction from the centre and
        /// would stretch it along tunnels. The picture is the outside's own rock texture; its colours are measured from the outside
        /// material, by drawing the same patches with both, so the two look alike where they meet.
        /// </summary>
        public static Cut For(Material outside, MaterialPropertyBlock block, int layer)
        {
            bool shared = block == null || block.isEmpty;
            if (shared && _cuts.TryGetValue(outside, out Cut known) && known.Material != null) return known;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var cut = new Cut { Material = new Material(Shader.Find(outside.HasProperty("_BumpMap") && outside.GetTexture("_BumpMap") != null ? "KSP/Bumped" : "KSP/Diffuse")) };
            Texture rock = outside.HasProperty("_lowTex") ? outside.GetTexture("_lowTex") : outside.mainTexture;
            if (rock != null) cut.Material.SetTexture("_MainTex", Detail(rock));
            if (cut.Material.HasProperty("_BumpMap")) cut.Material.SetTexture("_BumpMap", outside.GetTexture("_BumpMap"));
            cut.Material.SetColor("_Color", Color.white);
            cut.Tint = Measure(outside, block, cut.Material, layer);
            float top = 1;
            foreach (Color c in cut.Tint) top = Mathf.Max(top, c.r, c.g, c.b);
            // vertex colours stop at 1: the material's colour carries the rest
            for (int i = 0; i < TintSteps; i++) cut.Tint[i] = new Color(cut.Tint[i].r / top, cut.Tint[i].g / top, cut.Tint[i].b / top, 1);
            cut.Material.SetColor("_Color", new Color(top, top, top, 1));
            cut.Ms = watch.Elapsed.TotalMilliseconds;
            if (shared) _cuts[outside] = cut;
            return cut;
        }

        // The rock texture holds masks, not a colour: its green channel, as an even grey that repeats like the source.
        private static Texture2D Detail(Texture source)
        {
            if (_details.TryGetValue(source, out Texture2D t) && t != null) return t;
            int w = source.width, h = source.height;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32), was = RenderTexture.active;
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            t = new Texture2D(w, h, TextureFormat.RGB24, true) { wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8, name = "VolumetricAsteroids rock" };
            t.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            RenderTexture.active = was;
            RenderTexture.ReleaseTemporary(rt);
            Color32[] p = t.GetPixels32();
            double sum = 0;
            foreach (Color32 c in p) sum += c.g;
            float mean = Mathf.Max(1, (float)(sum / p.Length));
            for (int i = 0; i < p.Length; i++)
            {
                var g = (byte)Mathf.Clamp(128 * (1 + 1.2f * (p[i].g / mean - 1)), 4, 255);
                p[i] = new Color32(g, g, g, 255);
            }
            t.SetPixels32(p);
            t.Apply(true, true);
            return _details[source] = t;
        }

        /// <summary>
        /// Draws a row of patches, one per relative height, with the outside material and with the dug one under the same lights, far
        /// from everything, and returns per patch the colour that the dug one's vertices need to match. White if that fails.
        /// </summary>
        private static Color[] Measure(Material outside, MaterialPropertyBlock block, Material cut, int layer)
        {
            var tint = new Color[TintSteps];
            for (int i = 0; i < TintSteps; i++) tint[i] = Color.white;
            const int W = 32 * TintSteps, H = 32;
            const float D = 30, Q = 5; // distance of the patches from their mesh origin, and their size
            var root = new GameObject("VolumetricAsteroids colour probe");
            RenderTexture rt = null, was = RenderTexture.active;
            try
            {
                root.transform.position = new Vector3(0, 0, 0);
                Mesh a = Patches(D, Q, false), b = Patches(D, Q, true);
                var piece = new GameObject("patches") { layer = layer };
                piece.transform.SetParent(root.transform, false);
                var filter = piece.AddComponent<MeshFilter>();
                var renderer = piece.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.Off; renderer.receiveShadows = false;
                var lamp = new GameObject("light") { layer = layer };
                lamp.transform.SetParent(root.transform, false);
                lamp.transform.rotation = Quaternion.LookRotation(Vector3.back);
                var light = lamp.AddComponent<Light>();
                light.type = LightType.Directional; light.intensity = 1; light.color = Color.white; light.cullingMask = 1 << layer; light.shadows = LightShadows.None;
                var eye = new GameObject("eye").AddComponent<Camera>();
                eye.transform.SetParent(root.transform, false);
                eye.transform.localPosition = new Vector3(0, 0, D + 20);
                eye.transform.localRotation = Quaternion.LookRotation(Vector3.back);
                eye.orthographic = true; eye.orthographicSize = Q / 2; eye.aspect = TintSteps;
                eye.nearClipPlane = 1; eye.farClipPlane = 40; eye.cullingMask = 1 << layer;
                eye.clearFlags = CameraClearFlags.SolidColor; eye.backgroundColor = Color.black;
                eye.renderingPath = RenderingPath.Forward; eye.allowHDR = false; eye.allowMSAA = false; eye.enabled = false;
                rt = RenderTexture.GetTemporary(W, H, 24, RenderTextureFormat.ARGB32);
                eye.targetTexture = rt;
                // far from everything else on the layer, and away from the scene's own lights' reach as far as can be
                root.transform.position = new Vector3(0, 200000, 0);
                Color[] Shot(Mesh mesh, Material mat, MaterialPropertyBlock mb)
                {
                    filter.sharedMesh = mesh; renderer.sharedMaterial = mat;
                    if (mb != null && !mb.isEmpty) renderer.SetPropertyBlock(mb); else renderer.SetPropertyBlock(null);
                    eye.Render();
                    RenderTexture.active = rt;
                    var read = new Texture2D(W, H, TextureFormat.RGB24, false);
                    read.ReadPixels(new Rect(0, 0, W, H), 0, 0);
                    Color[] px = read.GetPixels();
                    UnityEngine.Object.Destroy(read);
                    var mean = new Color[TintSteps];
                    for (int i = 0; i < TintSteps; i++)
                    {
                        Color s = Color.clear; int n = 0;
                        for (int y = 6; y < H - 6; y++) for (int x = i * 32 + 6; x < i * 32 + 26; x++) { s += px[y * W + x]; n++; }
                        mean[i] = s / n;
                    }
                    return mean;
                }
                Color[] want = Shot(a, outside, block), have = Shot(b, cut, null);
                UnityEngine.Object.Destroy(a); UnityEngine.Object.Destroy(b);
                for (int i = 0; i < TintSteps; i++)
                {
                    Color w = want[i], h = have[i];
                    if (h.r < 0.02f || h.g < 0.02f || h.b < 0.02f || w.maxColorComponent < 0.005f) continue;
                    tint[i] = new Color(w.r / h.r, w.g / h.g, w.b / h.b, 1);
                }
                Debug.Log("[VolumetricAsteroids] dug rock colours from " + outside.name + ": " + string.Join(" ", Array.ConvertAll(tint, c => c.r.ToString("F2") + "/" + c.g.ToString("F2") + "/" + c.b.ToString("F2")))
                    + "; outside " + string.Join(" ", Array.ConvertAll(want, c => c.grayscale.ToString("F3"))) + ", plain " + string.Join(" ", Array.ConvertAll(have, c => c.grayscale.ToString("F3"))));
            }
            catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] dug rock colours not measured: " + e.Message); }
            finally
            {
                RenderTexture.active = was;
                if (rt != null) RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(root);
            }
            return tint;
        }

        // A row of square patches facing +z, D from the mesh origin, each at one relative height; flat texture coordinates when dug.
        private static Mesh Patches(float d, float q, bool dug)
        {
            var v = new List<Vector3>(); var n = new List<Vector3>(); var uv = new List<Vector2>(); var c = new List<Color32>(); var t = new List<Vector4>(); var tri = new List<int>();
            for (int i = 0; i < TintSteps; i++)
            {
                float x0 = (i - TintSteps / 2f) * q, h = TintLow + (TintHigh - TintLow) * i / (TintSteps - 1);
                int b = v.Count;
                foreach (var (x, y) in new[] { (x0, -q / 2), (x0 + q, -q / 2), (x0 + q, q / 2), (x0, q / 2) })
                {
                    v.Add(new Vector3(x, y, d)); n.Add(Vector3.forward); c.Add(new Color32(255, 255, 255, 255)); t.Add(new Vector4(1, 0, 0, 1));
                    uv.Add(dug ? new Vector2(x / CutPeriod, y / CutPeriod) : new Vector2(0, h));
                }
                tri.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2, b, b + 1, b + 2, b, b + 2, b + 3 }); // both ways: whichever faces the eye
            }
            var m = new Mesh();
            m.vertices = v.ToArray(); m.normals = n.ToArray(); m.uv = uv.ToArray(); m.colors32 = c.ToArray();
            if (dug) m.tangents = t.ToArray();
            m.triangles = tri.ToArray();
            return m;
        }
    }
}
