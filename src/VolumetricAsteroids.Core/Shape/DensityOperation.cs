using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>A cubic block of samples being evaluated. Positions are integer sample indices times the voxel size.</summary>
    public sealed class SampleBlock
    {
        public int Count { get; private set; }
        public double[] X { get; private set; } = new double[0];
        public double[] Y { get; private set; } = new double[0];
        public double[] Z { get; private set; } = new double[0];
        /// <summary>Density so far: metres inside the surface, negative outside.</summary>
        public double[] D { get; private set; } = new double[0];
        /// <summary>Sphere around all samples, for skipping work.</summary>
        public Double3 Center { get; private set; }
        public double Radius { get; private set; }

        private void Reserve(int count)
        {
            Count = count;
            if (D.Length >= count) return;
            X = new double[count]; Y = new double[count]; Z = new double[count]; D = new double[count];
        }

        /// <summary>Sets an n x n x n block starting at a sample index, x fastest.</summary>
        public void SetGrid(int ox, int oy, int oz, int n, double voxel)
        {
            Reserve(n * n * n);
            for (int z = 0, p = 0; z < n; z++)
                for (int y = 0; y < n; y++)
                    for (int x = 0; x < n; x++, p++)
                    {
                        X[p] = ((double)ox + x) * voxel; Y[p] = ((double)oy + y) * voxel; Z[p] = ((double)oz + z) * voxel;
                        D[p] = DensityOperation.Empty;
                    }
            double half = (n - 1) * 0.5;
            Center = new Double3((ox + half) * voxel, (oy + half) * voxel, (oz + half) * voxel);
            Radius = half * voxel * 1.7320508075688772 * 1.000001;
        }

        /// <summary>Makes room for positions that the caller then writes to X, Y and Z, all within a sphere.</summary>
        public void SetPoints(int count, Double3 center, double radius)
        {
            Reserve(count);
            for (int i = 0; i < count; i++) D[i] = DensityOperation.Empty;
            Center = center; Radius = radius;
        }

        public void SetPoint(Double3 p)
        {
            Reserve(1);
            X[0] = p.X; Y[0] = p.Y; Z[0] = p.Z; D[0] = DensityOperation.Empty;
            Center = p; Radius = 0;
        }
    }

    /// <summary>
    /// One step of a shape. Instances are immutable and used from several threads. Results must depend only on each sample's
    /// position and incoming density, never on the block it is in, or neighbouring chunks would not match.
    /// </summary>
    public abstract class DensityOperation
    {
        /// <summary>Density before the first operation.</summary>
        public const double Empty = -1e18;

        /// <summary>Changes the block's densities.</summary>
        public abstract void Apply(SampleBlock block);

        /// <summary>Bounds of the result inside a sphere, given the bounds of the incoming density.</summary>
        public abstract Interval Bound(Interval incoming, Double3 center, double radius);
    }

    public enum CombineMode { Union, Subtract, Intersect }

    /// <summary>Union, subtraction and intersection, optionally with a smooth blend of the given radius.</summary>
    public static class Combine
    {
        public static double Min(double a, double b, double k)
        {
            double m = a < b ? a : b;
            if (k <= 0) return m;
            double h = k - Math.Abs(a - b);
            return h <= 0 ? m : m - h * h / (k * 4);
        }

        public static double Max(double a, double b, double k) => -Min(-a, -b, k);

        public static double Apply(CombineMode mode, double d, double s, double blend)
        {
            switch (mode)
            {
                case CombineMode.Union: return Max(d, s, blend);
                case CombineMode.Subtract: return Min(d, -s, blend);
                default: return Min(d, s, blend);
            }
        }

        public static Interval Apply(CombineMode mode, Interval d, Interval s, double blend)
        {
            if (mode == CombineMode.Subtract) s = new Interval(-s.Hi, -s.Lo);
            double q = blend / 4; // the most a blend can change a value
            return mode == CombineMode.Union
                ? new Interval(Math.Max(d.Lo, s.Lo), Math.Max(d.Hi, s.Hi) + q)
                : new Interval(Math.Min(d.Lo, s.Lo) - q, Math.Min(d.Hi, s.Hi));
        }
    }
}
