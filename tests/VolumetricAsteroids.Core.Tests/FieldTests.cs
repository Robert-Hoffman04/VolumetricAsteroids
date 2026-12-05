using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VolumetricAsteroids.Core;
using Xunit;

public class FieldTests
{
    private static DensityField Rock(double radius, double voxel, long seed = 42) => new DensityField(Make.Shape(radius, seed, Make.Rock), voxel);

    [Theory]
    [InlineData(3, 0.25)]
    [InlineData(12, 0.5)]
    [InlineData(0.6, 0.25)]   // smaller than one chunk
    [InlineData(0.3, 0.25)]   // about one voxel
    [InlineData(30, 1)]
    public void ClosedAndFacingOut(double radius, double voxel)
    {
        DensityField f = Rock(radius, voxel);
        var all = Make.MeshAll(f, radius * 1.6 + 1);
        Make.AssertClosed(all.Values);
        Assert.True(Make.Volume(all.Values) > 0);
        foreach (ChunkMesh m in all.Values)
            for (int i = 0; i < m.Normals.Length; i += 3)
                Assert.Equal(1, Math.Sqrt(m.Normals[i] * m.Normals[i] + m.Normals[i + 1] * m.Normals[i + 1] + m.Normals[i + 2] * m.Normals[i + 2]), 5);
    }

    [Fact]
    public void SphereIsAccurateAndNormalsPointOut()
    {
        var f = new DensityField(Make.Shape(10, 1, "sphere"), 0.5);
        var all = Make.MeshAll(f, 11);
        double area = Make.Volume(all.Values);
        Assert.InRange(area, 4.0 / 3 * Math.PI * 1000 * 0.99, 4.0 / 3 * Math.PI * 1000 * 1.005);
        foreach (ChunkMesh m in all.Values)
        {
            for (int v = 0; v < m.VertexCount; v++)
            {
                Double3 p = Make.Vertex(m, v);
                Assert.InRange(p.Length, 9.95, 10.05);
                var n = new Double3(m.Normals[3 * v], m.Normals[3 * v + 1], m.Normals[3 * v + 2]);
                Assert.True(Double3.Dot(n, p.Normalized) > 0.99);
            }
            for (int t = 0; t < m.Triangles.Length; t += 3)
            {
                Double3 a = Make.Vertex(m, m.Triangles[t]), b = Make.Vertex(m, m.Triangles[t + 1]), c = Make.Vertex(m, m.Triangles[t + 2]);
                Assert.True(Double3.Dot(Double3.Cross(b - a, c - a), a) > 0);
            }
        }
    }

    [Fact]
    public void CullingNeverLosesSurface()
    {
        DensityField f = Rock(12, 0.5);
        var s = new sbyte[18 * 18 * 18];
        var block = new SampleBlock();
        int culled = 0;
        for (int z = -3; z < 3; z++) for (int y = -3; y < 3; y++) for (int x = -3; x < 3; x++)
        {
            var c = new ChunkCoord(x, y, z);
            if (f.MayHaveSurface(c)) continue;
            culled++;
            f.Sample(x * 16 - 1, y * 16 - 1, z * 16 - 1, 18, block, s);
            Assert.True(s.All(v => v > 0) || s.All(v => v <= 0));
        }
        Assert.True(culled > 20);
    }

    [Fact]
    public void ChunksAreIdenticalInAnyBuildOrderThreadAndInstance()
    {
        DensityField a = Rock(12, 0.5), b = Rock(12, 0.5);
        foreach (DensityField f in new[] { a, b })
        {
            f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(20, 0, 0), 2));
            f.Dig(new DigCapsule(new Double3(0, -8, 0), new Double3(0, 8, 3), 1.5));
        }
        var forward = Make.MeshAll(a, 24);
        var keys = forward.Keys.Reverse().ToList();
        var hashes = new ulong[keys.Count];
        Parallel.For(0, keys.Count, i => hashes[i] = new SurfaceNets().Build(b, keys[i]).Hash());
        for (int i = 0; i < keys.Count; i++) Assert.Equal(forward[keys[i]].Hash(), hashes[i]);
        // rebuilt after its neighbours were built and dropped
        var nets = new SurfaceNets();
        foreach (ChunkCoord c in keys) Assert.Equal(forward[c].Hash(), nets.Build(a, c).Hash());
    }

    [Fact]
    public void RestoreTakesDigsBack()
    {
        DensityField f = Rock(12, 0.5);
        f.Dig(new DigCapsule(new Double3(14, 0, 0), new Double3(6, 0, 0), 2));
        double near = f.Evaluate(new Double3(8, 0, 0)), far = f.Evaluate(new Double3(-11, 0, 0));
        int n = f.EditedChunkCount;
        EditTree before = f.Edits;
        f.Dig(new DigCapsule(new Double3(-14, 0, 0), new Double3(8, 0, 0), 2.5));
        f.Dig(new DigCapsule(new Double3(-14, 0, 0), new Double3(8, 0, 0), 3));
        Assert.True(f.Evaluate(new Double3(-11, 0, 0)) < 0);
        f.Edits = before;
        Assert.Equal(far, f.Evaluate(new Double3(-11, 0, 0)));
        Assert.Equal(near, f.Evaluate(new Double3(8, 0, 0)));
        Assert.Equal(n, f.EditedChunkCount);
    }

    [Fact]
    public void DigOrderDoesNotMatter()
    {
        var digs = Enumerable.Range(0, 6).Select(i => new DigCapsule(new Double3(i * 3 - 8, 0, 0), new Double3(i * 3 - 8, 11, i), 1.2)).ToArray();
        DensityField a = Rock(12, 0.5), b = Rock(12, 0.5);
        foreach (var d in digs) a.Dig(d);
        foreach (var d in digs.Reverse()) b.Dig(d);
        var ma = Make.MeshAll(a, 20); var mb = Make.MeshAll(b, 20);
        Assert.Equal(ma.Count, mb.Count);
        foreach (var k in ma) Assert.Equal(k.Value.Hash(), mb[k.Key].Hash());
    }

    [Fact]
    public void GoldenHash()
    {
        // Same value on every runtime; the dev driver checks it in both games too.
        Assert.Equal(GoldenShape.Expected, GoldenShape.Hash());
    }

    [Fact]
    public void TunnelMakesAClosedConcaveSurface()
    {
        var f = new DensityField(Make.Shape(10, 1, "sphere"), 0.5);
        double before = Make.Volume(Make.MeshAll(f, 13).Values);
        f.Dig(new DigCapsule(new Double3(-14, 0, 0), new Double3(14, 0, 0), 2));
        var all = Make.MeshAll(f, 13);
        Make.AssertClosed(all.Values);
        double removed = before - Make.Volume(all.Values);
        Assert.InRange(removed, Math.PI * 4 * 19 * 0.97, Math.PI * 4 * 20 * 1.02);
        // The chunk in the middle is concave: its normals point at the tunnel's axis.
        ChunkMesh m = all[new ChunkCoord(0, 0, 0)];
        bool concave = false;
        for (int v = 0; v < m.VertexCount; v++)
        {
            Double3 p = Make.Vertex(m, v);
            if (p.X > 6 || p.Length > 8) continue;
            Assert.True(m.Normals[3 * v + 1] * p.Y + m.Normals[3 * v + 2] * p.Z < 0);
            concave = true;
        }
        Assert.True(concave);
        Assert.Equal(0, f.Evaluate(new Double3(0, 2, 0)), 1);
        Assert.True(f.Evaluate(new Double3(0, 0, 0)) < 0);
        Assert.True(f.Evaluate(new Double3(0, 4, 0)) > 0);
    }

    [Fact]
    public void DiggingOnlyLowersAndReportsTheChangedChunks()
    {
        DensityField f = Rock(12, 0.5);
        var before = Make.MeshAll(f, 20);
        ChangedChunks changed = f.Dig(new DigCapsule(new Double3(10, 1, 1), new Double3(13, 1, 1), 2));
        var after = Make.MeshAll(f, 20);
        foreach (ChunkCoord c in before.Keys.Union(after.Keys))
        {
            ulong? a = before.TryGetValue(c, out var x) ? x.Hash() : (ulong?)null, b = after.TryGetValue(c, out var y) ? y.Hash() : (ulong?)null;
            if (a != b) Assert.True(changed.Contains(c));
        }
        Assert.False(changed.IsEmpty);
        Make.AssertClosed(after.Values);
        Assert.True(f.Dig(new DigCapsule(new Double3(10, 1, 1), new Double3(13, 1, 1), 2)).IsEmpty);   // nothing left to lower
        Assert.True(f.Dig(new DigCapsule(new Double3(100, 0, 0), new Double3(110, 0, 0), 2)).IsEmpty); // empty space stores nothing
    }

    [Fact]
    public void EditsAreStoredOnlyWhereTheyAre()
    {
        var f = new DensityField(Make.Shape(5000, 1, "sphere"), 0.5);
        Assert.Equal(0, f.EditedChunkCount);
        f.Dig(new DigCapsule(new Double3(5000, 0, 0), new Double3(4950, 0, 0), 2));
        Assert.InRange(f.EditedChunkCount, 20, 60); // 50 m of tunnel, 8 m chunks
    }

    [Theory]
    [InlineData(3)] [InlineData(5000)] [InlineData(500000)]
    public void NoPrecisionLossFarFromTheCentre(double radius)
    {
        // A flat-ish cut of the surface far out must be as exact as at the centre.
        var f = new DensityField(Make.Shape(radius, 1, "sphere"), 0.25);
        var p = new Double3(radius * 0.6, 0, radius * 0.8);
        var nets = new SurfaceNets();
        ChunkCoord c = f.ChunkAt(p);
        double worst = 0;
        int n = 0;
        for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
        {
            ChunkMesh m = nets.Build(f, new ChunkCoord(c.X + x, c.Y + y, c.Z + z));
            if (m == null) continue;
            for (int i = 0; i < m.Steps.Length; i++) Assert.InRange(m.Local(i), -0.25f, 4.25f);
            for (int v = 0; v < m.VertexCount; v++) { worst = Math.Max(worst, Math.Abs(Make.Vertex(m, v).Length - radius)); n++; }
        }
        Assert.True(n > 50);
        Assert.InRange(worst, 0, 0.02);
    }

    /// <summary>Meshing near one surface point costs the same on a small and a huge asteroid.</summary>
    [Fact]
    public void CostDoesNotGrowWithRadius()
    {
        long Bytes(double radius, out int triangles)
        {
            DensityField f = new DensityField(Make.Shape(radius, 42, "sphere", "noise amplitude=4m wavelength=30m octaves=4"), 0.5);
            f.Dig(new DigCapsule(new Double3(radius + 6, 0, 0), new Double3(radius - 20, 0, 0), 4));
            var nets = new SurfaceNets();
            ChunkCoord c = f.ChunkAt(new Double3(radius, 0, 0));
            nets.Build(f, c);
            long before = GC.GetAllocatedBytesForCurrentThread();
            triangles = 0;
            for (int z = -4; z <= 4; z++) for (int y = -4; y <= 4; y++) for (int x = -4; x <= 4; x++)
            {
                ChunkMesh m = nets.Build(f, new ChunkCoord(c.X + x, c.Y + y, c.Z + z));
                if (m != null) triangles += m.Triangles.Length / 3;
            }
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        long small = Bytes(50, out int ts), large = Bytes(5000, out int tl), huge = Bytes(100000, out int th);
        Assert.True(ts > 1000 && tl > 1000 && th > 1000);
        double perSmall = small / (double)ts, perLarge = large / (double)tl, perHuge = huge / (double)th;
        Assert.InRange(perLarge, perSmall * 0.5, perSmall * 1.5);
        Assert.InRange(perHuge, perSmall * 0.5, perSmall * 1.5);
        Assert.True(large < small * 1.5 && huge < small * 1.5);
    }

    [Fact]
    public void DigOutsideTheEditRangeFailsAndDigsNothing()
    {
        var f = new DensityField(Make.Shape(10, 3, "sphere"), 0.5);
        double edge = f.ChunkSize * (1 << EditTree.MaxLevel);
        f.Dig(new DigCapsule(new Double3(9, 0, 0), new Double3(9, 0, 0), 2));
        EditTree before = f.Edits;
        // wholly beyond the range on one side, which clamping once took as the edge chunks, and no box at all
        foreach (var d in new[] { new DigCapsule(new Double3(edge + 10, 0, 0), new Double3(edge + 1e6, 0, 0), 1),
            new DigCapsule(new Double3(0, -edge - 50, 0), new Double3(0, -edge - 10, 0), 2), new DigCapsule(new Double3(double.NaN, 0, 0), new Double3(0, 0, 0), 1) })
        {
            Assert.False(f.CanDig(d));
            Assert.Throws<ArgumentOutOfRangeException>(() => f.Dig(d));
            Assert.Same(before, f.Edits);
        }
        // partly beyond: only the part within is dug, the same as a dig ending inside the range
        var g = new DensityField(Make.Shape(10, 3, "sphere"), 0.5);
        var part = new DigCapsule(new Double3(0, 0, 0), new Double3(edge + 1e6, 0, 0), 2);
        Assert.True(f.CanDig(part));
        f.Dig(part); g.Dig(new DigCapsule(new Double3(9, 0, 0), new Double3(9, 0, 0), 2)); g.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(40, 0, 0), 2));
        foreach (double x in new[] { 0.0, 5, 9, 9.9 }) Assert.Equal(g.Evaluate(new Double3(x, 0.3, 0.1)), f.Evaluate(new Double3(x, 0.3, 0.1)));
    }
}
