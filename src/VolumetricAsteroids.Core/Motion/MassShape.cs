using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>How a shape's mass is spread, for a solid of one density: moments per unit mass about the shape's origin.</summary>
    public sealed class MassShape
    {
        public Double3 Moments { get; private set; }
        public Turn Axes { get; private set; }
        public double Volume { get; private set; }

        public static MassShape Of(Shape shape, double extent, int cells = 32)
        {
            double step = 2 * extent / cells, half = step / 2;
            var b = new SampleBlock();
            var m = new double[6];
            long count = 0;
            for (int z = 0; z < cells; z++)
                for (int y = 0; y < cells; y++)
                {
                    b.SetPoints(cells, new Double3(0, 0, 0), extent * 1.8);
                    for (int x = 0; x < cells; x++) { b.X[x] = -extent + half + x * step; b.Y[x] = -extent + half + y * step; b.Z[x] = -extent + half + z * step; }
                    shape.Evaluate(b);
                    for (int x = 0; x < cells; x++)
                    {
                        if (!(b.D[x] > 0)) continue;
                        count++;
                        m[0] += b.X[x] * b.X[x]; m[1] += b.Y[x] * b.Y[x]; m[2] += b.Z[x] * b.Z[x];
                        m[3] += b.X[x] * b.Y[x]; m[4] += b.X[x] * b.Z[x]; m[5] += b.Y[x] * b.Z[x];
                    }
                }
            if (count == 0) throw new ShapeException("the shape has no volume");
            for (int i = 0; i < 6; i++) m[i] /= count;
            double cell = step * step / 12; // a cube's own spread
            double xx = m[0] + cell, yy = m[1] + cell, zz = m[2] + cell;
            var a = new[,] { { yy + zz, -m[3], -m[4] }, { -m[3], xx + zz, -m[5] }, { -m[4], -m[5], xx + yy } };
            return Principal(a, count * step * step * step);
        }

        /// <summary>About the rock's own centre of mass.</summary>
        public static MassShape Of(RockMoments r)
        {
            RockMoments u = r.Unit;
            double xx = u.XX - u.X * u.X, yy = u.YY - u.Y * u.Y, zz = u.ZZ - u.Z * u.Z, xy = u.XY - u.X * u.Y, xz = u.XZ - u.X * u.Z, yz = u.YZ - u.Y * u.Z;
            return Principal(new[,] { { yy + zz, -xy, -xz }, { -xy, xx + zz, -yz }, { -xz, -yz, xx + yy } }, r.V);
        }

        /// <summary>False for a remainder so small that rounding spoiled it.</summary>
        public static bool Possible(RockMoments r)
        {
            RockMoments u = r.Unit;
            double xx = u.XX - u.X * u.X, yy = u.YY - u.Y * u.Y, zz = u.ZZ - u.Z * u.Z, xy = u.XY - u.X * u.Y, xz = u.XZ - u.X * u.Z, yz = u.YZ - u.Y * u.Z;
            return xx > 0 && xx * yy > xy * xy && xx * (yy * zz - yz * yz) - xy * (xy * zz - yz * xz) + xz * (xy * yz - yy * xz) > 0;
        }

        // Jacobi's method; the axes turn along.
        private static MassShape Principal(double[,] a, double volume)
        {
            Turn axes = Turn.None;
            for (int sweep = 0; sweep < 30; sweep++)
                for (int p = 0; p < 2; p++)
                    for (int q = p + 1; q < 3; q++)
                    {
                        if (Math.Abs(a[p, q]) < 1e-14 * (a[0, 0] + a[1, 1] + a[2, 2])) continue;
                        double t = 0.5 * Math.Atan2(2 * a[p, q], a[p, p] - a[q, q]), c = Math.Cos(t), s = Math.Sin(t);
                        var r = new double[3, 3];
                        for (int i = 0; i < 3; i++) r[i, i] = 1;
                        r[p, p] = c; r[p, q] = -s; r[q, p] = s; r[q, q] = c;
                        var next = new double[3, 3];
                        for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) for (int k = 0; k < 3; k++) for (int l = 0; l < 3; l++) next[i, j] += r[k, i] * a[k, l] * r[l, j];
                        a = next;
                        // column p of r is e_p turned towards e_q
                        int third = 3 - p - q;
                        double sign = (p == 0 && q == 2) ? -1 : 1;
                        axes = axes * Turn.About(new Double3(third == 0 ? t * sign : 0, third == 1 ? t * sign : 0, third == 2 ? t * sign : 0));
                    }
            return new MassShape { Moments = new Double3(a[0, 0], a[1, 1], a[2, 2]), Axes = axes, Volume = volume };
        }
    }
}
