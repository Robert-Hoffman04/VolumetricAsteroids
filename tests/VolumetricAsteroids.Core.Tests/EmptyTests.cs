using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;

/// <summary>Dug-out space: the field against a plain array, and what it costs.</summary>
public class EmptyTests
{
    private const int Half = 3, Edge = 2 * Half * 16; // chunks from -3 to 2

    // Every sample, kept plainly.
    private sealed class Dense
    {
        public sbyte[] S = new sbyte[(Edge + 2) * (Edge + 2) * (Edge + 2)];
        public Dense(Shape shape, double voxel) { new DensityField(shape, voxel).Sample(-Half * 16 - 1, -Half * 16 - 1, -Half * 16 - 1, Edge + 2, new SampleBlock(), S); }
        public void Dig(IDigShape d, double voxel)
        {
            for (int z = 0, p = 0; z < Edge + 2; z++) for (int y = 0; y < Edge + 2; y++) for (int x = 0; x < Edge + 2; x++, p++)
                S[p] = Math.Min(S[p], DensityField.Quantise(-d.Evaluate(new Double3((x - Half * 16 - 1) * voxel, (y - Half * 16 - 1) * voxel, (z - Half * 16 - 1) * voxel)), voxel));
        }
        public ChunkMesh Mesh(ChunkCoord c, double voxel)
        {
            var b = new sbyte[18 * 18 * 18];
            for (int z = 0, p = 0; z < 18; z++) for (int y = 0; y < 18; y++) for (int x = 0; x < 18; x++, p++)
                b[p] = S[(((c.Z + Half) * 16 + z) * (Edge + 2) + (c.Y + Half) * 16 + y) * (Edge + 2) + (c.X + Half) * 16 + x];
            return new SurfaceNets().Build(b, c, voxel);
        }
        public Dictionary<ChunkCoord, ulong> Meshes(double voxel)
        {
            var r = new Dictionary<ChunkCoord, ulong>();
            foreach (ChunkCoord c in Chunks()) { ChunkMesh m = Mesh(c, voxel); if (m != null) r[c] = m.Hash(); }
            return r;
        }
    }

    private static IEnumerable<ChunkCoord> Chunks()
    {
        for (int z = -Half; z < Half; z++) for (int y = -Half; y < Half; y++) for (int x = -Half; x < Half; x++) yield return new ChunkCoord(x, y, z);
    }

    private static IDigShape Random(Random r, double voxel, double extent)
    {
        double At() => (r.NextDouble() * 2 - 1) * extent;
        var a = new Double3(At(), At(), At());
        double c = voxel * 16;
        switch (r.Next(7))
        {
            case 0: return new DigCapsule(a, a, voxel * r.NextDouble());                                          // tiny
            case 1: return new DigCapsule(a, new Double3(At(), At(), At()), voxel * (1 + 4 * r.NextDouble()));   // tunnel
            case 2: return new DigCapsule(a, a, extent * (0.3 + 0.6 * r.NextDouble()));                           // huge
            case 3: a = new Double3(Math.Round(At() / c) * c, Math.Round(At() / c) * c, Math.Round(At() / c) * c); // about a corner of chunks
                    return new DigCapsule(a, a, c * r.Next(1, 3));
            case 4: a = new Double3(0, 0, 0); return new DigCapsule(a, a, voxel * (r.Next(1, 4) * 16 + 2));        // ends at node borders
            case 5: return new DigExcept(new DigCapsule(a, a, extent * 0.6), new[] { a + new Double3(voxel * 9, 0, 0), new Double3(At(), At(), At()) }, voxel * 6);
            default: return new DigCapsule(a, a, voxel * (2 + 20 * r.NextDouble()));
        }
    }

    [Fact]
    public void Random_digs_equal_a_plain_array()
    {
        int voids = 0, undone = 0;
        for (int seed = 0; seed < 10; seed++)
        {
            var r = new Random(seed);
            double voxel = 0.5, extent = 22;
            Shape shape = seed % 3 == 0 ? Make.Shape(100, seed, "sphere") : Make.Shape(17, seed, Make.Rock); // all rock, or not
            var f = new DensityField(shape, voxel);
            var dense = new Dense(shape, voxel);
            var digs = new List<IDigShape>();
            var meshes = dense.Meshes(voxel);
            for (int step = 0; step < 7; step++)
            {
                EditTree before = f.Edits;
                var old = (sbyte[])dense.S.Clone();
                IDigShape d = Random(r, voxel, extent);
                ChangedChunks changed = f.Dig(d);
                dense.Dig(d, voxel);
                Compare(f, dense);
                if (!changed.IsEmpty && r.Next(3) == 0)
                {
                    f.Edits = before; dense.S = old; undone++;
                    Compare(f, dense);
                    continue;
                }
                digs.Add(d);
                var now = dense.Meshes(voxel);
                var nets = new SurfaceNets();
                foreach (ChunkCoord c in Chunks())
                {
                    ulong a = meshes.TryGetValue(c, out ulong x) ? x : 0, b = now.TryGetValue(c, out ulong y) ? y : 0;
                    Assert.Equal(b, nets.Build(f, c)?.Hash() ?? 0); // no wall missing, none too many
                    if (a != b) { Assert.True(changed.Contains(c)); Assert.True(changed.Touches(0, c)); for (int l = 1; l < 5; l++) Assert.True(changed.Touches(l, new ChunkCoord(c.X >> l, c.Y >> l, c.Z >> l))); }
                }
                meshes = now;
                Assert.True(f.Dig(d).IsEmpty); // nothing left to do
            }
            // lower detail: where no surface is reported, the samples have none
            var s = new double[18 * 18 * 18];
            for (int l = 1; l < 5; l++)
                for (int z = -2; z < 2; z++) for (int y = -2; y < 2; y++) for (int x = -2; x < 2; x++)
                {
                    if (f.MayHaveSurface(l, new ChunkCoord(x, y, z))) continue;
                    f.SampleLevel(l, x * 16 - 1, y * 16 - 1, z * 16 - 1, 18, true, new SampleBlock(), s);
                    Assert.True(s.All(v => v > 0) || s.All(v => v <= 0));
                }
            // any order, and through a file
            if (f.Edits.IsEmpty) continue;
            voids += (int)f.Edits.Voids;
            var g = new DensityField(shape, voxel);
            foreach (IDigShape d in digs.AsEnumerable().Reverse().Concat(digs)) g.Dig(d);
            SaveTests.Same(f.Edits, g.Edits);
            byte[] bytes = new DigPacker(shape, voxel).Pack(f.Edits).ToArray();
            Assert.Equal(bytes, new DigPacker(shape, voxel).Pack(g.Edits).ToArray());
            var p = new DigPacker(shape, voxel);
            g.Edits = p.Unpack(DigFile.FromBytes(bytes), out bool same);
            Assert.True(same);
            SaveTests.Same(f.Edits, g.Edits);
            Compare(g, dense);
            var extra = new DigCapsule(new Double3(3, 3, 3), new Double3(-9, 5, 8), 3);
            f.Dig(extra); g.Dig(extra);
            Assert.Equal(new DigPacker(shape, voxel).Pack(f.Edits).ToArray(), p.Pack(g.Edits).ToArray());
        }
        Assert.True(voids > 50 && undone > 5);
    }

    private static void Compare(DensityField f, Dense d)
    {
        var s = new sbyte[d.S.Length];
        f.Sample(-Half * 16 - 1, -Half * 16 - 1, -Half * 16 - 1, Edge + 2, new SampleBlock(), s);
        Assert.Equal(d.S, s);
    }

    private static double Ms(Action a) { var w = Stopwatch.StartNew(); a(); return w.Elapsed.TotalMilliseconds; }

    private static (EditTree Edits, int Changed, long Bytes) Report(string name, Shape shape, double voxel, IEnumerable<IDigShape> digs)
    {
        var f = new DensityField(shape, voxel);
        long m0 = GC.GetTotalMemory(true);
        var changed = new ChangedChunks();
        int n = 0;
        double dig = Ms(() => { foreach (IDigShape d in digs) { f.Dig(d, changed); n++; } });
        int parts = changed.Count;
        double touch = Ms(() => changed.Touches(5, new ChunkCoord(0, 0, 0)));
        changed = null;
        long memory = GC.GetTotalMemory(true) - m0;
        double tree = 0; int keys = 0;
        double e = ShapeExtent.Outer(shape, 1000);
        tree = Ms(() => keys = new LodTree(f, e, 2.5, new[] { new Double3(10, 5, 3) }).Select().Count);
        var p = new DigPacker(shape, voxel);
        DigBytes b = null;
        double pack = Ms(() => b = p.Pack(f.Edits));
        double again = Ms(() => p.Pack(f.Edits));
        f.Dig(new DigCapsule(new Double3(5, 0, 0), new Double3(5, 0, 0), 3));
        double small = Ms(() => p.Pack(f.Edits));
        var m = new MemoryStream(); b.WriteTo(m); m.Position = 0;
        DigFile file = null; bool same = false;
        var q = new DigPacker(shape, voxel);
        double read = Ms(() => file = DigFile.Read(m)), on = Ms(() => q.Unpack(file, out same));
        Assert.True(same);
        Assert.Equal(b.Hash, q.Pack(file.Edits).Hash);
        Assert.True(b.Length < 2000000000);
        Console.WriteLine(FormattableString.Invariant($"BIG {name}: {n} digs {dig:F0} ms, changed {parts} (indexed {touch:F0} ms), leaves {f.Edits.Leaves}, gone {f.Edits.Voids:F0}, nodes {f.Edits.Nodes}, memory {memory / 1e6:F1} MB, file {b.Length / 1e6:F2} MB in {b.Parts.Count} parts, largest {b.Parts.Max(x => x.Length)}, pack {pack:F0} ms, again {again:F0}, after a small dig {small:F0}, read {read:F0} ms, check {on:F0} ms, detail tree {keys} nodes {tree:F0} ms"));
        return (f.Edits, parts, b.Length);
    }

    [Fact]
    public void Cost_follows_the_surface_of_a_huge_dig()
    {
        var r = new List<(EditTree, int, long)>();
        foreach (double radius in new[] { 375.0, 750, 1500 })
            r.Add(Report("ball of " + radius, Make.Shape(radius / 0.75, 7, Make.Rock), 1, new[] { new DigCapsule(new Double3(0, 0, 0), new Double3(0, 0, 0), radius) }));
        for (int i = 1; i < r.Count; i++)
        {
            Assert.InRange(r[i].Item1.Leaves / (double)r[i - 1].Item1.Leaves, 3, 4.8);
            Assert.InRange(r[i].Item2 / (double)r[i - 1].Item2, 3, 4.8);
            Assert.InRange(r[i].Item3 / (double)r[i - 1].Item3, 3, 4.8);
        }
    }

    [Fact]
    public void Thousands_of_tunnels()
    {
        var r = new Random(3);
        IEnumerable<IDigShape> Digs()
        {
            for (int i = 0; i < 3000; i++)
            {
                Double3 a = new Double3(r.NextDouble() - 0.5, r.NextDouble() - 0.5, r.NextDouble() - 0.5).Normalized * (400 * r.NextDouble());
                yield return new DigCapsule(a, a + new Double3(r.NextDouble() - 0.5, r.NextDouble() - 0.5, r.NextDouble() - 0.5) * 120, 4);
            }
        }
        Report("3000 tunnels", Make.Shape(500, 7, Make.Rock), 1, Digs());
    }

    [Fact]
    public void An_asteroid_that_is_all_gone_costs_nothing()
    {
        Shape shape = Make.Shape(2000, 7, Make.Rock);
        var o = new Double3(0, 0, 0);
        var r = Report("all gone", shape, 1, new[] { new DigCapsule(o, o, 4000) });
        Assert.True(r.Edits.Leaves == 0 && r.Edits.Nodes < 100000 && r.Bytes < 10000);
        var f = new DensityField(shape, 1) { Edits = r.Edits };
        foreach (double x in new[] { 0, 500.0, 1500, 1900, 2000 }) Assert.True(f.Evaluate(new Double3(x, x * 0.1, 3)) < 0);
        Assert.Empty(new LodTree(f, 2400, 2.5, new[] { o }).Select().Where(k => new LodMesher().Build(new LodSurface { Field = f, LowestRadius = 1500, HighestRadius = 2300 }, k) != null));
        Assert.True(f.Dig(new DigCapsule(o, new Double3(1000, 0, 0), 100)).IsEmpty);
        f.Edits = null;
        f.Dig(new DigCapsule(o, o, 1e12)); // further than places go
        Assert.True(f.Evaluate(o) < 0);
        Assert.True(f.Edits.Nodes < 100);
    }

    [Fact]
    public void Background_packing_gives_way_and_goes_on()
    {
        Shape shape = Make.Shape(400, 7, Make.Rock);
        var f = new DensityField(shape, 1);
        f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(0, 0, 0), 250));
        var p = new DigPacker(shape, 1);
        bool stopped = false;
        var t = new System.Threading.Thread(() => { try { p.Pack(f.Edits, false); } catch (OperationCanceledException) { stopped = true; } });
        t.Start();
        System.Threading.Thread.Sleep(30);
        byte[] b = p.Pack(f.Edits).ToArray();
        t.Join();
        Console.WriteLine("BIG background work stopped: " + stopped);
        Assert.Equal(new DigPacker(shape, 1).Pack(f.Edits).ToArray(), b);
    }
}
