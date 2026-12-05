using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;

public class ShapeTests
{
    [Theory]
    [InlineData("0.5", 0.5, 0.5, false)]
    [InlineData("0.8-1.2", 0.8, 1.2, false)]
    [InlineData("2-4m", 2, 4, true)]
    [InlineData("-3--1 m", -3, -1, true)]
    [InlineData("-0.5-1e-1", -0.5, 0.1, false)]
    public void RangesParse(string s, double lo, double hi, bool m)
    {
        Assert.True(ValueRange.TryParse(s, out ValueRange r));
        Assert.Equal((lo, hi, m), (r.Lo, r.Hi, r.Metres));
    }

    [Theory]
    [InlineData("")] [InlineData("a")] [InlineData("2-1")] [InlineData("1-2-3")] [InlineData("NaN")] [InlineData("1,5")] [InlineData("m")]
    public void BadRangesFail(string s) => Assert.False(ValueRange.TryParse(s, out _));

    [Fact]
    public void ParsingIgnoresTheCulture()
    {
        CultureInfo old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.True(ValueRange.TryParse("1.5", out ValueRange r));
            Assert.Equal(1.5, r.Lo);
            Assert.Contains("1.25m", Make.Shape(5, 1, "sphere radius=0.25").Resolved.Nodes[0].Get("radius"));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    // The example in the plan.
    private static ShapeNode Lumpy() => Make.Node("name = lumpyRock", "classes = C,D,E", "weight = 1",
        "OP", "type = ellipsoid", "size = 0.8-1.2, 0.7-1.0, 1.0",
        "OP", "type = noise", "kind = ridged", "amplitude = 0.05-0.15", "wavelength = 0.5",
        "OP", "type = crater", "count = 3-8", "radius = 0.1-0.3", "combine = subtract", "blend = 0.05");

    [Fact]
    public void PlanExampleParsesAndIsSeeded()
    {
        ShapeRecipe r = ShapeRecipe.Parse(Lumpy());
        Assert.True(r.AppliesTo("C", "primary"));
        Assert.False(r.AppliesTo("A", "primary"));
        Shape a = r.Build(new ShapeContext { Radius = 20, Seed = 1 }), b = r.Build(new ShapeContext { Radius = 20, Seed = 1 }),
            c = r.Build(new ShapeContext { Radius = 20, Seed = 2 });
        var rng = new Rng(3);
        bool differs = false;
        for (int i = 0; i < 200; i++)
        {
            Double3 p = rng.Direction() * rng.Range(5, 30);
            Assert.Equal(a.Evaluate(p), b.Evaluate(p));
            differs |= a.Evaluate(p) != c.Evaluate(p);
        }
        Assert.True(differs);
        Assert.InRange(int.Parse(a.Resolved.Nodes[2].Get("count")), 3, 8);
    }

    [Fact]
    public void ResolvedRecipeBuildsTheSameShapeWithoutItsRanges()
    {
        var context = new ShapeContext { Radius = 20, Seed = 77 };
        Shape a = ShapeRecipe.Parse(Lumpy()).Build(context), b = ShapeRecipe.Parse(a.Resolved).Build(context);
        Assert.DoesNotContain("-", a.Resolved.Nodes[0].Get("size"));
        var rng = new Rng(3);
        for (int i = 0; i < 200; i++)
        {
            Double3 p = rng.Direction() * rng.Range(5, 30);
            Assert.Equal(a.Evaluate(p), b.Evaluate(p));
        }
    }

    [Theory]
    [InlineData("sphere radius=x", "'x' is not a number or range for radius")]
    [InlineData("sphere raduis=1", "unknown parameter 'raduis'")]
    [InlineData("blob", "unknown operation type")]
    [InlineData("sphere combine=subtract", "first operation must be a source")]
    [InlineData("noise amplitude=1 wavelength=1", "first operation must be a source")]
    [InlineData("sphere combine=xor", "unknown combine")]
    [InlineData("ellipsoid size=1,2", "needs three values")]
    [InlineData("sphere radius=0", "greater than 0")]
    [InlineData("heightmap map=none", "not found")]
    public void ErrorsSayWhatAndWhere(string op, string message)
    {
        var e = Assert.Throws<ShapeException>(() => Make.Shape(10, 1, op));
        Assert.Contains(message, e.Message);
        Assert.Contains("shape 'test', operation 1", e.Message);
    }

    [Theory]
    [InlineData("noise wavelength=1", "missing amplitude")]
    [InlineData("noise amplitude=1 wavelength=0", "wavelength")]
    [InlineData("noise kind=foo amplitude=1 wavelength=1", "noise kind")]
    [InlineData("crater count=1.5 radius=0.1", "whole number")]
    [InlineData("crater count=1 radius=0.1 combine=union", "only subtract")]
    public void LaterOperationErrors(string op, string message)
    {
        var e = Assert.Throws<ShapeException>(() => Make.Shape(10, 1, "sphere", op));
        Assert.Contains(message, e.Message);
        Assert.Contains("operation 2", e.Message);
    }

    [Fact]
    public void RecipeLevelErrors()
    {
        Assert.Contains("no name", Assert.Throws<ShapeException>(() => ShapeRecipe.Parse(Make.Node("OP", "type = sphere"))).Message);
        Assert.Contains("no operations", Assert.Throws<ShapeException>(() => ShapeRecipe.Parse(Make.Node("name = a"))).Message);
        Assert.Contains("weight", Assert.Throws<ShapeException>(() => ShapeRecipe.Parse(Make.Node("name = a", "weight = -1", "OP", "type = sphere"))).Message);
        Assert.Contains("unknown type", Assert.Throws<ShapeException>(() => ShapeRecipe.Parse(Make.Node("name = a", "types = third", "OP", "type = sphere"))).Message);
        Assert.Contains("unknown parameter", Assert.Throws<ShapeException>(() => ShapeRecipe.Parse(Make.Node("name = a", "wieght = 1", "OP", "type = sphere"))).Message);
    }

    [Fact]
    public void SelectionFollowsClassTypeWeightAndSeedNotOrder()
    {
        ShapeRecipe R(string name, string extra) => ShapeRecipe.Parse(Make.Node("name = " + name, extra, "OP", "type = sphere"));
        var list = new List<ShapeRecipe> { R("a", "weight = 1"), R("b", "weight = 3"), R("never", "weight = 0"), R("onlyF", "classes = F"), R("sec", "types = secondary") };
        var count = new Dictionary<string, int>();
        for (int s = 0; s < 4000; s++)
        {
            string n = ShapeRecipe.Select(list, "C", "primary", s).Name;
            Assert.Equal(n, ShapeRecipe.Select(Enumerable.Reverse(list), "C", "primary", s).Name);
            count[n] = count.TryGetValue(n, out int k) ? k + 1 : 1;
        }
        Assert.Equal(new[] { "a", "b" }, count.Keys.OrderBy(x => x));
        Assert.InRange(count["b"] / (double)count["a"], 2.6, 3.4);
        Assert.Contains(Enumerable.Range(0, 100), s => ShapeRecipe.Select(list, "F", "primary", s).Name == "onlyF");
        Assert.Contains(Enumerable.Range(0, 100), s => ShapeRecipe.Select(list, "C", "secondary", s).Name == "sec");
        Assert.Equal("stock", ShapeRecipe.Select(new ShapeRecipe[0], "C", "primary", 1).Name);
    }

    [Fact]
    public void SpawnGroupsAndBodiesChooseTheirOwnRecipes()
    {
        ShapeRecipe R(string name, params string[] extra) =>
            ShapeRecipe.Parse(Make.Node(new[] { "name = " + name }.Concat(extra).Concat(new[] { "OP", "type = sphere" }).ToArray()));
        var list = new List<ShapeRecipe> { R("belt", "groups = Kuiper, Inner Belt"), R("dres", "bodies = Dres"), R("bigDres", "bodies = dres, Jool", "classes = E") };
        // a recipe that names groups or bodies is only for them; nothing else fits, so the rest stay stock
        Assert.Equal("stock", ShapeRecipe.Select(list, "C", "primary", 1).Name);
        Assert.Equal("stock", ShapeRecipe.Select(list, "C", "primary", 1, null, "Sun").Name);
        Assert.All(Enumerable.Range(0, 50), s => Assert.Equal("belt", ShapeRecipe.Select(list, "C", "primary", s, "Inner Belt", "Sun").Name));
        Assert.All(Enumerable.Range(0, 50), s => Assert.Equal("belt", ShapeRecipe.Select(list, "C", "primary", s, "kuiper", "Sun").Name));
        Assert.All(Enumerable.Range(0, 50), s => Assert.Equal("dres", ShapeRecipe.Select(list, "C", "primary", s, null, "Dres").Name));
        Assert.Contains(Enumerable.Range(0, 100), s => ShapeRecipe.Select(list, "E", "primary", s, null, "Dres").Name == "bigDres");
        Assert.All(Enumerable.Range(0, 50), s => Assert.Equal("bigDres", ShapeRecipe.Select(list, "E", "primary", s, null, "Jool").Name));
        // a recipe for everywhere still fits rocks in a group or at a body, by weight
        list.Add(R("anywhere", "weight = 1"));
        Assert.Contains(Enumerable.Range(0, 100), s => ShapeRecipe.Select(list, "C", "primary", s, null, "Dres").Name == "anywhere");
        Assert.Equal("anywhere", ShapeRecipe.Select(list, "C", "primary", 1, "Other", "Eve").Name);
    }

    private sealed class Cube : DensityOperation
    {
        public readonly double Half;
        public Cube(OperationArgs a) { Half = a.Length("half", null); }
        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
                b.D[i] = Math.Min(b.D[i], Half - Math.Max(Math.Abs(b.X[i]), Math.Max(Math.Abs(b.Y[i]), Math.Abs(b.Z[i]))));
        }
        public override Interval Bound(Interval d, Double3 c, double r)
        {
            double v = Half - Math.Max(Math.Abs(c.X), Math.Max(Math.Abs(c.Y), Math.Abs(c.Z)));
            return Combine.Apply(CombineMode.Intersect, d, Interval.Around(v, r), 0);
        }
    }

    [Fact]
    public void OtherModsCanRegisterOperations()
    {
        ShapeOperations.Register("testCube", a => new Cube(a));
        Assert.Throws<ArgumentException>(() => ShapeOperations.Register("testCube", a => new Cube(a)));
        Assert.Throws<ArgumentException>(() => ShapeOperations.Register("sphere", a => new Cube(a)));
        Shape s = Make.Shape(10, 1, "sphere", "testCube half=0.5");
        Assert.Equal(1, s.Evaluate(new Double3(4, 0, 0)), 9);
        Assert.Equal(-1, s.Evaluate(new Double3(0, 6, 0)), 9);
    }

    [Fact]
    public void CombineModes()
    {
        Shape u = Make.Shape(10, 1, "sphere", "sphere offset=1,0,0 radius=0.5");
        Assert.Equal(4, u.Evaluate(new Double3(11, 0, 0)), 9);
        Shape s = Make.Shape(10, 1, "sphere", "sphere offset=1,0,0 radius=0.5 combine=subtract");
        Assert.True(s.Evaluate(new Double3(9, 0, 0)) < 0);
        Assert.True(s.Evaluate(new Double3(0, 9, 0)) > 0);
        Shape i = Make.Shape(10, 1, "sphere", "sphere offset=1,0,0 radius=0.5 combine=intersect");
        Assert.True(i.Evaluate(new Double3(9, 0, 0)) > 0);
        Assert.True(i.Evaluate(new Double3(0, 0, 0)) < 0);
        Shape b = Make.Shape(10, 1, "sphere", "sphere offset=1,0,0 radius=0.5 blend=0.2");
        Assert.True(b.Evaluate(new Double3(8.7, 4.84, 0)) > u.Evaluate(new Double3(8.7, 4.84, 0)) + 0.1);
    }

    [Fact]
    public void RotationAndScaleApply()
    {
        Shape s = Make.Shape(10, 1, "ellipsoid size=2,0.5,0.5 rotation=0,0,90");
        Assert.True(s.Evaluate(new Double3(0, 19, 0)) > 0);
        Assert.True(s.Evaluate(new Double3(19, 0, 0)) < 0);
        Assert.Equal(1, Make.Shape(10, 1, "sphere scale=3").Evaluate(new Double3(29, 0, 0)), 9);
    }

    [Fact]
    public void TrigonometryMatchesTheMathLibrary()
    {
        for (double d = -725; d < 725; d += 0.37)
        {
            Assert.InRange(DeterministicMath.Sin(d) - Math.Sin(d * Math.PI / 180), -1e-11, 1e-11);
            Assert.InRange(DeterministicMath.Cos(d) - Math.Cos(d * Math.PI / 180), -1e-11, 1e-11);
        }
    }

    [Theory]
    [InlineData(0)] [InlineData(123456789.25)]
    public void NoiseStaysInRangeAndUnderItsSlope(double far)
    {
        var rng = new Rng(5);
        double min = 1, max = -1, slope = 0;
        for (int i = 0; i < 200000; i++)
        {
            double x = far + rng.Range(-50, 50), y = rng.Range(-50, 50), z = rng.Range(-50, 50), n = Noise.Simplex(x, y, z, 9);
            min = Math.Min(min, n); max = Math.Max(max, n);
            Double3 d = rng.Direction() * 1e-4;
            slope = Math.Max(slope, Math.Abs(Noise.Simplex(x + d.X, y + d.Y, z + d.Z, 9) - n) / 1e-4);
        }
        Assert.InRange(min, -1, -0.7);
        Assert.InRange(max, 0.7, 1);
        Assert.InRange(slope, 1, Noise.SimplexSlope);
    }

    [Fact]
    public void BoundsHoldForEveryOperation()
    {
        foreach (string[] ops in new[] { new[] { "sphere" }, new[] { "ellipsoid size=1.5,0.5,0.9 rotation=10,20,30" }, new[] { "stock" }, Make.Rock,
            new[] { "stock", "sphere radius=0.6 offset=0.5,0.3,0.1 blend=0.3", "ellipsoid size=0.2,0.4,0.6 combine=subtract blend=0.1 scale=1.5" } })
        {
            Shape s = Make.Shape(10, 4, ops);
            var rng = new Rng(8);
            for (int i = 0; i < 3000; i++)
            {
                Double3 c = rng.Direction() * rng.Range(0, 20);
                double r = rng.Range(0.1, 4);
                Interval b = s.Bound(c, r);
                for (int k = 0; k < 10; k++)
                {
                    double v = s.Evaluate(c + rng.Direction() * rng.Range(0, r));
                    Assert.True(v >= b.Lo - 1e-9 && v <= b.Hi + 1e-9, $"{string.Join(";", ops)}: {v} outside {b.Lo}..{b.Hi}, r={r}");
                }
            }
        }
    }

    [Fact]
    public void HeightFieldBakesAMesh()
    {
        // a cube: exact heights are known, and its faces are far larger than a texel
        double[] v = { -1, -1, -1, 1, -1, -1, 1, 1, -1, -1, 1, -1, -1, -1, 1, 1, -1, 1, 1, 1, 1, -1, 1, 1 };
        int[] t = { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5 };
        HeightField h = HeightField.FromMesh(v, t, 64);
        var rng = new Rng(2);
        for (int i = 0; i < 2000; i++)
        {
            Double3 d = rng.Direction();
            double exact = 1 / Math.Max(Math.Abs(d.X), Math.Max(Math.Abs(d.Y), Math.Abs(d.Z)));
            Assert.InRange(h.Sample(d), exact - 0.003, exact + 0.003);
        }
        Assert.InRange(h.Max, 1.73, 1.74);
        Assert.Throws<ShapeException>(() => new HeightField(4, _ => 0));
    }

    [Fact]
    public void HeightFieldHasNoSeamBetweenFaces()
    {
        var rng = new Rng(2);
        for (int i = 0; i < 2000; i++)
        {
            double a = rng.Range(-1, 1);
            Assert.InRange(Make.Bumpy.Sample(new Double3(1, 1 - 1e-9, a)) - Make.Bumpy.Sample(new Double3(1 - 1e-9, 1, a)), -1e-6, 1e-6);
        }
    }

    // flat at 10 m but for a steep spike near +X, so one region's slope must not loosen bounds elsewhere
    private static readonly HeightField Spiky = new HeightField(128, d => 10 + 6 * Math.Max(0, d.Normalized.X - 0.97) / 0.03 + 0.3 * Math.Sin(7 * d.Y) * Math.Sin(5 * d.Z));

    [Fact]
    public void HeightBoundsAreLocalAndConservative()
    {
        Shape s = ShapeRecipe.Parse(new ShapeNode(ShapeRecipe.NodeName).Add("name", "spiky").Add(new ShapeNode("OP").Add("type", "stock")))
            .Build(new ShapeContext { Radius = 10, Seed = 1, Stock = () => Spiky });
        var rng = new Rng(11);
        double near = 0, far = 0;
        for (int i = 0; i < 20000; i++)
        {
            Double3 c = rng.Direction() * rng.Range(0, 20);
            double r = i % 3 == 0 ? rng.Range(0.01, 0.5) : rng.Range(0.1, 8);
            Interval b = s.Bound(c, r);
            for (int k = 0; k < 12; k++)
            {
                Double3 p = c + rng.Direction() * (k < 4 ? r : rng.Range(0, r));
                double v = s.Evaluate(p);
                Assert.True(v >= b.Lo - 1e-9 && v <= b.Hi + 1e-9, $"{v} outside {b.Lo}..{b.Hi}, c={c.X},{c.Y},{c.Z} r={r}");
            }
            if (c.Length > 9 && c.Length < 11 && r > 1 && r < 2) { if (c.X / c.Length < 0) far = Math.Max(far, b.Hi - b.Lo); else if (c.X / c.Length > 0.98) near = Math.Max(near, b.Hi - b.Lo); }
        }
        // away from the spike a node's bound is about its own size, not the spike's slope
        Assert.True(far < 2 * 2 + 2, $"far {far}, near {near}");
        Assert.True(near > far, $"far {far}, near {near}");
    }

    [Fact]
    public void HeightFieldKeepsItsStepFarFromTheCentre()
    {
        // 1/1024 m steps survive at a radius where a float would round them to 0.5 m
        var h = new HeightField(16, d => 1e7 + (d.Normalized.X > 0 ? 1.0 / 1024 : 0));
        Assert.Equal(1e7 + 1.0 / 1024, h.Sample(new Double3(1, 0, 0)));
        Assert.Equal(1e7, h.Sample(new Double3(-1, 0, 0)));
        Assert.Equal(1e7, h.Min);
    }
}
