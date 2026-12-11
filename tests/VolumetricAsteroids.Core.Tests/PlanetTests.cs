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

    private static void NearHolds(PqsNoise n, string name)
    {
        // string.GetHashCode differs per process: a fixed seed per name keeps failures reproducible
        int seed = 17;
        foreach (char c in name) seed = seed * 31 + c;
        var rng = new Random(seed);
        double worst = 0;
        for (int i = 0; i < 1500; i++)
        {
            Double3 p = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
            double dist = Math.Pow(10, -7 + rng.NextDouble() * 6.5);
            Interval b = n.Near(p, dist);
            for (int k = 0; k < 20; k++)
            {
                var o = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                if (o.Length > 1 || o.Length < 1e-3) continue;
                if ((k & 1) == 1) o = o.Normalized; // the ball's edge, where a second-order bound is tightest
                Double3 q = p + o * dist;
                double v = n.Value(q);
                worst = Math.Max(worst, Math.Max(b.Lo - v, v - b.Hi));
                Assert.True(v >= b.Lo && v <= b.Hi, name + ": value " + v + " outside " + b.Lo + ".." + b.Hi + " at distance " + dist);
            }
        }
    }

    [Fact]
    public void NoiseNearHolds()
    {
        double[] vec = Vectors();
        NearHolds(new PqsSimplex(Perm(4), 8, 0.6, 30), "simplex");
        NearHolds(new PqsPerlin(vec, 300, 2.1, 0.5, 6, 3, PqsNoiseQuality.High), "perlin");
        NearHolds(new PqsBillow(vec, 100, 2, 0.45, 5, 8, PqsNoiseQuality.Standard), "billow");
        NearHolds(new PqsRidged(vec, 50, 2.2, 6, 5, PqsNoiseQuality.Low, Weights(2.2)), "ridged");
        NearHolds(new PqsRidged(vec, 50, 2.2, 6, 5, PqsNoiseQuality.Standard, Weights(2.2)), "ridged standard");
        NearHolds(new PqsPerlin(vec, 2, 2.0, 0.5, 3, 4, PqsNoiseQuality.Low), "perlin low");
        NearHolds(new PqsBillow(vec, 100, 2, 0.45, 5, 8, PqsNoiseQuality.High), "billow high");
        NearHolds(new PqsPerlin(vec, 3, 2.1, 0.5, 6, 3, PqsNoiseQuality.Standard), "perlin standard");
        NearHolds(new PqsSimplex(Perm(5), 3, 0.5, 2), "simplex low frequency");
        NearHolds(new PqsVoronoi(40, 0.8, 7, true), "voronoi distance");
        NearHolds(new PqsVoronoi(40, 1.3, 9, false), "voronoi cells");
    }

    [Fact]
    public void NoiseNearIsTight()
    {
        // for a small ball, the enclosure is a small part of the full range
        var n = new PqsVoronoi(40, 0.8, 7, true);
        Interval b = n.Near(new Double3(0.3, 0.4, 0.5).Normalized, 1e-4);
        Assert.True(b.Hi - b.Lo < 0.05 * (n.Highest - n.Lowest), "voronoi " + (b.Hi - b.Lo));
        var r = new PqsRidged(Vectors(), 50, 2.2, 6, 5, PqsNoiseQuality.Low, Weights(2.2));
        b = r.Near(new Double3(0.3, 0.4, 0.5).Normalized, 1e-5);
        Assert.True(b.Hi - b.Lo < 0.05 * (r.Highest - r.Lowest), "ridged " + (b.Hi - b.Lo));
    }

    private static PqsStack CraterStack()
    {
        var sphere = new PqsSphere { Radius = R, RadiusMin = R - 3000, RadiusMax = R + 7000, RadiusDelta = 10000, MapCoords = true };
        var crater = new PqsCurve(new[] { -0.9f, -0.4f, 0.2f, 1f }, new[] { -0.6f, -0.2f, 0.4f, 0f }, new[] { 0f, 1.5f, 0f, -0.5f }, new[] { 0f, 1.5f, 0f, -0.5f });
        var jit = new PqsCurve(new[] { -1f, 0f, 1f }, new[] { 0.2f, 1f, 0.1f }, new[] { 0f, 0f, 0f }, new[] { 0f, 0f, 0f });
        var vp = new PqsVertexPlanet
        {
            Continental = new PqsSimplex(Perm(11), 6, 0.6, 2), Ruggedness = new PqsSimplex(Perm(12), 4, 0.5, 12), Smoothing = new PqsSimplex(Perm(13), 3, 0.5, 3),
            SharpnessMap = new PqsSimplex(Perm(14), 3, 0.5, 4), TerrainType = new PqsSimplex(Perm(15), 3, 0.5, 4),
            Sharpness = new PqsRidged(Vectors(), 8, 2, 4, 3, PqsNoiseQuality.Standard, Weights(2)),
            ContinentalPersistance = 0.6, ContinentalDeformity = 1, RuggednessPersistance = 0.5, RuggednessDeformity = 1, SmoothingPersistance = 0.2,
            SharpnessDeformity = 0.6, SharpnessMapDeformity = 0.4, TerrainTypeDeformity = 0.5, Deformity = 5000, ColorDeformity = 5000, OceanLevel = 0.4,
            OceanStep = 0.05, OceanDepth = 0.3, ShapeStart = 0.5, ShapeEnd = 0.5, RidgesMin = 0.2, RidgesMax = 0.8, RidgeBalance = 0.4, Radius = R,
            FractalStart = new double[0], FractalEnd = new double[0], NoiseAmount = new double[0], LerpToNext = new bool[0], BaseColor = new float[0], NoiseColor = new float[0], ColorNoise = new PqsSimplex[0],
        };
        vp.Setup();
        var mods = new List<PqsMod>
        {
            vp,
            new PqsVoronoiCraters(new PqsVoronoi(30, 0.3, 4, true), new PqsSimplex(Perm(5), 4, 0.5, 60), crater, jit, 900, 0.3f, 0.5f, 1f, 0f, 1f, false,
                new[] { 0f, 1f }, new[] { 1f, 1f, 1f, 0f, 0f, 0f }, new[] { 0f, 1f }, new[] { 1f, 1f }, false),
            new PqsVertexVoronoi(new PqsVoronoi(120, 0.5, 9, true), 40),
            new PqsHeightNoise(new PqsBillow(Vectors(), 80, 2, 0.5, 4, 2, PqsNoiseQuality.Standard), 60),
        };
        return new PqsStack(sphere, mods);
    }

    [Fact]
    public void LocalBoundsHoldOnCones()
    {
        foreach (PqsStack st in new[] { S, CraterStack() })
        {
            var rng = new Random(9);
            int outside = 0; double width = 0, range = 0;
            for (int i = 0; i < 1500; i++)
            {
                Double3 c = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
                double ang = Math.Pow(10, -7 + rng.NextDouble() * 6);
                Interval iv = st.Bound(new PqsCone(c, ang));
                double lo = double.MaxValue, hi = double.MinValue;
                Double3 e1 = Double3.Cross(c, new Double3(0.6, 0.8, 0)).Normalized, e2 = Double3.Cross(c, e1);
                for (int k = 0; k < 30; k++)
                {
                    double a = rng.NextDouble() * ang * 0.999, t = rng.NextDouble() * 2 * Math.PI;
                    Double3 d = (c * Math.Cos(a) + (e1 * Math.Cos(t) + e2 * Math.Sin(t)) * Math.Sin(a)).Normalized;
                    double h = st.Height(d);
                    lo = Math.Min(lo, h); hi = Math.Max(hi, h);
                    if (h < iv.Lo - 1e-6 || h > iv.Hi + 1e-6) outside++;
                }
                width += iv.Hi - iv.Lo; range += hi - lo;
            }
            System.Console.WriteLine("cones: bound width / sampled range " + (width / Math.Max(1e-9, range)));
            foreach (double ang in new[] { 1e-6, 1e-5, 1e-4, 1e-3 })
                foreach (PqsMod m in st.Mods)
                {
                    Interval one = m.Bound(new PqsCone(new Double3(0.3, 0.4, 0.5).Normalized, ang), new Interval(R, R));
                    System.Console.WriteLine("  " + ang + " " + m.Name + " adds " + (one.Hi - one.Lo));
                }
            Assert.Equal(0, outside);
        }
    }

    [Fact]
    public void PlanetNearHoldsAndRejects()
    {
        foreach (PqsStack st in new[] { S, CraterStack() })
        {
            var rng = new Random(4);
            int outside = 0, empty = 0, rejected = 0;
            long cones = PlanetNear.Cones;
            for (int i = 0; i < 600; i++)
            {
                Double3 dir = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
                double r = Math.Pow(10, 0.5 + rng.NextDouble() * 2.5);
                Double3 c = dir * (st.Height(dir) + (rng.NextDouble() * 2 - 1) * 4 * r);
                Interval b = PlanetNear.Bound(st, c, r, 0.01);
                bool pos = false, neg = false;
                for (int k = 0; k < 200; k++)
                {
                    var o = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                    if (o.Length > 1) continue;
                    Double3 p = c + o * r;
                    double v = st.Height(p) - p.Length;
                    pos |= v > 0; neg |= v < 0;
                    if (v < b.Lo - 1e-6 || v > b.Hi + 1e-6) outside++;
                }
                if (!(pos && neg)) { empty++; if (!(b.Lo <= 0.01 && b.Hi >= -0.01)) rejected++; }
            }
            System.Console.WriteLine("near: " + rejected + " of " + empty + " sampled-empty balls rejected, " + (PlanetNear.Cones - cones) / 600.0 + " cones a ball");
            Assert.Equal(0, outside);
        }
    }

    private static int IntValue(int x, int y, int z, int seed) { unchecked { int n = (1619 * x + 31337 * y + 6971 * z + 1013 * seed) & 0x7FFFFFFF; n = (n >> 13) ^ n; return (n * (n * n * 60493 + 19990303) + 1376312589) & 0x7FFFFFFF; } }
    private static double VN(int x, int y, int z, int seed) => 1.0 - (double)IntValue(x, y, z, seed) / 1073741824.0;
    private static double VoronoiReference(double f, double disp, int seed, bool dist, double x, double y, double z)
    {
        x *= f; y *= f; z *= f;
        int xi = !(x > 0.0) ? (int)x - 1 : (int)x, yi = !(y > 0.0) ? (int)y - 1 : (int)y, zi = !(z > 0.0) ? (int)z - 1 : (int)z;
        double best = 2147483647.0, cx = 0, cy = 0, cz = 0;
        for (int i = zi - 2; i <= zi + 2; i++) for (int j = yi - 2; j <= yi + 2; j++) for (int k = xi - 2; k <= xi + 2; k++)
        {
            double px = k + VN(k, j, i, seed), py = j + VN(k, j, i, seed + 1), pz = i + VN(k, j, i, seed + 2);
            double d = (px - x) * (px - x) + (py - y) * (py - y) + (pz - z) * (pz - z);
            if (!(d < best)) continue; best = d; cx = px; cy = py; cz = pz;
        }
        double v = dist ? Math.Sqrt((cx - x) * (cx - x) + (cy - y) * (cy - y) + (cz - z) * (cz - z)) * 1.7320508075688772 - 1.0 : 0.0;
        int x2 = !(cx > 0.0) ? (int)cx - 1 : (int)cx, y2 = !(cy > 0.0) ? (int)cy - 1 : (int)cy, z2 = !(cz > 0.0) ? (int)cz - 1 : (int)cz;
        return v + disp * VN(x2, y2, z2, 0);
    }

    [Fact]
    public void VoronoiPruningIsExact()
    {
        var n = new PqsVoronoi(37, 0.7, 5, true);
        var rng = new Random(1);
        for (int i = 0; i < 200000; i++)
        {
            Double3 p = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
            Assert.Equal(VoronoiReference(37, 0.7, 5, true, p.X, p.Y, p.Z), n.Value(p));
        }
    }

    [Fact]
    public void ContactBinaryOblateBoundsEncloseAllDirections()
    {
        double pr = 1.6, sr = 1.25;
        double ps = pr * pr - 1.0, ss = sr * sr - 1.0;
        double pl = pr / (1.0 + ps), sl = -sr / (1.0 + ss);
        var oblate = new PqsOblate(4, 10000.0, 0, 1, 1, 1, pr, sr, ps, ss, pl, sl);
        var stack = new PqsStack(new PqsSphere { Radius = 10000.0, RadiusMin = 10000.0, RadiusMax = 40000.0, RadiusDelta = 30000.0, MapCoords = true }, new PqsMod[] { oblate });

        var rng = new Random(99);
        for (int i = 0; i < 60; i++)
        {
            Double3 ax = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
            double ang = 0.05 + rng.NextDouble() * 0.4;
            Interval iv = stack.Bound(new PqsCone(ax, ang));
            Double3 e1 = Double3.Cross(ax, Math.Abs(ax.X) < 0.6 ? new Double3(1, 0, 0) : new Double3(0, 1, 0)).Normalized;
            Double3 e2 = Double3.Cross(ax, e1);
            for (int k = 0; k < 30; k++)
            {
                double t = rng.NextDouble() * ang * 0.99, phi = rng.NextDouble() * Math.PI * 2;
                Double3 p = (ax * Math.Cos(t) + (e1 * Math.Cos(phi) + e2 * Math.Sin(phi)) * Math.Sin(t)).Normalized;
                double h = stack.Height(p);
                Assert.True(h >= iv.Lo - 1e-6 && h <= iv.Hi + 1e-6, $"h={h} outside [{iv.Lo}, {iv.Hi}]");
            }
        }
    }
}
