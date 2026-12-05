using System;
using System.Collections.Generic;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;

public class LodTests
{
    private static LodSurface Surface(DensityField f) => new LodSurface { Field = f, LowestRadius = 8, HighestRadius = 12 };

    private static List<LodMesh> Meshes(DensityField f, double extent, double factor, params Double3[] eyes)
    {
        var mesher = new LodMesher();
        return new LodTree(f, extent, factor, eyes).Select().Select(k => mesher.Build(Surface(f), k)).Where(m => m != null).ToList();
    }

    private static (long, long, long) Point(LodMesh m, int i) =>
        ((long)Math.Round((m.Origin.X + m.Positions[3 * i]) * 4096), (long)Math.Round((m.Origin.Y + m.Positions[3 * i + 1]) * 4096), (long)Math.Round((m.Origin.Z + m.Positions[3 * i + 2]) * 4096));

    // Edges without exactly one opposite partner, per total.
    private static (int open, int total) Edges(List<LodMesh> meshes)
    {
        var count = new Dictionary<((long, long, long), (long, long, long)), int>();
        foreach (LodMesh m in meshes)
            for (int t = 0; t < m.Triangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    var a = Point(m, m.Triangles[t + k]); var b = Point(m, m.Triangles[t + (k + 1) % 3]);
                    count.TryGetValue((a, b), out int n); count[(a, b)] = n + 1;
                    count.TryGetValue((b, a), out n); count[(b, a)] = n - 1;
                }
        return (count.Values.Count(v => v != 0), count.Count);
    }

    private static DensityField Rock(int size, double voxel) => new DensityField(Make.Shape(size, 7, Make.Rock), voxel);

    [Fact]
    public void FullDetailIsTheCollisionSurface()
    {
        DensityField f = Rock(10, 0.5);
        f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(14, 2, 1), 1.6));
        var nets = new SurfaceNets(); var lod = new LodMesher();
        int seen = 0;
        for (int z = -2; z < 2; z++) for (int y = -2; y < 2; y++) for (int x = -2; x < 2; x++)
        {
            var c = new ChunkCoord(x, y, z);
            ChunkMesh a = nets.Build(f, c);
            LodMesh b = lod.Build(Surface(f), new LodKey(0, c, 0, 0));
            Assert.Equal(a == null, b == null);
            if (a == null) continue;
            seen++;
            string T(Func<int, (double, double, double)> p, int[] t) => string.Join(";", Enumerable.Range(0, t.Length / 3)
                .Select(i => string.Join("|", Enumerable.Range(0, 3).Select(k => p(t[3 * i + k]).ToString()).OrderBy(s => s, StringComparer.Ordinal))).OrderBy(s => s, StringComparer.Ordinal));
            double cs = f.ChunkSize;
            Assert.Equal(T(i => (Math.Round(a.Local(3 * i) + x * cs, 3), Math.Round(a.Local(3 * i + 1) + y * cs, 3), Math.Round(a.Local(3 * i + 2) + z * cs, 3)), a.Triangles),
                T(i => (Math.Round(b.Positions[3 * i], 3), Math.Round(b.Positions[3 * i + 1], 3), Math.Round(b.Positions[3 * i + 2], 3)), b.Triangles));
        }
        Assert.True(seen > 20);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void MixedLevelsAreWatertight(double factor)
    {
        DensityField f = new DensityField(Make.Shape(60, 3, "stock scale=6"), 0.25);
        List<LodMesh> m = Meshes(f, 80, factor, new Double3(70, 5, 3));
        Assert.True(m.Select(x => x.Key.Level).Distinct().Count() >= 3);
        (int open, int total) = Edges(m);
        Assert.True(total > 20000);
        Assert.Equal(0, open);
    }

    [Theory]
    [InlineData(2, 58, 5, 3)]
    [InlineData(3, 58, 5, 3)]
    [InlineData(3, 40, -30, 20)]
    [InlineData(3, -20, 50, -35)]
    public void RoughRockWithATunnelIsWatertight(double factor, double x, double y, double z)
    {
        DensityField f = Rock(60, 0.25);
        f.Dig(new DigCapsule(new Double3(80, 5, 3), new Double3(30, 5, 3), 4));
        List<LodMesh> m = Meshes(f, 90, factor, new Double3(x, y, z));
        (int open, int total) = Edges(m);
        // a feature smaller than a coarse cell used to leave a gap where the finer side saw it and the coarser didn't
        Assert.True(open == 0, open + " of " + total);
    }

    [Fact]
    public void StockShapedRocksAreWatertightFromManyPlaces()
    {
        int open = 0, total = 0;
        foreach (long seed in new long[] { 3, 11, 20014 })
        {
            DensityField f = new DensityField(Make.Shape(35, seed, "stock"), 0.5);
            for (int i = 0; i < 12; i++)
            {
                double a = i * 0.9, h = 36 + i * 4;
                (int o, int t) = Edges(Meshes(f, 45, 3, new Double3(Math.Cos(a) * h, Math.Sin(i * 1.7) * 10, Math.Sin(a) * h)));
                open += o; total += t;
            }
        }
        Assert.True(open == 0, open + " of " + total);
    }

    [Fact]
    public void TouchingNodesDifferByOneLevelAtMost()
    {
        DensityField f = Rock(60, 0.25);
        var keys = new LodTree(f, 90, 2, new[] { new Double3(55, 10, -20), new Double3(-70, 0, 0) }).Select();
        foreach (LodKey a in keys)
            foreach (LodKey b in keys.Where(b => b.Level < a.Level - 1))
            {
                int s = 1 << (a.Level - b.Level);
                bool apart = Apart(a.Coord.X * s, s, b.Coord.X) || Apart(a.Coord.Y * s, s, b.Coord.Y) || Apart(a.Coord.Z * s, s, b.Coord.Z);
                Assert.True(apart);
            }
        bool Apart(int lo, int size, int c) => c + 1 < lo || c > lo + size;
    }

    [Theory]
    [InlineData(3, -1.0, 2.0)] [InlineData(3, 0.0, 3.0)] [InlineData(4, 5.0, 3.0)] [InlineData(3, 12.0, 3.0)] [InlineData(2, 30.0, 4.0)]
    public void CoarseFirstBuildStaysBalancedAndFullNearTheEye(int coarse, double radius, double factor)
    {
        DensityField f = Rock(60, 0.25);
        var eye = new Double3(61, 3, -2);
        var keys = new LodTree(f, 90, factor, new[] { eye, new Double3(-70, 0, 0) }) { CoarseFloor = coarse, NearRadius = radius }.Select();
        var full = new LodTree(f, 90, factor, new[] { eye, new Double3(-70, 0, 0) }).Select();
        Assert.True(keys.Count < full.Count, keys.Count + " of " + full.Count);
        foreach (LodKey a in keys)
            foreach (LodKey b in keys.Where(b => b.Level < a.Level - 1))
            {
                int s = 1 << (a.Level - b.Level);
                Assert.True(Apart(a.Coord.X * s, s, b.Coord.X) || Apart(a.Coord.Y * s, s, b.Coord.Y) || Apart(a.Coord.Z * s, s, b.Coord.Z));
            }
        if (radius >= 0)
        {
            // the node under the eye is as fine as in the full set
            double c = f.ChunkSize;
            var at = new ChunkCoord((int)Math.Floor(eye.X / c), (int)Math.Floor(eye.Y / c), (int)Math.Floor(eye.Z / c));
            Assert.Contains(keys, k => k.Level == 0 && k.Coord.Equals(at) || k.Level == 0 && Math.Abs(k.Coord.X - at.X) <= 1 && Math.Abs(k.Coord.Y - at.Y) <= 1 && Math.Abs(k.Coord.Z - at.Z) <= 1);
        }
        else Assert.DoesNotContain(keys, k => k.Level < coarse);
        bool Apart(int lo, int size, int c) => c + 1 < lo || c > lo + size;
    }

    [Fact]
    public void LowDetailVerticesLieOnTheSurface()
    {
        DensityField f = new DensityField(Make.Shape(60, 3, "sphere", "noise amplitude=0.1 wavelength=0.8"), 0.25);
        double worst = 0;
        foreach (LodMesh m in Meshes(f, 70, 2, new Double3(200, 0, 0)).Where(m => m.Key.Level > 1))
            for (int i = 0; i < m.VertexCount; i++)
                worst = Math.Max(worst, Math.Abs(f.Shape.Evaluate(new Double3(m.Origin.X + m.Positions[3 * i], m.Origin.Y + m.Positions[3 * i + 1], m.Origin.Z + m.Positions[3 * i + 2]))));
        Assert.True(worst < 0.02, worst.ToString());
    }

    [Fact]
    public void CostFollowsTheSurfaceNearby()
    {
        int Count(double r) => new LodTree(new DensityField(Make.Shape(r, 1, "sphere"), 0.5), r + 1, 3, new[] { new Double3(r + 5, 0, 0) }).Select().Count;
        int small = Count(500), huge = Count(8000);
        Assert.True(huge < small * 3.5, small + " -> " + huge);
    }

    [Fact]
    public void FarFromTheCentrePositionsStayPrecise()
    {
        DensityField f = new DensityField(Make.Shape(20000, 1, "sphere"), 0.5);
        var eye = new Double3(20001, 3, 4);
        var mesher = new LodMesher();
        LodKey k = new LodTree(f, 20001, 2, new[] { eye }).Select().First(x => x.Level == 0);
        LodMesh m = mesher.Build(Surface(f), k);
        for (int i = 0; i < m.VertexCount; i++)
        {
            Assert.True(Math.Abs(m.Positions[3 * i]) <= 520);
            Assert.True(Math.Abs(f.Shape.Evaluate(new Double3(m.Origin.X + m.Positions[3 * i], m.Origin.Y + m.Positions[3 * i + 1], m.Origin.Z + m.Positions[3 * i + 2]))) < 0.01);
        }
    }

    [Fact]
    public void ExtentAndHeights()
    {
        Shape s = Make.Shape(10, 1, "stock");
        double outer = ShapeExtent.Outer(s, 10);
        Assert.InRange(outer, Make.Bumpy.Max, Make.Bumpy.Max * 1.3);
        ShapeExtent.Heights(s, outer, 2000, out double lo, out double hi);
        Assert.InRange(lo, Make.Bumpy.Min - 0.1, Make.Bumpy.Min + 0.1);
        Assert.InRange(hi, Make.Bumpy.Max - 0.1, Make.Bumpy.Max + 0.1);
    }
}
