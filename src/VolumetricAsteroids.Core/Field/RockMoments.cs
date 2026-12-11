using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>Volume of some rock with its first and second moments about the shape's origin.</summary>
    public readonly struct RockMoments
    {
        public readonly double V, X, Y, Z, XX, YY, ZZ, XY, XZ, YZ;

        public RockMoments(double v, double x, double y, double z, double xx, double yy, double zz, double xy, double xz, double yz)
        { V = v; X = x; Y = y; Z = z; XX = xx; YY = yy; ZZ = zz; XY = xy; XZ = xz; YZ = yz; }

        /// <summary>A solid box.</summary>
        public static RockMoments Cube(Double3 c, double size, double share = 1)
        {
            double v = size * size * size * share, s = size * size / 12;
            return new RockMoments(v, v * c.X, v * c.Y, v * c.Z, v * (c.X * c.X + s), v * (c.Y * c.Y + s), v * (c.Z * c.Z + s), v * c.X * c.Y, v * c.X * c.Z, v * c.Y * c.Z);
        }

        public static RockMoments operator *(RockMoments a, double k) => new RockMoments(a.V * k, a.X * k, a.Y * k, a.Z * k, a.XX * k, a.YY * k, a.ZZ * k, a.XY * k, a.XZ * k, a.YZ * k);
        public static RockMoments operator +(RockMoments a, RockMoments b) => new RockMoments(a.V + b.V, a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.XX + b.XX, a.YY + b.YY, a.ZZ + b.ZZ, a.XY + b.XY, a.XZ + b.XZ, a.YZ + b.YZ);
        public static RockMoments operator -(RockMoments a, RockMoments b) => a + b * -1;

        public Double3 Centre => new Double3(X / V, Y / V, Z / V);
        /// <summary>Per unit volume.</summary>
        public RockMoments Unit => this * (1 / V);

        /// <summary>The original rock of a shape, on a grid fine enough for about a thousandth.</summary>
        public static RockMoments Of(Shape shape, double extent, int cells = 160)
        {
            double step = 2 * extent / cells;
            int level = 0;
            while (16 * step * (1 << level) < extent) level++;
            var b = new SampleBlock();
            var sum = new RockMoments();
            for (int o = 0; o < 8; o++) sum += Cube(shape, step, level, EditTree.Root(o), b, step);
            if (!(sum.V > 0)) throw new ShapeException("the shape has no volume");
            return sum;
        }

        /// <summary>The original rock in a cube of 16 x 2^level samples.</summary>
        internal static RockMoments Cube(Shape shape, double step, int level, ChunkCoord c, SampleBlock b, double margin)
        {
            double size = step * 16 * (1 << level);
            var mid = new Double3((c.X + 0.5) * size, (c.Y + 0.5) * size, (c.Z + 0.5) * size);
            Interval rock = shape.Bound(mid, size * 0.8660254037844387 * 1.000001);
            if (rock.Hi < -margin) return new RockMoments();
            if (rock.Lo > margin) return Cube(mid - new Double3(step / 2, step / 2, step / 2), size);
            var sum = new RockMoments();
            if (level > 0)
            {
                for (int k = 0; k < 8; k++) sum += Cube(shape, step, level - 1, EditTree.Kid(c, k), b, margin);
                return sum;
            }
            b.SetGrid(c.X * 16, c.Y * 16, c.Z * 16, 16, step);
            shape.Evaluate(b);
            var s = new Sum();
            for (int i = 0; i < 4096; i++)
            {
                double w = b.D[i] / step + 0.5;
                if (w > 0) s.Add(i, w > 1 ? 1 : w);
            }
            return s.Moments(c, step);
        }

        /// <summary>Adds up a chunk's samples in whole numbers of samples.</summary>
        internal struct Sum
        {
            private double _v, _x, _y, _z, _xx, _yy, _zz, _xy, _xz, _yz;
            public void Add(int i, double w)
            {
                int x = i & 15, y = i >> 4 & 15, z = i >> 8;
                double wx = w * x, wy = w * y, wz = w * z;
                _v += w; _x += wx; _y += wy; _z += wz;
                _xx += wx * x; _yy += wy * y; _zz += wz * z; _xy += wx * y; _xz += wx * z; _yz += wy * z;
            }

            public RockMoments Moments(ChunkCoord c, double h)
            {
                double ox = c.X * 16.0, oy = c.Y * 16.0, oz = c.Z * 16.0, v = h * h * h, own = _v / 12;
                return new RockMoments(v * _v, v * h * (_x + ox * _v), v * h * (_y + oy * _v), v * h * (_z + oz * _v),
                    v * h * h * (_xx + 2 * ox * _x + ox * ox * _v + own), v * h * h * (_yy + 2 * oy * _y + oy * oy * _v + own), v * h * h * (_zz + 2 * oz * _z + oz * oz * _v + own),
                    v * h * h * (_xy + ox * _y + oy * _x + ox * oy * _v), v * h * h * (_xz + ox * _z + oz * _x + ox * oz * _v), v * h * h * (_yz + oy * _z + oz * _y + oy * oz * _v));
            }
        }

        /// <summary>What part of a sample's own cube is rock.</summary>
        internal static double Share(sbyte v) { double w = v / DensityField.PerVoxel + 0.5; return w < 0 ? 0 : w > 1 ? 1 : w; }
    }

    /// <summary>
    /// How much rock digging took. Each part of the edit tree remembers its own sum, so after a dig only what changed is added up
    /// again, and the result depends on the edits alone: nothing accumulates. Any thread.
    /// </summary>
    public sealed class DugVolume
    {
        private readonly DensityField _field;
        // emptied cubes that had some surface; what was in them never changes
        private readonly System.Collections.Generic.Dictionary<(int, ChunkCoord), RockMoments> _voids = new System.Collections.Generic.Dictionary<(int, ChunkCoord), RockMoments>();
        private readonly SampleBlock _block = new SampleBlock();
        private readonly sbyte[] _was = new sbyte[4096], _low = new sbyte[4096];
        private EditTree _last = EditTree.Empty;
        private RockMoments _lastSum;
        /// <summary>Chunks sampled so far, for testing.</summary>
        public long Sampled { get; private set; }

        public RockMoments Original { get; }
        public DugVolume(DensityField field) { _field = field; }
        public DugVolume(DensityField field, double extent) { _field = field; Original = RockMoments.Of(field.Shape, extent); }

        public RockMoments Removed(EditTree edits)
        {
            lock (_voids)
            {
                if (edits == _last) return _lastSum;
                var sum = new RockMoments();
                for (int o = 0; o < 8; o++) sum += Node(edits.Level, EditTree.Root(o), edits.Roots[o]);
                _last = edits; _lastSum = sum;
                return sum;
            }
        }

        /// <summary>Remaining part of the original volume, from 1 down to the least mass a rock keeps.</summary>
        public double Remaining(EditTree edits) => RockMass.Share(Original.V, Removed(edits).V);

        /// <summary>The remaining rock's moments, or the original's when next to nothing is left.</summary>
        public RockMoments Rest(EditTree edits)
        {
            RockMoments r = Original - Removed(edits);
            return r.V > Original.V * RockMass.Least * 2 && MassShape.Possible(r) ? r : Original;
        }

        private RockMoments Node(int level, ChunkCoord c, EditNode n)
        {
            if (n == null) return new RockMoments();
            if (n == EditNode.Void) return Void(level, c);
            if (n.Removed.HasValue) return n.Removed.Value;
            var sum = new RockMoments();
            if (n.Kids != null) for (int k = 0; k < 8; k++) sum += Node(level - 1, EditTree.Kid(c, k), n.Kids[k]);
            else sum = Leaf(c, n);
            n.Removed = sum;
            return sum;
        }

        private RockMoments Void(int level, ChunkCoord c)
        {
            if (_voids.TryGetValue((level, c), out RockMoments m)) return m;
            double h = _field.VoxelSize, size = h * 16 * (1 << level);
            var mid = new Double3((c.X + 0.5) * size, (c.Y + 0.5) * size, (c.Z + 0.5) * size);
            Interval rock = _field.Shape.Bound(mid, size * 0.8660254037844387 * 1.000001);
            if (rock.Hi < -h) return m;
            if (rock.Lo > h) return RockMoments.Cube(mid - new Double3(h / 2, h / 2, h / 2), size);
            if (level > 0)
                for (int k = 0; k < 8; k++) { ChunkCoord kid = EditTree.Kid(c, k); m += Void(level - 1, kid); _voids.Remove((level - 1, kid)); }
            else
            {
                Sampled++;
                _field.Original(c, _block, _was);
                var s = new RockMoments.Sum();
                for (int i = 0; i < 4096; i++) if (_was[i] > -32) s.Add(i, RockMoments.Share(_was[i]));
                m = s.Moments(c, h);
            }
            _voids[(level, c)] = m;
            return m;
        }

        private RockMoments Leaf(ChunkCoord c, EditNode n)
        {
            double size = _field.ChunkSize;
            var mid = new Double3((c.X + 0.5) * size, (c.Y + 0.5) * size, (c.Z + 0.5) * size);
            if (_field.Shape.Bound(mid, size * 0.8660254037844387 * 1.000001).Lo > 2 * _field.VoxelSize) for (int i = 0; i < 4096; i++) _was[i] = 127;
            else _field.Original(c, _block, _was);
            Sampled++;
            n.Expand(_low);
            var s = new RockMoments.Sum();
            for (int i = 0; i < 4096; i++)
            {
                if (_low[i] >= _was[i]) continue;
                double d = RockMoments.Share(_was[i]) - RockMoments.Share(_low[i]);
                if (d > 0) s.Add(i, d);
            }
            return s.Moments(c, _field.VoxelSize);
        }
    }

    /// <summary>How digging changes the mass and the ore limit: both by the same factor.</summary>
    public static class RockMass
    {
        /// <summary>A rock dug away entirely keeps this part, so that neither value ever reaches zero.</summary>
        public const double Least = 1e-3;

        public static double Share(double original, double removed)
        {
            double s = 1 - removed / original;
            return s > 1 ? 1 : s > Least ? s : Least;
        }

        /// <summary>For a remaining share that changed; more than 1 when a dig was taken back.</summary>
        public static double Factor(double before, double after) => after / before;

        /// <summary>One step of the centre of mass on its way: at most half a metre per second.</summary>
        public static Double3 StepCentre(Double3 now, Double3 goal, double dt)
        {
            Double3 d = goal - now;
            double l = d.Length, step = Math.Min(l, Math.Min(0.5, Math.Max(0.005, l * 0.5)) * dt);
            return l > 0 ? now + d * (step / l) : goal;
        }
    }
}
