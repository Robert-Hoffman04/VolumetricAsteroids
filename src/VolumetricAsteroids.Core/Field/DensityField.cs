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
        /// <summary>(centre, radius, full): whether the volume stage keeps every rounded value of the ground in the ball (see
        /// PlanetBuild.VolumeKeeps); lets boxes and chunks a shell or cave can't reach skip their per-sample check. Optional.</summary>
        public Func<Double3, double, double, bool> Keeps;
        /// <summary>The ground before digs and caves, for the depth that gives exposed walls the dug look; null: <see cref="Shape"/>.</summary>
        public Shape Undug;

        /// <summary>Whether the volume stage may change the density in the node of a level or one touching it.</summary>
        public bool HasVolumeNear(int level, ChunkCoord c)
        {
            if (Volume == null) return false;
            double size = ChunkSize * (1 << level), half = size * 0.5;
            var center = new Double3(c.X * size + half, c.Y * size + half, c.Z * size + half);
            double r = (3 * half + VoxelSize * (4 << level)) * 1.7320508075688772 * 1.000001;
            r += GridPad(level, center, r);
            if (!Volume(center, r)) return false;
            // the volume stage reaches the ball but keeps every value under saturation exactly (a shell's ceiling far under the
            // ground): the node reads the ground alone, from the direction grid, as on a planet without a volume stage
            return !(Undug != null && Keeps != null && Keeps(center, r, 127 / PerVoxel * VoxelSize));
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
        public void SampleLevel(int level, int ox, int oy, int oz, int n, bool edits, SampleBlock scratch, double[] result, RadialGrid grid) =>
            SampleLevel(level, ox, oy, oz, n, edits, scratch, result, grid, null);

        /// <summary>As above; 'ground' (a direction grid) lets coarse samples of a planet with caves read the ground from it where no
        /// cut can reach (see <see cref="CoarseGround"/>).</summary>
        public void SampleLevel(int level, int ox, int oy, int oz, int n, bool edits, SampleBlock scratch, double[] result, RadialGrid grid, RadialGrid ground)
        {
            scratch.SetGrid(ox, oy, oz, n, VoxelSize * (1 << level));
            long tp = Profile.Now();
            double[] undug = null;
            if (grid != null && Height != null) { grid.Densities(Height, GridStep(level), scratch); Profile.Add(Profile.SGridDens, tp, scratch.Count); }
            else if (grid == null && CoarseGround(level, ground))
            {
                long tq = Profile.Now();
                byte[] mask = _gridMask.Value;
                if (mask.Length < n * n * n) _gridMask.Value = mask = new byte[n * n * n];
                Array.Clear(mask, 0, n * n * n);
                GroundBoxes(level, ox, oy, oz, n, mask);
                Profile.Add(Profile.SGroundBoxes, tq); tq = Profile.Now();
                int exact = 0;
                for (int i = 0, m = n * n * n; i < m; i++) if (mask[i] == 0) exact++;
                if (exact == n * n * n) { Undug.Evaluate(scratch); Profile.Add(Profile.SUndug, tq, exact); }
                else
                {
                    double step = GridStep(level);
                    SampleBlock sub = exact > 0 ? _exactGround.Value : null;
                    if (sub != null) sub.SetPoints(exact, scratch.Center, scratch.Radius);
                    for (int i = 0, k = 0, m = n * n * n; i < m; i++)
                    {
                        double x = scratch.X[i], y = scratch.Y[i], z = scratch.Z[i];
                        if (mask[i] != 0) scratch.D[i] = ground.Interpolated(Height, step, x, y, z) - Math.Sqrt(x * x + y * y + z * z);
                        else { sub.X[k] = x; sub.Y[k] = y; sub.Z[k] = z; k++; }
                    }
                    Profile.Add(Profile.SGroundGrid, tq, n * n * n - exact); tq = Profile.Now();
                    if (sub != null)
                    {
                        Undug.Evaluate(sub);
                        for (int i = 0, k = 0, m = n * n * n; i < m; i++) if (mask[i] == 0) scratch.D[i] = sub.D[k++];
                    }
                    Profile.Add(Profile.SUndug, tq, exact);
                }
                if (edits && Volume != null)
                {
                    undug = _undugMany.Value;
                    if (undug.Length < n * n * n) _undugMany.Value = undug = new double[n * n * n];
                    Array.Copy(scratch.D, undug, n * n * n);
                }
                long ta = Profile.Now();
                Shape.EvaluateAfterStart(scratch);
                Profile.Add(Profile.SAfter, ta, n * n * n);
            }
            else if (edits && Volume != null && Undug != null && Shape.StartsWith(Undug))
            {
                // the ground comes out of the same evaluation, for the samples in chunks the volume stage lowers (CaveSample):
                // one ground evaluation per sample instead of two, the second a one-point block per sample
                undug = _undugMany.Value;
                if (undug.Length < n * n * n) _undugMany.Value = undug = new double[n * n * n];
                Shape.Evaluate(scratch, Undug, undug);
            }
            else Shape.Evaluate(scratch);
            Profile.Add(Profile.SEval, tp); tp = Profile.Now();
            EditTree tree = _edits;
            EditNode last = null;
            ChunkCoord at = default;
            bool found = false, cave = false;
            byte[] plain = null;
            // a block no dig touches reads exactly as with no digs at all: the same bound-decided boxes, not a chunk check per sample
            // (once anything was dug, every block touching a subsurface ocean's shell anywhere on the body took the slow path)
            if (edits && Volume != null && (tree.IsEmpty || NoEditsAround(tree, level, ox, oy, oz, n)))
            {
                plain = _plain.Value;
                if (plain.Length < n * n * n) _plain.Value = plain = new byte[n * n * n];
                Array.Clear(plain, 0, n * n * n);
                PlainBoxes(level, ox, oy, oz, n, 0, 0, 0, n, plain);
                // saturated rock the bound can't decide (a shell's ceiling or floor band) reads as dug deep rock at every level, as a
                // level-0 chunk there would: the shape's rounded value, so neighbouring levels agree
                for (int i = 0, m = n * n * n; i < m; i++) if (plain[i] == 3) plain[i] = 2;
            }
            Profile.Add(Profile.SPlain, tp); tp = Profile.Now();
            // the whole block by one bound: where no chunk it touches can be lowered by the volume stage (dug ground far above a
            // subsurface ocean's ceiling), no sample asks its own chunk - a coarse block's samples each fall in their own chunk,
            // millions of chunk checks per dig's rebuild
            bool noCave = edits && Volume != null
                && NoCaveIn(new Double3((ox << level) * VoxelSize, (oy << level) * VoxelSize, (oz << level) * VoxelSize),
                            new Double3(((ox + n - 1) << level) * VoxelSize, ((oy + n - 1) << level) * VoxelSize, ((oz + n - 1) << level) * VoxelSize));
            for (int z = 0, p = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++, p++)
                    {
                        double d = scratch.D[p];
                        if (plain != null && plain[p] == 2) { int q = Quantise(d, VoxelSize); if (q < 127) d = WithEdits(DugDeep, (sbyte)q); } // as CaveSample in saturated rock
                        else if (edits && (plain == null || plain[p] == 0))
                        {
                            int sx = (ox + x) << level, sy = (oy + y) << level, sz = (oz + z) << level;
                            ChunkCoord c = ChunkCoord.FromCell(sx, sy, sz);
                            if (!found || !c.Equals(at)) { last = tree.Find(0, c); at = c; found = true; cave = last == null && !noCave && VolumeChunk(c); }
                            if (last != null) d = WithEdits(d, last.At(sx & 15, sy & 15, sz & 15));
                            else if (cave) d = CaveSample(d, sx * VoxelSize, sy * VoxelSize, sz * VoxelSize, undug != null ? undug[p] : double.NaN); // as a dug chunk's
                        }
                        result[p] = d;
                    }
            Profile.Add(Profile.SLoop, tp);
        }

        /// <summary>Whether no node of the tree at this level within one chunk of the block's samples has edits.</summary>
        private static bool NoEditsAround(EditTree tree, int level, int ox, int oy, int oz, int n)
        {
            for (int z = (oz >> 4) - 1; z <= ((oz + n - 1) >> 4) + 1; z++)
                for (int y = (oy >> 4) - 1; y <= ((oy + n - 1) >> 4) + 1; y++)
                    for (int x = (ox >> 4) - 1; x <= ((ox + n - 1) >> 4) + 1; x++)
                        if (tree.Find(level, new ChunkCoord(x, y, z)) != null) return false;
            return true;
        }

        private readonly ThreadLocal<int[]> _manyIdx = new ThreadLocal<int[]>(() => new int[0]), _manyTmp = new ThreadLocal<int[]>(() => new int[0]);
        private readonly ThreadLocal<byte[]> _gridMask = new ThreadLocal<byte[]>(() => new byte[0]);
        private readonly ThreadLocal<SampleBlock> _exactGround = new ThreadLocal<SampleBlock>(() => new SampleBlock());

        /// <summary>
        /// Whether coarse samples of this level may read the planet's ground from a direction grid where the volume stage can't
        /// reach (level 0 is always exact). Which samples do is decided per globally aligned box of the level (side one node,
        /// split down to two samples) by <see cref="Keeps"/>, so it depends only on the position and level: neighbouring nodes
        /// agree on shared samples, and a finer node's border samples, taken at the coarser level, follow that level's rule.
        /// The cuts are then applied to that ground as to the exact one.
        /// </summary>
        private bool CoarseGround(int level, RadialGrid ground) =>
            level > 0 && ground != null && Height != null && Undug != null && Keeps != null && Shape.StartsWith(Undug);

        // Marks (1) the samples of a level's n^3 block at (ox, oy, oz) whose aligned box the volume stage can't lower.
        private void GroundBoxes(int level, int ox, int oy, int oz, int n, byte[] mask)
        {
            const int B = ChunkCoord.Size;
            for (int bz = Floor(oz, B); bz <= Floor(oz + n - 1, B); bz++)
                for (int by = Floor(oy, B); by <= Floor(oy + n - 1, B); by++)
                    for (int bx = Floor(ox, B); bx <= Floor(ox + n - 1, B); bx++)
                        GroundBox(level, ox, oy, oz, n, bx * B, by * B, bz * B, B, mask);
        }

        private static int Floor(int a, int b) => a >= 0 ? a / b : -((-a + b - 1) / b);

        private void GroundBox(int level, int ox, int oy, int oz, int n, int x0, int y0, int z0, int m, byte[] mask)
        {
            int ax = Math.Max(x0, ox), bx = Math.Min(x0 + m, ox + n), ay = Math.Max(y0, oy), by = Math.Min(y0 + m, oy + n);
            int az = Math.Max(z0, oz), bz = Math.Min(z0 + m, oz + n);
            if (ax >= bx || ay >= by || az >= bz) return;
            double st = VoxelSize * (1 << level), h = (m - 1) * 0.5;
            var c = new Double3((x0 + h) * st, (y0 + h) * st, (z0 + h) * st);
            if (Keeps(c, h * st * 1.7320508075688772 * 1.000001, 127 / PerVoxel * VoxelSize))
            {
                for (int z = az; z < bz; z++) for (int y = ay; y < by; y++) for (int x = ax; x < bx; x++) mask[((z - oz) * n + y - oy) * n + x - ox] = 1;
                return;
            }
            if (m <= 2) return;
            int k = m / 2;
            for (int o = 0; o < 8; o++) GroundBox(level, ox, oy, oz, n, x0 + (o & 1) * k, y0 + (o >> 1 & 1) * k, z0 + (o >> 2) * k, k, mask);
        }

        private readonly ThreadLocal<double[]> _undugMany = new ThreadLocal<double[]>(() => new double[0]);
        private readonly ThreadLocal<byte[]> _plain = new ThreadLocal<byte[]>(() => new byte[0]);

        // Marks the samples of a box of a level's n^3 grid (corner x, y, z, side m) whose chunks the volume stage can't lower, by one
        // bound per box, splitting boxes larger than two chunks; the rest are left for the per-chunk test.
        // A box is marked 1 when its chunks keep the shape's values, 2 when every chunk is dug deep in rock (CaveState).
        private void PlainBoxes(int level, int ox, int oy, int oz, int n, int x, int y, int z, int m, byte[] plain)
        {
            int mx = Math.Min(m, n - x), my = Math.Min(m, n - y), mz = Math.Min(m, n - z);
            if (mx <= 0 || my <= 0 || mz <= 0) return;
            double st = VoxelSize * (1 << level);
            int state = CaveState(new Double3((ox + x) * st, (oy + y) * st, (oz + z) * st), new Double3((ox + x + mx - 1) * st, (oy + y + my - 1) * st, (oz + z + mz - 1) * st));
            // an undecided band in saturated rock reads as dug deep rock (see SampleLevel), whatever the box's size: no split
            if (state == 3) { for (int k = z; k < z + mz; k++) for (int j = y; j < y + my; j++) for (int i = x; i < x + mx; i++) plain[(k * n + j) * n + i] = 3; return; }
            if (state == 1 || state == 2)
            {
                for (int k = z; k < z + mz; k++) for (int j = y; j < y + my; j++) for (int i = x; i < x + mx; i++) plain[(k * n + j) * n + i] = (byte)state;
                return;
            }
            if (m <= 1 || (m - 1) * st <= 2 * ChunkSize) return;
            int h = (m + 1) / 2;
            for (int o = 0; o < 8; o++) PlainBoxes(level, ox, oy, oz, n, x + (o & 1) * h, y + (o >> 1 & 1) * h, z + (o >> 2) * h, h, plain);
        }

        /// <summary>One sample of a level (index in that level's steps), as <see cref="SampleLevel(int, int, int, int, int, bool, SampleBlock, double[], RadialGrid)"/> gives it.</summary>
        public double SampleAt(int level, int ix, int iy, int iz, bool edits, RadialGrid grid, SampleBlock scratch) =>
            SampleAt(level, ix, iy, iz, edits, grid, scratch, null);

        /// <summary>As above, with the coarse ground rule of <see cref="SampleLevel(int, int, int, int, int, bool, SampleBlock, double[], RadialGrid, RadialGrid)"/>.</summary>
        public double SampleAt(int level, int ix, int iy, int iz, bool edits, RadialGrid grid, SampleBlock scratch, RadialGrid ground)
        {
            double step = VoxelSize * (1 << level), x = ix * step, y = iy * step, z = iz * step, d, undug = double.NaN;
            if (grid != null && Height != null) d = grid.Interpolated(Height, GridStep(level), x, y, z) - Math.Sqrt(x * x + y * y + z * z);
            else if (CoarseGround(level, ground))
            {
                byte[] mask = _gridMask.Value;
                if (mask.Length < 1) _gridMask.Value = mask = new byte[1];
                mask[0] = 0;
                GroundBoxes(level, ix, iy, iz, 1, mask);
                scratch.SetGrid(ix, iy, iz, 1, step);
                if (mask[0] != 0) scratch.D[0] = ground.Interpolated(Height, GridStep(level), x, y, z) - Math.Sqrt(x * x + y * y + z * z);
                else Undug.Evaluate(scratch);
                undug = scratch.D[0];
                Shape.EvaluateAfterStart(scratch);
                d = scratch.D[0];
            }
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
                else if (VolumeChunk(c)) d = CaveSample(d, sx * VoxelSize, sy * VoxelSize, sz * VoxelSize, undug);
            }
            return d;
        }

        /// <summary>
        /// <see cref="SampleAt(int, int, int, int, bool, RadialGrid, SampleBlock, RadialGrid)"/> of many samples of one level, each
        /// exactly as that gives it, the shape evaluated once for all of them (operations read only each sample's position) and the
        /// ground boxes of <see cref="GroundBoxes"/> asked once per aligned box that holds any of them.
        /// </summary>
        public void SampleAtMany(int level, int count, int[] ix, int[] iy, int[] iz, bool edits, RadialGrid grid, SampleBlock scratch, RadialGrid ground, double[] result)
        {
            if (count == 0) return;
            double step = VoxelSize * (1 << level);
            double[] undug = null;
            if (grid != null && Height != null)
            {
                for (int i = 0; i < count; i++)
                {
                    double x = ix[i] * step, y = iy[i] * step, z = iz[i] * step;
                    result[i] = grid.Interpolated(Height, GridStep(level), x, y, z) - Math.Sqrt(x * x + y * y + z * z);
                }
            }
            else
            {
                double x0 = double.MaxValue, y0 = x0, z0 = x0, x1 = -x0, y1 = x1, z1 = x1;
                for (int i = 0; i < count; i++)
                {
                    double x = ix[i] * step, y = iy[i] * step, z = iz[i] * step;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); z0 = Math.Min(z0, z); z1 = Math.Max(z1, z);
                }
                var center = new Double3((x0 + x1) * 0.5, (y0 + y1) * 0.5, (z0 + z1) * 0.5);
                double radius = new Double3(x1 - x0, y1 - y0, z1 - z0).Length * 0.5 * 1.000001;
                scratch.SetPoints(count, center, radius);
                for (int i = 0; i < count; i++) { scratch.X[i] = ix[i] * step; scratch.Y[i] = iy[i] * step; scratch.Z[i] = iz[i] * step; }
                if (CoarseGround(level, ground))
                {
                    byte[] mask = _gridMask.Value;
                    if (mask.Length < count) _gridMask.Value = mask = new byte[count];
                    Array.Clear(mask, 0, count);
                    int[] idx = _manyIdx.Value, tmp = _manyTmp.Value;
                    if (idx.Length < count) { _manyIdx.Value = idx = new int[count]; _manyTmp.Value = tmp = new int[count]; }
                    for (int i = 0; i < count; i++) idx[i] = i;
                    const int B = ChunkCoord.Size;
                    // the aligned top boxes holding any sample, each with its samples
                    Array.Sort(idx, 0, count, System.Collections.Generic.Comparer<int>.Create((a, b) =>
                    {
                        int c = Floor(iz[a], B).CompareTo(Floor(iz[b], B)); if (c != 0) return c;
                        c = Floor(iy[a], B).CompareTo(Floor(iy[b], B)); if (c != 0) return c;
                        c = Floor(ix[a], B).CompareTo(Floor(ix[b], B)); return c != 0 ? c : a.CompareTo(b);
                    }));
                    for (int from = 0; from < count;)
                    {
                        int bx = Floor(ix[idx[from]], B), by = Floor(iy[idx[from]], B), bz = Floor(iz[idx[from]], B), to = from + 1;
                        while (to < count && Floor(ix[idx[to]], B) == bx && Floor(iy[idx[to]], B) == by && Floor(iz[idx[to]], B) == bz) to++;
                        GroundBoxOf(level, ix, iy, iz, idx, tmp, from, to, bx * B, by * B, bz * B, B, mask);
                        from = to;
                    }
                    int exact = 0;
                    for (int i = 0; i < count; i++) if (mask[i] == 0) exact++;
                    SampleBlock sub = exact > 0 ? _exactGround.Value : null;
                    if (sub != null) sub.SetPoints(exact, center, radius);
                    for (int i = 0, k = 0; i < count; i++)
                    {
                        double x = scratch.X[i], y = scratch.Y[i], z = scratch.Z[i];
                        if (mask[i] != 0) scratch.D[i] = ground.Interpolated(Height, GridStep(level), x, y, z) - Math.Sqrt(x * x + y * y + z * z);
                        else { sub.X[k] = x; sub.Y[k] = y; sub.Z[k] = z; k++; }
                    }
                    if (sub != null)
                    {
                        Undug.Evaluate(sub);
                        for (int i = 0, k = 0; i < count; i++) if (mask[i] == 0) scratch.D[i] = sub.D[k++];
                    }
                    undug = _undugMany.Value;
                    if (undug.Length < count) _undugMany.Value = undug = new double[count];
                    Array.Copy(scratch.D, undug, count);
                    Shape.EvaluateAfterStart(scratch);
                }
                else Shape.Evaluate(scratch);
                Array.Copy(scratch.D, result, count);
            }
            if (!edits) return;
            for (int i = 0; i < count; i++)
            {
                int sx = ix[i] << level, sy = iy[i] << level, sz = iz[i] << level;
                ChunkCoord c = ChunkCoord.FromCell(sx, sy, sz);
                EditNode e = _edits.Find(0, c);
                if (e != null) result[i] = WithEdits(result[i], e.At(sx & 15, sy & 15, sz & 15));
                else if (VolumeChunk(c)) result[i] = CaveSample(result[i], sx * VoxelSize, sy * VoxelSize, sz * VoxelSize, undug != null ? undug[i] : double.NaN);
            }
        }

        // As GroundBox for the samples idx[from..to), all in the aligned box at (x0, y0, z0) of side m: the same boxes asked, those
        // holding none of the samples left out (a sample's mark depends only on the boxes holding it)
        private void GroundBoxOf(int level, int[] ix, int[] iy, int[] iz, int[] idx, int[] tmp, int from, int to, int x0, int y0, int z0, int m, byte[] mask)
        {
            if (from >= to) return;
            double st = VoxelSize * (1 << level), h = (m - 1) * 0.5;
            var c = new Double3((x0 + h) * st, (y0 + h) * st, (z0 + h) * st);
            if (Keeps(c, h * st * 1.7320508075688772 * 1.000001, 127 / PerVoxel * VoxelSize))
            {
                for (int k = from; k < to; k++) mask[idx[k]] = 1;
                return;
            }
            if (m <= 2) return;
            int half = m / 2;
            int[] start = new int[9], put = new int[8];
            for (int k = from; k < to; k++) put[Child(ix, iy, iz, idx[k], x0, y0, z0, half)]++;
            start[0] = from;
            for (int o = 0; o < 8; o++) { start[o + 1] = start[o] + put[o]; put[o] = start[o]; }
            for (int k = from; k < to; k++) { int i = idx[k]; tmp[put[Child(ix, iy, iz, i, x0, y0, z0, half)]++] = i; }
            Array.Copy(tmp, from, idx, from, to - from);
            for (int o = 0; o < 8; o++)
                GroundBoxOf(level, ix, iy, iz, idx, tmp, start[o], start[o + 1], x0 + (o & 1) * half, y0 + (o >> 1 & 1) * half, z0 + (o >> 2) * half, half, mask);
        }

        private static int Child(int[] ix, int[] iy, int[] iz, int i, int x0, int y0, int z0, int half) =>
            (ix[i] >= x0 + half ? 1 : 0) | (iy[i] >= y0 + half ? 2 : 0) | (iz[i] >= z0 + half ? 4 : 0);

        /// <summary>
        /// Whether the volume stage lowers a sample of a level-0 chunk below the ground (<see cref="Undug"/>), as a dig that stores the
        /// chunk would. Such a chunk's samples read exactly as a dug one's: see <see cref="CaveSample"/>.
        /// </summary>
        /// <summary>
        /// Whether no level-0 chunk touching the box [lo, hi] can be one <see cref="VolumeChunk"/> lowers: the volume stage stays out
        /// of it, or the box is deep in rock the shape's bound keeps saturated (a subsurface ocean's crust far from its ceiling and
        /// floor). Decides a coarse node with one bound instead of a chunk lookup per vertex; same answer as asking every chunk.
        /// </summary>
        private bool NoCaveIn(Double3 lo, Double3 hi) => CaveState(lo, hi) == 1;

        // Undug value standing in for saturated rock: WithEdits of it and a rounded value below saturation is that value.
        private const double DugDeep = 1e9;

        /// <summary>
        /// The box [lo, hi] by bounds alone: 1 when no level-0 chunk touching it can be lowered (<see cref="NoCaveIn"/>); 2 when it lies
        /// in saturated undug rock (a shell's gap) and the shape stays under saturation there, so every chunk is lowered (the shape
        /// differs from the undug, so the volume stage is active) and every sample is the shape's rounded value; 3 when it lies in
        /// saturated undug rock but the shape's bound can't decide it (a shell's ceiling or floor band); 0 otherwise.
        /// </summary>
        private int CaveState(Double3 lo, Double3 hi)
        {
            if (Volume == null) return 1;
            Double3 c = (lo + hi) * 0.5;
            double r = (hi - lo).Length * 0.5 + (ChunkSize + 2 * VoxelSize) * 1.7320508075688772 * 1.000001;
            if (!Volume(c, r)) return 1;
            double full = 127 / PerVoxel * VoxelSize, under = 126.4 / PerVoxel * VoxelSize;
            if (Undug == null) return 0;
            Interval ub = Undug.Bound(c, r);
            // saturated undug air can't be lowered further, nor can a shape saturated in rock: no chunk there is dug
            if (ub.Hi <= -full) return 1;
            Interval sb = Shape.Bound(c, r);
            // the ground's surface is in the box: the volume stage's own bound (a shell's ceiling hundreds of metres down) decides it
            if (ub.Lo < full) return sb.Lo >= full || Keeps != null && Keeps(c, r, full) ? 1 : 0;
            return sb.Lo >= full ? 1 : sb.Hi < under ? 2 : 3;
        }

        /// <summary>
        /// Whether <see cref="CaveState"/> of the box is not 0, asking only the bounds that decide that: under the ground's saturated
        /// band (deep rock) every state but 0 follows from the ground's bound alone, without the volume stage's two bounds.
        /// </summary>
        private bool CaveStateNonZero(Double3 lo, Double3 hi)
        {
            if (Volume == null) return true;
            Double3 c = (lo + hi) * 0.5;
            double r = (hi - lo).Length * 0.5 + (ChunkSize + 2 * VoxelSize) * 1.7320508075688772 * 1.000001;
            double full = 127 / PerVoxel * VoxelSize;
            if (Undug == null) return !Volume(c, r);
            Interval ub = Undug.Bound(c, r);
            if (ub.Hi <= -full || ub.Lo >= full) return true; // 1 there, or 1, 2 or 3 in deep rock
            if (!Volume(c, r)) return true;
            Interval sb = Shape.Bound(c, r);
            return sb.Lo >= full || Keeps != null && Keeps(c, r, full);
        }

        private bool VolumeChunk(ChunkCoord c)
        {
            if (Volume == null) return false;
            if (_caveChunks.TryGetValue(c, out bool known)) return known;
            long t0 = Profile.Now();
            try { return VolumeChunkUntimed(c); } finally { Profile.Add(Profile.VolumeChunk, t0); }
        }

        private bool VolumeChunkUntimed(ChunkCoord c)
        {
            double size = ChunkSize, half = size * 0.5;
            bool dug = false;
            var center = new Double3(c.X * size + half, c.Y * size + half, c.Z * size + half);
            // decided by bounds alone: not kept (a coarse node's samples each fall in their own chunk, and keeping millions of
            // those answers filled the heap until the game's collector crawled)
            if (!Volume(center, half * 1.7320508075688772 * 1.000001)) return false;
            {
                // Deep under the ground (a subsurface ocean's gap, kilometres of it) every undug sample is saturated rock, so
                // the chunk is dug exactly where the volume stage leaves a sample under saturation: decided by bounds where they
                // can, else by the volume stage's samples alone. Sampling both shapes for every such chunk took minutes per node.
                double r = (half + VoxelSize) * 1.7320508075688772 * 1.000001, full = 127 / PerVoxel * VoxelSize, under = 126.4 / PerVoxel * VoxelSize;
                bool deep = Undug != null && Undug.Bound(center, r).Lo >= full;
                Interval sb = deep ? Shape.Bound(center, r) : default;
                if (deep && sb.Hi < under) return true;
                if (deep && sb.Lo >= full) return false;
                // undecided deep rock (a shell's ceiling or floor band) counts as dug: a chunk with no sample under saturation reads
                // saturated either way (dug: its rounded 127 or more; undug: the shape, at least full), so only rounded values change
                // and the mesh doesn't; sampling the band chunk by chunk to tell them apart cost most of a coarse node's time
                if (deep) dug = true;
                else if (Undug != null && Keeps != null && Keeps(center, r, full)) dug = false; // same answer as both blocks' samples
                else
                {
                    var a = new SampleBlock();
                    a.SetGrid(c.X * 16, c.Y * 16, c.Z * 16, 16, VoxelSize);
                    if (Undug != null && Shape.CutsOnly(Undug))
                    {
                        // the shape is the least of the ground and the cuts, so a sample is lowered only where the cuts round under
                        // saturation and under the ground: the ground is asked only there (most chunks beside a tunnel: nowhere)
                        Shape.EvaluateCuts(a);
                        int m = 0;
                        int[] at = new int[a.Count];
                        for (int i = 0; i < a.Count; i++) if (Quantise(a.D[i], VoxelSize) < 127) at[m++] = i;
                        // in batches, deepest cut first: inside a tunnel the first batch decides it
                        if (m > 0)
                        {
                            double[] depth = new double[m];
                            for (int k = 0; k < m; k++) depth[k] = a.D[at[k]];
                            Array.Sort(depth, at, 0, m);
                            var g = new SampleBlock();
                            for (int from = 0; from < m && !dug; from += 64)
                            {
                                int count = Math.Min(64, m - from);
                                g.SetPoints(count, a.Center, a.Radius);
                                for (int k = 0; k < count; k++) { int i = at[from + k]; g.X[k] = a.X[i]; g.Y[k] = a.Y[i]; g.Z[k] = a.Z[i]; }
                                Undug.Evaluate(g);
                                for (int k = 0; k < count && !dug; k++) dug = Quantise(a.D[at[from + k]], VoxelSize) < Quantise(g.D[k], VoxelSize);
                            }
                        }
                    }
                    else if (Undug != null && Shape.StartsWith(Undug))
                    {
                        // both from one ground evaluation (exactly the values of two)
                        var g = new double[a.Count];
                        Shape.Evaluate(a, Undug, g);
                        for (int i = 0; i < a.Count && !dug; i++) dug = Quantise(a.D[i], VoxelSize) < Quantise(g[i], VoxelSize);
                    }
                    else
                    {
                        Shape.Evaluate(a);
                        var b = new SampleBlock();
                        b.SetGrid(c.X * 16, c.Y * 16, c.Z * 16, 16, VoxelSize);
                        (Undug ?? Shape).Evaluate(b);
                        for (int i = 0; i < a.Count && !dug; i++) dug = Quantise(a.D[i], VoxelSize) < Quantise(b.D[i], VoxelSize);
                    }
                }
            }
            _caveChunks[c] = dug;
            return dug;
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<ChunkCoord, bool> _caveChunks = new System.Collections.Concurrent.ConcurrentDictionary<ChunkCoord, bool>();
        private readonly ThreadLocal<SampleBlock> _undugOne = new ThreadLocal<SampleBlock>(() => new SampleBlock());

        /// <summary>A sample in a chunk the volume stage lowers: the ground with the volume stage's rounded value as its dug value.</summary>
        private double CaveSample(double shape, double x, double y, double z, double undug = double.NaN)
        {
            int q = Quantise(shape, VoxelSize);
            // rock the volume stage leaves saturated reads the shape's own value by every route (plain, banded, dug): which route a
            // sample takes depends on boxes around it, and saturated values still place a coarse level's vertices, so they must agree
            if (q == 127 || Undug == null) return WithEdits(shape, (sbyte)q);
            if (double.IsNaN(undug))
            {
                SampleBlock b = _undugOne.Value;
                b.SetGrid(0, 0, 0, 1, 1); b.X[0] = x; b.Y[0] = y; b.Z[0] = z;
                Undug.Evaluate(b);
                undug = b.D[0];
            }
            int g = Quantise(undug, VoxelSize);
            return WithEdits(undug, q < g ? (sbyte)q : (sbyte)127); // a dig stores only the samples it lowers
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
        public void EvaluatePoints(SampleBlock b, bool edits, SampleBlock corner, sbyte[] eight) => EvaluatePoints(b, edits, corner, eight, false);

        /// <summary>As <see cref="EvaluatePoints(SampleBlock, bool)"/>; coarse (a detail level above 0) also keeps the shape's value in
        /// saturated undug rock, as that level's samples do, while level 0 interpolates there as a dig does.</summary>
        public void EvaluatePoints(SampleBlock b, bool edits, bool coarse) => EvaluatePoints(b, edits, null, null, coarse);

        private void EvaluatePoints(SampleBlock b, bool edits, SampleBlock corner, sbyte[] eight, bool coarse)
        {
            long t0 = Profile.Now();
            try { EvaluatePointsUntimed(b, edits, corner, eight, coarse); } finally { Profile.Add(Profile.Points, t0, b.Count); }
        }

        private void EvaluatePointsUntimed(SampleBlock b, bool edits, SampleBlock corner, sbyte[] eight, bool coarse)
        {
            long t0 = Profile.Now();
            Shape.Evaluate(b);
            Profile.Add(Profile.PShape, t0, b.Count);
            if (!edits) return;
            EditTree tree = _edits;
            if (tree.IsEmpty && Volume == null) return;
            t0 = Profile.Now();
            if (corner == null) corner = new SampleBlock();
            if (eight == null) eight = new sbyte[8];
            int[] idx = new int[b.Count];
            for (int i = 0; i < idx.Length; i++) idx[i] = i;
            try { PointsIn(b, tree, idx, 0, idx.Length, corner, eight, coarse); } finally { Profile.Add(Profile.PEdits, t0, b.Count); }
        }

        // The points idx[from..to): a box of them the volume stage can't lower (by one bound) keeps the shape's values; a larger box is
        // split in eight, a small one asks each point's level-0 chunks.
        private void PointsIn(SampleBlock b, EditTree tree, int[] idx, int from, int to, SampleBlock corner, sbyte[] eight, bool coarse)
        {
            if (from >= to) return;
            // coarse with no digs: each point's own chunk decides (cached), and a box test can only agree with every point's, so
            // the boxes are skipped
            if (coarse && tree.IsEmpty) { PointsEach(b, tree, idx, from, to, corner, eight, coarse); return; }
            double x0 = double.MaxValue, y0 = x0, z0 = x0, x1 = -x0, y1 = x1, z1 = x1;
            for (int k = from; k < to; k++)
            {
                int i = idx[k];
                x0 = Math.Min(x0, b.X[i]); x1 = Math.Max(x1, b.X[i]); y0 = Math.Min(y0, b.Y[i]); y1 = Math.Max(y1, b.Y[i]); z0 = Math.Min(z0, b.Z[i]); z1 = Math.Max(z1, b.Z[i]);
            }
            // saturated undug rock (a shell's gap and bands) keeps the shape's own value above level 0, as those levels' samples do
            // (a box no chunk can be lowered in has only such boxes inside, so this is the answer of every point's own box below)
            if (tree.IsEmpty && CaveState(new Double3(x0, y0, z0), new Double3(x1, y1, z1)) == 1) return;
            double ext = Math.Max(x1 - x0, Math.Max(y1 - y0, z1 - z0));
            if (to - from > 8 && ext > 2 * ChunkSize)
            {
                // split at the box's middle into octants (in place)
                double mx = (x0 + x1) * 0.5, my = (y0 + y1) * 0.5, mz = (z0 + z1) * 0.5;
                int[] start = new int[9];
                int[] counts = new int[8];
                for (int k = from; k < to; k++) counts[Octant(b, idx[k], mx, my, mz)]++;
                start[0] = from;
                for (int o = 0; o < 8; o++) start[o + 1] = start[o] + counts[o];
                int[] tmp = new int[to - from];
                int[] put = new int[8];
                for (int o = 0; o < 8; o++) put[o] = start[o] - from;
                for (int k = from; k < to; k++) { int i = idx[k]; tmp[put[Octant(b, i, mx, my, mz)]++] = i; }
                Array.Copy(tmp, 0, idx, from, tmp.Length);
                for (int o = 0; o < 8; o++) PointsIn(b, tree, idx, start[o], start[o + 1], corner, eight, coarse);
                return;
            }
            PointsEach(b, tree, idx, from, to, corner, eight, coarse);
        }

        private void PointsEach(SampleBlock b, EditTree tree, int[] idx, int from, int to, SampleBlock corner, sbyte[] eight, bool coarse)
        {
            StateCache states = coarse && tree.IsEmpty ? States() : null;
            for (int k = from; k < to; k++)
            {
                int i = idx[k];
                double gx = b.X[i] / VoxelSize, gy = b.Y[i] / VoxelSize, gz = b.Z[i] / VoxelSize;
                int x = (int)Math.Floor(gx), y = (int)Math.Floor(gy), z = (int)Math.Floor(gz);
                // saturated undug rock keeps the shape's own value above level 0, as that level's samples do; decided by the
                // point's own chunk (a box fixed by its position), never by the batch it came in, so every node that moves a
                // shared border vertex moves it alike
                if (coarse && tree.IsEmpty && PointKeepsShape(x, y, z, states)) continue;
                bool near = false;
                if (!tree.IsEmpty)
                    for (int c = 0; c < 8 && !near; c++)
                        near = tree.Find(0, ChunkCoord.FromCell(x + (c & 1), y + (c >> 1 & 1), z + (c >> 2))) != null;
                // caves and overhangs read as digs do: interpolated from the voxel samples, so their rims come out alike
                if (!near && Volume != null)
                    for (int c = 0; c < 8 && !near; c++)
                    {
                        ChunkCoord cc = ChunkCoord.FromCell(x + (c & 1), y + (c >> 1 & 1), z + (c >> 2));
                        near = tree.Find(0, cc) == null && VolumeChunk(cc);
                    }
                if (!near) continue;
                b.D[i] = Interpolate(gx - x, gy - y, gz - z, x, y, z, corner, eight);
            }
        }

        // the thread's cache of chunk states, emptied if the shape's volume stage was replaced
        private StateCache States()
        {
            StateCache cache = _states.Value;
            if (cache.Volume != Volume || cache.Keeps != Keeps || cache.Undug != Undug)
            {
                Array.Clear(cache.Full, 0, StateCache.Slots);
                Array.Clear(cache.Box4.Full, 0, BoxCache.Slots); Array.Clear(cache.Box16.Full, 0, BoxCache.Slots);
                cache.Volume = Volume; cache.Keeps = Keeps; cache.Undug = Undug;
            }
            return cache;
        }

        private bool PointKeepsShape(int x, int y, int z, StateCache cache)
        {
            ChunkCoord c = ChunkCoord.FromCell(x, y, z);
            // a pure function of the chunk and the shape (never of edits): a vertex's stencil points and passes keep asking the
            // same few chunks, and each answer costs several bounds of the whole shape
            int slot = (int)(((uint)c.X * 73856093u ^ (uint)c.Y * 19349663u ^ (uint)c.Z * 83492791u) & (StateCache.Slots - 1));
            if (cache.Full[slot] && cache.Key[slot].Equals(c)) return cache.State[slot];
            double cs = ChunkSize;
            return Miss(c, cache, slot, cs);
        }

        private bool Miss(ChunkCoord c, StateCache cache, int slot, double cs)
        {
            // Deep rock or open sky over a box of 16 or 4 chunks a side is so over each chunk inside it (the chunk's ball lies in
            // the box's), so one bound decides them all: each such box asked once, still a pure function of the chunk
            bool state = Undug != null && Volume != null && (UndugSaturated(cache.Box16, c, 4) || UndugSaturated(cache.Box4, c, 2))
                || CaveStateNonZero(new Double3(c.X * cs, c.Y * cs, c.Z * cs), new Double3((c.X + 1) * cs, (c.Y + 1) * cs, (c.Z + 1) * cs));
            cache.Key[slot] = c; cache.State[slot] = state; cache.Full[slot] = true;
            return state;
        }

        /// <summary>Whether the undug shape is saturated (deep rock, or well above ground) all over the box of 2^shift chunks a
        /// side holding a chunk, padded as <see cref="CaveStateNonZero"/> pads a chunk.</summary>
        private bool UndugSaturated(BoxCache lc, ChunkCoord c, int shift)
        {
            int bx = c.X >> shift, by = c.Y >> shift, bz = c.Z >> shift;
            int slot = (int)(((uint)bx * 73856093u ^ (uint)by * 19349663u ^ (uint)bz * 83492791u) & (BoxCache.Slots - 1));
            if (lc.Full[slot] && lc.X[slot] == bx && lc.Y[slot] == by && lc.Z[slot] == bz) return lc.State[slot];
            double size = ChunkSize * (1 << shift);
            var lo = new Double3(bx * size, by * size, bz * size);
            Double3 center = lo + new Double3(size * 0.5, size * 0.5, size * 0.5);
            double r = size * 1.7320508075688772 * 0.5 + (ChunkSize + 2 * VoxelSize) * 1.7320508075688772 * 1.000001;
            double full = 127 / PerVoxel * VoxelSize;
            Interval ub = Undug.Bound(center, r);
            bool state = ub.Hi <= -full || ub.Lo >= full;
            lc.X[slot] = bx; lc.Y[slot] = by; lc.Z[slot] = bz; lc.State[slot] = state; lc.Full[slot] = true;
            return state;
        }

        private sealed class BoxCache
        {
            public const int Slots = 4096;
            public readonly bool[] Full = new bool[Slots], State = new bool[Slots];
            public readonly int[] X = new int[Slots], Y = new int[Slots], Z = new int[Slots];
        }

        private sealed class StateCache
        {
            public readonly BoxCache Box4 = new BoxCache(), Box16 = new BoxCache();
            // a piece's vertices ask a chunk each, pass after pass: room for several pieces' worth (4096 thrashed)
            public const int Slots = 32768;
            public Func<Double3, double, bool> Volume;
            public Func<Double3, double, double, bool> Keeps;
            public Shape Undug;
            public readonly bool[] Full = new bool[Slots];
            public readonly ChunkCoord[] Key = new ChunkCoord[Slots];
            public readonly bool[] State = new bool[Slots];
        }
        private readonly ThreadLocal<StateCache> _states = new ThreadLocal<StateCache>(() => new StateCache());

        private static int Octant(SampleBlock b, int i, double mx, double my, double mz) => (b.X[i] > mx ? 1 : 0) | (b.Y[i] > my ? 2 : 0) | (b.Z[i] > mz ? 4 : 0);

        // The last cells interpolated on this thread: a vertex's gradient points and its passes share their eight samples.
        private sealed class CellCache
        {
            public const int Slots = 4096;
            public EditTree Edits;
            public readonly bool[] Full = new bool[Slots];
            public readonly int[] X = new int[Slots], Y = new int[Slots], Z = new int[Slots];
            public readonly sbyte[] S = new sbyte[Slots * 8];
        }
        private readonly ThreadLocal<CellCache> _cells = new ThreadLocal<CellCache>(() => new CellCache());

        private double Interpolate(double u, double v, double w, int x, int y, int z, SampleBlock scratch, sbyte[] s)
        {
            CellCache cache = _cells.Value;
            EditTree tree = _edits;
            if (cache.Edits != tree) { Array.Clear(cache.Full, 0, cache.Full.Length); cache.Edits = tree; }
            int slot = (int)(((uint)x * 73856093u ^ (uint)y * 19349663u ^ (uint)z * 83492791u) & (CellCache.Slots - 1));
            if (cache.Full[slot] && cache.X[slot] == x && cache.Y[slot] == y && cache.Z[slot] == z) Array.Copy(cache.S, slot * 8, s, 0, 8);
            else
            {
                Sample(x, y, z, 2, scratch, s);
                Array.Copy(s, 0, cache.S, slot * 8, 8);
                cache.X[slot] = x; cache.Y[slot] = y; cache.Z[slot] = z; cache.Full[slot] = true;
            }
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
