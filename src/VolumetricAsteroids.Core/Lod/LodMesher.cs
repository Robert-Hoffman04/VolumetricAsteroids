using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>A drawn piece of surface. Positions are relative to <see cref="Origin"/>.</summary>
    public sealed class LodMesh
    {
        public LodKey Key;
        public Double3 Origin;
        public float[] Positions, Normals;
        /// <summary>Per vertex: 1 - cosine between normal and direction from the centre, and relative height, as stock's meshes have them.</summary>
        public float[] Uv;
        /// <summary>Per vertex: 1 on the original surface, falling with depth below it.</summary>
        public float[] Open;
        public int[] Triangles;
        /// <summary>For tests (with <see cref="LodMesher.KeepExact"/>): positions in doubles, relative to the centre.</summary>
        public double[] Exact;
        public int VertexCount => Positions.Length / 3;
    }

    /// <summary>What the mesher needs besides the field.</summary>
    public sealed class LodSurface
    {
        /// <summary>
        /// Mesh origins are multiples of this many metres; 0 puts all at the centre, which stock's material needs (it places
        /// textures by direction from a mesh's origin) and floats allow up to some kilometres.
        /// </summary>
        public double OriginStep = 1000;

        public DensityField Field;
        /// <summary>Distances from the centre that are relative heights 0 and 1.</summary>
        public double LowestRadius, HighestRadius;
        /// <summary>Depth in metres below the original surface at which a vertex counts as fully inside.</summary>
        public double DarkDepth = 4;
        /// <summary>Optional: keeps each piece's projected vertices across rebuilds (see <see cref="ProjectionCache"/>).</summary>
        public ProjectionCache Projections;
    }

    /// <summary>
    /// Surface nets for one node of the detail tree. Level 0 is exactly the collision surface. Lower levels are meshed from
    /// coarser samples, then each vertex is moved onto the true surface, so levels differ only by how far triangles cut
    /// corners. Touching nodes of different levels share vertices: the finer one connects to its coarser neighbour's, and emits
    /// all triangles across the border. Reusable, one instance per thread.
    /// </summary>
    public sealed class LodMesher
    {
        private const int N = ChunkCoord.Size;
        private double[] _d = new double[0];
        private readonly SampleBlock _block = new SampleBlock(), _points = new SampleBlock(), _one = new SampleBlock();
        private readonly RadialGrid _grid = new RadialGrid();
        // the grid to sample the shape from: none where the volume stage (caves, overhangs) may reach, as the grid holds one height per direction
        private RadialGrid _sampleGrid;
        private readonly Dictionary<int, int> _vertex = new Dictionary<int, int>(); // packed level bit and cell -> index, -1 if none
        private readonly List<double> _pos = new List<double>(); // asteroid-local metres
        private readonly List<float> _normal = new List<float>();
        private readonly List<bool> _moves = new List<bool>(); // lower-detail vertices, still to be moved onto the surface
        private readonly List<double> _size = new List<double>();
        private readonly List<int> _tris = new List<int>();
        private DensityField _field;
        private LodKey _key;
        private bool _exact; // the cell's samples are rounded
        private int _s, _first; // samples per axis, and index of the first relative to the node

        /// <summary>Statistics (approximate under threads): pieces asked for; rejected by bounds before sampling; sampled with all
        /// samples on one side; sampled with a crossing yet no triangle of their own.</summary>
        public static long Pieces, Rejected, OneSided, Empty;
        /// <summary>Statistics: of <see cref="Rejected"/>, decided by the direction grid's node heights.</summary>
        public static long GridRejected;
        /// <summary>Statistics: lower-detail vertices put on the surface along their direction (one height each), and moved by
        /// the 3D field instead (near edits).</summary>
        public static long Radial, Moved;
        /// <summary>Vertices whose projection came from the <see cref="ProjectionCache"/>.</summary>
        public static long Reused;
        private ProjectionCache _projections;
        /// <summary>Profiling: vertices sent to the field by the volume stage, per level; by nearby edits; by the box being too large.</summary>
        public static readonly long[] TouchedVolume = new long[16];
        public static long TouchedEdits, TouchedLarge;
        /// <summary>For tests: also keep each mesh's positions in doubles.</summary>
        public static bool KeepExact;
        /// <summary>Height evaluations of the last piece built (grid directions plus vertices).</summary>
        public int LastEvaluations;
        /// <summary>Node heights of the next piece, from its listing (used once).</summary>
        public GridPatch Patch;

        /// <summary>Returns null if the node has no surface.</summary>
        public LodMesh Build(LodSurface surface, LodKey key)
        {
            _field = surface.Field; _key = key; _projections = surface.Projections;
            _vertex.Clear(); _pos.Clear(); _normal.Clear(); _moves.Clear(); _size.Clear(); _tris.Clear();
            bool border = key.Coarser != 0;
            _s = border ? N + 5 : N + 2;
            _first = border ? -2 : -1; // even, so that every second sample is one of the coarser neighbour's
            if (_d.Length < _s * _s * _s) _d = new double[_s * _s * _s];
            ChunkCoord c = key.Coord;
            bool edits = _field.HasEditsNear(key.Level, c) || border && _field.HasEditsNear(key.Level + 1, new ChunkCoord(c.X >> 1, c.Y >> 1, c.Z >> 1));
            System.Threading.Interlocked.Increment(ref Pieces);
            _grid.Reset(); LastEvaluations = 0;
            if (Patch != null && !edits) _grid.Use(Patch);
            Patch = null;
            // a planet: the direction grid's nodes decide (kept for the samples); elsewhere, or across faces, the bounds
            _sampleGrid = _field.HasVolumeNear(key.Level, c) || border && _field.HasVolumeNear(key.Level + 1, new ChunkCoord(c.X >> 1, c.Y >> 1, c.Z >> 1)) ? null : _grid;
            long t0 = Profile.Now();
            int side = edits ? 2 : _field.GridSide(key.Level, c, _grid);
            if (side == 2 && !edits && !Possible(key) || side == 1 || side == -1) { Profile.Add(Profile.Reject, t0); System.Threading.Interlocked.Increment(ref Rejected); if (side != 2) System.Threading.Interlocked.Increment(ref GridRejected); return null; }
            Profile.Add(Profile.Reject, t0);
            t0 = Profile.Now();
            _field.SampleLevel(key.Level, c.X * N + _first, c.Y * N + _first, c.Z * N + _first, _s, edits, _block, _d, _sampleGrid, _grid);
            Profile.Add(Profile.Sample, t0);
            t0 = Profile.Now();
            if (border && _field.Height != null) CoarseSamples(edits);
            // all on one side: no surface (blends of samples on one side stay on it)
            bool any = false, all = true;
            for (int i = 0, n = _s * _s * _s; i < n && (all || !any); i++) { bool r = Rock(_d[i]); any |= r; all &= r; }
            if (!any || all) { Profile.Add(Profile.Coarse, t0); System.Threading.Interlocked.Increment(ref OneSided); return null; }
            if (key.Coarser != 0) AsCoarse();
            Profile.Add(Profile.Coarse, t0);
            t0 = Profile.Now();
            int top = border ? N : N - 1;
            for (int z = 0; z <= top; z++)
                for (int y = 0; y <= top; y++)
                    for (int x = 0; x <= top; x++)
                    {
                        bool rock = Rock(x, y, z);
                        if (x < N && rock != Rock(x + 1, y, z)) Edge(x, y, z, 0, rock);
                        if (y < N && rock != Rock(x, y + 1, z)) Edge(x, y, z, 1, rock);
                        if (z < N && rock != Rock(x, y, z + 1)) Edge(x, y, z, 2, rock);
                    }
            Profile.Add(Profile.Cells, t0);
            if (_tris.Count == 0) { System.Threading.Interlocked.Increment(ref Empty); return null; }
            Project(edits);
            t0 = Profile.Now();
            LodMesh made = Finish(surface, edits);
            Profile.Add(Profile.Finish, t0);
            return made;
        }

        // Bounds of small parts are much tighter than the whole node's, and far cheaper than sampling it.
        private bool Possible(LodKey key)
        {
            double voxel = _field.VoxelSize * (1 << key.Level), part = voxel * (_s - 1) / 4, q = _field.VoxelSize / DensityField.PerVoxel;
            for (int z = 0; z < 4; z++)
                for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                    {
                        var c = new Double3(((double)key.Coord.X * N + _first) * voxel + (x + 0.5) * part, ((double)key.Coord.Y * N + _first) * voxel + (y + 0.5) * part, ((double)key.Coord.Z * N + _first) * voxel + (z + 0.5) * part);
                        // reaches one cell into the next part, so that every cell's corners are within one part
                        double r = (part * 0.5 + voxel) * 1.7320508075688772 * 1.000001;
                        Interval i = _field.Bound(c, r + _field.GridPad(key.Level, c, r));
                        if (i.Lo <= q && i.Hi >= -q) return true;
                    }
            return false;
        }

        /// <summary>
        /// Where a coarser neighbour touches, its grid decides what is rock: samples between its own are blended from them. Else a
        /// bump smaller than its cells shows on this side only, and the surface over it ends at the border with nothing to meet.
        /// A blend of samples all on one side of the surface stays on that side, so every crossing seen here has a coarse cell
        /// to connect to. The coarser neighbour's own samples are kept, and both sides of the border blend them the same way.
        /// </summary>
        private void AsCoarse()
        {
            int end = _first + _s;
            for (int z = _first; z < end; z++)
                for (int y = _first; y < end; y++)
                    for (int x = _first; x < end; x++)
                    {
                        if (((x | y | z) & 1) == 0 || !TouchesCoarser(x, y, z)) continue;
                        // _first is even, so these are the coarser grid's samples, all within the block
                        int x0 = x & ~1, y0 = y & ~1, z0 = z & ~1, x1 = x0 + (x & 1) * 2, y1 = y0 + (y & 1) * 2, z1 = z0 + (z & 1) * 2;
                        double sum = 0; int n = 0;
                        for (int k = 0; k < 8; k++)
                        {
                            int sx = (k & 1) != 0 ? x1 : x0, sy = (k & 2) != 0 ? y1 : y0, sz = (k & 4) != 0 ? z1 : z0;
                            if ((k & 1) != 0 && x1 == x0 || (k & 2) != 0 && y1 == y0 || (k & 4) != 0 && z1 == z0) continue;
                            sum += At(sx, sy, sz); n++;
                        }
                        _d[((z - _first) * _s + y - _first) * _s + x - _first] = sum / n;
                    }
        }

        /// <summary>
        /// A planet's samples come from a direction grid per level, so a coarser neighbour's samples are its level's, not this
        /// one's at the same points. Where a coarser neighbour touches, its own samples (every second one here) are taken as it
        /// takes them, so both sides blend the same values.
        /// </summary>
        private int[] _cx = new int[0], _cy = new int[0], _cz = new int[0], _ci = new int[0];
        private double[] _cd = new double[0];

        private void CoarseSamples(bool edits)
        {
            int end = _first + _s, n = 0, most = (_s / 2 + 1) * (_s / 2 + 1) * (_s / 2 + 1);
            if (_cx.Length < most) { _cx = new int[most]; _cy = new int[most]; _cz = new int[most]; _ci = new int[most]; _cd = new double[most]; }
            ChunkCoord c = _key.Coord;
            for (int z = _first; z < end; z += 2)
                for (int y = _first; y < end; y += 2)
                    for (int x = _first; x < end; x += 2)
                    {
                        if (!TouchesCoarser(x, y, z)) continue;
                        // global index at this level is even (node origin and _first are), so half of it is the coarser level's
                        int gx = c.X * N + x, gy = c.Y * N + y, gz = c.Z * N + z;
                        _cx[n] = gx >> 1; _cy[n] = gy >> 1; _cz[n] = gz >> 1; _ci[n] = ((z - _first) * _s + y - _first) * _s + x - _first; n++;
                    }
            // one evaluation of them all, each as SampleAt gives it
            _field.SampleAtMany(_key.Level + 1, n, _cx, _cy, _cz, edits, _sampleGrid, _one, _grid, _cd);
            for (int i = 0; i < n; i++) _d[_ci[i]] = _cd[i];
        }

        // Any of the eight cells around the sample is in a coarser neighbour.
        private bool TouchesCoarser(int x, int y, int z)
        {
            for (int k = 0; k < 8; k++)
                if ((_key.Coarser & Bit(x - (k & 1), y - (k >> 1 & 1), z - (k >> 2))) != 0) return true;
            return false;
        }

        private double At(int x, int y, int z) => _d[((z - _first) * _s + y - _first) * _s + x - _first];
        private bool Rock(int x, int y, int z) => Rock(At(x, y, z));
        // at every level the rule that rounded samples follow at full detail
        private bool Rock(double d) => d / _field.VoxelSize * DensityField.PerVoxel + 0.5 >= 1;

        private static int Side(int i) => i < 0 ? -1 : i >= N ? 1 : 0;
        private int Bit(int x, int y, int z) => LodKey.Bit(Side(x), Side(y), Side(z));

        // Connects the four cells around an edge that crosses the surface.
        private void Edge(int x, int y, int z, int axis, bool rock)
        {
            int ux = axis == 0 ? 0 : 1, uy = axis == 0 ? 1 : 0; // first perpendicular axis
            int wy = axis == 2 ? 1 : 0, wz = axis == 2 ? 0 : 1; // second
            bool owner = false, decided = false;
            for (int k = 0; k < 4; k++) // from the largest cell down
            {
                int a = k & 1, b = k >> 1, cx = x - ux * a, cy = y - uy * a - wy * b, cz = z - wz * b;
                int bit = Bit(cx, cy, cz);
                if ((_key.Finer & bit) != 0) return; // the finer neighbour makes these
                if (decided || (_key.Coarser & bit) != 0) continue;
                decided = true;
                owner = Side(cx) == 0 && Side(cy) == 0 && Side(cz) == 0;
            }
            if (!owner) return;
            int p = V(x, y, z), q = V(x - ux, y - uy, z), r = V(x - ux, y - uy - wy, z - wz), s = V(x, y - wy, z - wz);
            // winding: u then w is right-handed with the axis for x and z, left-handed for y
            bool flip = axis == 1;
            if (rock != flip) Quad(r, s, p, q); else Quad(r, q, p, s);
        }

        private void Quad(int a, int b, int c, int d)
        {
            if (Distance(a, c) <= Distance(b, d)) { Tri(a, b, c); Tri(a, c, d); }
            else { Tri(b, c, d); Tri(b, d, a); }
        }

        private void Tri(int a, int b, int c) { if (a != b && b != c && a != c) { _tris.Add(a); _tris.Add(b); _tris.Add(c); } }

        private double Distance(int a, int b)
        {
            double x = _pos[3 * a] - _pos[3 * b], y = _pos[3 * a + 1] - _pos[3 * b + 1], z = _pos[3 * a + 2] - _pos[3 * b + 2];
            return x * x + y * y + z * z;
        }

        private int V(int x, int y, int z)
        {
            if ((_key.Coarser & Bit(x, y, z)) != 0)
            {
                int c = Cell(x >> 1, y >> 1, z >> 1, 1);
                if (c >= 0) return c; // none if the crossing is too small for the coarser grid
            }
            return Cell(x, y, z, 0);
        }

        // Vertex of a cell at this level, or (up = 1) of the cell one level up that covers it. Same rules as SurfaceNets.
        private int Cell(int x, int y, int z, int up)
        {
            int id = ((((up << 6) | (x + 8)) << 6) | (y + 8)) << 6 | (z + 8);
            if (_vertex.TryGetValue(id, out int known)) return known;
            int s = 1 << up, sx = x << up, sy = y << up, sz = z << up;
            double a = At(sx, sy, sz), b = At(sx + s, sy, sz), c = At(sx, sy + s, sz), d = At(sx + s, sy + s, sz),
                e = At(sx, sy, sz + s), f = At(sx + s, sy, sz + s), g = At(sx, sy + s, sz + s), h = At(sx + s, sy + s, sz + s);
            int level = _key.Level + up;
            if (level == 0 && _field.Height == null) // full detail is exactly what collision uses (a planet's level 0 is meshed by this mesher for both)
            {
                double q = _field.VoxelSize;
                a = DensityField.Quantise(a, q); b = DensityField.Quantise(b, q); c = DensityField.Quantise(c, q); d = DensityField.Quantise(d, q);
                e = DensityField.Quantise(e, q); f = DensityField.Quantise(f, q); g = DensityField.Quantise(g, q); h = DensityField.Quantise(h, q);
                _exact = true;
            }
            else _exact = false;
            double px = 0, py = 0, pz = 0;
            int n = 0;
            Cross(a, b, 0, 0, 0, 0, ref px, ref py, ref pz, ref n); Cross(c, d, 0, 0, 1, 0, ref px, ref py, ref pz, ref n);
            Cross(e, f, 0, 0, 0, 1, ref px, ref py, ref pz, ref n); Cross(g, h, 0, 0, 1, 1, ref px, ref py, ref pz, ref n);
            Cross(a, c, 1, 0, 0, 0, ref px, ref py, ref pz, ref n); Cross(b, d, 1, 1, 0, 0, ref px, ref py, ref pz, ref n);
            Cross(e, g, 1, 0, 0, 1, ref px, ref py, ref pz, ref n); Cross(f, h, 1, 1, 0, 1, ref px, ref py, ref pz, ref n);
            Cross(a, e, 2, 0, 0, 0, ref px, ref py, ref pz, ref n); Cross(b, f, 2, 1, 0, 0, ref px, ref py, ref pz, ref n);
            Cross(c, g, 2, 0, 1, 0, ref px, ref py, ref pz, ref n); Cross(d, h, 2, 1, 1, 0, ref px, ref py, ref pz, ref n);
            if (n == 0) { _vertex[id] = -1; return -1; }
            double u = Step(px / n), v = Step(py / n), w = Step(pz / n);
            double voxel = _field.VoxelSize * (1 << level);
            _pos.Add((((double)_key.Coord.X * N + sx) / s + u) * voxel);
            _pos.Add((((double)_key.Coord.Y * N + sy) / s + v) * voxel);
            _pos.Add((((double)_key.Coord.Z * N + sz) / s + w) * voxel);
            double gx = Lerp2(b - a, d - c, f - e, h - g, v, w), gy = Lerp2(c - a, d - b, g - e, h - f, u, w), gz = Lerp2(e - a, f - b, g - c, h - d, u, v);
            double l = Math.Sqrt(gx * gx + gy * gy + gz * gz);
            if (l < 1e-12) { gx = 0; gy = -1; gz = 0; l = 1; }
            _normal.Add((float)(-gx / l)); _normal.Add((float)(-gy / l)); _normal.Add((float)(-gz / l));
            _moves.Add(level > 0 || _field.Height != null);
            _size.Add(voxel);
            return _vertex[id] = _moves.Count - 1;
        }

        private static double Step(double f)
        {
            double i = Math.Floor(f * ChunkMesh.Lattice + 0.5);
            return (i < 8 ? 8 : i > ChunkMesh.Lattice - 8 ? ChunkMesh.Lattice - 8 : i) / ChunkMesh.Lattice;
        }

        private static double Lerp2(double a, double b, double c, double d, double u, double v) =>
            (a + (b - a) * u) * (1 - v) + (c + (d - c) * u) * v;

        private void Cross(double a, double b, int axis, double x, double y, double z, ref double sx, ref double sy, ref double sz, ref int n)
        {
            if (_exact ? a > 0 == b > 0 : Rock(a) == Rock(b)) return;
            double t = a / (a - b);
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            n++;
            if (axis == 0) { sx += t; sy += y; sz += z; }
            else if (axis == 1) { sx += x; sy += t; sz += z; }
            else { sx += x; sy += y; sz += t; }
        }

        // Moves lower-detail vertices onto the surface. Depends only on each vertex's own position, so both sides of a border agree.
        private void Project(bool edits)
        {
            var list = new List<int>();
            for (int i = 0; i < _moves.Count; i++) if (_moves[i]) list.Add(i);
            ProjectionCache cache = _projections;
            if (cache == null || list.Count == 0) { Project(edits, list); return; }
            // a vertex's result depends only on its own start (and the field), so interior vertices, which a neighbour's level
            // can't change, are reused; only the rest (the border strip, or everything after a dig) is projected again
            var found = cache.Get(_key.Level, _key.Coord, _field, edits);
            var miss = new List<int>();
            var starts = new ProjectionCache.Vertex[list.Count];
            for (int k = 0; k < list.Count; k++)
            {
                int i = list[k];
                var v = new ProjectionCache.Vertex(_pos[3 * i], _pos[3 * i + 1], _pos[3 * i + 2], _normal[3 * i], _normal[3 * i + 1], _normal[3 * i + 2], _size[i]);
                starts[k] = v;
                if (found != null && found.TryGetValue(v, out ProjectionCache.Vertex e))
                {
                    _pos[3 * i] = e.X; _pos[3 * i + 1] = e.Y; _pos[3 * i + 2] = e.Z;
                    _normal[3 * i] = e.NX; _normal[3 * i + 1] = e.NY; _normal[3 * i + 2] = e.NZ;
                    System.Threading.Interlocked.Increment(ref Reused);
                }
                else miss.Add(i);
            }
            if (miss.Count == 0) { LastEvaluations = _grid.Count; return; }
            Project(edits, miss);
            var add = new Dictionary<ProjectionCache.Vertex, ProjectionCache.Vertex>(miss.Count);
            for (int k = 0, m = 0; k < list.Count && m < miss.Count; k++)
            {
                int i = list[k];
                if (i != miss[m]) continue;
                m++;
                add[starts[k]] = new ProjectionCache.Vertex(_pos[3 * i], _pos[3 * i + 1], _pos[3 * i + 2], _normal[3 * i], _normal[3 * i + 1], _normal[3 * i + 2], 0);
            }
            cache.Put(_key.Level, _key.Coord, _field, edits, found, add);
        }

        private void Project(bool edits, List<int> list)
        {
            if (list.Count == 0) { LastEvaluations = _grid.Count; return; }
            long t0 = Profile.Now();
            int all = list.Count;
            if (_field.Height != null)
            {
                // the exact surface along each vertex's own direction: one height each, where no edit can change it
                var rest = new List<int>();
                EditTree tree = _field.Edits;
                foreach (int i in list)
                {
                    var p = new Double3(_pos[3 * i], _pos[3 * i + 1], _pos[3 * i + 2]);
                    double l = p.Length;
                    if (!(l > 0)) { rest.Add(i); continue; }
                    Double3 dir = p * (1 / l);
                    double hgt = _field.Height(dir);
                    Double3 q = dir * hgt;
                    if ((!tree.IsEmpty || _field.Volume != null) && Touched(tree, p, q)) { rest.Add(i); continue; }
                    _pos[3 * i] = q.X; _pos[3 * i + 1] = q.Y; _pos[3 * i + 2] = q.Z;
                    System.Threading.Interlocked.Increment(ref Radial);
                }
                LastEvaluations = _grid.Count + list.Count;
                System.Threading.Interlocked.Add(ref RadialGrid.Evaluations, list.Count);
                System.Threading.Interlocked.Add(ref Moved, rest.Count);
                list = rest;
                Profile.Add(Profile.ProjectRadial, t0, all);
                t0 = Profile.Now();
                if (list.Count == 0) return;
            }
            else LastEvaluations = _grid.Count;
            try { ProjectField(edits, list); } finally { Profile.Add(Profile.ProjectField, t0, list.Count); }
        }

        private void ProjectField(bool edits, List<int> list)
        {
            double h = _field.VoxelSize * 0.5;
            var start = new double[list.Count * 3];
            for (int k = 0; k < list.Count; k++) for (int j = 0; j < 3; j++) start[3 * k + j] = _pos[3 * list[k] + j];
            for (int pass = 0; pass < 3; pass++)
            {
                Gather(list, h);
                _field.EvaluatePoints(_points, edits, _key.Level > 0);
                double[] d = _points.D;
                for (int k = 0, p = 0; k < list.Count; k++, p += 7)
                {
                    int i = list[k];
                    double gx = (d[p + 1] - d[p + 2]) / (2 * h), gy = (d[p + 3] - d[p + 4]) / (2 * h), gz = (d[p + 5] - d[p + 6]) / (2 * h);
                    double l2 = gx * gx + gy * gy + gz * gz;
                    if (!(l2 > 0.04) || l2 > 1e6) continue;
                    if (pass > 0)
                    {
                        double l = Math.Sqrt(l2);
                        _normal[3 * i] = (float)(-gx / l); _normal[3 * i + 1] = (float)(-gy / l); _normal[3 * i + 2] = (float)(-gz / l);
                    }
                    if (pass == 2) continue;
                    double t = -d[p] / l2, max = _size[i] * 0.5;
                    Move(3 * i, start[3 * k], t * gx, max); Move(3 * i + 1, start[3 * k + 1], t * gy, max); Move(3 * i + 2, start[3 * k + 2], t * gz, max);
                }
            }
        }

        /// <summary>Whether any full-detail chunk with edits touches the box around a vertex's start and its place on the
        /// surface, grown by a chunk. A pure function of the two points, so both sides of a border decide alike.</summary>
        private bool Touched(EditTree tree, Double3 a, Double3 b)
        {
            double cs = _field.ChunkSize;
            if (_field.Volume != null)
            {
                Double3 mid = (a + b) * 0.5;
                double r = (a - b).Length * 0.5 + 2 * cs * 1.7320508075688772;
                if (_field.Volume(mid, r))
                {
                    System.Threading.Interlocked.Increment(ref TouchedVolume[Math.Min(_key.Level, 15)]);
                    return true;
                }
            }
            int x0 = (int)Math.Floor(Math.Min(a.X, b.X) / cs) - 1, x1 = (int)Math.Floor(Math.Max(a.X, b.X) / cs) + 1;
            int y0 = (int)Math.Floor(Math.Min(a.Y, b.Y) / cs) - 1, y1 = (int)Math.Floor(Math.Max(a.Y, b.Y) / cs) + 1;
            int z0 = (int)Math.Floor(Math.Min(a.Z, b.Z) / cs) - 1, z1 = (int)Math.Floor(Math.Max(a.Z, b.Z) / cs) + 1;
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 4096) { System.Threading.Interlocked.Increment(ref TouchedLarge); return true; }
            for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if (tree.Find(0, new ChunkCoord(x, y, z)) != null) { System.Threading.Interlocked.Increment(ref TouchedEdits); return true; }
            return false;
        }

        private void Move(int i, double from, double by, double max)
        {
            double p = _pos[i] + by;
            _pos[i] = p < from - max ? from - max : p > from + max ? from + max : p;
        }

        private void Gather(List<int> list, double h)
        {
            Sphere(list, out Double3 center, out double radius);
            _points.SetPoints(list.Count * 7, center, radius + h * 1.01);
            for (int k = 0, p = 0; k < list.Count; k++)
                for (int j = 0; j < 7; j++, p++)
                {
                    int i = 3 * list[k];
                    _points.X[p] = _pos[i] + (j == 1 ? h : j == 2 ? -h : 0);
                    _points.Y[p] = _pos[i + 1] + (j == 3 ? h : j == 4 ? -h : 0);
                    _points.Z[p] = _pos[i + 2] + (j == 5 ? h : j == 6 ? -h : 0);
                }
        }

        private void Sphere(List<int> list, out Double3 center, out double radius)
        {
            double x0 = 1e300, y0 = 1e300, z0 = 1e300, x1 = -1e300, y1 = -1e300, z1 = -1e300;
            foreach (int i in list)
            {
                x0 = Math.Min(x0, _pos[3 * i]); x1 = Math.Max(x1, _pos[3 * i]);
                y0 = Math.Min(y0, _pos[3 * i + 1]); y1 = Math.Max(y1, _pos[3 * i + 1]);
                z0 = Math.Min(z0, _pos[3 * i + 2]); z1 = Math.Max(z1, _pos[3 * i + 2]);
            }
            center = new Double3((x0 + x1) / 2, (y0 + y1) / 2, (z0 + z1) / 2);
            radius = new Double3(x1 - x0, y1 - y0, z1 - z0).Length / 2 * 1.000001;
        }

        private LodMesh Finish(LodSurface surface, bool edits)
        {
            int n = _moves.Count;
            var used = new int[n];
            foreach (int t in _tris) used[t] = -1;
            int count = 0;
            for (int i = 0; i < n; i++) if (used[i] < 0) used[i] = ++count;
            double size = _field.ChunkSize * (1 << _key.Level), o = surface.OriginStep;
            double Snap(int c) => o > 0 ? Math.Floor((c + 0.5) * size / o + 0.5) * o : 0;
            var m = new LodMesh
            {
                Key = _key, Positions = new float[3 * count], Normals = new float[3 * count], Uv = new float[2 * count], Open = new float[count],
                Triangles = new int[_tris.Count],
                Origin = new Double3(Snap(_key.Coord.X), Snap(_key.Coord.Y), Snap(_key.Coord.Z))
            };
            // Depth below the original surface: the shape without edits.
            var all = new List<int>();
            for (int i = 0; i < n; i++) if (used[i] > 0) all.Add(i);
            Sphere(all, out Double3 center, out double radius);
            _points.SetPoints(count, center, radius);
            for (int k = 0; k < count; k++) { _points.X[k] = _pos[3 * all[k]]; _points.Y[k] = _pos[3 * all[k] + 1]; _points.Z[k] = _pos[3 * all[k] + 2]; }
            // A coarse vertex can end a little below the true surface. It is dug rock only if digging changed the density there.
            double[] dug = null;
            if (edits)
            {
                _field.EvaluatePoints(_points, true, _key.Level > 0);
                dug = new double[count];
                Array.Copy(_points.D, dug, count);
                _points.SetPoints(count, center, radius);
                for (int k = 0; k < count; k++) { _points.X[k] = _pos[3 * all[k]]; _points.Y[k] = _pos[3 * all[k] + 1]; _points.Z[k] = _pos[3 * all[k] + 2]; }
            }
            // the undug depth is only needed where something was dug
            if (edits) (_field.Undug ?? _field.Shape).Evaluate(_points);
            double span = Math.Max(1e-6, surface.HighestRadius - surface.LowestRadius);
            for (int k = 0; k < count; k++)
            {
                int i = all[k];
                var p = new Double3(_pos[3 * i], _pos[3 * i + 1], _pos[3 * i + 2]);
                m.Positions[3 * k] = (float)(p.X - m.Origin.X); m.Positions[3 * k + 1] = (float)(p.Y - m.Origin.Y); m.Positions[3 * k + 2] = (float)(p.Z - m.Origin.Z);
                for (int j = 0; j < 3; j++) m.Normals[3 * k + j] = _normal[3 * i + j];
                double l = p.Length, dot = l > 0 ? (p.X * _normal[3 * i] + p.Y * _normal[3 * i + 1] + p.Z * _normal[3 * i + 2]) / l : 1;
                double open = dug == null || dug[k] > _points.D[k] - 0.5 * _field.VoxelSize ? 1 : 1 - Clamp((_points.D[k] - _field.VoxelSize) / surface.DarkDepth);
                m.Uv[2 * k] = (float)Clamp(1 - dot);
                m.Uv[2 * k + 1] = (float)Clamp((l - surface.LowestRadius) / span);
                m.Open[k] = (float)open;
            }
            for (int i = 0; i < m.Triangles.Length; i++) m.Triangles[i] = used[_tris[i]] - 1;
            if (KeepExact)
            {
                m.Exact = new double[3 * count];
                for (int k = 0; k < count; k++) for (int j = 0; j < 3; j++) m.Exact[3 * k + j] = _pos[3 * all[k] + j];
            }
            return m;
        }

        private static double Clamp(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
    }
}

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Each piece's projected vertices, from start (position, normal, cell size) to end (position, normal), kept across rebuilds of
    /// the same node with other neighbour levels. Keyed by level and coordinate; an entry is valid only for the field, edit tree
    /// and volume it was made with, so a dig or an undo (a different tree) never reads a stale one. Size-limited: the oldest
    /// pieces go first. Thread-safe.
    /// </summary>
    public sealed class ProjectionCache
    {
        public readonly struct Vertex : System.IEquatable<Vertex>
        {
            public readonly double X, Y, Z, Size;
            public readonly float NX, NY, NZ;
            public Vertex(double x, double y, double z, float nx, float ny, float nz, double size) { X = x; Y = y; Z = z; NX = nx; NY = ny; NZ = nz; Size = size; }
            public bool Equals(Vertex o) => X.Equals(o.X) && Y.Equals(o.Y) && Z.Equals(o.Z) && NX.Equals(o.NX) && NY.Equals(o.NY) && NZ.Equals(o.NZ) && Size.Equals(o.Size);
            public override bool Equals(object obj) => obj is Vertex v && Equals(v);
            public override int GetHashCode() => unchecked(((X.GetHashCode() * 397 ^ Y.GetHashCode()) * 397 ^ Z.GetHashCode()) * 397 ^ NX.GetHashCode());
        }

        private sealed class Entry
        {
            public DensityField Field; public EditTree Edits; public object Volume; public bool WithEdits;
            public Dictionary<Vertex, Vertex> Map;
        }

        private readonly Dictionary<LodCache.Key, Entry> _entries = new Dictionary<LodCache.Key, Entry>();
        private readonly Queue<LodCache.Key> _order = new Queue<LodCache.Key>();
        private readonly int _maxVertices;
        private long _vertices;

        public ProjectionCache(int maxVertices = 400000) { _maxVertices = maxVertices; }

        public long Vertices { get { lock (_entries) return _vertices; } }

        /// <summary>The piece's map if made with this field state, else null. Read-only for the caller.</summary>
        public Dictionary<Vertex, Vertex> Get(int level, ChunkCoord c, DensityField field, bool edits)
        {
            lock (_entries)
                return _entries.TryGetValue(new LodCache.Key(level, c), out Entry e) && Valid(e, field, edits) ? e.Map : null;
        }

        private static bool Valid(Entry e, DensityField field, bool edits) =>
            e.Field == field && e.Edits == field.Edits && ReferenceEquals(e.Volume, field.Volume) && e.WithEdits == edits;

        /// <summary>Stores <paramref name="old"/> (what <see cref="Get"/> returned) plus <paramref name="add"/>.</summary>
        public void Put(int level, ChunkCoord c, DensityField field, bool edits, Dictionary<Vertex, Vertex> old, Dictionary<Vertex, Vertex> add)
        {
            Dictionary<Vertex, Vertex> map = add;
            if (old != null) { map = new Dictionary<Vertex, Vertex>(old); foreach (var kv in add) map[kv.Key] = kv.Value; }
            if (map.Count > _maxVertices / 4) return;
            var key = new LodCache.Key(level, c);
            lock (_entries)
            {
                if (_entries.TryGetValue(key, out Entry e)) _vertices -= e.Map.Count;
                else _order.Enqueue(key);
                _entries[key] = new Entry { Field = field, Edits = field.Edits, Volume = field.Volume, WithEdits = edits, Map = map };
                _vertices += map.Count;
                while (_vertices > _maxVertices && _order.Count > 0)
                {
                    LodCache.Key k = _order.Dequeue();
                    if (_entries.TryGetValue(k, out Entry gone)) { _vertices -= gone.Map.Count; _entries.Remove(k); }
                }
            }
        }

        public void Clear() { lock (_entries) { _entries.Clear(); _order.Clear(); _vertices = 0; } }
    }
}
