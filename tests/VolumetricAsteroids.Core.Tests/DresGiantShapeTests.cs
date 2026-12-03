using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using VolumetricAsteroids.Core;
using Xunit;

// The shipped recipes for class L and M rocks around Dres.
public class DresGiantShapeTests
{
    private static List<ShapeRecipe> Shipped()
    {
        const string file = "GameData/VolumetricAsteroids/Shapes/DresGiants.cfg";
        string dir = Path.GetDirectoryName(typeof(DresGiantShapeTests).Assembly.Location);
        while (!File.Exists(Path.Combine(dir, file))) dir = Path.GetDirectoryName(dir);
        string text = Regex.Replace(File.ReadAllText(Path.Combine(dir, file)), "//[^\n]*", "");
        var recipes = new List<ShapeRecipe>();
        foreach (Match r in Regex.Matches(text, @"VOLUMETRIC_ASTEROID_SHAPE\s*\{((?:[^{}]|\{[^{}]*\})*)\}"))
        {
            var node = new ShapeNode(ShapeRecipe.NodeName);
            string body = r.Groups[1].Value;
            foreach (Match kv in Regex.Matches(Regex.Replace(body, @"OP\s*\{[^}]*\}", ""), @"(\w+)\s*=\s*([^\n]+)")) node.Add(kv.Groups[1].Value, kv.Groups[2].Value.Trim());
            foreach (Match op in Regex.Matches(body, @"OP\s*\{([^}]*)\}"))
            {
                var o = new ShapeNode("OP");
                foreach (Match kv in Regex.Matches(op.Groups[1].Value, @"(\w+)\s*=\s*(.*?)(?=\s+\w+\s*=|\s*$)")) o.Add(kv.Groups[1].Value, kv.Groups[2].Value.Trim());
                node.Add(o);
            }
            recipes.Add(ShapeRecipe.Parse(node));
        }
        return recipes;
    }

    [Fact]
    public void AllBuildAndReachAboutTheRadius()
    {
        List<ShapeRecipe> all = Shipped();
        Assert.Equal(5, all.Count);
        foreach (ShapeRecipe r in all)
            for (long seed = 1; seed <= 3; seed++)
            {
                Shape s = r.Build(new ShapeContext { Radius = 100, Seed = seed });
                double outer = ShapeExtent.Outer(s, 100);
                Assert.InRange(outer, 60, 200);
            }
    }

    [Fact]
    public void OnlyGiantsAtDresTakeThem()
    {
        List<ShapeRecipe> all = Shipped();
        var picked = new HashSet<string>();
        for (long seed = 0; seed < 200; seed++) picked.Add(ShapeRecipe.Select(all, seed % 2 == 0 ? "L" : "M", "primary", seed, null, "Dres").Name);
        Assert.Equal(5, picked.Count);
        Assert.Equal(ShapeRecipe.Default.Name, ShapeRecipe.Select(all, "E", "primary", 7, null, "Dres").Name);
        Assert.Equal(ShapeRecipe.Default.Name, ShapeRecipe.Select(all, "L", "primary", 7, null, "Sun").Name);
    }
}
