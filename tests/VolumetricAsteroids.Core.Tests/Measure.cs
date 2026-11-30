using System;
using System.Diagnostics;
using VolumetricAsteroids.Core;
using Xunit;
using Xunit.Abstractions;

/// <summary>Numbers for the docs: dotnet test -c Release --filter Measure --logger "console;verbosity=detailed"</summary>
public class Measure
{
    private readonly ITestOutputHelper _out;
    public Measure(ITestOutputHelper o) { _out = o; }

    [Theory]
    [InlineData(3, 0.25)] [InlineData(50, 0.5)] [InlineData(500, 0.5)] [InlineData(5000, 0.5)] [InlineData(5000, 1)] [InlineData(100000, 0.5)]
    public void ChunksAroundASurfacePoint(double radius, double voxel)
    {
        Run(radius, voxel); // warm up the JIT
        _out.WriteLine(Run(radius, voxel));
    }

    private static string Run(double radius, double voxel)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        var total = Stopwatch.StartNew();
        double amp = Math.Min(4, radius * 0.1);
        var f = new DensityField(Make.Shape(radius, 42, "sphere", FormattableString.Invariant($"noise amplitude={amp}m wavelength={amp * 8}m octaves=4")), voxel);
        f.Dig(new DigCapsule(new Double3(radius + 2, 0, 0), new Double3(radius - Math.Min(20, radius), 0, 0), Math.Min(4, radius * 0.2)));
        double setup = total.Elapsed.TotalMilliseconds;
        var nets = new SurfaceNets();
        ChunkCoord c = f.ChunkAt(new Double3(radius, 0, 0));
        int n = (int)Math.Ceiling(30 / f.ChunkSize), chunks = 0, visited = 0, sampled = 0, tris = 0;
        long kept = 0;
        total.Restart();
        for (int z = -n; z <= n; z++) for (int y = -n; y <= n; y++) for (int x = -n; x <= n; x++)
        {
            var k = new ChunkCoord(c.X + x, c.Y + y, c.Z + z);
            visited++;
            if (!f.MayHaveSurface(k)) continue;
            sampled++;
            ChunkMesh m = nets.Build(f, k);
            if (m == null) continue;
            chunks++; tris += m.Triangles.Length / 3;
            kept += m.Steps.Length * 4 + m.Normals.Length * 4 + m.Triangles.Length * 4;
        }
        double ms = total.Elapsed.TotalMilliseconds;
        return FormattableString.Invariant($"radius {radius} m, voxel {voxel} m: visited {visited}, sampled {sampled}, with surface {chunks}, {ms / Math.Max(1, sampled):F2} ms per sampled chunk, {ms:F0} ms in all, dig {setup:F1} ms, {tris / Math.Max(1, chunks)} triangles and {kept / Math.Max(1, chunks) / 1024.0:F1} KB per chunk kept, edited chunks {f.EditedChunkCount}, allocated in all {(GC.GetAllocatedBytesForCurrentThread() - start) / 1048576.0:F1} MB");
    }
}
