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
}
