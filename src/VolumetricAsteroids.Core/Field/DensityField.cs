using System;
using System.Threading;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// The asteroid's density: the shape, plus the chunks that digging has changed. Samples are signed bytes of signed distance,
    /// full scale at 2 voxels, positive in rock. Only lowered samples are stored, and emptied cubes as one mark, so memory follows the
    /// dug surface.
    /// Reading is safe from any thread while one thread digs.
    /// </summary>
    public sealed class DensityField
    {
        /// <summary>Sample value of a distance of one voxel.</summary>
        public const double PerVoxel = 63.5;

        // Replaced by every dig, never changed.
        private volatile EditTree _edits = EditTree.Empty;

        public Shape Shape { get; }
        /// <summary>Edge of a voxel in metres; fixed for the asteroid's life.</summary>
        public double VoxelSize { get; }

        /// <summary>A tighter enclosure of the density within a ball than the shape's own bound, if the shape has one (a planet: its
        /// height at the ball's direction and a largest slope). Only ever narrows <see cref="Bound"/>.</summary>
        public Func<Double3, double, Interval> Near;

        /// <summary>
        /// For a planet (the shape is exactly height(direction) - distance): the height along a direction. When set, detail
        /// levels sample the shape from a direction grid (<see cref="RadialGrid"/>) and their vertices are put exactly on the
        /// surface along their direction (moved in the 3D field next to edits). Level 0 too: colliders are built by the same
        /// mesher from the same samples, so the collision surface is the full-detail render surface.
        /// </summary>
        public Func<Double3, double> Height;
        /// <summary>
        /// For a planet with a volume stage (caves, overhangs): whether those operations may change the density within a ball.
        /// Where they may, nodes are treated as if edited: sampled and meshed from the 3D field, never from <see cref="Height"/>.
        /// </summary>
        public Func<Double3, double, bool> Volume;
        /// <summary>The ground before digs and caves, for the depth that gives exposed walls the dug look; null: <see cref="Shape"/>.</summary>
        public Shape Undug;

        /// <summary>Whether the volume stage may change the density in the node of a level or one touching it.</summary>
        public bool HasVolumeNear(int level, ChunkCoord c)
        {
            if (Volume == null) return false;
            double size = ChunkSize * (1 << level), half = size * 0.5;
            var center = new Double3(c.X * size + half, c.Y * size + half, c.Z * size + half);
            double r = (3 * half + VoxelSize * (4 << level)) * 1.7320508075688772 * 1.000001;
            return Volume(center, r + GridPad(level, center, r));
        }

        /// <summary>Radius that sets the direction grids' steps (the planet's).</summary>
        public double HeightRadius = 1;

        /// <summary>Face-coordinate step of a level's direction grid.</summary>
        public double GridStep(int level) => RadialGrid.Step(HeightRadius, VoxelSize * (2 << level)); // between one and two cells

        /// <summary>
        /// Radius to add to a ball so that a bound over it also holds the grid-sampled densities used for nodes up to this level
        /// and their coarser neighbours': an interpolated height is a blend of node heights whose directions are within
        /// <see cref="RadialGrid.Spread"/> of the point's, and a ball grown by distance times that angle holds those rays.
        /// </summary>
        public double GridPad(int level, Double3 c, double r) => Height == null ? 0 : (c.Length + r) * RadialGrid.Spread(GridStep(level + 1)) * 1.000001;

        /// <summary>The shape's bound of the density within a ball, narrowed by <see cref="Near"/>.</summary>
        public Interval Bound(Double3 c, double r)
        {
            Interval b = Shape.Bound(c, r);
            if (Near == null) return b;
            Interval e = Near(c, r);
            double lo = Math.Max(b.Lo, e.Lo), hi = Math.Min(b.Hi, e.Hi);
            return lo <= hi ? new Interval(lo, hi) : b;
        }

        /// <summary>All edits so far; setting it back to an earlier value undoes exactly what was dug since.</summary>
        public EditTree Edits { get => _edits; set => _edits = value ?? EditTree.Empty; }

        /// <summary>Chunks with lowered samples or nothing left in them.</summary>
        public int EditedChunkCount { get { EditTree e = _edits; return (int)Math.Min(int.MaxValue, e.Leaves + e.Voids); } }
        public double ChunkSize => VoxelSize * ChunkCoord.Size;

        public DensityField(Shape shape, double voxelSize)
        {
            if (!(voxelSize > 0)) throw new ArgumentOutOfRangeException(nameof(voxelSize));
            Shape = shape; VoxelSize = voxelSize;
        }

        public static sbyte Quantise(double distance, double voxel)
        {
            double v = Math.Floor(distance / voxel * PerVoxel + 0.5);
            return v >= 127 ? (sbyte)127 : v <= -127 ? (sbyte)-127 : (sbyte)v;
        }

        public ChunkCoord ChunkAt(Double3 p)
        {
            double s = ChunkSize;
            return new ChunkCoord((int)Math.Floor(p.X / s), (int)Math.Floor(p.Y / s), (int)Math.Floor(p.Z / s));
        }

        /// <summary>Fills n x n x n samples starting at a sample index, x fastest.</summary>
        public void Sample(int ox, int oy, int oz, int n, SampleBlock scratch, sbyte[] result)
        {
            scratch.SetGrid(ox, oy, oz, n, VoxelSize);
            Shape.Evaluate(scratch);
            int count = n * n * n;
            for (int i = 0; i < count; i++) result[i] = Quantise(scratch.D[i], VoxelSize);
            EditTree edits = _edits;
            if (edits.IsEmpty) return;
            ChunkCoord lo = ChunkCoord.FromCell(ox, oy, oz), hi = ChunkCoord.FromCell(ox + n - 1, oy + n - 1, oz + n - 1);
            for (int cz = lo.Z; cz <= hi.Z; cz++)
                for (int cy = lo.Y; cy <= hi.Y; cy++)
                    for (int cx = lo.X; cx <= hi.X; cx++)
                    {
                        EditNode e = edits.Find(0, new ChunkCoord(cx, cy, cz));
                        if (e == null) continue;
                        int bx = cx << 4, by = cy << 4, bz = cz << 4;
                        for (int z = Math.Max(oz, bz); z < Math.Min(oz + n, bz + 16); z++)
                            for (int y = Math.Max(oy, by); y < Math.Min(oy + n, by + 16); y++)
                                for (int x = Math.Max(ox, bx); x < Math.Min(ox + n, bx + 16); x++)
                                    {
                                    sbyte v = e.At(x - bx, y - by, z - bz);
                                    int p = ((z - oz) * n + y - oy) * n + x - ox;
                                    if (v < result[p]) result[p] = v;
                                }
                    }
        }

        /// <summary>False if the chunk certainly has no surface. Cheap: nothing is sampled.</summary>
        public bool MayHaveSurface(ChunkCoord c) => MayHaveSurface(0, c);

        /// <summary>For a node of a detail level: a cube of 16 cells, each 2^level voxels. Level 0 is a chunk.</summary>
        public bool MayHaveSurface(int level, ChunkCoord c) => MayHaveSurface(level, c, null);

        /// <summary>As above; with a grid, a planet node with no edits near is decided by <see cref="GridSide"/> (the grid is reset first).</summary>
        public bool MayHaveSurface(int level, ChunkCoord c, RadialGrid grid) => MayHaveSurface(level, c, grid, out _);

        /// <summary>As above; a node the grid finds may cross comes with its nodes' heights (see <see cref="GridSide(int, ChunkCoord, RadialGrid, bool, out GridPatch)"/>).</summary>
        public bool MayHaveSurface(int level, ChunkCoord c, RadialGrid grid, out GridPatch patch) => MayHaveSurface(level, c, grid, null, out patch);

        /// <summary>As above; the parent node's patch, if given, serves the nodes it has (every second one of this level's).</summary>
        public bool MayHaveSurface(int level, ChunkCoord c, RadialGrid grid, GridPatch parent, out GridPatch patch)
        {
            patch = null;
            if (grid != null && Height != null && !HasEditsNear(level, c))
            {
                // the shape's own single-cone bound first: cheap, and it settles most nodes well clear of the surface
                double gs = ChunkSize * (1 << level), gh = gs * 0.5;
                var gc = new Double3(c.X * gs + gh, c.Y * gs + gh, c.Z * gs + gh);
                double gr = (gh + VoxelSize * (2 << level)) * 1.7320508075688772 * 1.000001;
                Interval sb = Shape.Bound(gc, gr + GridPad(level, gc, gr));
                if (!(sb.Lo <= VoxelSize / PerVoxel && sb.Hi >= -VoxelSize / PerVoxel)) return false;
                grid.Reset();
                grid.Use(parent);
                int side = GridSide(level, c, grid, true, out patch);
                if (side == 0) return true;
                if (side != 2) return false;
            }
            EditTree edits = _edits;
            if (!edits.IsEmpty)
            {
                bool any = false, all = true;
                for (int i = 0; i < 27 && (!any || all); i++)
                {
                    EditNode n = edits.Find(level, new ChunkCoord(c.X + i % 3 - 1, c.Y + i / 3 % 3 - 1, c.Z + i / 9 - 1));
                    any |= n != null; all &= n == EditNode.Void;
                }
                if (any) return !all; // nothing is left here nor around it
            }
            double size = ChunkSize * (1 << level), half = size * 0.5, q = VoxelSize / PerVoxel;
            var center = new Double3(c.X * size + half, c.Y * size + half, c.Z * size + half);
            // samples from -1 to 16 reach one voxel beyond a chunk
            double r = (half + (level == 0 ? VoxelSize : VoxelSize * (2 << level))) * 1.7320508075688772 * 1.000001;
            Interval b = Bound(center, r + GridPad(level, center, r));
            return b.Lo <= q && b.Hi >= -q;
        }

        /// <summary>
        /// For a planet node of a level with no edits near: which side every sample its piece is meshed from lies on, from the
        /// direction grid's node heights alone (no 3D sampling, no cone bounds). The piece's samples (indices -2 to 18 of the
        /// level, its own grid and its coarser neighbour's) take their heights bilinearly from nodes of the level's grid within
        /// the footprint of the box's corners (the box lies in one face's convex cone, so its central projection is the hull of
        /// theirs), padded by two steps for the coarser grid; a blend stays within its nodes' range. So density at every sample
        /// lies within [min node - farthest radius, max node - nearest radius]: -1 all air, +1 all rock, 0 may cross, 2 not
        /// decidable here (box on several faces, around the centre: use the bounds). Nodes are kept in the grid, for the mesher to reuse.
        /// </summary>
        public int GridSide(int level, ChunkCoord c, RadialGrid grid) => GridSide(level, c, grid, false, out _);

        /// <summary>As above; with capture, a piece that may cross gets all its nodes in a patch (for its mesher), else null.</summary>
        public int GridSide(int level, ChunkCoord c, RadialGrid grid, bool capture, out GridPatch patch)
        {
            patch = null;
            if (Height == null || grid == null) return 2;
            double cell = VoxelSize * (1 << level), size = ChunkSize * (1 << level);
            double x0 = c.X * size - 2 * cell, y0 = c.Y * size - 2 * cell, z0 = c.Z * size - 2 * cell, w = size + 4 * cell;
            int face = -1;
            double smin = double.PositiveInfinity, smax = double.NegativeInfinity, tmin = smin, tmax = smax, rmax = 0;
            for (int i = 0; i < 8; i++)
            {
                double x = x0 + (i & 1) * w, y = y0 + (i >> 1 & 1) * w, z = z0 + (i >> 2) * w;
                if (x == 0 && y == 0 && z == 0) return 2;
                RadialGrid.Face(x, y, z, out int f, out double s, out double t);
                if (face >= 0 && f != face) return 2;
                face = f;
                double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z), m = Math.Max(ax, Math.Max(ay, az));
                // strictly inside the face's cone, so every point of the box takes this face (ties go to the earlier axis)
                if (f >= 2 && ax >= m || f >= 4 && ay >= m) return 2;
                if (s < smin) smin = s; if (s > smax) smax = s; if (t < tmin) tmin = t; if (t > tmax) tmax = t;
                rmax = Math.Max(rmax, Math.Sqrt(x * x + y * y + z * z));
            }
            double cx = Math.Max(x0, Math.Min(0, x0 + w)), cy = Math.Max(y0, Math.Min(0, y0 + w)), cz = Math.Max(z0, Math.Min(0, z0 + w));
            double rmin = Math.Sqrt(cx * cx + cy * cy + cz * cz);
            double step = GridStep(level);
            long i0 = (long)Math.Floor(smin / step) - 2, i1 = (long)Math.Floor(smax / step) + 3, j0 = (long)Math.Floor(tmin / step) - 2, j1 = (long)Math.Floor(tmax / step) + 3;
            if ((i1 - i0 + 1) * (j1 - j0 + 1) > 4096) return 2;
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity, q = VoxelSize / PerVoxel;
            if (capture)
            {
                patch = RadialGrid.Capture(grid, Height, face, step, i0, j0, (int)(i1 - i0 + 1), (int)(j1 - j0 + 1));
                foreach (double h in patch.H) { if (h < lo) lo = h; if (h > hi) hi = h; }
                if (hi - rmin < 0) { patch = null; return -1; }
                if (lo - rmax > q) { patch = null; return 1; }
                return 0;
            }
            for (long j = j0; j <= j1; j++)
                for (long i = i0; i <= i1; i++)
                {
                    double h = grid.Height(Height, face, i * step, j * step);
                    if (h < lo) lo = h;
                    if (h > hi) hi = h;
                    // both sides possible: stop early
                    if (hi - rmin >= 0 && lo - rmax <= q) return 0;
                }
            // samples are rock at density >= q/2 (see the mesher's Rock)
            if (hi - rmin < 0) return -1;
            if (lo - rmax > q) return 1;
            return 0;
        }

        /// <summary>Whether the node of a detail level, or one touching it, has edits.</summary>
        public bool HasEditsNear(int level, ChunkCoord c)
        {
            if (HasVolumeNear(level, c)) return true;
            EditTree edits = _edits;
            if (edits.IsEmpty) return false;
            for (int i = 0; i < 27; i++)
                if (edits.Find(level, new ChunkCoord(c.X + i % 3 - 1, c.Y + i / 3 % 3 - 1, c.Z + i / 9 - 1)) != null) return true;
            return false;
        }

        /// <summary>
        /// Removes a volume; returns where the surface may have changed, added to 'into' if given. Cost follows the surface of the
        /// volume: cubes deep inside it are emptied in one go, also where the original rock can't cheaply be told to be empty there.
        /// Digging only lowers samples, so the order of digs doesn't matter. If it throws, nothing is dug: a volume wholly
        /// outside the edit range, or with no valid box, throws ArgumentOutOfRangeException (see <see cref="CanDig"/>); of one
        /// partly outside, only the part within is dug.
        /// </summary>
        public ChangedChunks Dig(IDigShape dig, ChangedChunks into = null)
        {
            ChangedChunks changed = into ?? new ChangedChunks();
            EditTree edits = _edits;
            dig.Box(out Double3 min, out Double3 max);
            // a sample is lowered up to 2 voxels outside the volume
            double pad = 2 * VoxelSize;
            if (!CanDig(min, max, pad)) throw new ArgumentOutOfRangeException(nameof(dig), "the dig is wholly outside the edit range");
            var job = new DigJob { Dig = dig, Lo = Clamped(min, -pad), Hi = Clamped(max, pad), Changed = changed };
            int level = edits.Level;
            while (level < EditTree.MaxLevel && !(Fits(job.Lo, level) && Fits(job.Hi, level))) level++;
            EditNode[] roots = edits.RootsAt(level);
            bool any = false;
            for (int o = 0; o < 8; o++)
            {
                EditNode n = DigNode(job, level, EditTree.Root(o), roots[o]);
                any |= n != roots[o];
                roots[o] = n;
            }
            if (any) _edits = EditTree.Of(level, roots);
            return changed;
        }

        /// <summary>
        /// Whether a volume reaches the edit range, so <see cref="Dig"/> takes it. Only its part within the range is dug: there is
        /// no rock beyond it to dig.
        /// </summary>
        public bool CanDig(IDigShape dig)
        {
            dig.Box(out Double3 min, out Double3 max);
            return CanDig(min, max, 2 * VoxelSize);
        }

        // chunks from -2^MaxLevel to 2^MaxLevel - 1; NaN reaches nothing
        private bool CanDig(Double3 min, Double3 max, double pad)
        {
            const double m = 1 << EditTree.MaxLevel;
            bool Overlaps(double lo, double hi) { double a = Math.Floor((lo - pad) / ChunkSize), b = Math.Floor((hi + pad) / ChunkSize); return a <= b && b >= -m && a < m; }
            return Overlaps(min.X, max.X) && Overlaps(min.Y, max.Y) && Overlaps(min.Z, max.Z);
        }

        // the part within the edit range, which CanDig has found to overlap it
        private ChunkCoord Clamped(Double3 p, double pad)
        {
            int At(double x) { const int m = 1 << EditTree.MaxLevel; double c = Math.Floor((x + pad) / ChunkSize); return c >= m ? m - 1 : c >= -m ? (int)c : -m; }
            return new ChunkCoord(At(p.X), At(p.Y), At(p.Z));
        }

        private static bool Fits(ChunkCoord c, int l) => Math.Max(c.X, ~c.X) >> l <= 0 && Math.Max(c.Y, ~c.Y) >> l <= 0 && Math.Max(c.Z, ~c.Z) >> l <= 0;

        private sealed class DigJob
        {
            public IDigShape Dig;
            public ChunkCoord Lo, Hi;
            public ChangedChunks Changed;
            public readonly SampleBlock Block = new SampleBlock();
            public readonly sbyte[] Now = new sbyte[4096], Low = new sbyte[4096];
        }

        private EditNode DigNode(DigJob job, int level, ChunkCoord c, EditNode old)
        {
            if (old == EditNode.Void) return old;
            if (c.X > job.Hi.X >> level || c.Y > job.Hi.Y >> level || c.Z > job.Hi.Z >> level ||
                c.X < job.Lo.X >> level || c.Y < job.Lo.Y >> level || c.Z < job.Lo.Z >> level) return old;
            double size = ChunkSize * (1 << level), pad = 2 * VoxelSize, r = size * 0.8660254037844387 * 1.000001;
            var center = new Double3((c.X + 0.5) * size, (c.Y + 0.5) * size, (c.Z + 0.5) * size);
            if (job.Dig.UpperBound(center, r) < -pad) return old;
            Interval rock = Shape.Bound(center, r);
            if (rock.Hi < -pad) return old; // never had rock
            // Small cubes that may never have had rock are looked at exactly.
            if (job.Dig.LowerBound(center, r) > pad * 1.000001 && (level > 1 || rock.Lo > -pad))
            {
                job.Changed.Cubes.Add((level, c));
                return EditNode.Void;
            }
            if (level == 0) return DigChunk(job, c, old, rock.Lo > pad);
            EditNode[] kids = null;
            for (int k = 0; k < 8; k++)
            {
                EditNode was = old?.Kids[k], now = DigNode(job, level - 1, EditTree.Kid(c, k), was);
                if (now == was) continue;
                if (kids == null) kids = old == null ? new EditNode[8] : (EditNode[])old.Kids.Clone();
                kids[k] = now;
            }
            return kids == null ? old : EditNode.Join(kids, level);
        }

        private EditNode DigChunk(DigJob job, ChunkCoord c, EditNode old, bool solid)
        {
            const int n = ChunkCoord.Size;
            int ox = c.X * n, oy = c.Y * n, oz = c.Z * n;
            sbyte[] now = job.Now, low = job.Low;
            ulong check = old == null ? 0 : old.Check;
            if (solid)
                for (int i = 0; i < now.Length; i++) now[i] = 127;
            else
            {
                Original(c, job.Block, now);
                if (check == 0) check = Check(c, now);
            }
            if (old != null) old.Expand(low); else for (int i = 0; i < low.Length; i++) low[i] = EditNode.None;
            for (int i = 0; i < now.Length; i++) if (low[i] < now[i]) now[i] = low[i];
            int x0 = n, y0 = n, z0 = n, x1 = -1, y1 = -1, z1 = -1;
            double pad = 2 * VoxelSize, reach = VoxelSize * 2.6;
            for (int b = 0; b < 64; b++)
            {
                int bx = (b & 3) * 4, by = (b >> 2 & 3) * 4, bz = (b >> 4) * 4;
                var mid = new Double3((ox + bx + 1.5) * VoxelSize, (oy + by + 1.5) * VoxelSize, (oz + bz + 1.5) * VoxelSize);
                if (job.Dig.UpperBound(mid, reach) < -pad) continue;
                bool deep = job.Dig.LowerBound(mid, reach) > pad * 1.000001;
                for (int i = 0, at = EditNode.Corner(b); i < 64; i++)
                {
                    int p = at + EditNode.Inner(i);
                    if (now[p] == -127) continue;
                    int x = bx + (i & 3), y = by + (i >> 2 & 3), z = bz + (i >> 4);
                    sbyte v = deep ? (sbyte)-127 : Quantise(-job.Dig.Evaluate(new Double3(((double)ox + x) * VoxelSize, ((double)oy + y) * VoxelSize, ((double)oz + z) * VoxelSize)), VoxelSize);
                    if (v >= now[p]) continue;
                    now[p] = low[p] = v;
                    x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z);
                    x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); z1 = Math.Max(z1, z);
                }
            }
            if (x1 < 0) return old;
            // A chunk reads samples from -1 to 16, so an edit on a face also reaches the neighbour across it.
            for (int z = z0 == 0 ? -1 : 0; z <= (z1 == n - 1 ? 1 : 0); z++)
                for (int y = y0 == 0 ? -1 : 0; y <= (y1 == n - 1 ? 1 : 0); y++)
                    for (int x = x0 == 0 ? -1 : 0; x <= (x1 == n - 1 ? 1 : 0); x++)
                        job.Changed.Chunks.Add(new ChunkCoord(c.X + x, c.Y + y, c.Z + z));
            foreach (sbyte v in now) if (v != -127) return EditNode.Leaf(low, check);
            return EditNode.Void;
        }

        internal void Original(ChunkCoord c, SampleBlock block, sbyte[] s)
        {
            block.SetGrid(c.X * 16, c.Y * 16, c.Z * 16, 16, VoxelSize);
            Shape.Evaluate(block);
            for (int i = 0; i < s.Length; i++) s[i] = Quantise(block.D[i], VoxelSize);
        }

        /// <summary>Check value of the original rock in a chunk, never 0.</summary>
        internal ulong Check(ChunkCoord c, SampleBlock block)
        {
            var s = new sbyte[4096];
            Original(c, block, s);
            return Check(c, s);
        }

        private static ulong Check(ChunkCoord c, sbyte[] s)
        {
            ulong h = unchecked(14695981039346656037 ^ (ulong)(c.X * 73856093L) ^ (ulong)(c.Y * 19349663L) ^ (ulong)(c.Z * 83492791L));
            foreach (sbyte v in s) h = unchecked((h ^ (byte)v) * 1099511628211);
            return h == 0 ? 1 : h;
        }

        /// <summary>
        /// Densities in metres, not rounded, on a grid whose step is 2^level voxels. A value depends only on its position.
        /// </summary>
        public void SampleLevel(int level, int ox, int oy, int oz, int n, bool edits, SampleBlock scratch, double[] result) =>
            SampleLevel(level, ox, oy, oz, n, edits, scratch, result, null);

        /// <summary>As above; with a grid, a planet's levels above 0 sample the shape from its direction grid.</summary>
        public void SampleLevel(int level, int ox, int oy, int oz, int n, bool edits, SampleBlock scratch, double[] result, RadialGrid grid)
        {
            scratch.SetGrid(ox, oy, oz, n, VoxelSize * (1 << level));
            if (grid != null && Height != null) grid.Densities(Height, GridStep(level), scratch);
            else Shape.Evaluate(scratch);
            EditTree tree = _edits;
            EditNode last = null;
            ChunkCoord at = default;
            bool found = false, cave = false;
            for (int z = 0, p = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++, p++)
                    {
                        double d = scratch.D[p];
                        if (edits)
                        {
                            int sx = (ox + x) << level, sy = (oy + y) << level, sz = (oz + z) << level;
                            ChunkCoord c = ChunkCoord.FromCell(sx, sy, sz);
                            if (!found || !c.Equals(at)) { last = tree.Find(0, c); at = c; found = true; cave = last == null && VolumeChunk(c); }
                            if (last != null) d = WithEdits(d, last.At(sx & 15, sy & 15, sz & 15));
                            else if (cave) d = CaveSample(d, sx * VoxelSize, sy * VoxelSize, sz * VoxelSize); // as a dug chunk's
                        }
                        result[p] = d;
                    }
        }

        /// <summary>One sample of a level (index in that level's steps), as <see cref="SampleLevel(int, int, int, int, int, bool, SampleBlock, double[], RadialGrid)"/> gives it.</summary>
        public double SampleAt(int level, int ix, int iy, int iz, bool edits, RadialGrid grid, SampleBlock scratch)
        {
            double step = VoxelSize * (1 << level), x = ix * step, y = iy * step, z = iz * step, d;
            if (grid != null && Height != null) d = grid.Interpolated(Height, GridStep(level), x, y, z) - Math.Sqrt(x * x + y * y + z * z);
            else
            {
                scratch.SetGrid(ix, iy, iz, 1, step);
                Shape.Evaluate(scratch);
                d = scratch.D[0];
            }
            if (edits)
            {
                int sx = ix << level, sy = iy << level, sz = iz << level;
                ChunkCoord c = ChunkCoord.FromCell(sx, sy, sz);
                EditNode e = _edits.Find(0, c);
                if (e != null) d = WithEdits(d, e.At(sx & 15, sy & 15, sz & 15));
                else if (VolumeChunk(c)) d = CaveSample(d, sx * VoxelSize, sy * VoxelSize, sz * VoxelSize);
            }
            return d;
        }

        /// <summary>
        /// Whether the volume stage lowers a sample of a level-0 chunk below the ground (<see cref="Undug"/>), as a dig that stores the
        /// chunk would. Such a chunk's samples read exactly as a dug one's: see <see cref="CaveSample"/>.
        /// </summary>
        private bool VolumeChunk(ChunkCoord c)
        {
            if (Volume == null) return false;
            if (_caveChunks.TryGetValue(c, out bool known)) return known;
            double size = ChunkSize, half = size * 0.5;
            bool dug = false;
            if (Volume(new Double3(c.X * size + half, c.Y * size + half, c.Z * size + half), half * 1.7320508075688772 * 1.000001))
            {
                var a = new SampleBlock(); var b = new SampleBlock();
                a.SetGrid(c.X * 16, c.Y * 16, c.Z * 16, 16, VoxelSize); b.SetGrid(c.X * 16, c.Y * 16, c.Z * 16, 16, VoxelSize);
                Shape.Evaluate(a); (Undug ?? Shape).Evaluate(b);
                for (int i = 0; i < a.Count && !dug; i++) dug = Quantise(a.D[i], VoxelSize) < Quantise(b.D[i], VoxelSize);
            }
            _caveChunks[c] = dug;
            return dug;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<ChunkCoord, bool> _caveChunks = new System.Collections.Concurrent.ConcurrentDictionary<ChunkCoord, bool>();
        private readonly ThreadLocal<SampleBlock> _undugOne = new ThreadLocal<SampleBlock>(() => new SampleBlock());

        /// <summary>A sample in a chunk the volume stage lowers: the ground with the volume stage's rounded value as its dug value.</summary>
        private double CaveSample(double shape, double x, double y, double z)
        {
            int q = Quantise(shape, VoxelSize);
            if (Undug == null) return WithEdits(shape, (sbyte)q);
            SampleBlock b = _undugOne.Value;
            b.SetGrid(0, 0, 0, 1, 1); b.X[0] = x; b.Y[0] = y; b.Z[0] = z;
            Undug.Evaluate(b);
            int g = Quantise(b.D[0], VoxelSize);
            return WithEdits(b.D[0], q < g ? (sbyte)q : (sbyte)127); // a dig stores only the samples it lowers
        }

        private double WithEdits(double d, sbyte low)
        {
            int v = Math.Min(low, Quantise(d, VoxelSize));
            double m = v / PerVoxel * VoxelSize;
            return v == 127 ? Math.Max(d, m) : v == -127 ? Math.Min(d, m) : m;
        }

        /// <summary>
        /// Densities at scattered points: the shape's own value away from edits, else interpolated from the samples.
        /// </summary>
        public void EvaluatePoints(SampleBlock b, bool edits) => EvaluatePoints(b, edits, null, null);

        /// <summary>As <see cref="EvaluatePoints(SampleBlock, bool)"/>, with scratch for the interpolation given (a block and 8 sbytes) so
        /// nothing is allocated; either may be null to have it made when needed.</summary>
        public void EvaluatePoints(SampleBlock b, bool edits, SampleBlock corner, sbyte[] eight)
        {
            Shape.Evaluate(b);
            if (!edits) return;
            EditTree tree = _edits;
            if (tree.IsEmpty && Volume == null) return;
            for (int i = 0; i < b.Count; i++)
            {
                double gx = b.X[i] / VoxelSize, gy = b.Y[i] / VoxelSize, gz = b.Z[i] / VoxelSize;
                int x = (int)Math.Floor(gx), y = (int)Math.Floor(gy), z = (int)Math.Floor(gz);
                bool near = false;
                if (!tree.IsEmpty)
                    for (int k = 0; k < 8 && !near; k++)
                        near = tree.Find(0, ChunkCoord.FromCell(x + (k & 1), y + (k >> 1 & 1), z + (k >> 2))) != null;
                // caves and overhangs read as digs do: interpolated from the voxel samples, so their rims come out alike
                if (!near && Volume != null)
                    for (int k = 0; k < 8 && !near; k++)
                    {
                        ChunkCoord c = ChunkCoord.FromCell(x + (k & 1), y + (k >> 1 & 1), z + (k >> 2));
                        near = tree.Find(0, c) == null && VolumeChunk(c);
                    }
                if (!near) continue;
                if (corner == null) corner = new SampleBlock();
                if (eight == null) eight = new sbyte[8];
                b.D[i] = Interpolate(gx - x, gy - y, gz - z, x, y, z, corner, eight);
            }
        }

        private double Interpolate(double u, double v, double w, int x, int y, int z, SampleBlock scratch, sbyte[] s)
        {
            Sample(x, y, z, 2, scratch, s);
            double sum = 0;
            for (int i = 0; i < 8; i++)
                sum += s[i] * ((i & 1) == 0 ? 1 - u : u) * ((i & 2) == 0 ? 1 - v : v) * ((i & 4) == 0 ? 1 - w : w);
            return sum / PerVoxel * VoxelSize;
        }

        /// <summary>Density in metres at a point, interpolated from the samples. Clamped to 2 voxels.</summary>
        public double Evaluate(Double3 p)
        {
            double gx = p.X / VoxelSize, gy = p.Y / VoxelSize, gz = p.Z / VoxelSize;
            int x = (int)Math.Floor(gx), y = (int)Math.Floor(gy), z = (int)Math.Floor(gz);
            return Interpolate(gx - x, gy - y, gz - z, x, y, z, new SampleBlock(), new sbyte[8]);
        }
    }
}
