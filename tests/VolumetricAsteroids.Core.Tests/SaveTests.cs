using System;
using System.Diagnostics;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;
using Xunit.Abstractions;

public class SaveTests
{
    private readonly ITestOutputHelper _out;
    public SaveTests(ITestOutputHelper o) { _out = o; }

    private static (DensityField, AsteroidSave) Dug(int digs, double radius = 3)
    {
        Shape shape = Make.Shape(40, 7, Make.Rock);
        var f = new DensityField(shape, 0.5);
        var s = new AsteroidSave { VoxelSize = 0.5, Radius = 40, Recipe = shape.Resolved };
        var rng = new Random(5);
        for (int i = 0; i < digs; i++)
        {
            var at = new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5).Normalized * (38 - rng.NextDouble() * 12);
            foreach (var c in f.Dig(new DigCapsule(at, at, radius))) if (f.Edited(c) is sbyte[] e) s.Chunks[c] = e;
        }
        return (f, s);
    }

    [Fact]
    public void Round_trip_gives_the_same_field_and_text()
    {
        (DensityField f, AsteroidSave s) = Dug(20);
        s.Heights = Make.Bumpy;
        string text = s.ToText();
        Assert.Matches("^[A-Za-z0-9_-]+$", text);
        AsteroidSave r = AsteroidSave.FromText(text);
        Assert.Equal(text, r.ToText());
        Assert.Equal(s.Hash(), r.Hash());
        Assert.Equal(f.EditedChunkCount, r.Chunks.Count);
        foreach (var c in s.Chunks) Assert.Equal(c.Value, r.Chunks[c.Key]);
        var d = new Double3(0.3, -0.7, 0.2);
        Assert.Equal(Make.Bumpy.Sample(d), r.Heights.Sample(d));
        Assert.Equal(Make.Bumpy.MaxSlope, r.Heights.MaxSlope);
        var g = new DensityField(ShapeRecipe.Parse(r.Recipe).Build(new ShapeContext { Radius = r.Radius, Seed = 7 }), r.VoxelSize);
        g.Load(r.Chunks);
        var a = Make.MeshAll(f, 56); var b = Make.MeshAll(g, 56);
        Assert.Equal(a.Count, b.Count);
        foreach (var m in a) Assert.Equal(m.Value.Hash(), b[m.Key].Hash());
        Assert.True(g.HasEditsNear(3, new ChunkCoord(0, 0, 0)));
    }

    [Fact]
    public void Text_does_not_depend_on_the_order_of_chunks()
    {
        (_, AsteroidSave s) = Dug(10);
        string text = s.ToText();
        s.Chunks = s.Chunks.Reverse().ToDictionary(c => c.Key, c => c.Value);
        Assert.Equal(text, s.ToText());
    }

    [Fact]
    public void Damaged_text_is_refused_and_never_throws_anything_else()
    {
        (_, AsteroidSave s) = Dug(3);
        string text = s.ToText();
        for (int i = 0; i < 400; i++)
        {
            int at = (int)((long)i * text.Length / 400);
            string bad = text.Substring(0, at) + (text[at] == 'A' ? 'B' : 'A') + text.Substring(at + 1);
            // a change in padding bits may decode to the same data
            try { Assert.Equal(s.Hash(), AsteroidSave.FromText(bad).Hash()); } catch (SaveException) { }
            Assert.Throws<SaveException>(() => AsteroidSave.FromText(text.Substring(0, at)));
        }
        foreach (string t in new[] { null, "", "x", "!!!", "AAAA", "a//b", text + "=" }) Assert.Throws<SaveException>(() => AsteroidSave.FromText(t));
    }

    [Fact]
    public void Newer_versions_are_told_apart()
    {
        string text = Dug(1).Item2.ToText();
        byte[] raw = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));
        raw[2] = AsteroidSave.Version + 1;
        string newer = Convert.ToBase64String(raw).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.True(Assert.Throws<SaveException>(() => AsteroidSave.FromText(newer)).Newer);
    }

    [Fact]
    public void Cache_gives_the_same_text_and_packs_only_what_changed()
    {
        (DensityField f, AsteroidSave s) = Dug(20);
        s.Heights = Make.Bumpy;
        var cache = new AsteroidSave.PackCache();
        string first = s.ToText(cache);
        Assert.Equal(s.ToText(), first);
        Assert.Equal(s.Chunks.Count, cache.Packed);
        Assert.Equal(first, s.ToText(cache));
        Assert.Equal(s.Chunks.Count, cache.Packed);
        int n = 0;
        foreach (var c in f.Dig(new DigCapsule(new Double3(0, 0, 30), new Double3(0, 0, 30), 3))) if (f.Edited(c) is sbyte[] e && (!s.Chunks.TryGetValue(c, out var was) || was != e)) { s.Chunks[c] = e; n++; }
        int before = cache.Packed;
        string second = s.ToText(cache);
        Assert.NotEqual(first, second);
        Assert.Equal(s.ToText(), second);
        Assert.Equal(before + n, cache.Packed);
        // a loaded one starts with its packed chunks
        var loaded = new AsteroidSave.PackCache();
        Assert.Equal(second, AsteroidSave.FromText(second, loaded).ToText(loaded));
        Assert.Equal(0, loaded.Packed);
        // samples in another array are packed again
        var key = s.Chunks.Keys.First();
        s.Chunks[key] = (sbyte[])s.Chunks[key].Clone();
        s.Chunks[key][0] ^= 1;
        Assert.Equal(s.ToText(), s.ToText(loaded));
    }

    [Fact]
    public void Format_1_still_loads()
    {
        (_, AsteroidSave s) = Dug(5);
        s.Heights = Make.Bumpy;
        var content = (byte[])typeof(AsteroidSave).GetMethod("Content", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Invoke(s, null);
        uint crc = (uint)typeof(AsteroidSave).GetMethod("Crc", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { content, 0 });
        var m = new System.IO.MemoryStream();
        m.Write(new byte[] { (byte)'V', (byte)'A', 1 }); m.Write(BitConverter.GetBytes(crc));
        using (var d = new System.IO.Compression.DeflateStream(m, System.IO.Compression.CompressionMode.Compress, true)) d.Write(content);
        string text = Convert.ToBase64String(m.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(s.Hash(), AsteroidSave.FromText(text).Hash());
    }

    [Theory]
    [InlineData(1, 3, 12000)]
    [InlineData(50, 3, 300000)]
    [InlineData(500, 3, AsteroidSave.Budget)]
    [InlineData(200, 10, AsteroidSave.Budget)]
    public void Sizes(int digs, double radius, int limit)
    {
        (_, AsteroidSave s) = Dug(digs, radius);
        s.ToText();
        var w = Stopwatch.StartNew();
        string t = s.ToText();
        double enc = w.Elapsed.TotalMilliseconds;
        var cache = new AsteroidSave.PackCache();
        s.ToText(cache);
        w.Restart(); s.ToText(cache);
        Console.WriteLine($"cached {w.Elapsed.TotalMilliseconds:F1} ms");
        w.Restart(); AsteroidSave.FromText(t);
        Console.WriteLine($"SIZE {digs} digs of {radius} m: {s.Chunks.Count} chunks, {t.Length} characters, write {enc:F1} ms, read {w.Elapsed.TotalMilliseconds:F1} ms");
        Assert.True(t.Length < limit, t.Length.ToString());
    }
}
