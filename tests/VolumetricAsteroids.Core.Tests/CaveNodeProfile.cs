using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;
using Xunit.Abstractions;

/// <summary>Level-0 nodes inside a Mun-sized body's random tunnels (the cave test's recipe): time per node, shape vs mesher.</summary>
public class CaveNodeProfile
{
    private readonly ITestOutputHelper _out;
    public CaveNodeProfile(ITestOutputHelper o) { _out = o; }
    private const double R = 200000;

    private static int[] Perm(int seed)
    {
        var r = new Random(seed); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = r.Next(255);
        for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF];
        return p;
    }

    [Fact]
    public void TunnelTreeIsExactAndNodeTimed()
    {
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 400, RadiusMax = R + 400, RadiusDelta = 800, MapCoords = true },
            new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 30, 0.5, 4), 300, true) });
        var recipe = new ShapeNode(PlanetRecipe.NodeName).Add("name", "mun-caves").Add("bodies", "Mun")
            .Add(new ShapeNode("OP").Add("type", "pqs"))
            .Add(new ShapeNode("OP").Add("type", "tunnels").Add("count", "100").Add("radius", "20-40m"));
        PlanetBuild b = PlanetRecipe.Parse(recipe).Build(stack, "Mun");
        const double voxel = 1;
        var f = new DensityField(b.Shape, voxel) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        // the first tunnel's mouth (reflection: the capsules are private), 60 m along it
        var ops = (DensityOperation[])typeof(Shape).GetField("_ops", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(b.Shape);
        var all = (Array)typeof(CapsulesOperation).GetField("_all", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(ops[1]);
        object cap = all.GetValue(0); var ct = cap.GetType();
        Double3 ca = (Double3)ct.GetField("A").GetValue(cap), cab = (Double3)ct.GetField("Ab").GetValue(cap);
        Double3 pt = ca + cab.Normalized * 80;
        double best = b.Shape.Evaluate(pt) - b.HeightShape.Evaluate(pt);
        Double3 dir = pt.Normalized;
        // the tree gives exactly what visiting every capsule gives
        var ev = typeof(CapsulesOperation).GetMethod("Evaluate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance, null, new[] { typeof(Double3) }, null);
        var caps = new List<(Double3 a, Double3 ab, double r)>();
        foreach (object o in all) caps.Add(((Double3)ct.GetField("A").GetValue(o), (Double3)ct.GetField("Ab").GetValue(o), (double)ct.GetField("R").GetValue(o)));
        var rnd = new Random(7);
        for (int i = 0; i < 20000; i++)
        {
            Double3 q = i % 2 == 0 ? pt + new Double3(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5) * 400
                : new Double3(rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5, rnd.NextDouble() - 0.5) * (2.2 * R);
            double brute = DensityOperation.Empty;
            foreach (var c in caps)
            {
                Double3 ap = q - c.a; double l = c.ab.LengthSquared;
                if (l > 0) { double t = Double3.Dot(ap, c.ab) / l; ap = ap - c.ab * (t < 0 ? 0 : t > 1 ? 1 : t); }
                brute = Math.Max(brute, c.r - ap.Length);
            }
            Assert.Equal(brute, (double)ev.Invoke(ops[1], new object[] { q }));
        }
        Double3 eye = pt; _out.WriteLine("depth " + (stack.Height(dir) - pt.Length).ToString("F1"));
        _out.WriteLine("eye depth inside tunnel: cave lowers by " + (-best).ToString("F1"));
        var tree = new LodTree(f, stack.Max + 2, 2.5, new[] { eye });
        var keys = tree.Select().Where(k => k.Level == 0).ToList();
        var surface = new LodSurface { Field = f, LowestRadius = stack.Min - 100, HighestRadius = stack.Max, OriginStep = 0 };
        var m = new LodMesher();
        var times = new List<(double ms, LodKey k)>();
        foreach (LodKey k in keys.OrderBy(k => (new Double3(k.Coord.X, k.Coord.Y, k.Coord.Z) * f.ChunkSize - eye).LengthSquared).Take(12))
        {
            m.Build(surface, k); // warm (JIT, the thread's caches are per cell, so a fresh field below)
            f = new DensityField(b.Shape, voxel) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape }; surface.Field = f;
            var w = Stopwatch.StartNew(); LodMesh mm = m.Build(surface, k); w.Stop();
            times.Add((w.Elapsed.TotalMilliseconds, k));
        }
        if (Environment.GetEnvironmentVariable("CAVEPROFILE") == "loop")
            for (var lw = Stopwatch.StartNew(); lw.ElapsedMilliseconds < 40000;) foreach (var t in times) { f = new DensityField(b.Shape, voxel) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape }; surface.Field = f; m.Build(surface, t.k); }
        // timing is reported, not asserted (Debug builds and loaded machines vary)
        foreach (var t in times) _out.WriteLine("node " + t.k.Coord.X + "," + t.k.Coord.Y + "," + t.k.Coord.Z + " " + t.ms.ToString("F1") + " ms");
        // the shape alone over one node's samples
        var blk = new SampleBlock();
        int gx = (int)Math.Floor(eye.X / voxel), gy = (int)Math.Floor(eye.Y / voxel), gz = (int)Math.Floor(eye.Z / voxel);
        var sw = Stopwatch.StartNew();
        blk.SetGrid(gx, gy, gz, 18, voxel); b.Shape.Evaluate(blk);
        sw.Stop();
        _out.WriteLine("shape over 5832 points " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms");
        sw.Restart(); int calls = 0; for (int i = 0; i < 5832; i++) { b.VolumeNear(eye + new Double3(i % 18, 0, 0), 1); calls++; } sw.Stop();
        _out.WriteLine("VolumeNear x5832 " + sw.Elapsed.TotalMilliseconds.ToString("F1") + " ms");
    }

    [Fact]
    public void CoarseNodesTimed()
    {
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 400, RadiusMax = R + 400, RadiusDelta = 800, MapCoords = true },
            new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 30, 0.5, 4), 300, true) });
        var recipe = new ShapeNode(PlanetRecipe.NodeName).Add("name", "mun-caves").Add("bodies", "Mun")
            .Add(new ShapeNode("OP").Add("type", "pqs"))
            .Add(new ShapeNode("OP").Add("type", "tunnels").Add("count", "100").Add("radius", "20-40m"));
        PlanetBuild b = PlanetRecipe.Parse(recipe).Build(stack, "Mun");
        Func<DensityField> make = () => new DensityField(b.Shape, 1) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        var f = make();
        Double3 dir = new Double3(0.3, 0.8, 0.5).Normalized; Double3 eye = dir * (stack.Height(dir) + 2);
        var tree = new LodTree(f, stack.Max + 2, 2.5, new[] { eye });
        var surface = new LodSurface { Field = f, LowestRadius = stack.Min - 100, HighestRadius = stack.Max, OriginStep = 0 };
        var m = new LodMesher();
        var keys = tree.Select().Where(k => k.Level >= 7).ToList();
        foreach (var k in keys.Take(3)) m.Build(surface, k);
        int lev = Environment.GetEnvironmentVariable("CAVELEVEL") is string s ? int.Parse(s) : -1;
        // the tunnels over a coarse node's block (split in parts, each with its own capsules) give exactly what each point alone gives
        var blk = new SampleBlock(); var one = new SampleBlock();
        foreach (var k in keys.Where(k => k.Level >= 9).Take(6))
        {
            blk.SetGrid(k.Coord.X * 16 - 1, k.Coord.Y * 16 - 1, k.Coord.Z * 16 - 1, 18, 1 << k.Level); b.Shape.EvaluateCuts(blk);
            for (int i = 0; i < blk.Count; i += 7) { one.SetPoint(new Double3(blk.X[i], blk.Y[i], blk.Z[i])); b.Shape.EvaluateCuts(one); Assert.Equal(one.D[0], blk.D[i]); }
        }
        var all = Stopwatch.StartNew();
        foreach (var g in keys.GroupBy(k => k.Level).OrderBy(g => g.Key))
        {
            if (lev >= 0 && g.Key != lev) continue;
            f = make(); surface.Field = f;
            var w = Stopwatch.StartNew(); int built = 0;
            foreach (var k in g) if (m.Build(surface, k) != null) built++;
            _out.WriteLine("level " + g.Key + ": " + g.Count() + " nodes, " + built + " meshed, " + w.Elapsed.TotalMilliseconds.ToString("F0") + " ms");
        }
        _out.WriteLine("all " + all.Elapsed.TotalMilliseconds.ToString("F0") + " ms");
    }

    // saturated deep rock may read as dug deep rock in one node's plain boxes and not another's (as before): both full rock
    private static void Same(double u, double v) { if (!(u >= 2 && v >= 2)) Assert.Equal(u, v); }

    [Fact]
    public void CoarseGroundSeamFree()
    {
        // coarse samples read the ground from the direction grid where no tunnel can reach: per aligned box, so a sample shared by
        // two nodes of a level, or taken at the coarser level for a finer node's border, has one value
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 400, RadiusMax = R + 400, RadiusDelta = 800, MapCoords = true },
            new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 30, 0.5, 4), 300, true) });
        var recipe = new ShapeNode(PlanetRecipe.NodeName).Add("name", "mun-caves").Add("bodies", "Mun")
            .Add(new ShapeNode("OP").Add("type", "pqs"))
            .Add(new ShapeNode("OP").Add("type", "tunnels").Add("count", "100").Add("radius", "20-40m"));
        PlanetBuild b = PlanetRecipe.Parse(recipe).Build(stack, "Mun");
        var f = new DensityField(b.Shape, 1) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        Double3 dir = new Double3(0.3, 0.8, 0.5).Normalized; Double3 eye = dir * (stack.Height(dir) + 2);
        var keys = new LodTree(f, stack.Max + 2, 2.5, new[] { eye }).Select().Where(k => k.Level >= 1 && f.HasVolumeNear(k.Level, k.Coord)).Take(60).ToList();
        Assert.NotEmpty(keys);
        int checkedShared = 0, checkedCoarse = 0, gridded = 0;
        var sc = new SampleBlock(); var one = new SampleBlock();
        foreach (var k in keys)
        {
            int l = k.Level, ox = k.Coord.X * 16 - 2, oy = k.Coord.Y * 16 - 2, oz = k.Coord.Z * 16 - 2, n = 21;
            var a = new double[n * n * n]; var exact = new double[n * n * n];
            f.SampleLevel(l, ox, oy, oz, n, true, sc, a, null, new RadialGrid());
            f.SampleLevel(l, ox, oy, oz, n, true, sc, exact, null, null);
            for (int i = 0; i < a.Length; i++) if (a[i] != exact[i]) gridded++;
            // the +x neighbour's block holds the shared face (and the overlap)
            var bb = new double[n * n * n];
            f.SampleLevel(l, ox + 16, oy, oz, n, true, sc, bb, null, new RadialGrid());
            for (int z = 0; z < n; z++) for (int y = 0; y < n; y++) for (int x = 16; x < n; x++)
            { Same(a[(z * n + y) * n + x], bb[(z * n + y) * n + x - 16]); checkedShared++; }
            // the coarser level's samples, as a finer node's border takes them one at a time
            int cx = k.Coord.X * 8 - 1, cy = k.Coord.Y * 8 - 1, cz = k.Coord.Z * 8 - 1, cn = 11;
            var c = new double[cn * cn * cn];
            f.SampleLevel(l + 1, cx, cy, cz, cn, true, sc, c, null, new RadialGrid());
            for (int i = 0; i < c.Length; i += 5)
            {
                int x = i % cn, y = i / cn % cn, z = i / (cn * cn);
                Same(c[i], f.SampleAt(l + 1, cx + x, cy + y, cz + z, true, null, one, new RadialGrid())); checkedCoarse++;
            }
        }
        _out.WriteLine("nodes " + keys.Count + ", shared " + checkedShared + ", coarse " + checkedCoarse + ", grid-ground samples " + gridded);
        Assert.True(gridded > 0);
    }
}
