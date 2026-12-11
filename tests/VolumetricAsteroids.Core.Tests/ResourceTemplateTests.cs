using System;
using System.Collections.Generic;
using VolumetricAsteroids.Core;
using Xunit;

namespace VolumetricAsteroids.Core.Tests
{
    public class ResourceTemplateTests
    {
        private static ShapeNode SamplePrimaryNode()
        {
            var root = new ShapeNode("VOLUMETRIC_RESOURCE_TEMPLATE");
            root.Add("name", "silicate");
            root.Add("bodies", "Dres, Kerbin");
            root.Add("classes", "C, D, giant");
            root.Add("weight", "2");
            root.Add("emissiveColor", "0.8, 0.2, 0.1, 1");
            root.Add("emissiveIntensity", "1.5");
            root.Add("shader", "KSP/Emissive/Diffuse");

            var r1 = new ShapeNode("RESOURCE"); r1.Add("name", "Ore"); r1.Add("density", "0.7"); root.Nodes.Add(r1);
            var r2 = new ShapeNode("RESOURCE"); r2.Add("name", "Silicates"); r2.Add("density", "0.3"); root.Nodes.Add(r2);

            var c0 = new ShapeNode("COLOR_KEY"); c0.Add("pos", "0.0"); c0.Add("color", "0.2, 0.2, 0.2, 0.1"); root.Nodes.Add(c0);
            var c1 = new ShapeNode("COLOR_KEY"); c1.Add("pos", "0.5"); c1.Add("color", "0.5, 0.4, 0.3, 0.5"); root.Nodes.Add(c1);
            var c2 = new ShapeNode("COLOR_KEY"); c2.Add("pos", "1.0"); c2.Add("color", "0.8, 0.7, 0.6, 0.9"); root.Nodes.Add(c2);

            var v = new ShapeNode("VEIN");
            v.Add("template", "richMetallic");
            v.Add("chance", "0.75");
            v.Add("minFraction", "0.10");
            v.Add("maxFraction", "0.25");
            v.Add("scale", "0.3");
            v.Add("sharpness", "5.0");
            root.Nodes.Add(v);
            return root;
        }

        private static ResourceTemplate SampleSecondary()
        {
            var root = new ShapeNode("VOLUMETRIC_RESOURCE_TEMPLATE");
            root.Add("name", "richMetallic");
            var r = new ShapeNode("RESOURCE"); r.Add("name", "MetalOre"); r.Add("density", "1.0"); root.Nodes.Add(r);
            var c0 = new ShapeNode("COLOR_KEY"); c0.Add("pos", "0.0"); c0.Add("color", "0.9, 0.6, 0.1, 0.8"); root.Nodes.Add(c0);
            var c1 = new ShapeNode("COLOR_KEY"); c1.Add("pos", "1.0"); c1.Add("color", "1.0, 0.8, 0.2, 1.0"); root.Nodes.Add(c1);
            return ResourceTemplate.Parse(root);
        }

        [Fact]
        public void ParsesTemplateAndMatchesFilters()
        {
            ResourceTemplate t = ResourceTemplate.Parse(SamplePrimaryNode());
            Assert.Equal("silicate", t.Name);
            Assert.Equal(2, t.Resources.Count);
            Assert.Equal(3, t.ColorKeys.Count);
            Assert.True(t.HasColoring);
            Assert.True(t.HasEmission);
            Assert.Equal("KSP/Emissive/Diffuse", t.ShaderName);
            Assert.Single(t.Veins);

            Assert.True(t.Matches("Dres", "L", "dresGiantRidged"));
            Assert.True(t.Matches("Kerbin", "C", "stock"));
            Assert.False(t.Matches("Mun", "C", "stock"));
            Assert.False(t.Matches("Dres", "A", "stock"));

            t.SampleColor(0.25f, out float r, out float g, out float b, out float a);
            Assert.InRange(r, 0.34f, 0.36f);
            Assert.InRange(a, 0.29f, 0.31f);
        }

        [Fact]
        public void VeinFieldIsDeterministicAndBlendsColorsAndResources()
        {
            ResourceTemplate primary = ResourceTemplate.Parse(SamplePrimaryNode());
            ResourceTemplate secondary = SampleSecondary();
            var vf = new VeinField(primary, secondary, 12345, 50.0, 0.20, 0.35, 5.0);

            int hits = 0, total = 0;
            Double3? veinSpot = null, hostSpot = null;
            for (int x = -40; x <= 40; x += 8)
                for (int y = -40; y <= 40; y += 8)
                    for (int z = -40; z <= 40; z += 8)
                    {
                        var p = new Double3(x, y, z);
                        if (p.Length > 45) continue;
                        total++;
                        float b = vf.Blend(p);
                        Assert.Equal(b, vf.Blend(p));
                        if (b > 0.7f) { hits++; veinSpot = p; }
                        else if (b < 0.05f) hostSpot = p;
                    }

            double frac = (double)hits / total;
            Assert.InRange(frac, 0.03, 0.45);
            Assert.NotNull(veinSpot);
            Assert.NotNull(hostSpot);

            var hostMix = vf.ResourceMix(hostSpot.Value);
            var veinMix = vf.ResourceMix(veinSpot.Value);
            Assert.True(hostMix["Ore"] > 0.6);
            Assert.True(veinMix["MetalOre"] > 0.7);

            vf.SampleColor(hostSpot.Value, 0.5f, out float hr, out _, out _, out _);
            vf.SampleColor(veinSpot.Value, 0.5f, out float vr, out _, out _, out _);
            Assert.True(vr > hr + 0.2f);
        }
    }
}
