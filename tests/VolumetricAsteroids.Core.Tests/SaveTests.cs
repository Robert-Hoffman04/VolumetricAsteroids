using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;

public class SaveTests
{
    private static EditTree Edits(DensityField f, IEnumerable<IDigShape> digs)
    {
        foreach (IDigShape d in digs) f.Dig(d);
        return f.Edits;
    }

    internal static void Same(EditTree a, EditTree b)
    {
        var x = new sbyte[4096]; var y = new sbyte[4096];
        using var q = b.All().GetEnumerator();
        foreach (var n in a.All())
        {
            Assert.True(q.MoveNext());
            Assert.Equal((n.Level, n.Coord), (q.Current.Level, q.Current.Coord));
            n.Node.Expand(x); q.Current.Node.Expand(y);
            Assert.Equal(x, y);
        }
        Assert.False(q.MoveNext());
    }

    private static IEnumerable<IDigShape> Scattered(int n, double r = 3, double deep = 12)
    {
        var rng = new Random(5);
        for (int i = 0; i < n; i++)
        {
            var at = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized * (38 - rng.NextDouble() * deep);
            yield return new DigCapsule(at, at, r);
        }
    }

    private static IEnumerable<IDigShape> Tunnel(double from, double length, double r, double step)
    {
        // a drill's path wanders a little
        Double3 At(double t) => new Double3(from - t, 0.7 * Math.Sin(t * 0.21), 1 + 0.5 * Math.Cos(t * 0.13) + 0.3 * t * 0.1);
        for (double t = 0; t < length; t += step) yield return new DigCapsule(At(t), At(t + step), r);
    }

    private static Shape Rock => Make.Shape(40, 7, Make.Rock);

    private static (DensityField, EditTree, byte[]) Dug(int n)
    {
        var f = new DensityField(Rock, 0.5);
        var e = Edits(f, Scattered(n));
        return (f, e, new DigPacker(Rock, 0.5).Pack(e).ToArray());
    }

    [Fact]
    public void Round_trip_gives_the_same_field_and_bytes()
    {
        (DensityField f, var e, byte[] b) = Dug(20);
        var p = new DigPacker(Rock, 0.5);
        var r = p.Unpack(DigFile.FromBytes(b), out bool same);
        Assert.True(same);
        Assert.Equal(b, p.Pack(r).ToArray());
        Same(e, r);
        Assert.Equal(b, new DigPacker(Rock, 0.5).Pack(r).ToArray());
        var g = new DensityField(Rock, 0.5);
        g.Edits = r;
        var x = Make.MeshAll(f, 56); var y = Make.MeshAll(g, 56);
        Assert.Equal(x.Count, y.Count);
        foreach (var m in x) Assert.Equal(m.Value.Hash(), y[m.Key].Hash());
        Assert.Null(new DigPacker(Rock, 0.5).Pack(EditTree.Empty));
    }

    [Fact]
    public void Packing_after_every_dig_gives_the_same_bytes_as_packing_once()
    {
        var f = new DensityField(Rock, 0.5);
        var p = new DigPacker(Rock, 0.5);
        EditTree e = null;
        byte[] b = null;
        foreach (IDigShape d in Tunnel(38, 20, 3, 1))
        {
            e = Edits(f, new[] { d });
            b = p.Pack(e).ToArray();
        }
        Assert.Equal(new DigPacker(Rock, 0.5).Pack(e).ToArray(), b);
        // further digging after loading
        var q = new DigPacker(Rock, 0.5);
        var r = q.Unpack(DigFile.FromBytes(b), out _);
        var g = new DensityField(Rock, 0.5);
        g.Edits = r;
        r = Edits(g, Scattered(3));
        e = Edits(f, Scattered(3));
        Assert.Equal(p.Pack(e).ToArray(), q.Pack(r).ToArray());
    }

    [Fact]
    public void Edits_of_undug_rock_need_no_file()
    {
        var f = new DensityField(Rock, 0.5);
        Assert.Null(new DigPacker(Rock, 0.5).Pack(Edits(f, new[] { new DigCapsule(new Double3(300, 0, 0), new Double3(300, 0, 0), 3) })));
    }

    [Fact]
    public void Another_rock_is_noticed_and_still_dug()
    {
        (_, _, byte[] b) = Dug(5);
        var other = Make.Shape(40, 8, Make.Rock);
        var r = new DigPacker(other, 0.5).Unpack(DigFile.FromBytes(b), out bool same);
        Assert.False(same);
        Same(r, DigFile.FromBytes(b).Edits);
        Assert.Throws<SaveException>(() => new DigPacker(other, 0.25).Unpack(DigFile.FromBytes(b), out _));
    }

    [Fact]
    public void Damage_is_refused_and_never_throws_anything_else()
    {
        (_, _, byte[] b) = Dug(3);
        for (int i = 0; i < b.Length; i++)
        {
            var bad = (byte[])b.Clone();
            bad[i] ^= 0x55;
            Assert.Throws<SaveException>(() => DigFile.FromBytes(bad));
            Assert.Throws<SaveException>(() => DigFile.FromBytes(b.Take(i).ToArray()));
        }
        Assert.Throws<SaveException>(() => DigFile.FromBytes(null));
        Assert.Throws<SaveException>(() => DigFile.FromBytes(b.Concat(new byte[] { 0 }).ToArray()));
        // damage that the checksum doesn't see
        var rng = new Random(1);
        for (int i = 0; i < 300; i++)
        {
            var bad = (byte[])b.Clone();
            bad[rng.Next(24, b.Length)] ^= (byte)rng.Next(1, 256);
            DigFile.FixChecksums(bad);
            try { DigFile.FromBytes(bad); } catch (SaveException) { }
        }
        var newer = (byte[])b.Clone(); newer[3]++;
        Assert.True(Assert.Throws<SaveException>(() => DigFile.FromBytes(newer)).Newer);
    }

    // For comparison only: runs and differences in plain Deflate.
    private static int Deflated(DigFile f)
    {
        var m = new MemoryStream();
        using (var d = new DeflateStream(m, CompressionLevel.Optimal, true))
            foreach (var c in f.Edits.All().Where(c => c.Node.IsLeaf).OrderBy(c => c.Coord.Z).ThenBy(c => c.Coord.Y).ThenBy(c => c.Coord.X))
            {
                var s = new sbyte[4096];
                c.Node.Expand(s);
                for (int i = 0; i < 4096; i++)
                {
                    int g(int q, bool ok) => ok ? s[q] : 127;
                    int x = g(i - 1, (i & 15) > 0), y = g(i - 16, (i & 255) >= 16), xy = g(i - 17, (i & 15) > 0 && (i & 255) >= 16);
                    d.WriteByte((byte)(s[i] - (x + y - xy)));
                }
            }
        return (int)m.Length;
    }

    [Theory]
    [InlineData("tunnel", 15 * 1024)]
    [InlineData("room", 15 * 1024)]
    [InlineData("scattered", 150 * 1024)]
    [InlineData("overlapping", 1024 * 1024)]
    [InlineData("big", 100 * 1024)]
    public void Sizes(string kind, int limit)
    {
        Shape shape = kind == "big" ? Make.Shape(2000, 7, Make.Rock) : Rock;
        double voxel = kind == "big" ? 1 : 0.5;
        var f = new DensityField(shape, voxel);
        double from = kind == "big" ? 1900 : 38;
        var e = Edits(f, kind == "tunnel" ? Tunnel(from, 50, 3, 0.5) : kind == "big" ? Tunnel(from, 200, 4, 1)
            : kind == "room" ? new[] { new DigCapsule(new Double3(3, 0, 0), new Double3(3, 0, 0), 10) }
            : kind == "scattered" ? Scattered(200) : Scattered(5000, 2, 30));
        var p = new DigPacker(shape, voxel);
        new DigPacker(shape, voxel).Pack(e);
        var w = Stopwatch.StartNew();
        byte[] b = p.Pack(e).ToArray();
        double first = w.Elapsed.TotalMilliseconds;
        w.Restart(); p.Pack(e); double again = w.Elapsed.TotalMilliseconds;
        w.Restart(); var d = DigFile.FromBytes(b); double dec = w.Elapsed.TotalMilliseconds;
        w.Restart(); var r = p.Unpack(d, out bool same); double un = w.Elapsed.TotalMilliseconds;
        Console.WriteLine($"SIZE {kind}: {e.Leaves} chunks + {e.Voids} gone, {b.Length} bytes, plain deflate {Deflated(d)}, pack {first:F0} ms, again {again:F0} ms, decode {dec:F0} ms, onto rock {un:F0} ms, memory {e.Bytes / 1024} KB");
        Assert.True(same);
        Same(e, r);
        Assert.True(b.Length <= limit, b.Length.ToString());
    }
}
