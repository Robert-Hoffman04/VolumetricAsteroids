using System;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;

public class OperationTests
{
    static OperationTests()
    {
        var g = new byte[64 * 32];
        for (int i = 0; i < g.Length; i++) g[i] = (byte)(128 + 100 * Math.Sin(i % 64 * 0.3) * Math.Cos(i / 64 * 0.4));
        HeightMaps.Register("testMap", new HeightMap(64, 32, g));
    }

    public static readonly object[][] Recipes =
    {
        new object[] { new[] { "capsule radius=0.5 length=1 rotation=0,0,40" } },
        new object[] { new[] { "heightmap map=testMap low=0.7 high=1.1" } },
        new object[] { new[] { "sphere", "noise kind=cellular amplitude=0.1 wavelength=0.4 octaves=2" } },
        new object[] { new[] { "sphere", "noise amplitude=0.1 wavelength=0.5 scale=2 rotation=10,0,0" } },
        new object[] { new[] { "ellipsoid size=1,0.8,0.7", "warp amplitude=0.1 wavelength=0.6 octaves=2" } },
        new object[] { new[] { "sphere", "terrace step=0.15 sharpness=0.8" } },
        new object[] { new[] { "sphere", "caves wavelength=0.5 threshold=0.5" } },
        new object[] { new[] { "sphere", "tunnels count=2 radius=0.1-0.15 segments=4" } },
        new object[] { new[] { "sphere", "voids count=3 radius=0.15 depth=0.1" } },
        new object[] { new[] { "sphere", "shell top=0.2 bottom=0.4 amplitude=0.03 floorAmplitude=0.05 wavelength=0.3 crust=0.1" } },
        new object[] { new[] { "sphere", "sphere radius=0.5 offset=1,0,0 combine=intersect blend=0.1", "capsule radius=0.2 combine=subtract blend=0.05" } },
        new object[] { new[] { "sphere radius=0.6", "sphere radius=0.3 offset=1.5,0,0" } }, // a detached piece
        new object[] { new[] { "stock", "warp amplitude=0.05 wavelength=0.5", "caves kind=ridged wavelength=0.6 threshold=0.6", "crater count=3 radius=0.1-0.2 blend=0.02" } },
    };

    private static Shape S(string[] ops, long seed = 3, double radius = 10) => Make.Shape(radius, seed, ops);

    [Theory, MemberData(nameof(Recipes))]
    public void DeterministicAndIndependentOfBlocks(string[] ops)
    {
        Shape a = S(ops), b = S(ops);
        var block = new SampleBlock();
        for (int c = 0; c < 4; c++)
        {
            block.SetGrid(-17 + c * 7, -9 + c * 3, -5 - c * 4, 18, 0.5);
            b.Evaluate(block);
            for (int i = 0; i < block.Count; i += 37)
                Assert.Equal(block.D[i], a.Evaluate(new Double3(block.X[i], block.Y[i], block.Z[i])));
        }
    }

    [Theory, MemberData(nameof(Recipes))]
    public void BoundsAreConservative(string[] ops)
    {
        Shape s = S(ops);
        var rng = new Rng(8);
        for (int i = 0; i < 1500; i++)
        {
            Double3 c = rng.Direction() * rng.Range(0, 20);
            double r = rng.Range(0.1, 6);
            Interval b = s.Bound(c, r);
            for (int k = 0; k < 8; k++)
            {
                double v = s.Evaluate(c + rng.Direction() * rng.Range(0, r));
                Assert.True(v >= b.Lo - 1e-9 && v <= b.Hi + 1e-9, $"{v} outside {b.Lo}..{b.Hi}");
            }
        }
    }

    [Theory, MemberData(nameof(Recipes))]
    public void ResolvedRoundTrip(string[] ops)
    {
        Shape a = S(ops);
        Shape b = ShapeRecipe.Parse(a.Resolved).Build(new ShapeContext { Radius = 10, Seed = 3, Stock = () => Make.Bumpy });
        Assert.Equal(Flat(a.Resolved), Flat(b.Resolved));
        // craters keep their range, drawn again from the seed as before this version
        Assert.DoesNotContain(string.Join(";", a.Resolved.Nodes.Where(o => o.Get("type") != "crater").Select(Flat)).Split(';'), v => v.Contains("-") && !v.StartsWith("rotation") && !v.StartsWith("offset") && !v.Contains("e-"));
        var rng = new Rng(4);
        for (int i = 0; i < 300; i++) { Double3 p = rng.Direction() * rng.Range(0, 15); Assert.Equal(a.Evaluate(p), b.Evaluate(p)); }
    }

    [Theory, MemberData(nameof(Recipes))]
    public void MeshesClosedAndDigsOnlyLower(string[] ops)
    {
        var f = new DensityField(S(ops), 0.5);
        double extent = ShapeExtent.Outer(f.Shape, 10);
        RockMoments before = RockMoments.Of(f.Shape, extent);
        var undug = Make.MeshAll(f, extent + 1);
        Make.AssertClosed(undug.Values);
        // skipped chunks really have no surface
        var nets = new SurfaceNets();
        int n = (int)Math.Ceiling((extent + 1) / f.ChunkSize);
        for (int z = -n; z < n; z++) for (int y = -n; y < n; y++) for (int x = -n; x < n; x++)
            if (!f.MayHaveSurface(new ChunkCoord(x, y, z))) Assert.False(undug.ContainsKey(new ChunkCoord(x, y, z)));
        var s0 = new sbyte[18 * 18 * 18]; var s1 = new sbyte[s0.Length];
        f.Sample(-9, -9, -9, 18, new SampleBlock(), s0);
        f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(12, 3, 1), 2.5));
        f.Sample(-9, -9, -9, 18, new SampleBlock(), s1);
        for (int i = 0; i < s0.Length; i++) Assert.True(s1[i] <= s0[i]);
        Make.AssertClosed(Make.MeshAll(f, extent + 1).Values);
        var volume = new DugVolume(f, extent);
        double share = volume.Remaining(f.Edits);
        Assert.InRange(share, 0.01, 0.999);
        Assert.InRange(Math.Abs(volume.Original.V - before.V) / before.V, 0, 1e-9);
    }

    private static string Flat(ShapeNode n) => string.Join(";", n.Values.Select(v => v.Key + "=" + v.Value)) + "{" + string.Join("|", n.Nodes.Select(Flat)) + "}";

    [Fact]
    public void WorksFromSmallToHuge()
    {
        foreach (double radius in new[] { 3.0, 3000 })
        {
            Shape s = Make.Shape(radius, 2, "sphere", "warp amplitude=0.05 wavelength=0.4", "caves wavelength=0.3", "voids count=2 radius=0.1");
            double e = ShapeExtent.Outer(s, radius);
            Assert.InRange(e, radius * 0.9, radius * 1.3);
        }
    }

    [Fact]
    public void RadiusScaledCountsAndBadInputFail()
    {
        Assert.Equal("5", Make.Shape(50, 1, "sphere", "voids count=0.1r radius=0.05").Resolved.Nodes[1].Get("count"));
        Assert.Contains("at most", Assert.Throws<ShapeException>(() => Make.Shape(10, 1, "sphere", "voids count=5000 radius=0.1")).Message);
        Assert.Contains("first operation", Assert.Throws<ShapeException>(() => Make.Shape(10, 1, "caves wavelength=1")).Message);
        Assert.Contains("too large", Assert.Throws<ShapeException>(() => Make.Shape(10, 1, "sphere radius=1e300")).Message);
        Assert.Contains("sharpness", Assert.Throws<ShapeException>(() => Make.Shape(10, 1, "sphere", "terrace step=0.1 sharpness=2")).Message);
    }

    [Fact]
    public void Atan2MatchesTheMathLibrary()
    {
        var rng = new Rng(1);
        for (int i = 0; i < 20000; i++) { double y = rng.Range(-5, 5), x = rng.Range(-5, 5); Assert.InRange(DeterministicMath.Atan2(y, x) - Math.Atan2(y, x), -1e-12, 1e-12); }
    }
}
