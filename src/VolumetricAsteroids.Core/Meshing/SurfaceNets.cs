using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// A chunk's surface. Positions are relative to the chunk's corner, so floats stay precise at any distance from the centre.
    /// Triangles wind clockwise seen from outside, as Unity expects.
    /// </summary>
    public sealed class ChunkMesh
    {
        /// <summary>Lattice steps per voxel; every vertex lies on this lattice, in asteroid-wide integer coordinates.</summary>
        public const int Lattice = 256;

        public ChunkCoord Coord;
        public double VoxelSize;
        /// <summary>x, y, z per vertex, in lattice steps from the chunk's corner.</summary>
        public int[] Steps;
        /// <summary>x, y, z per vertex, unit length, pointing out of the rock.</summary>
        public float[] Normals;
        public int[] Triangles;

        /// <summary>Off the lattice (a planet's vertices sit exactly on height(direction)): x, y, z per vertex in metres from the
        /// chunk's corner, used instead of <see cref="Steps"/>.</summary>
        public float[] Positions;

        public int VertexCount => (Positions != null ? Positions.Length : Steps.Length) / 3;

        /// <summary>Vertex coordinate in metres from the chunk's corner.</summary>
        public float Local(int i) => Positions != null ? Positions[i] : (float)(Steps[i] * (VoxelSize / Lattice));

        /// <summary>A planet's full-detail piece as the renderer gets it (same vertices and triangles), for a collider.</summary>
        public static ChunkMesh FromLod(LodMesh m, double voxel)
        {
            double cs = voxel * ChunkCoord.Size;
            ChunkCoord c = m.Key.Coord;
            var r = new ChunkMesh { Coord = c, VoxelSize = voxel, Triangles = m.Triangles, Normals = m.Normals, Positions = new float[m.Positions.Length] };
            double ox = m.Origin.X - c.X * cs, oy = m.Origin.Y - c.Y * cs, oz = m.Origin.Z - c.Z * cs;
            for (int i = 0; i < m.Positions.Length; i += 3)
            {
                r.Positions[i] = (float)(m.Positions[i] + ox); r.Positions[i + 1] = (float)(m.Positions[i + 1] + oy); r.Positions[i + 2] = (float)(m.Positions[i + 2] + oz);
            }
            return r;
        }

        /// <summary>Same value for the same mesh in every game and run.</summary>
        public ulong Hash()
        {
            ulong h = 14695981039346656037UL;
            unchecked
            {
                foreach (int v in Steps) h = (h ^ (uint)v) * 1099511628211UL;
                foreach (int v in Triangles) h = (h ^ (uint)v) * 1099511628211UL;
            }
            return h;
        }
    }

    /// <summary>
    /// Surface nets over one chunk. Reusable, one instance per thread. Each chunk reads one extra sample on every side and owns
    /// the sample edges that start in it, so chunks meet without gaps or duplicate triangles, in any build order.
    /// </summary>
    public sealed class SurfaceNets
    {
        private const int N = ChunkCoord.Size, S = N + 2, C = N + 1; // samples and cells from -1
        private readonly sbyte[] _s = new sbyte[S * S * S];
        private readonly int[] _vertex = new int[C * C * C];
        private readonly SampleBlock _block = new SampleBlock();
        private readonly List<int> _steps = new List<int>();
        private readonly List<float> _normals = new List<float>();
        private readonly List<int> _tris = new List<int>();

        /// <summary>Returns null if the chunk has no surface.</summary>
        public ChunkMesh Build(DensityField field, ChunkCoord c)
        {
            if (!field.MayHaveSurface(c)) return null;
            field.Sample(c.X * N - 1, c.Y * N - 1, c.Z * N - 1, S, _block, _s);
            return Build(_s, c, field.VoxelSize);
        }

        /// <summary>Meshes 18 x 18 x 18 samples that start one before the chunk.</summary>
        public ChunkMesh Build(sbyte[] s, ChunkCoord coord, double voxel)
        {
            _steps.Clear(); _normals.Clear(); _tris.Clear();
            for (int z = 0, p = 0; z < C; z++)
                for (int y = 0; y < C; y++)
                    for (int x = 0; x < C; x++, p++)
                        _vertex[p] = Cell(s, x, y, z);
            if (_steps.Count == 0) return null;
            for (int z = 1; z <= N; z++)
                for (int y = 1; y <= N; y++)
                    for (int x = 1; x <= N; x++)
                    {
                        int i = (z * S + y) * S + x;
                        bool rock = s[i] > 0;
                        if (rock != s[i + 1] > 0) Quad(V(x, y - 1, z - 1), V(x, y, z - 1), V(x, y, z), V(x, y - 1, z), rock);
                        if (rock != s[i + S] > 0) Quad(V(x - 1, y, z - 1), V(x - 1, y, z), V(x, y, z), V(x, y, z - 1), rock);
                        if (rock != s[i + S * S] > 0) Quad(V(x - 1, y - 1, z), V(x, y - 1, z), V(x, y, z), V(x - 1, y, z), rock);
                    }
            if (_tris.Count == 0) return null;
            return Compact(coord, voxel);
        }

        private int V(int x, int y, int z) => _vertex[(z * C + y) * C + x];

        // Vertex of a cell: mean of where its edges cross the surface. Integer results, so neighbours agree exactly.
        private int Cell(sbyte[] s, int x, int y, int z)
        {
            int p = (z * S + y) * S + x;
            int a = s[p], b = s[p + 1], c = s[p + S], d = s[p + S + 1], e = s[p + S * S], f = s[p + S * S + 1], g = s[p + S * S + S], h = s[p + S * S + S + 1];
            int mask = (a > 0 ? 1 : 0) | (b > 0 ? 2 : 0) | (c > 0 ? 4 : 0) | (d > 0 ? 8 : 0) | (e > 0 ? 16 : 0) | (f > 0 ? 32 : 0) | (g > 0 ? 64 : 0) | (h > 0 ? 128 : 0);
            if (mask == 0 || mask == 255) return -1;
            double sx = 0, sy = 0, sz = 0;
            int n = 0;
            Cross(a, b, 0, 0, 0, 0, ref sx, ref sy, ref sz, ref n); Cross(c, d, 0, 0, 1, 0, ref sx, ref sy, ref sz, ref n);
            Cross(e, f, 0, 0, 0, 1, ref sx, ref sy, ref sz, ref n); Cross(g, h, 0, 0, 1, 1, ref sx, ref sy, ref sz, ref n);
            Cross(a, c, 1, 0, 0, 0, ref sx, ref sy, ref sz, ref n); Cross(b, d, 1, 1, 0, 0, ref sx, ref sy, ref sz, ref n);
            Cross(e, g, 1, 0, 0, 1, ref sx, ref sy, ref sz, ref n); Cross(f, h, 1, 1, 0, 1, ref sx, ref sy, ref sz, ref n);
            Cross(a, e, 2, 0, 0, 0, ref sx, ref sy, ref sz, ref n); Cross(b, f, 2, 1, 0, 0, ref sx, ref sy, ref sz, ref n);
            Cross(c, g, 2, 0, 1, 0, ref sx, ref sy, ref sz, ref n); Cross(d, h, 2, 1, 1, 0, ref sx, ref sy, ref sz, ref n);
            // Kept off the cell's faces so that no two vertices coincide and no triangle is degenerate.
            int ix = Step(sx / n), iy = Step(sy / n), iz = Step(sz / n);
            _steps.Add((x - 1) * ChunkMesh.Lattice + ix); _steps.Add((y - 1) * ChunkMesh.Lattice + iy); _steps.Add((z - 1) * ChunkMesh.Lattice + iz);

            // Gradient of the trilinear field at the vertex.
            double u = ix / (double)ChunkMesh.Lattice, v = iy / (double)ChunkMesh.Lattice, w = iz / (double)ChunkMesh.Lattice;
            double gx = Lerp2(b - a, d - c, f - e, h - g, v, w), gy = Lerp2(c - a, d - b, g - e, h - f, u, w), gz = Lerp2(e - a, f - b, g - c, h - d, u, v);
            double l = Math.Sqrt(gx * gx + gy * gy + gz * gz);
            if (l < 1e-9) { gx = 0; gy = -1; gz = 0; l = 1; }
            _normals.Add((float)(-gx / l)); _normals.Add((float)(-gy / l)); _normals.Add((float)(-gz / l));
            return _steps.Count / 3 - 1;
        }

        private static int Step(double f)
        {
            int i = (int)Math.Floor(f * ChunkMesh.Lattice + 0.5);
            return i < 8 ? 8 : i > ChunkMesh.Lattice - 8 ? ChunkMesh.Lattice - 8 : i;
        }

        private static double Lerp2(double a, double b, double c, double d, double u, double v) =>
            (a + (b - a) * u) * (1 - v) + (c + (d - c) * u) * v;

        private static void Cross(int a, int b, int axis, double x, double y, double z, ref double sx, ref double sy, ref double sz, ref int n)
        {
            if (a > 0 == b > 0) return;
            double t = a / (double)(a - b);
            n++;
            if (axis == 0) { sx += t; sy += y; sz += z; }
            else if (axis == 1) { sx += x; sy += t; sz += z; }
            else { sx += x; sy += y; sz += t; }
        }

        private void Quad(int a, int b, int c, int d, bool rockFirst)
        {
            if (!rockFirst) { int t = b; b = d; d = t; }
            // the shorter diagonal, decided on integers
            if (Distance(a, c) <= Distance(b, d)) { Tri(a, b, c); Tri(a, c, d); }
            else { Tri(b, c, d); Tri(b, d, a); }
        }

        private void Tri(int a, int b, int c) { _tris.Add(a); _tris.Add(b); _tris.Add(c); }

        private long Distance(int a, int b)
        {
            long x = _steps[3 * a] - _steps[3 * b], y = _steps[3 * a + 1] - _steps[3 * b + 1], z = _steps[3 * a + 2] - _steps[3 * b + 2];
            return x * x + y * y + z * z;
        }

        // Drops vertices that only neighbouring chunks' triangles use.
        private ChunkMesh Compact(ChunkCoord coord, double voxel)
        {
            var map = new int[_steps.Count / 3];
            int n = 0;
            foreach (int t in _tris) if (map[t] == 0) map[t] = -1;
            for (int i = 0; i < map.Length; i++) if (map[i] < 0) map[i] = ++n;
            var m = new ChunkMesh { Coord = coord, VoxelSize = voxel, Steps = new int[3 * n], Normals = new float[3 * n], Triangles = new int[_tris.Count] };
            for (int i = 0; i < map.Length; i++)
                if (map[i] > 0)
                    for (int k = 0; k < 3; k++)
                    {
                        m.Steps[3 * (map[i] - 1) + k] = _steps[3 * i + k];
                        m.Normals[3 * (map[i] - 1) + k] = _normals[3 * i + k];
                    }
            for (int i = 0; i < m.Triangles.Length; i++) m.Triangles[i] = map[_tris[i]] - 1;
            return m;
        }
    }
}
