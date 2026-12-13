using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;


/// <summary>
/// Replays the cave mouth the in-game cave test dumped (devdriver PlanetCaveTest, Data/mouth-dump.txt.gz, the height grid and recipe lines of a dump): the Mun's ground there
/// (a 0.25 m tangent grid of the height stage), the resolved recipe and the voxel size, meshed as the game meshes it.
/// </summary>
public class MouthReplayTests
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // the dumped ground: bilinear over the tangent grid, along each direction
    private sealed class DumpedGround : PqsMod
    {
        public Double3 Mouth, Ax, Ay; public double[,] H = new double[0, 0]; public double Lo, Hi;
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height = At(v.Dir);
        public double At(Double3 d)
        {
            Double3 up = Mouth.Normalized;
            if (!(Double3.Dot(d, up) > 0.5)) return Lo;
            Double3 q = d * (Mouth.Length / Double3.Dot(d, up)) - Mouth;
            int n = Math.Min(H.GetLength(0), H.GetLength(1));
            double u = Math.Max(0, Math.Min(n - 1.000001, Double3.Dot(q, Ax) / 0.25 + 160)), w = Math.Max(0, Math.Min(n - 1.000001, Double3.Dot(q, Ay) / 0.25 + 160));
            int i = (int)u, j = (int)w; double fu = u - i, fw = w - j;
            double a = H[j, i] + (H[j, i + 1] - H[j, i]) * fu, b = H[j + 1, i] + (H[j + 1, i + 1] - H[j + 1, i]) * fu;
            return a + (b - a) * fw;
        }
        public override Interval Bound(PqsCone c, Interval h) => new Interval(Lo, Hi);
    }

    private static ShapeNode ReadNode(string[] lines, ref int k)
    {
        var n = new ShapeNode(lines[k].Trim().Substring(5)); k++;
        for (; lines[k].Trim() != "end"; k++)
        {
            string l = lines[k].Trim();
            if (l.StartsWith("node ")) n.Add(ReadNode(lines, ref k));
            else { int e = l.IndexOf(" = ", StringComparison.Ordinal); n.Add(l.Substring(0, e), l.Substring(e + 3)); }
        }
        return n;
    }

    private static (DensityField F, Double3 Mouth, Double3 Up, DumpedGround G, PlanetBuild B) Load()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Data", "mouth-dump.txt.gz");
        string[] lines;
        using (var z = new System.IO.Compression.GZipStream(File.OpenRead(path), System.IO.Compression.CompressionMode.Decompress))
        using (var r = new StreamReader(z)) lines = r.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        string[] w = lines[0].Split(' ');
        var mouth = new Double3(double.Parse(w[1], Inv), double.Parse(w[2], Inv), double.Parse(w[3], Inv));
        double voxel = double.Parse(w[5], Inv);
        int k = 1; ShapeNode recipe = ReadNode(lines, ref k); k++;
        string[] fr = lines[k].Split(' '); k++;
        var g = new DumpedGround { Mouth = mouth, Ax = new Double3(double.Parse(fr[1], Inv), double.Parse(fr[2], Inv), double.Parse(fr[3], Inv)), Ay = new Double3(double.Parse(fr[4], Inv), double.Parse(fr[5], Inv), double.Parse(fr[6], Inv)) };
        var rows = new List<double[]>();
        for (; k < lines.Length && lines[k].StartsWith("h "); k++) rows.Add(lines[k].Substring(2).Split(' ').Select(x => double.Parse(x, Inv)).ToArray());
        g.H = new double[rows.Count, rows[0].Length];
        for (int j = 0; j < rows.Count; j++) for (int i = 0; i < rows[j].Length; i++) g.H[j, i] = rows[j][i];
        g.Lo = rows.SelectMany(r => r).Min(); g.Hi = rows.SelectMany(r => r).Max();
        double rad = mouth.Length;
        var stack = new PqsStack(new PqsSphere { Radius = rad, RadiusMin = g.Lo, RadiusMax = g.Hi, RadiusDelta = g.Hi - g.Lo, MapCoords = true }, new List<PqsMod> { g });
        PlanetBuild b = PlanetRecipe.Parse(recipe).Build(stack, "Mun");
        var f = new DensityField(b.Shape, voxel) { Height = stack.Height, HeightRadius = rad, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        return (f, mouth, mouth.Normalized, g, b);
    }

    // The cave mouth must mesh exactly as a dig of the same spheres into the bare ground: the dug rim is clean in game, the old
    // cave rim was sawtoothed (runs/20261212-162734-stock/volasteroids-cave-mouth.png). Judged against the dug rim, not the exact
    // crease: the dug path does not put vertices on the crease either.
    [Theory]
    [InlineData(30)]
    [InlineData(10)]
    public void ReplayedMouthRimMatchesDugRim(double eye)
    {
        var (f, mouth, up, g, b) = Load();
        var spheres = b.Resolved.Nodes.Where(n => n.Get("type") == "sphere").Select(n =>
        { string[] o = n.Get("offset").Split(','); return (C: new Double3(double.Parse(o[0].Trim().TrimEnd('m'), Inv), double.Parse(o[1].Trim().TrimEnd('m'), Inv), double.Parse(o[2].Trim().TrimEnd('m'), Inv)), R: double.Parse(n.Get("radius").TrimEnd('m'), Inv)); }).ToList();
        var fd = new DensityField(b.HeightShape, f.VoxelSize) { Height = f.Height, HeightRadius = f.HeightRadius };
        foreach (var c in spheres) fd.Dig(new DigCapsule(c.C, c.C, c.R));
        List<Double3> Near(DensityField field)
        {
            var surface = new LodSurface { Field = field, LowestRadius = g.Lo - 60, HighestRadius = g.Hi + 2, OriginStep = 1000 };
            var m = new LodMesher(); var list = new List<Double3>();
            foreach (LodKey key in new LodTree(field, g.Hi + 4, 2.5, new[] { mouth + up * eye }).Select())
            {
                LodMesh mm = m.Build(surface, key); if (mm == null || key.Level != 0) continue;
                for (int i = 0; i < mm.VertexCount; i++)
                {
                    Double3 p = mm.Origin + new Double3(mm.Positions[3 * i], mm.Positions[3 * i + 1], mm.Positions[3 * i + 2]);
                    if ((p - mouth).Length < 25) list.Add(p);
                }
            }
            return list;
        }
        List<Double3> a = Near(f), d = Near(fd);
        double worst = 0;
        foreach (Double3 p in a) worst = Math.Max(worst, d.Min(q => (p - q).Length));
        foreach (Double3 p in d) worst = Math.Max(worst, a.Min(q => (p - q).Length));
        Assert.True(a.Count > 20, "cave vertices " + a.Count);
        Assert.True(worst < f.VoxelSize * 0.1, "worst cave/dug vertex apart " + worst.ToString("F3") + " m (cave " + a.Count + ", dug " + d.Count + ")");
    }
}
