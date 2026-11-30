using System;
using System.Collections.Generic;
using System.Linq;
using VolumetricAsteroids.Core;
using VolumetricAsteroidsDev;
using Xunit;

public class SlabTests
{
    [Fact]
    public void SlabsAreDeterministicAndCoverTheSurfaceWithinTolerance()
    {
        var f = new DensityField(Make.Shape(12, 42, Make.Rock), 0.5);
        f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(20, 0, 0), 2));
        double worst = 0;
        int slabs = 0, quads = 0;
        foreach (ChunkMesh m in Make.MeshAll(f, 24).Values)
        {
            List<SlabBuilder.Slab> a = SlabBuilder.Build(m), b = SlabBuilder.Build(new SurfaceNets().Build(f, m.Coord));
            Assert.Equal(a.Count, b.Count);
            for (int i = 0; i < a.Count; i++) Assert.Equal(a[i].Vertices, b[i].Vertices);
            slabs += a.Count; quads += m.Triangles.Length / 6;
            foreach (SlabBuilder.Slab s in a)
                for (int i = 0; i < s.Vertices.Length / 6; i++) // the tops lie on the surface
                {
                    var p = new Double3(s.Vertices[3 * i] + m.Coord.X * 8.0, s.Vertices[3 * i + 1] + m.Coord.Y * 8.0, s.Vertices[3 * i + 2] + m.Coord.Z * 8.0);
                    worst = Math.Max(worst, Math.Abs(f.Evaluate(p)));
                }
        }
        Assert.InRange(worst, 0, 0.25);
        Assert.True(slabs < quads * 2, slabs + " " + quads);
    }
}
