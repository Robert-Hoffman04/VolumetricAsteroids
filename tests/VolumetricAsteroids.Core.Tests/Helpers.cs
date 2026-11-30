using System;
using System.Collections.Generic;
using System.Linq;
using VolumetricAsteroids.Core;
using Xunit;

internal static class Make
{
    /// <summary>Recipe from lines of "key = value"; "OP" starts an operation.</summary>
    public static ShapeNode Node(params string[] lines)
    {
        var root = new ShapeNode(ShapeRecipe.NodeName);
        ShapeNode at = root;
        foreach (string l in lines)
        {
            if (l == "OP") { at = new ShapeNode("OP"); root.Add(at); continue; }
            int e = l.IndexOf('=');
            at.Add(l.Substring(0, e).Trim(), l.Substring(e + 1).Trim());
        }
        return root;
    }

    /// <summary>Operations written as "type key=value key=value".</summary>
    public static Shape Shape(double radius, long seed, params string[] ops)
    {
        ShapeNode root = new ShapeNode(ShapeRecipe.NodeName).Add("name", "test");
        foreach (string op in ops)
        {
            string[] p = op.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var n = new ShapeNode("OP").Add("type", p[0]);
            foreach (string kv in p.Skip(1)) n.Add(kv.Split('=')[0], kv.Split('=')[1]);
            root.Add(n);
        }
        return ShapeRecipe.Parse(root).Build(new ShapeContext { Radius = radius, Seed = seed, Stock = () => Bumpy });
    }

    public static readonly HeightField Bumpy = new HeightField(32, d => 10 + 2 * Math.Sin(3 * d.X) * Math.Cos(2 * d.Y + d.Z));

    public static readonly string[] Rock = { "sphere", "noise amplitude=0.1 wavelength=0.6 octaves=3", "noise kind=ridged amplitude=0.05 wavelength=0.4", "crater count=6 radius=0.1-0.4 blend=0.05" };

    /// <summary>All chunks of an asteroid that fits in a cube of +-extent metres.</summary>
    public static Dictionary<ChunkCoord, ChunkMesh> MeshAll(DensityField f, double extent)
    {
        var r = new Dictionary<ChunkCoord, ChunkMesh>();
        var nets = new SurfaceNets();
        int n = (int)Math.Ceiling(extent / f.ChunkSize);
        for (int z = -n; z < n; z++) for (int y = -n; y < n; y++) for (int x = -n; x < n; x++)
        {
            var c = new ChunkCoord(x, y, z);
            ChunkMesh m = nets.Build(f, c);
            if (m != null) r.Add(c, m);
        }
        return r;
    }

    public static (long, long, long) Key(ChunkMesh m, int v) =>
        (m.Steps[3 * v] + (long)m.Coord.X * 4096, m.Steps[3 * v + 1] + (long)m.Coord.Y * 4096, m.Steps[3 * v + 2] + (long)m.Coord.Z * 4096);

    /// <summary>Every directed edge must be matched by its reverse, across chunks too, on exact integer positions.</summary>
    public static void AssertClosed(IEnumerable<ChunkMesh> meshes)
    {
        var edges = new Dictionary<((long, long, long), (long, long, long)), int>();
        int tris = 0;
        foreach (ChunkMesh m in meshes)
            for (int t = 0; t < m.Triangles.Length; t += 3)
            {
                tris++;
                for (int k = 0; k < 3; k++)
                {
                    var a = Key(m, m.Triangles[t + k]); var b = Key(m, m.Triangles[t + (k + 1) % 3]);
                    Assert.NotEqual(a, b);
                    int o = a.CompareTo(b);
                    var e = o < 0 ? (a, b) : (b, a);
                    edges.TryGetValue(e, out int n);
                    edges[e] = n + (o < 0 ? 1 : -1);
                }
            }
        Assert.True(tris > 0);
        Assert.DoesNotContain(edges, e => e.Value != 0);
    }

    public static Double3 Vertex(ChunkMesh m, int v) => new Double3(
        m.Coord.X * 16 * m.VoxelSize + (double)m.Local(3 * v), m.Coord.Y * 16 * m.VoxelSize + (double)m.Local(3 * v + 1), m.Coord.Z * 16 * m.VoxelSize + (double)m.Local(3 * v + 2));

    /// <summary>Volume enclosed by a closed mesh.</summary>
    public static double Volume(IEnumerable<ChunkMesh> meshes) => meshes.Sum(m =>
    {
        double s = 0;
        for (int t = 0; t < m.Triangles.Length; t += 3)
            s += Double3.Dot(Vertex(m, m.Triangles[t]), Double3.Cross(Vertex(m, m.Triangles[t + 1]), Vertex(m, m.Triangles[t + 2]))) / 6;
        return s;
    });
}
