using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;
using Xunit.Abstractions;

/// <summary>Replay of the in-game shell check at Vall's scale: a viewpoint in the gap of a subsurface ocean, ~1.4 km under the ground.</summary>
public class ShellLodReplayTests
{
    private const double R = 300000;
    private readonly ITestOutputHelper _out;
    public ShellLodReplayTests(ITestOutputHelper o) { _out = o; }

    private static int[] Perm(int seed)
    {
        var r = new Random(seed); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = r.Next(255);
        for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF];
        return p;
    }

    private void Log(string m) { _out.WriteLine(m); var f = Environment.GetEnvironmentVariable("SHELL_REPLAY_LOG"); if (f != null) System.IO.File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss ") + m + "\n"); }

    // Vall's real stack costs ~20x the one simplex mod per height (in game ~233 ms per coarse node against ~11 ms here before):
    // a main simplex plus small detail layers of the same per-height cost stands in for it
    private static List<PqsMod> Mods()
    {
        var m = new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 3e-5, 0.5, 4), 1500, true) };
        for (int i = 0; i < Detail; i++) m.Add(new PqsSimplexHeight(new PqsSimplex(Perm(10 + i), 1e-3 * (i + 1), 0.5, 4), 1, true));
        return m;
    }
    private const int Detail = 20;

    [Fact]
    public void ShellGapAroundViewpointIsSelectedAndMeshed()
    {
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 500, RadiusMax = R + 3000, RadiusDelta = 3500, MapCoords = true },
            Mods());
        var n = new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "B").Add(new ShapeNode("OP").Add("type", "pqs"))
            .Add(new ShapeNode("OP").Add("type", "tunnels").Add("count", "12").Add("radius", "60-90m"))
            .Add(new ShapeNode("OP").Add("type", "shell").Add("top", "1km").Add("bottom", "4km").Add("amplitude", "200m").Add("floorAmplitude", "400m").Add("wavelength", "3km").Add("octaves", "3").Add("crust", "300m"));
        Log("start"); PlanetBuild b = PlanetRecipe.Parse(n).Build(stack, "B"); Log("built");
        var f = new DensityField(b.Shape, 1) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        Double3 d = new Double3(0.3, 0.9, 0.2).Normalized;
        double g = stack.Height(d);
        double r = g - 1001; while (b.Shape.Evaluate(d * r) > 0) r -= 1; // just under the ceiling
        double ceil = g - r; double r2 = r; while (b.Shape.Evaluate(d * r2) <= 0) r2 -= 1;
        Double3 eye = d * (r - 200); Log("found ceiling");
        Log("ground " + g + " ceiling depth " + ceil + " floor depth " + (g - r2) + " eye depth " + (g - r + 200));
        foreach (double cr in new[] { 8.0, 100, 1000 }) { var hb = stack.Bound(new PqsCone(d, cr / R)); Log("stack bound cone " + cr + " m: " + hb.Lo + ".." + hb.Hi + " height " + g); }
        foreach (int lv in new[] { 0, 2, 4, 6 }) { double s0 = 16 << lv; var gc = d * g; var cc = new ChunkCoord((int)Math.Floor(gc.X / s0), (int)Math.Floor(gc.Y / s0), (int)Math.Floor(gc.Z / s0)); Log("ground node level " + lv + " volume near " + f.HasVolumeNear(lv, cc)); }
        { var bw = Stopwatch.StartNew(); double acc = 0; for (int i = 0; i < 2000; i++) acc += stack.Height((d + new Double3(i * 1e-6, 0, 0)).Normalized); Log("2000 heights " + bw.ElapsedMilliseconds + " ms"); bw.Restart();
          for (int i = 0; i < 2000; i++) acc += b.Shape.Evaluate(eye + new Double3(i * 0.01, 0, 0)); Log("2000 shape evals " + bw.ElapsedMilliseconds + " ms " + acc); }
        { var blk = new SampleBlock(); var cc = f.ChunkAt(eye + d * 200); var bw = Stopwatch.StartNew(); long e0 = RadialGrid.Evaluations;
          for (int k = 0; k < 4; k++) { blk.SetGrid((cc.X + k) * 16, cc.Y * 16, cc.Z * 16, 16, 1); b.Shape.Evaluate(blk); }
          Log("4 chunk blocks " + bw.ElapsedMilliseconds + " ms, grid evals " + (RadialGrid.Evaluations - e0)); }
        // the same point sampled by level 0 and by level 1 (every other level-0 sample) reads the same value around the ceiling:
        // neighbouring levels evaluate one function, so their shared borders meet without cracks
        {
            Double3 at = d * (g - ceil);
            var c1 = new ChunkCoord((int)Math.Floor(at.X / 32), (int)Math.Floor(at.Y / 32), (int)Math.Floor(at.Z / 32));
            int x1 = c1.X * 16 - 1, y1 = c1.Y * 16 - 1, z1 = c1.Z * 16 - 1;
            var r1 = new double[18 * 18 * 18]; var r0 = new double[35 * 35 * 35];
            f.SampleLevel(1, x1, y1, z1, 18, true, new SampleBlock(), r1);
            f.SampleLevel(0, 2 * x1, 2 * y1, 2 * z1, 35, true, new SampleBlock(), r0);
            int near = 0; double worst = 0;
            for (int z = 0; z < 18; z++) for (int y = 0; y < 18; y++) for (int x = 0; x < 18; x++)
            {
                double a = r1[(z * 18 + y) * 18 + x], c = r0[((2 * z) * 35 + 2 * y) * 35 + 2 * x];
                if (Math.Abs(a) > 4 && Math.Abs(c) > 4) continue;
                near++; worst = Math.Max(worst, Math.Abs(a - c));
            }
            Log("level 0/1 shared samples near the ceiling " + near + ", worst difference " + worst);
            Assert.True(near > 0, "no surface in the sampled block");
            Assert.True(worst < 1e-6, "levels disagree near the ceiling by " + worst + " m");
        }
        var surface = new LodSurface { Field = f, LowestRadius = stack.Min, HighestRadius = b.MaxHeight, OriginStep = 1000 };
        foreach (var (floor, coarse, radius) in new[] { (0, 10, 0.0), (0, -1, -1.0) })
        {
            var sw = Stopwatch.StartNew();
            var tree = new LodTree(f, b.MaxHeight, 3, new[] { eye }) { Floor = floor, CoarseFloor = coarse, NearRadius = radius, Parallel = true, TimeLimit = 20000 };
            List<LodKey> keys = tree.Select();
            Log("select coarse " + coarse + ": " + (keys == null ? "null" : keys.Count.ToString()) + " in " + sw.ElapsedMilliseconds + " ms, visits " + tree.Visits);
            Assert.NotNull(keys);
            var near = keys.Where(k => { double s = 16 * (1 << k.Level); var c = new Double3((k.Coord.X + .5) * s, (k.Coord.Y + .5) * s, (k.Coord.Z + .5) * s); return (c - eye).Length < 700 + s; }).OrderBy(k => k.Level).ToList();
            Log("near eye: " + near.Count + " levels " + string.Join(",", near.Select(k => k.Level).Distinct()));
            Log("meshing " + near.Count + " first " + near[0].Level + " " + near[0].Coord.X + "," + near[0].Coord.Y + "," + near[0].Coord.Z);
            { var k0 = near[0]; var bw = Stopwatch.StartNew(); bool ed = f.HasEditsNear(k0.Level, k0.Coord); Log("edits near " + ed + " " + bw.ElapsedMilliseconds);
              var res = new double[18 * 18 * 18]; f.SampleLevel(0, k0.Coord.X * 16 - 1, k0.Coord.Y * 16 - 1, k0.Coord.Z * 16 - 1, 18, ed, new SampleBlock(), res); Log("sampled " + bw.ElapsedMilliseconds + " grid " + RadialGrid.Evaluations); }
            using var timer = new System.Threading.Timer(_ => Log("grid evals " + RadialGrid.Evaluations), null, 5000, 5000);
            var m0 = new LodMesher(); var fw = Stopwatch.StartNew(); m0.Build(surface, near[0]); long first = fw.ElapsedMilliseconds; Log("first node " + first + " ms");
            Assert.True(first < 1000, "first level-0 node near the eye took " + first + " ms");
            var m = new LodMesher(); long n0 = RadialGrid.Evaluations; int tris = 0; double up = double.MaxValue, down = double.MaxValue; sw.Restart();
            foreach (LodKey k in near)
            {
                LodMesh mm = m.Build(surface, k); if (mm == null) continue;
                tris += mm.Triangles.Length / 3;
                for (int i = 0; i < mm.VertexCount; i++)
                {
                    var p = mm.Origin + new Double3(mm.Positions[3 * i], mm.Positions[3 * i + 1], mm.Positions[3 * i + 2]);
                    Double3 q = p - eye; double along = Double3.Dot(q, d), side = (q - d * along).Length;
                    if (side < 60) { if (along > 0) up = Math.Min(up, along); else down = Math.Min(down, -along); }
                }
            }
            Log("meshed tris " + tris + " in " + sw.ElapsedMilliseconds + " ms, grid evals " + (RadialGrid.Evaluations - n0) + ", ceiling up " + up + " floor/sea down " + down);
            Assert.True(up < 400, "no ceiling over the eye");
            Assert.InRange(g - r2, 3000.0, 5000.0); // the floor, ~2.8 km under the eye, is outside the 700 m set
            Assert.True(sw.ElapsedMilliseconds < 20000, "ground around the eye too slow to mesh");
            if (coarse < 0) continue;
            // the whole first request as the game makes it (floor 0, coarse floor 10, radius 0, detail distance 3, 1 m voxels), on ~8 workers
            sw.Restart();
            var byLevel = new System.Collections.Concurrent.ConcurrentDictionary<int, long>();
            var mesher = new System.Threading.ThreadLocal<LodMesher>(() => new LodMesher());
            System.Threading.Tasks.Parallel.ForEach(keys, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 8 }, k =>
            { var kw = Stopwatch.StartNew(); mesher.Value.Build(surface, k); byLevel.AddOrUpdate(k.Level, kw.ElapsedMilliseconds, (_, v) => v + kw.ElapsedMilliseconds); });
            long all = sw.ElapsedMilliseconds;
            Log("all " + keys.Count + " nodes in " + all + " ms on 8 workers; ms by level " + string.Join(" ", byLevel.OrderBy(e => e.Key).Select(e => e.Key + ":" + keys.Count(q => q.Level == e.Key) + "/" + e.Value)));
            // 5.8 s here (was 20 s, ~1000 s in game against the 180 s hold): far under the 60 s ground-ready goal even at in-game cost
            Assert.True(all < 10000, "first request too slow: " + all + " ms");
        }
    }
}
