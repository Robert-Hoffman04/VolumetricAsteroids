using System;
using System.Collections.Generic;
using System.Linq;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;

/// <summary>Pieces rebuilt with another neighbour mask reuse cached projections, and must match a build from scratch exactly;
/// the selection's hysteresis must keep touching nodes within one level.</summary>
public class LodReuseTests
{
    private const double R = 600;

    private static DensityField Rock() => new DensityField(Make.Shape(60, 7, Make.Rock), 0.25);

    private static DensityField Planet(out PqsStack s)
    {
        var r = new Random(1); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = r.Next(255);
        for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF];
        var sphere = new PqsSphere { Radius = R, RadiusMin = R - 40, RadiusMax = R + 40, RadiusDelta = 80, MapCoords = true };
        s = new PqsStack(sphere, new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(p, 30, 0.5, 4), 25, true) });
        return new DensityField(PlanetShape.Of(s), 0.5) { Near = PlanetNear.For(s, 0.5 / DensityField.PerVoxel), Height = s.Height, HeightRadius = R };
    }

    private static LodKey Remask(LodKey k, Random rnd)
    {
        int coarser = 0, finer = 0;
        for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
                {
                    if (x == 0 && y == 0 && z == 0) continue;
                    int v = rnd.Next(3);
                    if (v == 1) coarser |= LodKey.Bit(x, y, z); else if (v == 2 && k.Level > 0) finer |= LodKey.Bit(x, y, z);
                }
        return new LodKey(k.Level, k.Coord, coarser, finer);
    }

    private static void Same(LodMesh a, LodMesh b)
    {
        Assert.Equal(a == null, b == null);
        if (a == null) return;
        Assert.Equal(a.Positions, b.Positions); Assert.Equal(a.Normals, b.Normals); Assert.Equal(a.Triangles, b.Triangles);
        Assert.Equal(a.Uv, b.Uv); Assert.Equal(a.Open, b.Open);
    }

    // build each key fresh, and with a cache warmed by the same node under random other masks
    private static int Check(DensityField f, List<LodKey> keys, double low, double high, int seed)
    {
        var rnd = new Random(seed);
        var plain = new LodSurface { Field = f, LowestRadius = low, HighestRadius = high, OriginStep = 0 };
        var cached = new LodSurface { Field = f, LowestRadius = low, HighestRadius = high, OriginStep = 0, Projections = new ProjectionCache() };
        var a = new LodMesher(); var b = new LodMesher();
        long before = LodMesher.Reused;
        int n = 0;
        foreach (LodKey k in keys)
        {
            b.Build(cached, Remask(k, rnd));
            b.Build(cached, k); // and the same mask again: everything from the cache
            Same(a.Build(plain, k), b.Build(cached, k));
            LodKey other = Remask(k, rnd);
            Same(a.Build(plain, other), b.Build(cached, other));
            n++;
        }
        Assert.True(LodMesher.Reused > before);
        return n;
    }

    [Fact]
    public void RoughRockRebuiltWithOtherMasksMatchesFromScratch()
    {
        DensityField f = Rock();
        var keys = new LodTree(f, 90, 2, new[] { new Double3(55, 10, -20) }).Select().Where(k => k.Level > 0).Take(120).ToList();
        Check(f, keys, 8, 12, 3);
        // after a dig the cache is never read for the old tree, and an undo gets the old tree's results back
        EditTree before = f.Edits;
        f.Dig(new DigCapsule(new Double3(50, 5, 3), new Double3(30, 5, 3), 4));
        Check(f, keys, 8, 12, 4);
        f.Edits = before;
        Check(f, keys, 8, 12, 5);
    }

    [Fact]
    public void PlanetRebuiltWithOtherMasksMatchesFromScratch()
    {
        DensityField f = Planet(out PqsStack s);
        var eye = new Double3(0, R + 30, 0);
        var keys = new LodTree(f, s.Max + 2, 2.5, new[] { eye }).Select().Where(k => k.Level > 0).Take(150).ToList();
        Check(f, keys, s.Min, s.Max, 7);
        EditTree before = f.Edits;
        Double3 at = eye.Normalized * s.Height(eye.Normalized);
        f.Dig(new DigCapsule(at, at + new Double3(4, 0, 0), 7));
        Check(f, keys, s.Min, s.Max, 8);
        f.Edits = before;
        Check(f, keys, s.Min, s.Max, 9);
    }

    [Fact]
    public void HeldSplitsKeepTouchingNodesWithinOneLevel()
    {
        DensityField f = Rock();
        var rnd = new Random(11);
        for (int t = 0; t < 12; t++)
        {
            Double3 Eye() => new Double3(rnd.NextDouble() * 160 - 80, rnd.NextDouble() * 160 - 80, rnd.NextDouble() * 160 - 80);
            var prev = new LodTree(f, 90, 2, new[] { Eye() });
            prev.Select();
            var eyes = new[] { Eye() };
            var tree = new LodTree(f, 90, 2, eyes) { Previous = new HashSet<LodCache.Key>(prev.SplitNodes) };
            var keys = tree.Select();
            var again = new LodTree(f, 90, 2, eyes) { Previous = new HashSet<LodCache.Key>(prev.SplitNodes) }.Select();
            Assert.Equal(new HashSet<LodKey>(keys), new HashSet<LodKey>(again));
            foreach (LodKey a in keys)
                foreach (LodKey b in keys.Where(b => b.Level < a.Level - 1))
                {
                    int sz = 1 << (a.Level - b.Level);
                    Assert.True(Apart(a.Coord.X * sz, sz, b.Coord.X) || Apart(a.Coord.Y * sz, sz, b.Coord.Y) || Apart(a.Coord.Z * sz, sz, b.Coord.Z));
                }
        }
        bool Apart(int lo, int size, int c) => c + 1 < lo || c > lo + size;
    }

    [Fact]
    public void SmallMoveBackKeepsTheSelection()
    {
        DensityField f = Rock();
        var a = new Double3(55, 10, -20);
        var first = new LodTree(f, 90, 2, new[] { a });
        var keys = new HashSet<LodKey>(first.Select());
        // step slightly away and back: held splits mean the step away changes no more than without them
        var away = new LodTree(f, 90, 2, new[] { a + new Double3(0.3, 0, 0) }) { Previous = new HashSet<LodCache.Key>(first.SplitNodes) };
        var held = new HashSet<LodKey>(away.Select());
        var plain = new HashSet<LodKey>(new LodTree(f, 90, 2, new[] { a + new Double3(0.3, 0, 0) }).Select());
        Assert.True(keys.Except(held).Count() <= keys.Except(plain).Count());
    }
}
