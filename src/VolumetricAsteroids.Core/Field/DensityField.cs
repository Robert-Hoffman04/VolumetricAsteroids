using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// The asteroid's density: the shape, plus the chunks that digging has changed. Samples are signed bytes of signed distance,
    /// full scale at 2 voxels, positive in rock. Only edited chunks are stored, so memory follows the dug volume.
    /// Reading is safe from any thread while one thread digs.
    /// </summary>
    public sealed class DensityField
    {
        /// <summary>Sample value of a distance of one voxel.</summary>
        public const double PerVoxel = 63.5;

        // Arrays are never changed once stored; an edit replaces them.
        private readonly ConcurrentDictionary<ChunkCoord, sbyte[]> _edited = new ConcurrentDictionary<ChunkCoord, sbyte[]>();

        public Shape Shape { get; }
        /// <summary>Edge of a voxel in metres; fixed for the asteroid's life.</summary>
        public double VoxelSize { get; }
        // Level and node of every edited chunk and the nodes above it, for skipping at lower detail.
        private readonly ConcurrentDictionary<(int, ChunkCoord), byte> _editedNodes = new ConcurrentDictionary<(int, ChunkCoord), byte>();
        private const int EditedLevels = 24;

        public int EditedChunkCount => _edited.Count;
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
            if (_edited.IsEmpty) return;
            ChunkCoord lo = ChunkCoord.FromCell(ox, oy, oz), hi = ChunkCoord.FromCell(ox + n - 1, oy + n - 1, oz + n - 1);
            for (int cz = lo.Z; cz <= hi.Z; cz++)
                for (int cy = lo.Y; cy <= hi.Y; cy++)
                    for (int cx = lo.X; cx <= hi.X; cx++)
                    {
                        if (!_edited.TryGetValue(new ChunkCoord(cx, cy, cz), out sbyte[] e)) continue;
                        int bx = cx << 4, by = cy << 4, bz = cz << 4;
                        for (int z = Math.Max(oz, bz); z < Math.Min(oz + n, bz + 16); z++)
                            for (int y = Math.Max(oy, by); y < Math.Min(oy + n, by + 16); y++)
                                for (int x = Math.Max(ox, bx); x < Math.Min(ox + n, bx + 16); x++)
                                    result[((z - oz) * n + y - oy) * n + x - ox] = e[(((z - bz) << 4) + y - by) * 16 + x - bx];
                    }
        }

        /// <summary>False if the chunk certainly has no surface. Cheap: nothing is sampled.</summary>
        public bool MayHaveSurface(ChunkCoord c)
        {
            if (!_edited.IsEmpty)
                for (int z = -1; z <= 1; z++)
                    for (int y = -1; y <= 1; y++)
                        for (int x = -1; x <= 1; x++)
                            if (_edited.ContainsKey(new ChunkCoord(c.X + x, c.Y + y, c.Z + z))) return true;
            double half = ChunkSize * 0.5, q = VoxelSize / PerVoxel;
            var center = new Double3(c.X * ChunkSize + half, c.Y * ChunkSize + half, c.Z * ChunkSize + half);
            // samples from -1 to 16 reach one voxel beyond the cube
            Interval i = Shape.Bound(center, (half + VoxelSize) * 1.7320508075688772 * 1.000001);
            return i.Lo <= q && i.Hi >= -q;
        }

        /// <summary>
        /// Removes a volume. Returns the chunks whose surface may have changed. Cost follows the dug volume. Digging only lowers
        /// samples, so the order of digs doesn't matter.
        /// </summary>
        public HashSet<ChunkCoord> Dig(IDigShape dig, Dictionary<ChunkCoord, sbyte[]> before = null)
        {
            var changed = new HashSet<ChunkCoord>();
            var block = new SampleBlock();
            dig.Box(out Double3 min, out Double3 max);
            // a sample is lowered up to 2 voxels outside the volume
            double pad = 2 * VoxelSize, s = ChunkSize;
            ChunkCoord lo = ChunkAt(min - new Double3(pad, pad, pad)), hi = ChunkAt(max + new Double3(pad, pad, pad));
            for (int cz = lo.Z; cz <= hi.Z; cz++)
                for (int cy = lo.Y; cy <= hi.Y; cy++)
                    for (int cx = lo.X; cx <= hi.X; cx++)
                    {
                        var c = new ChunkCoord(cx, cy, cz);
                        var center = new Double3((cx + 0.5) * s, (cy + 0.5) * s, (cz + 0.5) * s);
                        if (dig.UpperBound(center, s * 0.8660254037844387) < -pad) continue;
                        DigChunk(c, dig, block, changed, before);
                    }
            return changed;
        }

        private void Mark(ChunkCoord c)
        {
            for (int l = 0; l < EditedLevels; l++)
                if (!_editedNodes.TryAdd((l, new ChunkCoord(c.X >> l, c.Y >> l, c.Z >> l)), 0)) break;
        }

        /// <summary>An edited chunk's samples, never to be changed, or null.</summary>
        public sbyte[] Edited(ChunkCoord c) => _edited.TryGetValue(c, out sbyte[] e) ? e : null;

        /// <summary>Puts saved edits in, before the field is used.</summary>
        public void Load(IEnumerable<KeyValuePair<ChunkCoord, sbyte[]>> chunks)
        {
            foreach (KeyValuePair<ChunkCoord, sbyte[]> c in chunks) { _edited[c.Key] = c.Value; Mark(c.Key); }
        }

        /// <summary>Takes digs back: 'before' is what Dig filled, null for a chunk that had no edits.</summary>
        public void Restore(Dictionary<ChunkCoord, sbyte[]> before)
        {
            foreach (KeyValuePair<ChunkCoord, sbyte[]> b in before)
                if (b.Value == null) _edited.TryRemove(b.Key, out _);
                else _edited[b.Key] = b.Value;
        }

        private void DigChunk(ChunkCoord c, IDigShape dig, SampleBlock block, HashSet<ChunkCoord> changed, Dictionary<ChunkCoord, sbyte[]> before)
        {
            const int n = ChunkCoord.Size;
            int ox = c.X * n, oy = c.Y * n, oz = c.Z * n;
            var samples = new sbyte[n * n * n];
            Sample(ox, oy, oz, n, block, samples);
            int x0 = n, y0 = n, z0 = n, x1 = -1, y1 = -1, z1 = -1;
            for (int z = 0, p = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++, p++)
                    {
                        sbyte v = Quantise(-dig.Evaluate(new Double3(((double)ox + x) * VoxelSize, ((double)oy + y) * VoxelSize, ((double)oz + z) * VoxelSize)), VoxelSize);
                        if (v >= samples[p]) continue;
                        samples[p] = v;
                        x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); z0 = Math.Min(z0, z);
                        x1 = Math.Max(x1, x); y1 = Math.Max(y1, y); z1 = Math.Max(z1, z);
                    }
            if (x1 < 0) return;
            if (before != null && !before.ContainsKey(c)) before[c] = _edited.TryGetValue(c, out sbyte[] old) ? old : null;
            _edited[c] = samples;
            Mark(c);
            // A chunk reads samples from -1 to 16, so an edit on a face also reaches the neighbour across it.
            for (int z = z0 == 0 ? -1 : 0; z <= (z1 == n - 1 ? 1 : 0); z++)
                for (int y = y0 == 0 ? -1 : 0; y <= (y1 == n - 1 ? 1 : 0); y++)
                    for (int x = x0 == 0 ? -1 : 0; x <= (x1 == n - 1 ? 1 : 0); x++)
                        changed.Add(new ChunkCoord(c.X + x, c.Y + y, c.Z + z));
        }

        /// <summary>
        /// Like MayHaveSurface, for a node of a detail level: a cube of 16 cells, each 2^level voxels. Level 0 is a chunk.
        /// </summary>
        public bool MayHaveSurface(int level, ChunkCoord c)
        {
            if (HasEditsNear(level, c)) return true;
            double size = ChunkSize * (1 << level), half = size * 0.5, q = VoxelSize / PerVoxel;
            var center = new Double3(c.X * size + half, c.Y * size + half, c.Z * size + half);
            Interval i = Shape.Bound(center, (half + VoxelSize * (2 << level)) * 1.7320508075688772 * 1.000001);
            return i.Lo <= q && i.Hi >= -q;
        }

        /// <summary>Whether the node of a detail level, or one touching it, has edits.</summary>
        public bool HasEditsNear(int level, ChunkCoord c)
        {
            if (_editedNodes.IsEmpty) return false;
            for (int z = -1; z <= 1; z++)
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                        if (_editedNodes.ContainsKey((level, new ChunkCoord(c.X + x, c.Y + y, c.Z + z)))) return true;
            return false;
        }

        /// <summary>
        /// Densities in metres, not rounded, on a grid whose step is 2^level voxels. A value depends only on its position.
        /// </summary>
        public void SampleLevel(int level, int ox, int oy, int oz, int n, bool edits, SampleBlock scratch, double[] result)
        {
            scratch.SetGrid(ox, oy, oz, n, VoxelSize * (1 << level));
            Shape.Evaluate(scratch);
            for (int z = 0, p = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++, p++)
                    {
                        double d = scratch.D[p];
                        if (edits) d = WithEdits(d, (ox + x) << level, (oy + y) << level, (oz + z) << level);
                        result[p] = d;
                    }
        }

        private double WithEdits(double d, int x, int y, int z)
        {
            if (!_edited.TryGetValue(ChunkCoord.FromCell(x, y, z), out sbyte[] e)) return d;
            int v = e[(((z & 15) << 4) + (y & 15)) * 16 + (x & 15)];
            double m = v / PerVoxel * VoxelSize;
            return v == 127 ? Math.Max(d, m) : v == -127 ? Math.Min(d, m) : m;
        }

        /// <summary>
        /// Densities at scattered points: the shape's own value away from edits, else interpolated from the samples.
        /// </summary>
        public void EvaluatePoints(SampleBlock b, bool edits)
        {
            Shape.Evaluate(b);
            if (!edits) return;
            SampleBlock corner = null;
            for (int i = 0; i < b.Count; i++)
            {
                double gx = b.X[i] / VoxelSize, gy = b.Y[i] / VoxelSize, gz = b.Z[i] / VoxelSize;
                int x = (int)Math.Floor(gx), y = (int)Math.Floor(gy), z = (int)Math.Floor(gz);
                bool near = false;
                for (int k = 0; k < 8 && !near; k++)
                    near = _edited.ContainsKey(ChunkCoord.FromCell(x + (k & 1), y + (k >> 1 & 1), z + (k >> 2)));
                if (!near) continue;
                if (corner == null) corner = new SampleBlock();
                b.D[i] = Interpolate(gx - x, gy - y, gz - z, x, y, z, corner);
            }
        }

        private double Interpolate(double u, double v, double w, int x, int y, int z, SampleBlock scratch)
        {
            var s = new sbyte[8];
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
            return Interpolate(gx - x, gy - y, gz - z, x, y, z, new SampleBlock());
        }
    }
}
