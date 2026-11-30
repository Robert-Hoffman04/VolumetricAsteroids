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
    private static Dictionary<ChunkCoord, sbyte[]> Edits(DensityField f, IEnumerable<IDigShape> digs)
    {
        var r = new Dictionary<ChunkCoord, sbyte[]>();
        foreach (IDigShape d in digs) foreach (var c in f.Dig(d)) if (f.Edited(c) is sbyte[] e) r[c] = e;
        return r;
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

    private static (DensityField, Dictionary<ChunkCoord, sbyte[]>, byte[]) Dug(int n)
    {
        var f = new DensityField(Rock, 0.5);
        var e = Edits(f, Scattered(n));
        return (f, e, new DigPacker(Rock, 0.5).Pack(e));
    }

    [Fact]
    public void Round_trip_gives_the_same_field_and_bytes()
    {
        (DensityField f, var e, byte[] b) = Dug(20);
        var p = new DigPacker(Rock, 0.5);
        var r = p.Unpack(DigFile.FromBytes(b), out bool same);
        Assert.True(same);
        Assert.Equal(b, p.Pack(r));
        Assert.Equal(b, new DigPacker(Rock, 0.5).Pack(r.Reverse()));
        var g = new DensityField(Rock, 0.5);
        g.Load(r);
        var x = Make.MeshAll(f, 56); var y = Make.MeshAll(g, 56);
        Assert.Equal(x.Count, y.Count);
        foreach (var m in x) Assert.Equal(m.Value.Hash(), y[m.Key].Hash());
        foreach (var c in r) Assert.Equal(e[c.Key], c.Value);
        Assert.Null(new DigPacker(Rock, 0.5).Pack(new Dictionary<ChunkCoord, sbyte[]>()));
    }

    [Fact]
    public void Packing_after_every_dig_gives_the_same_bytes_as_packing_once()
    {
        var f = new DensityField(Rock, 0.5);
        var p = new DigPacker(Rock, 0.5);
        var e = new Dictionary<ChunkCoord, sbyte[]>();
        byte[] b = null;
        foreach (IDigShape d in Tunnel(38, 20, 3, 1))
        {
            foreach (var c in Edits(f, new[] { d })) e[c.Key] = c.Value;
            b = p.Pack(e);
        }
        Assert.Equal(new DigPacker(Rock, 0.5).Pack(e), b);
        // further digging after loading
        var q = new DigPacker(Rock, 0.5);
        var r = q.Unpack(DigFile.FromBytes(b), out _);
        var g = new DensityField(Rock, 0.5);
        g.Load(r);
        foreach (var c in Edits(g, Scattered(3))) r[c.Key] = c.Value;
        foreach (var c in Edits(f, Scattered(3))) e[c.Key] = c.Value;
        Assert.Equal(p.Pack(e), q.Pack(r));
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
        foreach (var c in DigFile.FromBytes(b).Chunks) for (int i = 0; i < 4096; i++) Assert.True(r[c.Key][i] <= c.Value[i]);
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
            uint crc = DigFile.Crc(bad, 8);
            for (int k = 0; k < 4; k++) bad[4 + k] = (byte)(crc >> 8 * k);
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
            foreach (var c in f.Chunks.OrderBy(c => c.Key.Z).ThenBy(c => c.Key.Y).ThenBy(c => c.Key.X))
                for (int i = 0; i < 4096; i++)
                {
                    sbyte[] s = c.Value;
                    int g(int q, bool ok) => ok ? s[q] : 127;
                    int x = g(i - 1, (i & 15) > 0), y = g(i - 16, (i & 255) >= 16), xy = g(i - 17, (i & 15) > 0 && (i & 255) >= 16);
                    d.WriteByte((byte)(s[i] - (x + y - xy)));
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
        byte[] b = p.Pack(e);
        double first = w.Elapsed.TotalMilliseconds;
        w.Restart(); p.Pack(e); double again = w.Elapsed.TotalMilliseconds;
        w.Restart(); var d = DigFile.FromBytes(b); double dec = w.Elapsed.TotalMilliseconds;
        w.Restart(); var r = p.Unpack(d, out bool same); double un = w.Elapsed.TotalMilliseconds;
        Console.WriteLine($"SIZE {kind}: {e.Count} chunks, {d.Chunks.Values.Sum(c => c.Count(v => v < 127 && v > -127))} values, {b.Length} bytes, plain deflate {Deflated(d)}, pack {first:F0} ms, again {again:F0} ms, decode {dec:F0} ms, onto rock {un:F0} ms, chunk memory {e.Count * 4} KB, packer {e.Count * 600 / 1024} KB");
        Assert.True(same);
        foreach (var c in r) Assert.Equal(e[c.Key], c.Value);
        Assert.True(b.Length <= limit, b.Length.ToString());
    }
}
