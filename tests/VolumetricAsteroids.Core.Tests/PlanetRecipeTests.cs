using System;
using System.Collections.Generic;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;

/// <summary>VOLUMETRIC_PLANET_SHAPE: parsing, the pqs source, the height and volume stages, bounds.</summary>
public class PlanetRecipeTests
{
    private const double R = 600;

    private static int[] Perm(int seed)
    {
        var r = new Random(seed); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = r.Next(255);
        for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF];
        return p;
    }

    private static readonly PqsStack S = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 40, RadiusMax = R + 40, RadiusDelta = 80, MapCoords = true },
        new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 30, 0.5, 4), 25, true) });

    private static ShapeNode Op(string type, params string[] kv)
    {
        var n = new ShapeNode("OP").Add("type", type);
        for (int i = 0; i < kv.Length; i += 2) n.Add(kv[i], kv[i + 1]);
        return n;
    }

    private static PlanetRecipe Recipe(params ShapeNode[] ops)
    {
        var n = new ShapeNode(PlanetRecipe.NodeName).Add("name", "test").Add("bodies", "Mun");
        foreach (ShapeNode o in ops) n.Add(o);
        return PlanetRecipe.Parse(n);
    }

    private static IEnumerable<Double3> Points(int count, int seed, double spread)
    {
        var r = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            var d = new Double3(r.NextDouble() * 2 - 1, r.NextDouble() * 2 - 1, r.NextDouble() * 2 - 1).Normalized;
            yield return d * (R + (r.NextDouble() * 2 - 1) * spread);
        }
    }

    [Fact]
    public void NoRecipeAndPqsAreExactlyToday()
    {
        Shape today = PlanetShape.Of(S);
        PlanetBuild none = PlanetShape.Build(S, "Mun"), pqs = Recipe(Op("pqs")).Build(S, "Mun");
        foreach (PlanetBuild b in new[] { none, pqs })
        {
            Assert.True(b.Height.IsPlain);
            Assert.False(b.HasVolume);
            Assert.Equal(S.Max, b.MaxHeight);
            foreach (Double3 p in Points(500, 1, 80))
            {
                Assert.Equal(today.Evaluate(p), b.Shape.Evaluate(p));
                Assert.Equal(S.Height(p), b.Height.Height(p));
            }
            foreach (Double3 c in Points(50, 2, 60))
                Assert.Equal(today.Bound(c, 7), b.Shape.Bound(c, 7));
        }
        Assert.Equal(none.Hash, pqs.Hash);
    }

    private static readonly ShapeNode[] Terrain =
    {
        Op("pqs"),
        Op("noise", "amplitude", "8m", "wavelength", "0.1"),
        Op("crater", "count", "20", "radius", "30-80m", "blend", "4m"),
        Op("terrace", "step", "15m"),
    };

    private static void CheckBounds(PlanetBuild b, int seed)
    {
        var rng = new Random(seed);
        // height bounds hold every height in the cone
        for (int k = 0; k < 60; k++)
        {
            Double3 axis = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
            double angle = rng.NextDouble() * 0.3;
            Interval h = b.Height.Bound(new PqsCone(axis, angle));
            Double3 e1 = Double3.Cross(axis, Math.Abs(axis.X) < 0.6 ? new Double3(1, 0, 0) : new Double3(0, 1, 0)).Normalized, e2 = Double3.Cross(axis, e1);
            for (int i = 0; i < 40; i++)
            {
                double a = rng.NextDouble() * angle, t = rng.NextDouble() * 2 * Math.PI;
                Double3 d = axis * Math.Cos(a) + (e1 * Math.Cos(t) + e2 * Math.Sin(t)) * Math.Sin(a);
                double v = b.Height.Height(d);
                Assert.InRange(v, h.Lo - 1e-9, h.Hi + 1e-9);
                Assert.InRange(v, b.Height.Min - 1e-9, b.Height.Max + 1e-9);
            }
        }
        // density bounds hold every density in the ball
        foreach (Double3 c in Points(80, seed + 1, 70))
        {
            double radius = 1 + rng.NextDouble() * 20;
            Interval d = b.Shape.Bound(c, radius);
            for (int i = 0; i < 30; i++)
            {
                Double3 o = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                if (o.LengthSquared > 1) continue;
                double v = b.Shape.Evaluate(c + o * radius);
                Assert.InRange(v, d.Lo - 1e-9, d.Hi + 1e-9);
                if (v > 0) Assert.True((c + o * radius).Length <= b.MaxHeight);
            }
        }
    }

    [Fact]
    public void HeightStageBoundsHold()
    {
        PlanetBuild b = Recipe(Terrain).Build(S, "Mun");
        Assert.False(b.Height.IsPlain);
        Assert.False(b.HasVolume);
        CheckBounds(b, 10);
        // the density is the height stage's surface: inside below it, outside above it
        foreach (Double3 p in Points(200, 3, 1))
        {
            double h = b.Height.Height(p);
            Assert.True(b.Shape.Evaluate(p.Normalized * (h - 0.01)) > 0);
            Assert.True(b.Shape.Evaluate(p.Normalized * (h + 0.01)) < 0);
        }
    }

    [Fact]
    public void VolumeStageBoundsHold()
    {
        var ops = new List<ShapeNode>(Terrain)
        {
            Op("caves", "wavelength", "40m", "threshold", "0.5"),
            Op("voids", "count", "5", "radius", "10-20m", "depth", "10m"),
            Op("sphere", "radius", "50m", "offset", "0, 620m, 0"),
        };
        PlanetBuild b = Recipe(ops.ToArray()).Build(S, "Mun");
        Assert.True(b.HasVolume);
        Assert.True(b.MaxHeight >= 670);
        CheckBounds(b, 20);
    }

    [Fact]
    public void OtherSourcesNeedNoPqs()
    {
        PlanetBuild b = Recipe(Op("sphere", "radius", "0.9"), Op("noise", "amplitude", "5m", "wavelength", "0.2"),
            Op("ellipsoid", "size", "1.1, 0.8, 0.8", "combine", "union", "blend", "10m")).Build(S, "Mun");
        Assert.InRange(b.Height.Height(new Double3(0, 0, 1)), R * 0.9 - 5, R * 0.9 + 5 + 10);
        Assert.InRange(b.Height.Height(new Double3(1, 0, 0)), R * 1.1 - 5 - 1e-9, R * 1.1 + 5);
        CheckBounds(b, 30);
    }

    [Fact]
    public void StageOrderAndPlanetOnlyErrors()
    {
        var e = Assert.Throws<ShapeException>(() => Recipe(Op("pqs"), Op("caves", "wavelength", "40m"), Op("noise", "amplitude", "1m", "wavelength", "0.1")).Build(S, "Mun"));
        Assert.Contains("operation 3", e.Message);
        Assert.Contains("can't follow", e.Message);
        Assert.Throws<ShapeException>(() => Recipe(Op("stock")).Build(S, "Mun"));
        Assert.Throws<ShapeException>(() => Recipe(Op("caves", "wavelength", "40m")).Build(S, "Mun"));
        Assert.Throws<ShapeException>(() => Recipe(Op("sphere", "offset", "1m, 0, 0")).Build(S, "Mun"));
        // pqs needs a planet
        var asteroid = new ShapeNode(ShapeRecipe.NodeName).Add("name", "a").Add(Op("pqs"));
        Assert.Throws<ShapeException>(() => ShapeRecipe.Parse(asteroid).Build(new ShapeContext { Seed = 1, Radius = 10 }));
    }

    [Fact]
    public void Parsing()
    {
        var n = new ShapeNode(PlanetRecipe.NodeName).Add("name", "mun").Add("bodies", "Mun, minmus")
            .Add(Op("pqs")).Add(new ShapeNode("OCEAN").Add("altitude", "-1.5km").Add("material", "Kerbin"));
        PlanetRecipe r = PlanetRecipe.Parse(n);
        Assert.True(r.AppliesTo("mun") && r.AppliesTo("Minmus") && !r.AppliesTo("Duna"));
        Assert.Equal(-1500, r.Ocean.Altitude);
        Assert.Equal("Kerbin", r.Ocean.Material);
        Assert.Single(PlanetRecipe.For(new[] { r }, "MUN"));
        Assert.Empty(PlanetRecipe.For(new[] { r }, "Duna"));

        Assert.Throws<ShapeException>(() => PlanetRecipe.Parse(new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add(Op("pqs")))); // no bodies
        Assert.Throws<ShapeException>(() => PlanetRecipe.Parse(new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "Mun"))); // no OP
        Assert.Throws<ShapeException>(() => PlanetRecipe.Parse(new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "Mun").Add("weight", "1").Add(Op("pqs"))));
        Assert.Throws<ShapeException>(() => PlanetRecipe.Parse(new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "Mun").Add(Op("pqs"))
            .Add(new ShapeNode("OCEAN").Add("altitude", "10")))); // no material

        Assert.True(ValueRange.TryParse("2-3km", out ValueRange km));
        Assert.True(km.Metres && km.Lo == 2000 && km.Hi == 3000);
    }

    [Fact]
    public void SeedAndHashAreStable()
    {
        PlanetRecipe r = Recipe(Op("pqs"), Op("crater", "count", "3-9", "radius", "20-40m"));
        PlanetBuild a = r.Build(S, "Mun"), b = r.Build(S, "Mun"), c = r.Build(S, "Minmus");
        Assert.Equal(a.Hash, b.Hash);
        Assert.Equal(PlanetRecipe.Canonical(a.Resolved), PlanetRecipe.Canonical(b.Resolved));
        Assert.NotEqual(a.Hash, c.Hash);
        Assert.Equal(PlanetRecipe.BodySeed("Mun"), PlanetRecipe.BodySeed("Mun"));
    }

    private static readonly ShapeNode[] ShellOps =
    {
        Op("pqs"),
        Op("shell", "top", "20m", "bottom", "60m", "amplitude", "6m", "floorAmplitude", "10m", "wavelength", "30m", "crust", "5m"),
    };

    [Fact]
    public void ShellParsesAndIsVolumeStage()
    {
        PlanetBuild b = Recipe(ShellOps).Build(S, "Mun");
        Assert.True(b.HasVolume);
        Assert.True(b.Height.IsPlain); // the height stage stays the stock terrain
        Assert.Equal(S.Max, b.MaxHeight);
        CheckBounds(b, 40);
        // surface chunks: a ball around the ground, clear of the shell, is not a volume chunk
        foreach (Double3 p in Points(100, 41, 0))
        {
            Double3 d = p.Normalized;
            Assert.False(b.VolumeNear(d * S.Height(d), 2));
            Assert.True(b.VolumeNear(d * (S.Height(d) - 40), 2));
        }
        Assert.Throws<ShapeException>(() => Recipe(Op("pqs"), Op("shell", "top", "60m", "bottom", "20m", "wavelength", "30m")).Build(S, "Mun"));
        Assert.Throws<ShapeException>(() => Recipe(Op("pqs"), Op("shell", "bottom", "20m", "wavelength", "30m")).Build(S, "Mun"));
        Assert.Throws<ShapeException>(() => Recipe(Op("shell", "top", "1m", "bottom", "2m", "wavelength", "30m")).Build(S, "Mun"));
    }

    [Fact]
    public void ShellCeilingAndFloorAreRoughCrustedAndOrdered()
    {
        PlanetBuild b = Recipe(ShellOps).Build(S, "Mun");
        double cMin = 1e9, cMax = -1e9, fMin = 1e9, fMax = -1e9;
        foreach (Double3 p in Points(300, 42, 0))
        {
            Double3 d = p.Normalized;
            double s = S.Height(d), r = s - 0.01, ceiling, floor;
            while (b.Shape.Evaluate(d * r) > 0) r -= 0.05;
            ceiling = s - r;
            while (b.Shape.Evaluate(d * r) <= 0 && r > s - 100) r -= 0.05;
            floor = s - r;
            Assert.True(ceiling >= 5 - 0.1, "crust " + ceiling);
            Assert.InRange(ceiling, 20 - 6 - 0.1, 20 + 6 + 0.1);
            Assert.InRange(floor, 60 - 10 - 0.1, 60 + 10 + 0.1);
            cMin = Math.Min(cMin, ceiling); cMax = Math.Max(cMax, ceiling); fMin = Math.Min(fMin, floor); fMax = Math.Max(fMax, floor);
        }
        Assert.True(cMax - cMin > 4, "ceiling not flat");
        Assert.True(fMax - fMin > 6, "floor not flat");
        // a deep crust flattens the ceiling to it; a floor above the ceiling leaves rock
        PlanetBuild crusted = Recipe(Op("pqs"), Op("shell", "top", "20m", "bottom", "60m", "amplitude", "6m", "wavelength", "30m", "crust", "30m")).Build(S, "Mun");
        PlanetBuild closed = Recipe(Op("pqs"), Op("shell", "top", "20m", "bottom", "21m", "amplitude", "10m", "wavelength", "30m", "crust", "1m")).Build(S, "Mun");
        int rock = 0;
        foreach (Double3 p in Points(200, 43, 0))
        {
            Double3 d = p.Normalized;
            double s = S.Height(d);
            Assert.True(crusted.Shape.Evaluate(d * (s - 29.9)) > 0);
            if (closed.Shape.Evaluate(d * (s - 20.5)) > 0) rock++;
        }
        Assert.InRange(rock, 1, 199);
    }

    [Fact]
    public void DirectionMapIsSmoothAndMeetsAtFaceEdges()
    {
        // bumps a few texels long, as a planet's
        var map = new DirectionMap(64, 1000, d => (1000 + 100 * Math.Sin(d.X * 13 + 1) * Math.Cos(d.Y * 11) * Math.Sin(d.Z * 12 + 2), 500 + 100 * Math.Sin(d.Y * 14)));
        var rng = new Random(5);
        double Edge(Double3 d) { double[] c = { Math.Abs(d.X), Math.Abs(d.Y), Math.Abs(d.Z) }; Array.Sort(c); return c[2] - c[1]; }
        for (int n = 0; n < 4000; n++)
        {
            // along a great circle, steps a 20th of a texel: neighbouring slopes differ a little, never by a crease (and no jump at a face's edge)
            Double3 a = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized, t = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized;
            if (n % 2 == 0) a = new Double3(Math.Sign(a.X), Math.Sign(a.Y), (rng.NextDouble() - 0.5) * 1.8).Normalized; // on an edge between faces; at the 8 corners, where three meet, the last texel may be off by a hair
            const double h = 0.00125;
            double V(double s) { map.At((a + t * s).Normalized, out double c, out _); return c; }
            double x0 = V(-h), x1 = V(0), x2 = V(h);
            // the grid bends at a face's edge, and the slope with it a little, but the two faces' values meet (a 1e-9 step across changes nothing)
            if (n % 2 == 0) Assert.True(Math.Abs(V(1e-9) - V(-1e-9)) < 1e-3, "jump at " + a.X + " " + a.Y + " " + a.Z);
            else if (Edge(a) > 0.01) Assert.True(Math.Abs(x2 - 2 * x1 + x0) < 0.15, "bend " + (x2 - 2 * x1 + x0) + " at " + a.X + " " + a.Y + " " + a.Z);
            map.Range(a, 0.02, out double lo, out double hi, out double lo2, out double hi2);
            for (int k = 0; k < 8; k++)
            {
                Double3 o = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized;
                map.At((a + o * 0.019).Normalized, out double c, out double f);
                Assert.InRange(c, lo, hi); Assert.InRange(f, lo2, hi2);
            }
        }
    }

    [Fact]
    public void AbsoluteShellCeilingNeverAboveItsAltitude()
    {
        double R = S.Sphere.Radius, ca = Math.Floor(S.Min - R) - 10, fa = ca - 40;
        string M(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture) + "m";
        PlanetBuild b = Recipe(Op("pqs"), Op("shell", "ceilingAltitude", M(ca), "floorAltitude", M(fa), "amplitude", "6m", "floorAmplitude", "10m", "wavelength", "30m")).Build(S, "Mun");
        Assert.True(b.HasVolume);
        double cMin = 1e9, cMax = -1e9, fMin = 1e9, fMax = -1e9;
        foreach (Double3 p in Points(300, 44, 0))
        {
            Double3 d = p.Normalized;
            double r = S.Height(d) - 0.01;
            while (b.Shape.Evaluate(d * r) > 0) r -= 0.05;
            double ceiling = r - R;
            while (b.Shape.Evaluate(d * r) <= 0 && r > R + fa - 50) r -= 0.05;
            double floor = r - R;
            Assert.InRange(ceiling, ca - 6 - 0.2, ca + 0.1); // bumps only go down: thinnest crust exact
            Assert.InRange(floor, fa - 10 - 0.2, fa + 10 + 0.2);
            Assert.True(floor < ceiling);
            cMin = Math.Min(cMin, ceiling); cMax = Math.Max(cMax, ceiling); fMin = Math.Min(fMin, floor); fMax = Math.Max(fMax, floor);
        }
        Assert.True(cMax - cMin > 2, "ceiling not rough");
        Assert.True(fMax - fMin > 4, "floor not rough");
        Assert.Throws<ShapeException>(() => Recipe(Op("pqs"), Op("shell", "ceilingAltitude", M(fa), "floorAltitude", M(ca), "wavelength", "30m")).Build(S, "Mun"));
        Assert.Throws<ShapeException>(() => Recipe(Op("pqs"), Op("shell", "ceilingAltitude", M(ca), "wavelength", "30m")).Build(S, "Mun"));
    }
}
