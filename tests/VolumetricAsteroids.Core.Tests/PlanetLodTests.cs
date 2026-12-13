using System;
using System.Collections.Generic;
using System.Linq;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Xunit;

/// <summary>A small planet meshed from its direction grids: watertight across levels and digs, vertices on the surface.</summary>
public class PlanetLodTests
{
    private const double R = 600;

    private static int[] Perm(int seed)
    {
        var r = new Random(seed); var p = new int[512];
        for (int i = 0; i < 256; i++) p[i] = r.Next(255);
        for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF];
        return p;
    }

    private static PqsStack Stack()
    {
        var sphere = new PqsSphere { Radius = R, RadiusMin = R - 40, RadiusMax = R + 40, RadiusDelta = 80, MapCoords = true };
        return new PqsStack(sphere, new List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 30, 0.5, 4), 25, true) });
    }

    private static DensityField Field(PqsStack s) =>
        new DensityField(PlanetShape.Of(s), 0.5) { Near = PlanetNear.For(s, 0.5 / DensityField.PerVoxel), Height = s.Height, HeightRadius = R };

    private static List<LodMesh> Meshes(DensityField f, PqsStack s, Double3 eye, out LodMesher mesher)
    {
        var m = new LodMesher();
        mesher = m;
        var surface = new LodSurface { Field = f, LowestRadius = s.Min, HighestRadius = s.Max, OriginStep = 0 };
        return new LodTree(f, s.Max + 2, 2.5, new[] { eye }).Select().Select(k => m.Build(surface, k)).Where(x => x != null).ToList();
    }

    private static (long, long, long) Point(LodMesh m, int i) =>
        ((long)Math.Round((m.Origin.X + m.Positions[3 * i]) * 4096), (long)Math.Round((m.Origin.Y + m.Positions[3 * i + 1]) * 4096), (long)Math.Round((m.Origin.Z + m.Positions[3 * i + 2]) * 4096));

    private static int Open(List<LodMesh> meshes)
    {
        var count = new Dictionary<((long, long, long), (long, long, long)), int>();
        foreach (LodMesh m in meshes)
            for (int t = 0; t < m.Triangles.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    var a = Point(m, m.Triangles[t + k]); var b = Point(m, m.Triangles[t + (k + 1) % 3]);
                    count.TryGetValue((a, b), out int n); count[(a, b)] = n + 1;
                    count.TryGetValue((b, a), out n); count[(b, a)] = n - 1;
                }
        return count.Values.Count(v => v != 0);
    }

    // Distance from the surface along the direction, allowing for the float positions of a mesh (about 3e-5 m here): the least
    // over directions within that of the point's. The stack has rare steps of millimetres narrower than that.
    private static double Within(PqsStack s, Double3 p)
    {
        double best = double.MaxValue, l = p.Length, d = 6e-5;
        for (int k = 0; k < 27; k++)
            best = Math.Min(best, Math.Abs(l - s.Height(p + new Double3((k % 3 - 1) * d, (k / 3 % 3 - 1) * d, (k / 9 - 1) * d))));
        return best;
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(12.0)]
    [InlineData(70.0)]
    [InlineData(150.0)]
    public void GridMeshedPlanetIsWatertightAndExact(double away)
    {
        PqsStack s = Stack();
        DensityField f = Field(s);
        Double3 dir = new Double3(0.3, 0.9, 0.2).Normalized;
        Double3 ground = dir * s.Height(dir);
        bool dig = away > 0;
        Double3 side = Double3.Cross(dir, new Double3(1, 0, 0)).Normalized;
        Double3 at = (dir + side * (away / R)).Normalized;
        at = at * s.Height(at);
        // a dig at the surface, near (full detail) or far (lower detail pieces meet grid-meshed ones around it)
        if (dig) f.Dig(new DigCapsule(at, at + side * 4, 7));
        long m0 = LodMesher.Moved;
        long r0 = LodMesher.Radial;
        List<LodMesh> m = Meshes(f, s, ground + dir * 3, out LodMesher mesher);
        Assert.True(m.Select(x => x.Key.Level).Distinct().Count() >= 4);
        Assert.Equal(0, Open(m));
        Assert.True(LodMesher.Radial > r0, "radial " + (LodMesher.Radial - r0));
        // every vertex away from the dig is exactly on height(dir)
        double worst = 0; int checkedCount = 0; var bad = new List<string>();
        foreach (LodMesh x in m) // level 0 too: it is meshed from the grid as well
            for (int i = 0; i < x.VertexCount; i++)
            {
                var p = new Double3(x.Origin.X + x.Positions[3 * i], x.Origin.Y + x.Positions[3 * i + 1], x.Origin.Z + x.Positions[3 * i + 2]);
                if (dig && (p - at).Length < 30) continue;
                double e = Within(s, p); if (e > 0.001) bad.Add(x.Key.Level + ":" + e.ToString("F4")); worst = Math.Max(worst, e); checkedCount++;
            }
        if (away > 50) Assert.True(LodMesher.Moved > m0, "a dig moves vertices by the field");
        Assert.True(checkedCount > 1000, "checked " + checkedCount);
        Assert.True(worst < 0.001, worst + " " + bad.Count + " " + string.Join(" ", bad.Take(20)));
    }

    [Fact]
    public void LodCacheMatchesUncachedBeforeAndAfterDig()
    {
        PqsStack s = Stack();
        DensityField f = Field(s);
        var cache = new LodCache();
        Double3 dir1 = new Double3(0.3, 0.9, 0.2).Normalized;
        Double3 eye1 = dir1 * (s.Height(dir1) + 5);
        Double3 dir2 = new Double3(0.35, 0.88, 0.22).Normalized;
        Double3 eye2 = dir2 * (s.Height(dir2) + 8);

        // First call populates cache; second call hits cache for a nearby eye
        var c1 = new HashSet<LodKey>(new LodTree(f, s.Max + 2, 2.5, new[] { eye1 }) { Parallel = true, Cache = cache }.Select());
        var u1 = new HashSet<LodKey>(new LodTree(f, s.Max + 2, 2.5, new[] { eye1 }).Select());
        Assert.True(c1.SetEquals(u1));

        var c2 = new HashSet<LodKey>(new LodTree(f, s.Max + 2, 2.5, new[] { eye2 }) { Parallel = true, Cache = cache }.Select());
        var u2 = new HashSet<LodKey>(new LodTree(f, s.Max + 2, 2.5, new[] { eye2 }).Select());
        Assert.True(c2.SetEquals(u2));

        // After digging, edited nodes must bypass the cache and match uncached selection
        Double3 ground = dir2 * s.Height(dir2);
        f.Dig(new DigCapsule(ground, ground - dir2 * 10, 8));
        var c3 = new HashSet<LodKey>(new LodTree(f, s.Max + 2, 2.5, new[] { eye2 }) { Parallel = true, Cache = cache }.Select());
        var u3 = new HashSet<LodKey>(new LodTree(f, s.Max + 2, 2.5, new[] { eye2 }).Select());
        Assert.True(c3.SetEquals(u3));
    }

    [Fact]
    public void StockGridMatchesCornersIsEdgeContinuousAndBounded()
    {
        PqsStack s = Stack();
        s.StockGridCells = 28; // 14 * 2^1

        // 1. Exact match at grid vertices
        for (int ix = 0; ix <= 28; ix += 7)
            for (int iy = 0; iy <= 28; iy += 7)
            {
                double u = -1.0 + 2.0 * ix / 28, v = -1.0 + 2.0 * iy / 28;
                Double3 d = new Double3(1.0, u, v).Normalized;
                Assert.True(Math.Abs(s.Height(d) - s.RawHeight(d)) < 1e-9);
            }

        // 2. Watertight continuity across cube-face edges (+X/+Y, +X/-Y, +X/+Z, +Y/+Z)
        Double3[] edges =
        {
            new Double3(1, 1, 0.37),
            new Double3(1, -1, -0.42),
            new Double3(1, 0.61, 1),
            new Double3(-0.23, 1, 1),
        };
        foreach (Double3 e in edges)
        {
            Double3 a = new Double3(e.X + 1e-7, e.Y - 1e-7, e.Z).Normalized;
            Double3 b = new Double3(e.X - 1e-7, e.Y + 1e-7, e.Z).Normalized;
            Assert.True(Math.Abs(s.Height(a) - s.Height(b)) < 1e-3);
        }

        // 3. Cone bound encloses stock-grid Height everywhere inside the cone
        var rng = new Random(42);
        for (int i = 0; i < 40; i++)
        {
            Double3 ax = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
            double ang = 0.02 + rng.NextDouble() * 0.1;
            Interval iv = s.Bound(new PqsCone(ax, ang));
            Double3 e1 = Double3.Cross(ax, Math.Abs(ax.X) < 0.6 ? new Double3(1, 0, 0) : new Double3(0, 1, 0)).Normalized;
            Double3 e2 = Double3.Cross(ax, e1);
            for (int k = 0; k < 25; k++)
            {
                double t = rng.NextDouble() * ang * 0.99, phi = rng.NextDouble() * Math.PI * 2;
                Double3 p = (ax * Math.Cos(t) + (e1 * Math.Cos(phi) + e2 * Math.Sin(phi)) * Math.Sin(t)).Normalized;
                double h = s.Height(p);
                Assert.True(h >= iv.Lo - 1e-9 && h <= iv.Hi + 1e-9, $"h={h} outside [{iv.Lo}, {iv.Hi}]");
            }
        }
    }

    // A volume-stage pit is meshed from the 3D field, not the height grid: walls reach its floor, normals face into the hole.
    [Fact]
    public void VolumeStagePitHasWallsFacingTheHole()
    {
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 1, RadiusMax = R + 1, RadiusDelta = 2, MapCoords = true }, new List<PqsMod>());
        var c = new Double3(0, R - 4, 0);
        var n = new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "B").Add(new ShapeNode("OP").Add("type", "pqs"))
            .Add(new ShapeNode("OP").Add("type", "sphere").Add("combine", "subtract").Add("radius", "10m").Add("offset", "0m," + (R - 4) + "m,0m"));
        PlanetBuild b = PlanetRecipe.Parse(n).Build(stack, "B");
        var f = new DensityField(b.Shape, 0.5) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        var surface = new LodSurface { Field = f, LowestRadius = R - 20, HighestRadius = R + 2, OriginStep = 0 };
        var m = new LodMesher();
        int into = 0, away = 0; double deepest = 0;
        foreach (LodKey k in new LodTree(f, R + 4, 2.5, new[] { new Double3(0, R + 5, 0) }).Select())
        {
            LodMesh mm = m.Build(surface, k); if (mm == null) continue;
            for (int i = 0; i < mm.VertexCount; i++)
            {
                var p = mm.Origin + new Double3(mm.Positions[3 * i], mm.Positions[3 * i + 1], mm.Positions[3 * i + 2]);
                Double3 d = p - c; if (d.Length > 10.3 || p.Y > R - 0.5) continue;
                deepest = Math.Max(deepest, R - p.Length);
                if (Double3.Dot(new Double3(mm.Normals[3 * i], mm.Normals[3 * i + 1], mm.Normals[3 * i + 2]), d) < 0) into++; else away++;
            }
        }
        Assert.True(deepest > 13.5, "deepest " + deepest);
        Assert.True(into > 1000 && away == 0, into + " into the hole, " + away + " into rock");
    }

    // The rim where a volume-stage pit cuts the ground (a thin rock lip: the ground meets the pit's wall at a sharp angle) is a
    // clean edge, wherever the pit sits on the voxel grid: no ground left over the hole and no wall poking out into the ground
    // (the sawtooth seen in game, where the ground is oblique to the grid).
    [Theory]
    [InlineData(0, 1, 0, 0.5)]
    [InlineData(0.42, 0.81, 0.41, 0.5)]
    [InlineData(0.42, 0.81, 0.41, 1)]
    [InlineData(-0.7, 0.2, 0.69, 1)]
    [InlineData(0.42, 0.81, 0.41, 1, 40, 1000)]
    [InlineData(0.42, 0.81, 0.41, 1, 40, 0)]
    [InlineData(0.42, 0.81, 0.41, 1, 5, 1000)]
    public void VolumeStagePitRimIsClean(double ax, double ay, double az, double voxel, double eye = 5, double originStep = 0)
    {
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 1, RadiusMax = R + 1, RadiusDelta = 2, MapCoords = true }, new List<PqsMod>());
        Double3 axis = new Double3(ax, ay, az).Normalized, c = axis * (R - 4);
        var n = new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "B").Add(new ShapeNode("OP").Add("type", "pqs"))
            .Add(new ShapeNode("OP").Add("type", "sphere").Add("combine", "subtract").Add("radius", "10m")
                .Add("offset", c.X.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "m," + c.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "m," + c.Z.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "m"));
        PlanetBuild b = PlanetRecipe.Parse(n).Build(stack, "B");
        var f = new DensityField(b.Shape, voxel) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        var surface = new LodSurface { Field = f, LowestRadius = R - 20, HighestRadius = R + 2, OriginStep = originStep };
        double rim = Math.Sqrt(100 - 16);
        var m = new LodMesher();
        int over = 0, out_ = 0, verts = 0; double worst = 0;
        foreach (LodKey k in new LodTree(f, R + 4, 2.5, new[] { axis * (R + eye) }).Select())
        {
            LodMesh mm = m.Build(surface, k); if (mm == null) continue;
            for (int i = 0; i < mm.VertexCount; i++)
            {
                Double3 p = mm.Origin + new Double3(mm.Positions[3 * i], mm.Positions[3 * i + 1], mm.Positions[3 * i + 2]);
                double h = p.Length - R, along = Double3.Dot(p, axis); if (along < 0) continue;
                double hd = (p - axis * along).Length;
                if (hd > rim + 3 || h < -3) continue;
                verts++;
                // the sphere's wall at this height, and the ground: the vertex is near one of them
                double wall = Math.Sqrt(Math.Max(0, 100 - (h + 4) * (h + 4)));
                double off = Math.Min(Math.Abs(hd - wall) , hd >= rim - 0.05 ? Math.Abs(h) : double.MaxValue);
                if (h > -0.05 && hd < rim - voxel * 0.5) over++;
                if (h < -voxel * 0.5 && hd > wall + voxel * 0.5) out_++;
                worst = Math.Max(worst, off);
            }
        }
        Assert.True(verts > 50, "verts " + verts);
        Assert.True(over == 0 && out_ == 0 && worst < voxel * 0.5, over + " ground vertices over the hole, " + out_ + " wall vertices out in the rock, worst off the surface " + worst.ToString("F2") + " of " + verts);
    }

    // A recipe cave (volume stage) and a dig of the same sphere at the same place mesh alike: caves take the dug path
    // (voxel samples, interpolated placement), so a cave's rim is as clean as a dug hole's.
    [Theory]
    [InlineData(0, 1, 0, 0.5, 1)]
    [InlineData(0.42, 0.81, 0.41, 0.5, 1)]
    [InlineData(0.42, 0.81, 0.41, 1, 1)]
    [InlineData(-0.7, 0.2, 0.69, 1, 1)]
    [InlineData(0.42, 0.81, 0.41, 0.5, 4)]
    [InlineData(-0.7, 0.2, 0.69, 1, 4)]
    public void CaveRimMatchesDugRim(double ax, double ay, double az, double voxel, int spheres)
    {
        var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 1, RadiusMax = R + 1, RadiusDelta = 2, MapCoords = true }, new List<PqsMod>());
        Double3 axis = new Double3(ax, ay, az).Normalized, c = axis * (R - 4);
        string F(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "m";
        // a tunnel: spheres stepping down and sideways from the mouth, every one of them dug in the A/B field
        Double3 side = Double3.Cross(axis, Math.Abs(axis.Y) < 0.9 ? new Double3(0, 1, 0) : new Double3(1, 0, 0)).Normalized;
        var centres = new List<Double3>();
        for (int i = 0; i < spheres; i++) centres.Add(c + side * (7.0 * i) - axis * (3.0 * i));
        var cave = new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "B").Add(new ShapeNode("OP").Add("type", "pqs"));
        foreach (Double3 s in centres)
            cave.Add(new ShapeNode("OP").Add("type", "sphere").Add("combine", "subtract").Add("radius", "10m").Add("offset", F(s.X) + "," + F(s.Y) + "," + F(s.Z)));
        PlanetBuild b = PlanetRecipe.Parse(cave).Build(stack, "B");
        var fc = new DensityField(b.Shape, voxel) { Height = stack.Height, HeightRadius = R, Volume = b.VolumeNear, Keeps = b.VolumeKeeps, Undug = b.HeightShape };
        PlanetBuild plain = PlanetRecipe.Parse(new ShapeNode(PlanetRecipe.NodeName).Add("name", "y").Add("bodies", "B").Add(new ShapeNode("OP").Add("type", "pqs"))).Build(stack, "B");
        var fd = new DensityField(plain.Shape, voxel) { Height = stack.Height, HeightRadius = R };
        foreach (Double3 s in centres) fd.Dig(new DigCapsule(s, s, 10));
        List<Double3> Rim(DensityField f)
        {
            var surface = new LodSurface { Field = f, LowestRadius = R - 20, HighestRadius = R + 2, OriginStep = 0 };
            var m = new LodMesher(); var list = new List<Double3>();
            foreach (LodKey k in new LodTree(f, R + 4, 2.5, new[] { axis * (R + 5) }).Select())
            {
                LodMesh mm = m.Build(surface, k); if (mm == null || k.Level != 0) continue;
                for (int i = 0; i < mm.VertexCount; i++)
                {
                    Double3 p = mm.Origin + new Double3(mm.Positions[3 * i], mm.Positions[3 * i + 1], mm.Positions[3 * i + 2]);
                    double h = p.Length - R; if (Double3.Dot(p, axis) < 0) continue;
                    if (Math.Abs(h) < 2 && centres.Min(s => Math.Abs((p - s).Length - 10)) < 2) list.Add(p);
                }
            }
            return list;
        }
        List<Double3> a = Rim(fc), d = Rim(fd);
        if (Environment.GetEnvironmentVariable("RIMDIAG") != null)
        {
            Double3 bad = a.OrderByDescending(p => d.Min(q => (p - q).Length)).First();
            Console.WriteLine("DIAG worst at " + bad + " dist " + d.Min(q => (bad - q).Length));
            var sc = new SampleBlock(); int diff = 0; double big = 0;
            int bx = (int)Math.Floor(bad.X / voxel), by = (int)Math.Floor(bad.Y / voxel), bz = (int)Math.Floor(bad.Z / voxel);
            for (int x = bx - 3; x <= bx + 4; x++) for (int y = by - 3; y <= by + 4; y++) for (int z = bz - 3; z <= bz + 4; z++)
            {
                double u = fc.SampleAt(0, x, y, z, true, null, sc), v = fd.SampleAt(0, x, y, z, true, null, sc);
                if (u != v) { diff++; if (Math.Abs(u - v) > big) big = Math.Abs(u - v); if (diff < 15) Console.WriteLine("DIAG corner " + x + "," + y + "," + z + " cave " + u + " dug " + v); }
            }
            Console.WriteLine("DIAG corners differ " + diff + " max " + big);
            var pb = new SampleBlock(); pb.SetGrid(0, 0, 0, 1, 1); pb.X[0] = bad.X; pb.Y[0] = bad.Y; pb.Z[0] = bad.Z;
            fc.EvaluatePoints(pb, true); double ec = pb.D[0];
            pb.SetGrid(0, 0, 0, 1, 1); pb.X[0] = bad.X; pb.Y[0] = bad.Y; pb.Z[0] = bad.Z; fd.EvaluatePoints(pb, true);
            Console.WriteLine("DIAG point cave " + ec + " dug " + pb.D[0]);
        }
        double worst = 0;
        foreach (Double3 p in a) worst = Math.Max(worst, d.Min(q => (p - q).Length));
        foreach (Double3 p in d) worst = Math.Max(worst, a.Min(q => (p - q).Length));
        Assert.True(a.Count > 20 && Math.Abs(a.Count - d.Count) <= a.Count / 20, "cave " + a.Count + " dug " + d.Count);
        Assert.True(worst < voxel * 0.1, "worst cave/dug rim vertex apart " + worst.ToString("F3") + " (cave " + a.Count + ", dug " + d.Count + ")");
    }
}
