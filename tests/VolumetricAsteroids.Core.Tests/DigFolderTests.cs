using System;
using System.IO;
using VolumetricAsteroids.Core;
using Xunit;

public sealed class DigFolderTests : IDisposable
{
    private readonly string _saves = Path.Combine(Path.GetTempPath(), "va-" + Guid.NewGuid().ToString("N"));
    private readonly DigFolder _f;
    private string Game => Path.Combine(_saves, "my game");
    private string Dir => Path.Combine(Game, DigFolder.Name);
    public DigFolderTests() { Directory.CreateDirectory(Game); _f = DigFolder.Of(_saves, "my game"); }
    public void Dispose() { Directory.Delete(_saves, true); }

    private string Make(uint id, byte b)
    {
        var data = new[] { b };
        string n = DigFolder.NameOf(id, data);
        Assert.True(_f.Write(n, data));
        Assert.False(_f.Write(n, data));
        return n;
    }

    private void Sfs(string path, params string[] names)
    {
        string p = Path.Combine(Game, path);
        Directory.CreateDirectory(Path.GetDirectoryName(p));
        File.WriteAllText(p, "GAME\n{\n" + string.Concat(Array.ConvertAll(names, n => "\tdigs = " + n + "\n")) + "}\n");
    }

    [Fact]
    public void Names_are_safe()
    {
        Assert.True(DigFolder.IsName(DigFolder.NameOf(uint.MaxValue, new byte[0])));
        foreach (string n in new[] { null, "", "../a", "00000000-0000000000000000.vad/..", "00000000-0000000000000000.VAD", "00000000-0000000000000000.vad\n" + "x" }) Assert.False(DigFolder.IsName(n));
        foreach (string s in new[] { null, "", "..", "a/../b", "/a", "a\\..", "C:\\x", " ", "a//b", ". ." }) if (s != ". .") Assert.Null(DigFolder.Of(_saves, s));
        foreach (string s in new[] { "default", "missions/one", "Ünï cödé", "v1.2" }) Assert.NotNull(DigFolder.Of(_saves, s));
    }

    [Fact]
    public void No_files_no_line() { Assert.Null(_f.Clean()); Sfs("persistent.sfs"); Assert.Null(_f.Clean()); Assert.False(Directory.Exists(Dir)); }

    [Fact]
    public void Keeps_what_any_save_names_and_frees_it_later()
    {
        string a = Make(1, 1), b = Make(1, 2), c = Make(2, 3), d = Make(3, 4), old = Make(4, 5);
        Sfs("persistent.sfs", b); Sfs("quicksave.sfs", a.ToUpperInvariant()); Sfs("Backup/persistent 1.sfs", c); Sfs("x/y/z.SFS", d);
        File.WriteAllText(Path.Combine(Dir, "notes.txt"), "mine");
        File.WriteAllText(Path.Combine(Dir, a + ".bak"), "mine");
        File.WriteAllText(Path.Combine(Dir, a + ".tmp"), "ours");
        Directory.CreateDirectory(Path.Combine(Dir, "sub")); File.WriteAllText(Path.Combine(Dir, "sub", old), "not ours");
        Assert.StartsWith("dig files: 4 kept, 2 deleted", _f.Clean());
        Assert.True(_f.Has(a) && _f.Has(b) && _f.Has(c) && _f.Has(d) && !_f.Has(old));
        Assert.True(File.Exists(Path.Combine(Dir, "notes.txt")) && File.Exists(Path.Combine(Dir, a + ".bak")) && File.Exists(Path.Combine(Dir, "sub", old)));
        File.Delete(Path.Combine(Game, "quicksave.sfs"));
        _f.Clean();
        Assert.False(_f.Has(a)); Assert.True(_f.Has(b));
    }

    [Theory]
    [InlineData("")]
    [InlineData("GAME\n{\n\tx = 1\n")]
    [InlineData("rubbish\n}")]
    public void A_damaged_save_keeps_everything(string text)
    {
        string a = Make(1, 1);
        Sfs("persistent.sfs");
        File.WriteAllText(Path.Combine(Game, "quicksave.sfs"), text);
        Assert.StartsWith("kept all 1", _f.Clean());
        Assert.True(_f.Has(a));
    }

    [Fact]
    public void A_locked_save_keeps_everything()
    {
        string a = Make(1, 1);
        Sfs("persistent.sfs");
        using (new FileStream(Path.Combine(Game, "persistent.sfs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.StartsWith("kept all 1", _f.Clean());
        Assert.True(_f.Has(a));
    }

    [Fact]
    public void A_damaged_file_is_replaced_by_the_same_digs()
    {
        string a = Make(1, 1);
        File.WriteAllBytes(Path.Combine(Dir, a), new byte[] { 9, 9 });
        Assert.True(_f.Write(a, new byte[] { 1 }));
        using (var s = _f.Open(a)) Assert.Equal(1, s.ReadByte() + s.Length - 1);
        Assert.Null(_f.Open(DigFolder.NameOf(9, new byte[0])));
    }
}
