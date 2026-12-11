using System;
using System.Collections.Generic;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Loads VOLUMETRIC_RESOURCE_TEMPLATE configs from GameDatabase, resolves primary + optional internal vein
    /// templates per asteroid, applies custom shader/emissive/glossiness properties, and samples thread-safe vertex colors.
    /// </summary>
    public static class AsteroidTemplates
    {
        private static bool _loaded;
        private static readonly List<ResourceTemplate> All = new List<ResourceTemplate>();
        private static readonly Dictionary<string, ResourceTemplate> ByName = new Dictionary<string, ResourceTemplate>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Color[]> GradientSamples = new Dictionary<string, Color[]>(StringComparer.OrdinalIgnoreCase);

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            All.Clear();
            ByName.Clear();
            GradientSamples.Clear();
            if (GameDatabase.Instance == null) return;
            foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes(ResourceTemplate.NodeName))
            {
                ResourceTemplate t = ResourceTemplate.Parse(ConfigNodeAdapter.ToShapeNode(n));
                if (t == null || string.IsNullOrEmpty(t.Name)) continue;
                All.Add(t);
                ByName[t.Name] = t;
                if (!string.IsNullOrEmpty(t.GradientTexture)) LoadGradient(t.GradientTexture);
            }
            if (All.Count > 0)
                Debug.Log("[VolumetricAsteroids] loaded " + All.Count + " resource templates");
        }

        public static ResourceTemplate Find(string name)
        {
            EnsureLoaded();
            return !string.IsNullOrEmpty(name) && ByName.TryGetValue(name, out ResourceTemplate t) ? t : null;
        }

        private static void LoadGradient(string path)
        {
            if (GradientSamples.ContainsKey(path)) return;
            Texture2D tex = GameDatabase.Instance?.GetTexture(path, false);
            if (tex == null) return;
            try
            {
                Color[] row = new Color[tex.width];
                int midY = tex.height / 2;
                for (int x = 0; x < tex.width; x++) row[x] = tex.GetPixel(x, midY);
                GradientSamples[path] = row;
            }
            catch
            {
                // Unreadable texture: skip gradient sampling cleanly
            }
        }

        /// <summary>Resolves the primary template and optional internal vein field for an asteroid.</summary>
        public static VeinField Resolve(string savedTemplate, string savedVein, double savedVeinFraction,
            ShapeNode resolvedShape, string body, string sizeClass, string shapeName, int seed, double radius)
        {
            EnsureLoaded();
            ResourceTemplate primary = !string.IsNullOrEmpty(savedTemplate)
                ? Find(savedTemplate)
                : ResourceTemplate.Pick(All, body, sizeClass, shapeName, seed);

            // Also support inline RESOURCE / COLOR_KEY / VEIN blocks directly inside VOLUMETRIC_ASTEROID_SHAPE
            if (primary == null && resolvedShape != null)
            {
                ResourceTemplate inline = ResourceTemplate.Parse(resolvedShape);
                if (inline != null && (inline.Resources.Count > 0 || inline.HasColoring || inline.HasEmission || !string.IsNullOrEmpty(inline.ShaderName) || inline.Veins.Count > 0))
                    primary = inline;
            }
            if (primary == null) return null;

            ResourceTemplate secondary = null;
            double frac = 0, scale = 0.35, sharp = 4.0;
            if (!string.IsNullOrEmpty(savedVein))
            {
                secondary = Find(savedVein);
                frac = savedVeinFraction;
                foreach (VeinSpec vs in primary.Veins)
                    if (string.Equals(vs.Template, savedVein, StringComparison.OrdinalIgnoreCase)) { scale = vs.Scale; sharp = vs.Sharpness; break; }
            }
            else if (primary.Veins.Count > 0)
            {
                var rng = new System.Random(seed ^ 0x6D2B79F5);
                foreach (VeinSpec vs in primary.Veins)
                {
                    if (rng.NextDouble() <= vs.Chance)
                    {
                        secondary = Find(vs.Template);
                        if (secondary != null)
                        {
                            frac = vs.MinFraction + rng.NextDouble() * Math.Max(0, vs.MaxFraction - vs.MinFraction);
                            scale = vs.Scale;
                            sharp = vs.Sharpness;
                            break;
                        }
                    }
                }
            }
            return new VeinField(primary, secondary, seed, radius, frac, scale, sharp);
        }

        /// <summary>Thread-safe color sampling (A = glossiness) combining gradientTexture/COLOR_KEY and 3D vein blend.</summary>
        public static Color ColorAt(VeinField vf, Double3 localPos, float relHeight)
        {
            if (vf == null || vf.Primary == null) return Color.white;
            float t = Mathf.Clamp01(relHeight);
            Color c = SampleTemplateColor(vf.Primary, t);
            float w = vf.Blend(localPos);
            if (w > 0f && vf.Secondary != null)
            {
                Color sc = SampleTemplateColor(vf.Secondary, t);
                c = Color.Lerp(c, sc, w);
            }
            return c;
        }

        private static Color SampleTemplateColor(ResourceTemplate tpl, float t)
        {
            if (!string.IsNullOrEmpty(tpl.GradientTexture) && GradientSamples.TryGetValue(tpl.GradientTexture, out Color[] row) && row.Length > 0)
            {
                float idx = Mathf.Clamp01(t) * (row.Length - 1);
                int i = Mathf.Min((int)idx, row.Length - 2);
                return Color.Lerp(row[i], row[i + 1], idx - i);
            }
            tpl.SampleColor(t, out float r, out float g, out float b, out float a);
            return new Color(r, g, b, a);
        }

        /// <summary>Applies custom shader override, emissive controls, and glossiness from a ResourceTemplate onto a material.</summary>
        public static Material ApplyMaterial(Material baseMat, ResourceTemplate t, ref bool made)
        {
            if (baseMat == null || t == null) return baseMat;
            bool needCopy = !string.IsNullOrEmpty(t.ShaderName) || t.HasEmission || t.HasColoring;
            if (!needCopy) return baseMat;
            Material m = made ? baseMat : new Material(baseMat);
            made = true;

            if (!string.IsNullOrEmpty(t.ShaderName))
            {
                Shader custom = Shader.Find(t.ShaderName);
                if (custom != null && custom.isSupported) m.shader = custom;
                else Debug.LogWarning("[VolumetricAsteroids] template '" + t.Name + "' shader '" + t.ShaderName + "' not found or unsupported");
            }
            if (t.HasColoring)
            {
                Color mid = SampleTemplateColor(t, 0.5f);
                if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(mid.r, mid.g, mid.b, 1f));
                if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", Mathf.Clamp01(mid.a));
                if (m.HasProperty("_Shininess")) m.SetFloat("_Shininess", Mathf.Clamp01(mid.a));
            }
            if (t.HasEmission)
            {
                Color em = new Color(t.EmissiveR * t.EmissiveIntensity, t.EmissiveG * t.EmissiveIntensity, t.EmissiveB * t.EmissiveIntensity, 1f);
                if (m.HasProperty("_EmissiveColor")) m.SetColor("_EmissiveColor", em);
                if (m.HasProperty("_EmissionColor")) m.SetColor("_EmissionColor", em);
                m.EnableKeyword("_EMISSION");
            }
            return m;
        }
    }
}
