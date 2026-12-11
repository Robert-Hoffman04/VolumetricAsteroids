using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>One connected solid component found by <see cref="RockSplitter"/>.</summary>
    public sealed class RockComponent
    {
        public int Label;
        public int CellCount;
        public double Share;
        public Double3 Centroid;
        public Double3 Min, Max;
    }

    /// <summary>
    /// Detects when digging has severed a volumetric asteroid into two or more disconnected solid components
    /// via a coarse 3D flood fill, and produces exact <see cref="IDigShape"/> masks that isolate each piece.
    /// </summary>
    public sealed class RockSplitResult
    {
        public int GridN { get; }
        public double HalfExtent { get; }
        public double CellSize { get; }
        public int[] Labels { get; }
        public List<RockComponent> Components { get; }

        public RockSplitResult(int n, double halfExtent, int[] labels, List<RockComponent> components)
        {
            GridN = n;
            HalfExtent = halfExtent;
            CellSize = (2.0 * halfExtent) / n;
            Labels = labels;
            Components = components;
        }

        /// <summary>Returns an <see cref="IDigShape"/> that removes all rock NOT belonging to the given component label.</summary>
        public IDigShape MaskKeeping(int keepLabel) => new DigOutsideComponent(this, keepLabel);
    }

    /// <summary>Dig shape whose signed distance is positive everywhere OUTSIDE the kept component (removing all other pieces).</summary>
    public sealed class DigOutsideComponent : IDigShape
    {
        private readonly RockSplitResult _split;
        private readonly int _keepLabel;
        private readonly Double3 _min, _max;

        public DigOutsideComponent(RockSplitResult split, int keepLabel)
        {
            _split = split;
            _keepLabel = keepLabel;
            // Bounding box of all OTHER components (padded by 2 cells so their surface transitions cleanly to empty)
            double pad = split.CellSize * 2.0;
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
            double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            foreach (RockComponent c in split.Components)
            {
                if (c.Label == keepLabel) continue;
                if (c.Min.X < x0) x0 = c.Min.X; if (c.Max.X > x1) x1 = c.Max.X;
                if (c.Min.Y < y0) y0 = c.Min.Y; if (c.Max.Y > y1) y1 = c.Max.Y;
                if (c.Min.Z < z0) z0 = c.Min.Z; if (c.Max.Z > z1) z1 = c.Max.Z;
            }
            if (x0 > x1) { _min = _max = default; }
            else
            {
                _min = new Double3(x0 - pad, y0 - pad, z0 - pad);
                _max = new Double3(x1 + pad, y1 + pad, z1 + pad);
            }
        }

        public void Box(out Double3 min, out Double3 max) { min = _min; max = _max; }

        public double UpperBound(Double3 center, double radius)
        {
            if (center.X + radius < _min.X || center.X - radius > _max.X ||
                center.Y + radius < _min.Y || center.Y - radius > _max.Y ||
                center.Z + radius < _min.Z || center.Z - radius > _max.Z)
                return -_split.CellSize;
            return _split.CellSize * 2.0;
        }

        public double LowerBound(Double3 center, double radius) => -_split.CellSize * 2.0;

        public double Evaluate(Double3 p)
        {
            int n = _split.GridN;
            double half = _split.HalfExtent;
            double inv = n / (2.0 * half);
            int ix = (int)Math.Floor((p.X + half) * inv);
            int iy = (int)Math.Floor((p.Y + half) * inv);
            int iz = (int)Math.Floor((p.Z + half) * inv);
            if (ix < 0 || ix >= n || iy < 0 || iy >= n || iz < 0 || iz >= n) return -10.0;
            int lbl = _split.Labels[(iz * n + iy) * n + ix];
            if (lbl == _keepLabel) return -_split.CellSize * 2.0;
            if (lbl > 0) return _split.CellSize * 2.0; // belongs to another solid component: remove it!
            // Empty cell: check 6-neighbors so we don't accidentally nibble the kept component's surface
            if (IsLabel(ix - 1, iy, iz, n, _keepLabel) || IsLabel(ix + 1, iy, iz, n, _keepLabel) ||
                IsLabel(ix, iy - 1, iz, n, _keepLabel) || IsLabel(ix, iy + 1, iz, n, _keepLabel) ||
                IsLabel(ix, iy, iz - 1, n, _keepLabel) || IsLabel(ix, iy, iz + 1, n, _keepLabel))
                return -_split.CellSize;
            return _split.CellSize;
        }

        private bool IsLabel(int x, int y, int z, int n, int lbl) =>
            x >= 0 && x < n && y >= 0 && y < n && z >= 0 && z < n && _split.Labels[(z * n + y) * n + x] == lbl;
    }

    public static class RockSplitter
    {
        /// <summary>
        /// Samples <paramref name="field"/> on a coarse 3D grid across [-extent, +extent]^3 and finds 6-connected solid components.
        /// Returns null if the rock is still a single connected piece (after filtering tiny dust flecks).
        /// </summary>
        public static RockSplitResult Analyze(DensityField field, double extent, double minShare = 0.02)
        {
            if (field == null || !(extent > 0)) return null;
            double half = extent + field.VoxelSize * 2.0;
            // Grid resolution: fine enough to resolve drill tunnels (~1-2 m), capped at 48^3 for ~2 ms runtime
            int n = (int)Math.Ceiling((2.0 * half) / Math.Max(field.VoxelSize, extent / 16.0));
            if (n < 20) n = 20;
            if (n > 48) n = 48;

            double step = (2.0 * half) / n;
            var solid = new byte[n * n * n];
            var block = new SampleBlock();
            var corner = new SampleBlock();
            var eight = new sbyte[8];

            // Evaluate slab-by-slab (n*n points per Z slice)
            int sliceN = n * n;
            int totalSolid = 0;
            for (int iz = 0; iz < n; iz++)
            {
                double z = -half + (iz + 0.5) * step;
                block.SetPoints(sliceN, new Double3(0, 0, z), half * 1.42 + step);
                double[] X = block.X, Y = block.Y, Z = block.Z;
                for (int iy = 0, idx = 0; iy < n; iy++)
                {
                    double y = -half + (iy + 0.5) * step;
                    for (int ix = 0; ix < n; ix++, idx++)
                    {
                        X[idx] = -half + (ix + 0.5) * step;
                        Y[idx] = y;
                        Z[idx] = z;
                    }
                }
                field.EvaluatePoints(block, true, corner, eight);
                double[] D = block.D;
                int baseIdx = iz * sliceN;
                for (int i = 0; i < sliceN; i++)
                {
                    if (D[i] > 0.0) { solid[baseIdx + i] = 1; totalSolid++; }
                }
            }
            if (totalSolid < 8) return null;

            var labels = new int[n * n * n];
            var queue = new int[totalSolid];
            var comps = new List<RockComponent>();
            int nextLabel = 1;

            for (int i = 0; i < solid.Length; i++)
            {
                if (solid[i] == 0 || labels[i] != 0) continue;
                int lbl = nextLabel++;
                int head = 0, tail = 0;
                queue[tail++] = i;
                labels[i] = lbl;
                double sx = 0, sy = 0, sz = 0;
                double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue;
                double x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;

                while (head < tail)
                {
                    int cur = queue[head++];
                    int iz = cur / sliceN;
                    int rem = cur - iz * sliceN;
                    int iy = rem / n;
                    int ix = rem - iy * n;
                    double px = -half + (ix + 0.5) * step;
                    double py = -half + (iy + 0.5) * step;
                    double pz = -half + (iz + 0.5) * step;
                    sx += px; sy += py; sz += pz;
                    if (px < x0) x0 = px; if (px > x1) x1 = px;
                    if (py < y0) y0 = py; if (py > y1) y1 = py;
                    if (pz < z0) z0 = pz; if (pz > z1) z1 = pz;

                    if (ix > 0) TryEnqueue(cur - 1, lbl, solid, labels, queue, ref tail);
                    if (ix + 1 < n) TryEnqueue(cur + 1, lbl, solid, labels, queue, ref tail);
                    if (iy > 0) TryEnqueue(cur - n, lbl, solid, labels, queue, ref tail);
                    if (iy + 1 < n) TryEnqueue(cur + n, lbl, solid, labels, queue, ref tail);
                    if (iz > 0) TryEnqueue(cur - sliceN, lbl, solid, labels, queue, ref tail);
                    if (iz + 1 < n) TryEnqueue(cur + sliceN, lbl, solid, labels, queue, ref tail);
                }

                comps.Add(new RockComponent
                {
                    Label = lbl,
                    CellCount = tail,
                    Centroid = new Double3(sx / tail, sy / tail, sz / tail),
                    Min = new Double3(x0, y0, z0),
                    Max = new Double3(x1, y1, z1),
                });
            }

            if (comps.Count <= 1) return null;
            // Filter out tiny dust flecks
            int minCells = Math.Max(4, (int)(totalSolid * minShare));
            var major = new List<RockComponent>();
            int majorTotal = 0;
            foreach (RockComponent c in comps)
                if (c.CellCount >= minCells) { major.Add(c); majorTotal += c.CellCount; }
            if (major.Count <= 1) return null;

            major.Sort((a, b) => b.CellCount.CompareTo(a.CellCount));
            foreach (RockComponent c in major) c.Share = (double)c.CellCount / majorTotal;
            return new RockSplitResult(n, half, labels, major);
        }

        private static void TryEnqueue(int idx, int lbl, byte[] solid, int[] labels, int[] queue, ref int tail)
        {
            if (solid[idx] != 0 && labels[idx] == 0)
            {
                labels[idx] = lbl;
                queue[tail++] = idx;
            }
        }
    }
}
