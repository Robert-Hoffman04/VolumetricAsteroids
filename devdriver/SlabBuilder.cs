using System;
using System.Collections.Generic;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// Candidate B: covers a chunk's surface with convex slabs that reach one voxel into the rock. Flat areas become one slab,
    /// anything else one prism per triangle. Depends on nothing but the chunk's mesh.
    /// </summary>
    public sealed class SlabBuilder
    {
        /// <summary>How far a merged area may be from flat, in voxels.</summary>
        public const double Tolerance = 0.1;

        public sealed class Slab { public float[] Vertices; public int[] Triangles; }

        private readonly ChunkMesh _m;
        private readonly Double3[] _p, _n; // vertex positions; triangle normals, twice the area long
        private readonly int[] _order, _quad, _mark;
        private readonly int[] _ids, _hull;
        private readonly double[] _u, _v;
        private int _stamp;
        private readonly List<Slab> _slabs = new List<Slab>();

        public static List<Slab> Build(ChunkMesh m) => new SlabBuilder(m).Run();

        private SlabBuilder(ChunkMesh m)
        {
            _m = m;
            double k = m.VoxelSize / ChunkMesh.Lattice;
            _p = new Double3[m.VertexCount];
            for (int i = 0; i < _p.Length; i++) _p[i] = new Double3(m.Steps[3 * i] * k, m.Steps[3 * i + 1] * k, m.Steps[3 * i + 2] * k);
            _n = new Double3[m.Triangles.Length / 3];
            for (int t = 0; t < _n.Length; t++)
            {
                Double3 a = _p[m.Triangles[3 * t]];
                _n[t] = Double3.Cross(_p[m.Triangles[3 * t + 1]] - a, _p[m.Triangles[3 * t + 2]] - a);
            }
            _quad = new int[_n.Length / 2]; _order = new int[_quad.Length];
            for (int i = 0; i < _quad.Length; i++) _quad[i] = i;
            _mark = new int[_p.Length]; _ids = new int[_p.Length]; _hull = new int[_p.Length * 2 + 2];
            _u = new double[_p.Length]; _v = new double[_p.Length];
        }

        private List<Slab> Run() { Split(0, _quad.Length, -1, -1, -1, 32); return _slabs; }

        // Octree over quads; each belongs to the cell of its first vertex. The partition keeps their order.
        private void Split(int from, int to, int x, int y, int z, int size)
        {
            if (from == to) return;
            if (size <= 8 && TryFlat(from, to)) return;
            if (size == 1)
            {
                for (int i = from; i < to; i++)
                    if (to - from == 1 || !TryFlat(i, i + 1)) { Prism(2 * _quad[i]); Prism(2 * _quad[i] + 1); }
                return;
            }
            int h = size / 2, at = from;
            var ends = new int[9];
            ends[0] = from;
            for (int o = 0; o < 8; o++)
            {
                for (int i = from; i < to; i++) if (Octant(_quad[i], x + h, y + h, z + h) == o) _order[at++] = _quad[i];
                ends[o + 1] = at;
            }
            Array.Copy(_order, from, _quad, from, to - from);
            for (int o = 0; o < 8; o++) Split(ends[o], ends[o + 1], x + (o & 1) * h, y + ((o >> 1) & 1) * h, z + (o >> 2) * h, h);
        }

        private int Octant(int q, int x, int y, int z)
        {
            int v = 3 * _m.Triangles[6 * q];
            return (_m.Steps[v] >> 8 >= x ? 1 : 0) + (_m.Steps[v + 1] >> 8 >= y ? 2 : 0) + (_m.Steps[v + 2] >> 8 >= z ? 4 : 0);
        }

        private bool TryFlat(int from, int to)
        {
            var sum = new Double3(0, 0, 0);
            for (int i = from; i < to; i++) sum += _n[2 * _quad[i]] + _n[2 * _quad[i] + 1];
            Double3 n = sum.Normalized;
            if (n.LengthSquared < 0.5) return false;
            double area = 0, d0 = 0;
            int count = 0;
            _stamp++;
            for (int i = from; i < to; i++)
                for (int t = 2 * _quad[i]; t < 2 * _quad[i] + 2; t++)
                {
                    double a = Double3.Dot(_n[t], n);
                    if (a < _n[t].Length * 0.9) return false;
                    area += a / 2;
                    for (int k = 0; k < 3; k++)
                    {
                        int v = _m.Triangles[3 * t + k];
                        if (_mark[v] == _stamp) continue;
                        _mark[v] = _stamp; _ids[count++] = v;
                        d0 += Double3.Dot(_p[v], n);
                    }
                }
            d0 /= count;
            for (int i = 0; i < count; i++) if (Math.Abs(Double3.Dot(_p[_ids[i]], n) - d0) > Tolerance * _m.VoxelSize) return false;
            // outline in the plane; a gap or notch makes the hull larger than the surface
            Double3 u = (Math.Abs(n.X) < 0.7 ? Double3.Cross(n, new Double3(1, 0, 0)) : Double3.Cross(n, new Double3(0, 1, 0))).Normalized, w = Double3.Cross(n, u);
            for (int i = 0; i < count; i++) { _u[_ids[i]] = Double3.Dot(_p[_ids[i]], u); _v[_ids[i]] = Double3.Dot(_p[_ids[i]], w); }
            int hull = Hull(count, out double hullArea);
            if (hull < 3 || area < hullArea * 0.97) return false;
            var top = new Double3[hull];
            for (int i = 0; i < hull; i++) top[i] = _p[_hull[i]];
            Extrude(top, n * -_m.VoxelSize);
            return true;
        }

        private void Prism(int t) =>
            Extrude(new[] { _p[_m.Triangles[3 * t]], _p[_m.Triangles[3 * t + 1]], _p[_m.Triangles[3 * t + 2]] }, _n[t].Normalized * -_m.VoxelSize);

        private void Extrude(Double3[] top, Double3 down)
        {
            int n = top.Length;
            var s = new Slab { Vertices = new float[6 * n], Triangles = new int[6 * (n - 2)] };
            for (int i = 0; i < n; i++)
            {
                Double3 b = top[i] + down;
                s.Vertices[3 * i] = (float)top[i].X; s.Vertices[3 * i + 1] = (float)top[i].Y; s.Vertices[3 * i + 2] = (float)top[i].Z;
                s.Vertices[3 * (n + i)] = (float)b.X; s.Vertices[3 * (n + i) + 1] = (float)b.Y; s.Vertices[3 * (n + i) + 2] = (float)b.Z;
            }
            for (int i = 0, p = 0; i < n - 2; i++)
            {
                s.Triangles[p++] = 0; s.Triangles[p++] = i + 1; s.Triangles[p++] = i + 2;
                s.Triangles[p++] = n; s.Triangles[p++] = n + i + 2; s.Triangles[p++] = n + i + 1;
            }
            _slabs.Add(s);
        }

        private bool Before(int a, int b) => _u[a] != _u[b] ? _u[a] < _u[b] : _v[a] != _v[b] ? _v[a] < _v[b] : a < b;

        private int Hull(int count, out double area)
        {
            for (int i = 1; i < count; i++)
            {
                int x = _ids[i], j = i - 1;
                for (; j >= 0 && Before(x, _ids[j]); j--) _ids[j + 1] = _ids[j];
                _ids[j + 1] = x;
            }
            int h = 0;
            for (int pass = 0; pass < 2; pass++)
            {
                int floor = h;
                for (int i = 0; i < count; i++)
                {
                    int c = _ids[pass == 0 ? i : count - 1 - i];
                    while (h >= floor + 2 && (_u[_hull[h - 1]] - _u[_hull[h - 2]]) * (_v[c] - _v[_hull[h - 2]]) - (_v[_hull[h - 1]] - _v[_hull[h - 2]]) * (_u[c] - _u[_hull[h - 2]]) <= 0) h--;
                    _hull[h++] = c;
                }
                h--;
            }
            area = 0;
            for (int i = 0; i < h; i++)
            {
                int a = _hull[i], b = _hull[(i + 1) % h];
                area += (_u[a] * _v[b] - _u[b] * _v[a]) / 2;
            }
            return h;
        }
    }
}
