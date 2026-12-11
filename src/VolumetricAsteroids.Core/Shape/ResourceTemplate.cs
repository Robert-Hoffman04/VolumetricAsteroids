using System;
using System.Collections.Generic;
using System.Globalization;

namespace VolumetricAsteroids.Core
{
    /// <summary>One resource entry in a template: resource name and relative density/mass weight.</summary>
    public readonly struct ResourceShare
    {
        public readonly string Name;
        public readonly double Density;
        public ResourceShare(string name, double density) { Name = name; Density = density; }
    }

    /// <summary>One RGBA gradient key (A = glossiness/smoothness) at normalized position Pos in [0, 1].</summary>
    public readonly struct ColorKey
    {
        public readonly float Pos, R, G, B, A;
        public ColorKey(float pos, float r, float g, float b, float a) { Pos = pos; R = r; G = g; B = b; A = a; }
    }

    /// <summary>Configures a chance of internal hot spots/veins of another template inside an asteroid.</summary>
    public sealed class VeinSpec
    {
        public string Template;
        public double Chance = 0.5;
        public double MinFraction = 0.05;
        public double MaxFraction = 0.20;
        public double Scale = 0.35;
        public double Sharpness = 4.0;
    }

    /// <summary>
    /// Config-driven asteroid resource, coloring, emissive, shader, and internal vein template (VOLUMETRIC_RESOURCE_TEMPLATE).
    /// Pure C# in Core so selection, gradient sampling, and 3D vein blending are deterministic and unit-tested.
    /// </summary>
    public sealed class ResourceTemplate
    {
        public const string NodeName = "VOLUMETRIC_RESOURCE_TEMPLATE";

        public string Name = "";
        public string[] Bodies = Array.Empty<string>();
        public string[] Classes = Array.Empty<string>();
        public string[] Shapes = Array.Empty<string>();
        public double Weight = 1.0;

        public List<ResourceShare> Resources { get; } = new List<ResourceShare>();
        public List<ColorKey> ColorKeys { get; } = new List<ColorKey>();
        public string GradientTexture = "";
        public float EmissiveR, EmissiveG, EmissiveB, EmissiveIntensity;
        public string ShaderName = "";
        public List<VeinSpec> Veins { get; } = new List<VeinSpec>();

        public bool HasColoring => ColorKeys.Count > 0 || !string.IsNullOrEmpty(GradientTexture);
        public bool HasEmission => EmissiveIntensity > 0f && (EmissiveR > 0f || EmissiveG > 0f || EmissiveB > 0f);

        public bool Matches(string body, string sizeClass, string shapeName)
        {
            if (Bodies.Length > 0 && !ContainsIgnoreCase(Bodies, body)) return false;
            if (Classes.Length > 0 && !MatchesClass(Classes, sizeClass)) return false;
            if (Shapes.Length > 0 && !ContainsIgnoreCase(Shapes, shapeName)) return false;
            return Weight > 0;
        }

        private static bool ContainsIgnoreCase(string[] arr, string val)
        {
            if (string.IsNullOrEmpty(val)) return false;
            for (int i = 0; i < arr.Length; i++)
                if (string.Equals(arr[i], val, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool MatchesClass(string[] arr, string sizeClass)
        {
            if (string.IsNullOrEmpty(sizeClass)) return false;
            bool isGiant = sizeClass.Length == 1 && char.ToUpperInvariant(sizeClass[0]) > 'E';
            for (int i = 0; i < arr.Length; i++)
            {
                if (string.Equals(arr[i], sizeClass, StringComparison.OrdinalIgnoreCase)) return true;
                if (isGiant && string.Equals(arr[i], "giant", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>Samples the RGBA color gradient at normalized t in [0, 1].</summary>
        public void SampleColor(float t, out float r, out float g, out float b, out float a)
        {
            if (ColorKeys.Count == 0) { r = g = b = 1f; a = 0.25f; return; }
            if (ColorKeys.Count == 1 || t <= ColorKeys[0].Pos)
            {
                ColorKey k = ColorKeys[0];
                r = k.R; g = k.G; b = k.B; a = k.A;
                return;
            }
            int last = ColorKeys.Count - 1;
            if (t >= ColorKeys[last].Pos)
            {
                ColorKey k = ColorKeys[last];
                r = k.R; g = k.G; b = k.B; a = k.A;
                return;
            }
            for (int i = 0; i < last; i++)
            {
                ColorKey k0 = ColorKeys[i], k1 = ColorKeys[i + 1];
                if (t <= k1.Pos)
                {
                    float span = k1.Pos - k0.Pos;
                    float f = span > 1e-6f ? (t - k0.Pos) / span : 0f;
                    r = k0.R + (k1.R - k0.R) * f;
                    g = k0.G + (k1.G - k0.G) * f;
                    b = k0.B + (k1.B - k0.B) * f;
                    a = k0.A + (k1.A - k0.A) * f;
                    return;
                }
            }
            ColorKey kl = ColorKeys[last];
            r = kl.R; g = kl.G; b = kl.B; a = kl.A;
        }

        public static ResourceTemplate Pick(IList<ResourceTemplate> all, string body, string sizeClass, string shapeName, int seed)
        {
            if (all == null || all.Count == 0) return null;
            double total = 0;
            for (int i = 0; i < all.Count; i++)
                if (all[i].Matches(body, sizeClass, shapeName)) total += all[i].Weight;
            if (!(total > 0)) return null;
            var rng = new Random(seed ^ 0x51A7E23);
            double roll = rng.NextDouble() * total, acc = 0;
            for (int i = 0; i < all.Count; i++)
            {
                if (!all[i].Matches(body, sizeClass, shapeName)) continue;
                acc += all[i].Weight;
                if (roll <= acc) return all[i];
            }
            return null;
        }

        /// <summary>Parses a VOLUMETRIC_RESOURCE_TEMPLATE (or inline RESOURCE blocks inside a shape node).</summary>
        public static ResourceTemplate Parse(ShapeNode node)
        {
            if (node == null) return null;
            var t = new ResourceTemplate
            {
                Name = node.Get("name") ?? "",
                Bodies = Split(node.Get("bodies")),
                Classes = Split(node.Get("classes")),
                Shapes = Split(node.Get("shapes")),
                Weight = Num(node.Get("weight"), 1.0),
                GradientTexture = node.Get("gradientTexture") ?? "",
                EmissiveIntensity = (float)Num(node.Get("emissiveIntensity"), 0.0),
                ShaderName = node.Get("shader") ?? "",
            };
            ParseRgba(node.Get("emissiveColor"), out t.EmissiveR, out t.EmissiveG, out t.EmissiveB, out _);
            foreach (ShapeNode child in node.Nodes)
            {
                if (string.Equals(child.Name, "RESOURCE", StringComparison.OrdinalIgnoreCase))
                {
                    string rName = child.Get("name");
                    double dens = Num(child.Get("density"), 0.0);
                    if (!string.IsNullOrEmpty(rName) && dens > 0) t.Resources.Add(new ResourceShare(rName, dens));
                }
                else if (string.Equals(child.Name, "COLOR_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    float pos = (float)Num(child.Get("pos"), 0.0);
                    ParseRgba(child.Get("color"), out float r, out float g, out float b, out float a);
                    t.ColorKeys.Add(new ColorKey(pos, r, g, b, a));
                }
                else if (string.Equals(child.Name, "VEIN", StringComparison.OrdinalIgnoreCase))
                {
                    string vName = child.Get("template");
                    if (!string.IsNullOrEmpty(vName))
                    {
                        t.Veins.Add(new VeinSpec
                        {
                            Template = vName,
                            Chance = Clamp(Num(child.Get("chance"), 0.5), 0.0, 1.0),
                            MinFraction = Clamp(Num(child.Get("minFraction"), 0.05), 0.01, 0.5),
                            MaxFraction = Clamp(Num(child.Get("maxFraction"), 0.20), 0.01, 0.5),
                            Scale = Clamp(Num(child.Get("scale"), 0.35), 0.05, 4.0),
                            Sharpness = Clamp(Num(child.Get("sharpness"), 4.0), 0.5, 20.0),
                        });
                    }
                }
            }
            t.ColorKeys.Sort((x, y) => x.Pos.CompareTo(y.Pos));
            return t;
        }

        private static string[] Split(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return Array.Empty<string>();
            string[] parts = s.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            return parts;
        }

        private static double Num(string s, double fallback) =>
            !string.IsNullOrEmpty(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

        private static double Clamp(double v, double lo, double hi) => v < lo ? lo : v > hi ? hi : v;

        private static void ParseRgba(string s, out float r, out float g, out float b, out float a)
        {
            r = g = b = 0f; a = 0.25f;
            if (string.IsNullOrWhiteSpace(s)) return;
            string[] p = s.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length >= 1) float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out r);
            if (p.Length >= 2) float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out g);
            if (p.Length >= 3) float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out b);
            if (p.Length >= 4) float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out a);
        }
    }

    /// <summary>
    /// Pure deterministic 3D vein/hot-spot blend field evaluated on the fly from (seed, localPos).
    /// Requires zero per-voxel storage in DensityField or .vad save files.
    /// </summary>
    public sealed class VeinField
    {
        public ResourceTemplate Primary { get; }
        public ResourceTemplate Secondary { get; }
        public int Seed { get; }
        public double Radius { get; }
        public double Fraction { get; }
        public double Wavelength { get; }
        public double Sharpness { get; }
        private readonly double _threshold;
        private readonly ulong _seed;

        public VeinField(ResourceTemplate primary, ResourceTemplate secondary, int seed, double radius, double fraction, double scale, double sharpness)
        {
            Primary = primary;
            Secondary = secondary;
            Seed = seed;
            Radius = Math.Max(1.0, radius);
            Fraction = Math.Max(0.0, Math.Min(0.5, fraction));
            Wavelength = Math.Max(1.0, Radius * Math.Max(0.05, scale));
            Sharpness = Math.Max(0.5, sharpness);
            _seed = unchecked((ulong)(uint)seed * 0x9E3779B97F4A7C15UL ^ 0x3F2A91B5C7D8E123UL);
            // Smooth 2-octave Simplex noise in [-1, 1] is roughly bell-shaped around 0; map target volume fraction to threshold
            _threshold = 0.60 * (1.0 - 2.0 * Fraction);
        }

        /// <summary>Blend weight in [0, 1]: 0 = pure primary template, 1 = pure secondary vein template.</summary>
        public float Blend(Double3 localPos)
        {
            if (Secondary == null || !(Fraction > 0)) return 0f;
            double inv = 1.0 / Wavelength;
            double qx = localPos.X * inv, qy = localPos.Y * inv, qz = localPos.Z * inv;
            double n = 0.7 * Noise.Simplex(qx, qy, qz, _seed) + 0.3 * Noise.Simplex(qx * 2.1 + 17.3, qy * 2.1 - 9.1, qz * 2.1 + 4.7, _seed + 1);
            double x = (n - _threshold) * Sharpness + 0.5;
            if (x <= 0.0) return 0f;
            if (x >= 1.0) return 1f;
            return (float)(x * x * (3.0 - 2.0 * x));
        }

        /// <summary>Blended RGBA color (A = glossiness) at localPos and normalized height t in [0, 1].</summary>
        public void SampleColor(Double3 localPos, float t, out float r, out float g, out float b, out float a)
        {
            Primary.SampleColor(t, out r, out g, out b, out a);
            float w = Blend(localPos);
            if (w <= 0f || Secondary == null) return;
            Secondary.SampleColor(t, out float sr, out float sg, out float sb, out float sa);
            r += (sr - r) * w;
            g += (sg - g) * w;
            b += (sb - b) * w;
            a += (sa - a) * w;
        }

        /// <summary>Computes normalized resource mass shares at localPos (primary blended with secondary vein).</summary>
        public Dictionary<string, double> ResourceMix(Double3 localPos)
        {
            var mix = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            float w = Blend(localPos);
            AddWeighted(mix, Primary, 1.0 - w);
            if (w > 0f && Secondary != null) AddWeighted(mix, Secondary, w);
            double sum = 0;
            foreach (double v in mix.Values) sum += v;
            if (sum > 0)
            {
                var keys = new List<string>(mix.Keys);
                for (int i = 0; i < keys.Count; i++) mix[keys[i]] /= sum;
            }
            return mix;
        }

        private static void AddWeighted(Dictionary<string, double> dst, ResourceTemplate t, double weight)
        {
            if (t == null || !(weight > 0) || t.Resources.Count == 0) return;
            double sum = 0;
            for (int i = 0; i < t.Resources.Count; i++) sum += t.Resources[i].Density;
            if (!(sum > 0)) return;
            for (int i = 0; i < t.Resources.Count; i++)
            {
                ResourceShare s = t.Resources[i];
                double add = weight * (s.Density / sum);
                dst[s.Name] = dst.TryGetValue(s.Name, out double cur) ? cur + add : add;
            }
        }
    }
}
