using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;

// The inactive example planet recipe shipped in Shapes/PlanetExample.cfg.off.
public class PlanetExampleTests
{
    [Fact]
    public void ExampleParsesAndBuildsOnAMunSizedBody()
    {
        const string file = "GameData/VolumetricAsteroids/Shapes/PlanetExample.cfg.off";
        string dir = Path.GetDirectoryName(typeof(PlanetExampleTests).Assembly.Location);
        while (!File.Exists(Path.Combine(dir, file))) dir = Path.GetDirectoryName(dir);
        string text = Regex.Replace(File.ReadAllText(Path.Combine(dir, file)), "//[^\n]*", "");
        Match m = Regex.Match(text, @"VOLUMETRIC_PLANET_SHAPE\s*\{((?:[^{}]|\{[^{}]*\})*)\}");
        Assert.True(m.Success);
        string body = m.Groups[1].Value;
        var node = new ShapeNode(PlanetRecipe.NodeName);
        foreach (Match kv in Regex.Matches(Regex.Replace(body, @"\w+\s*\{[^}]*\}", ""), @"(\w+)\s*=\s*([^\n]+)")) node.Add(kv.Groups[1].Value, kv.Groups[2].Value.Trim());
        foreach (Match c in Regex.Matches(body, @"(\w+)\s*\{([^}]*)\}"))
        {
            var n = new ShapeNode(c.Groups[1].Value);
            foreach (Match kv in Regex.Matches(c.Groups[2].Value, @"(\w+)\s*=\s*([^\n]+)")) n.Add(kv.Groups[1].Value, kv.Groups[2].Value.Trim());
            node.Add(n);
        }
        PlanetRecipe r = PlanetRecipe.Parse(node);
        Assert.True(r.AppliesTo("mun"));
        const double R = 200000;
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 4000, RadiusMax = R + 4000, RadiusDelta = 8000, MapCoords = true }, new List<PqsMod>());
        PlanetBuild b = r.Build(stack, "Mun");
        Assert.False(b.HasVolume);
        Assert.False(b.Height.IsPlain);
        Assert.InRange(b.Height.Min, R - 20000, R);
        Assert.InRange(b.Height.Max, R, R + 20000);
    }
}
