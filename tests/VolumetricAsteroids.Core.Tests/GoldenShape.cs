using VolumetricAsteroids.Core;

/// <summary>A fixed shape and tunnel. Shared with the dev driver, so the games can be compared with the unit tests.</summary>
public static class GoldenShape
{
    public const ulong Expected = 2571941746318021445;

    public static ulong Hash()
    {
        ShapeNode n = new ShapeNode(ShapeRecipe.NodeName).Add("name", "golden");
        n.Add(new ShapeNode("OP").Add("type", "ellipsoid").Add("size", "0.8-1.2, 0.7-1.0, 1.0").Add("rotation", "10-50, 20, 5"));
        n.Add(new ShapeNode("OP").Add("type", "noise").Add("kind", "ridged").Add("amplitude", "0.05-0.15").Add("wavelength", "0.5").Add("octaves", "3"));
        n.Add(new ShapeNode("OP").Add("type", "crater").Add("count", "3-8").Add("radius", "0.1-0.3").Add("blend", "0.05"));
        var f = new DensityField(ShapeRecipe.Parse(n).Build(new ShapeContext { Radius = 10, Seed = 12345 }), 0.5);
        f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(9, 5, 3), 1.7));
        var nets = new SurfaceNets();
        ulong h = 0;
        for (int z = -3; z < 3; z++)
            for (int y = -3; y < 3; y++)
                for (int x = -3; x < 3; x++)
                {
                    ChunkMesh m = nets.Build(f, new ChunkCoord(x, y, z));
                    if (m != null) h = unchecked(h * 31 + m.Hash());
                }
        return h;
    }
}
