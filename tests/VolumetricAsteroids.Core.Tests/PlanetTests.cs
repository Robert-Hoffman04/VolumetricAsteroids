using System;
using System.Collections.Generic;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;

public class PlanetTests
{
    private const double R = 200000;
    private static readonly Double3 Here = new Double3(0.3, 0.8, -0.5).Normalized;

    private static int[] Perm(int seed)
    {
        var r = new Random(seed); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = r.Next(255);
        for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF];
        return p;
    }

    private static double[] Vectors()
    {
        var r = new Random(5); var v = new double[1024];
        for (int i = 0; i < 256; i++)
        {
            double x = r.NextDouble() * 2 - 1, y = r.NextDouble() * 2 - 1, z = r.NextDouble() * 2 - 1, l = Math.Sqrt(x * x + y * y + z * z);
            v[i * 4] = x / l; v[i * 4 + 1] = y / l; v[i * 4 + 2] = z / l;
        }
        return v;
    }

    private static double[] Weights(double lac) { var w = new double[30]; double f = 1; for (int i = 0; i < 30; i++) { w[i] = Math.Pow(f, -1); f *= lac; } return w; }

    /// <summary>A stack like a stock body's: height map, absolute simplex, ridged curve, a flattened area and an ocean floor.</summary>
    private static PqsStack Stack()
    {
        var sphere = new PqsSphere { Radius = R, RadiusMin = R - 1000, RadiusMax = R + 9000, RadiusDelta = 10000, MapCoords = true };
        var rng = new Random(3);
        int w = 512, h = 256; var px = new float[w * h];
        for (int i = 0; i < px.Length; i++) px[i] = (float)(0.5 + 0.5 * Math.Sin(i % w * 0.05) * Math.Cos(i / w * 0.07));
        var map = new PqsMap(w, h, 1, px);
        var curve = new PqsCurve(new[] { 0f, 0.5f, 1f }, new[] { 0f, 1f, 0.3f }, new[] { 0f, 2f, -1f }, new[] { 0f, 2f, -1f });
        double[] vec = Vectors();
        var mods = new List<PqsMod>
        {
            new PqsHeightMap(map, 4000, -1000),
            new PqsSimplexHeight(new PqsSimplex(Perm(1), 6, 0.5, 4), 800, true),
            new PqsHeightCurve2(new PqsRidged(vec, 30, 2, 3, 7, PqsNoiseQuality.Standard, Weights(2)), new PqsRidged(vec, 50, 2, 2, 9, PqsNoiseQuality.Low, Weights(2)),
                new PqsSimplex(Perm(2), 4, 0.5, 8), curve, 600, 0, 4000, 1.0 / 4000, sphere.RadiusMin),
            new PqsHeightNoise(new PqsPerlin(vec, 200, 2, 0.5, 4, 11, PqsNoiseQuality.High), 20),
            new PqsFlattenArea(Here, 300 / R, 800 / R, 1600 / R, 500 / R, R + 50, 0, 0, false),
            new PqsFlattenOcean((float)(R - 200)),
        };
        return new PqsStack(sphere, mods);
    }

    private static readonly PqsStack S = Stack();

    [Fact]
    public void FlattenedAreaIsFlat()
    {
        Assert.Equal(R + 50, S.Height(Here), 9);
    }

    [Fact]
    public void BoundsHoldTheField()
    {
        Shape shape = PlanetShape.Of(S);
        var rng = new Random(2);
        for (int i = 0; i < 3000; i++)
        {
            double scale = Math.Pow(10, rng.NextDouble() * 5.5); // 1 m to 300 km spheres
            Double3 dir = (Here + new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5) * (scale / R * 40)).Normalized;
            Double3 c = dir * (S.Height(dir) + (rng.NextDouble() - 0.5) * 2 * scale);
            Interval b = shape.Bound(c, scale);
            for (int k = 0; k < 30; k++)
            {
                var o = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                if (o.Length > 1) continue;
                double v = shape.Evaluate(c + o * scale);
                Assert.True(v >= b.Lo - 1e-6 && v <= b.Hi + 1e-6, "value " + v + " outside " + b.Lo + ".." + b.Hi + " at scale " + scale);
            }
        }
    }

    [Fact]
    public void BoundsAreLocal()
    {
        Shape shape = PlanetShape.Of(S);
        Double3 d = new Double3(-0.6, 0.1, 0.79).Normalized;
        Interval b = shape.Bound(d * S.Height(d), 16);
        foreach (PqsMod m in S.Mods)
        {
            Interval one = m.Bound(new PqsCone(d, 16 / R), new Interval(R, R));
            System.Console.WriteLine(m.Name + " adds " + (one.Hi - one.Lo));
        }
        Assert.True(b.Hi - b.Lo < 0.1 * (S.Max - S.Min), "width " + (b.Hi - b.Lo) + " of " + (S.Max - S.Min));
    }

    [Fact]
    public void CurveHitsItsKeys()
    {
        var c = new PqsCurve(new[] { 0f, 1f, 3f }, new[] { 2f, 5f, -1f }, new[] { 0f, 1f, 0f }, new[] { 0f, 1f, 0f });
        Assert.Equal(2f, c.Evaluate(-1f)); Assert.Equal(5f, c.Evaluate(1f), 4); Assert.Equal(-1f, c.Evaluate(9f));
        Interval r = c.Range(0, 3);
        for (float t = 0; t <= 3; t += 0.01f) { float v = c.Evaluate(t); Assert.True(v >= r.Lo && v <= r.Hi); }
    }

    [Fact]
    public void BigBodiesAreRefused()
    {
        Assert.Null(PlanetShape.Fits(600000, 1));
        Assert.NotNull(PlanetShape.Fits(7e7, 1));
    }
}
