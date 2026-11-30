using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>3D simplex noise in double precision. Lattice points are hashed, so it never repeats and has no size limit.</summary>
    public static class Noise
    {
        /// <summary>Upper bound of the gradient length of <see cref="Simplex"/>; checked by a unit test.</summary>
        public const double SimplexSlope = 8;

        /// <summary>Simplex noise, in [-1, 1].</summary>
        public static double Simplex(double x, double y, double z, ulong seed)
        {
            double s = (x + y + z) * (1.0 / 3);
            double fi = Math.Floor(x + s), fj = Math.Floor(y + s), fk = Math.Floor(z + s);
            double t = (fi + fj + fk) * (1.0 / 6);
            double x0 = x - (fi - t), y0 = y - (fj - t), z0 = z - (fk - t);
            int i1, j1, k1, i2, j2, k2;
            if (x0 >= y0)
            {
                if (y0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
                else if (x0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 0; k2 = 1; }
                else { i1 = 0; j1 = 0; k1 = 1; i2 = 1; j2 = 0; k2 = 1; }
            }
            else
            {
                if (y0 < z0) { i1 = 0; j1 = 0; k1 = 1; i2 = 0; j2 = 1; k2 = 1; }
                else if (x0 < z0) { i1 = 0; j1 = 1; k1 = 0; i2 = 0; j2 = 1; k2 = 1; }
                else { i1 = 0; j1 = 1; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
            }
            long i = (long)fi, j = (long)fj, k = (long)fk;
            const double g = 1.0 / 6;
            double n = Corner(i, j, k, x0, y0, z0, seed)
                + Corner(i + i1, j + j1, k + k1, x0 - i1 + g, y0 - j1 + g, z0 - k1 + g, seed)
                + Corner(i + i2, j + j2, k + k2, x0 - i2 + 2 * g, y0 - j2 + 2 * g, z0 - k2 + 2 * g, seed)
                + Corner(i + 1, j + 1, k + 1, x0 - 1 + 3 * g, y0 - 1 + 3 * g, z0 - 1 + 3 * g, seed);
            n *= 70;
            return n > 1 ? 1 : n < -1 ? -1 : n;
        }

        /// <summary>Upper bound of the gradient length of <see cref="Cellular"/>.</summary>
        public const double CellularSlope = 2;

        /// <summary>Round bumps around scattered points: 1 at a point, -1 a whole cell or more from every point.</summary>
        public static double Cellular(double x, double y, double z, ulong seed)
        {
            double fx = Math.Floor(x), fy = Math.Floor(y), fz = Math.Floor(z);
            long i = (long)fx, j = (long)fy, k = (long)fz;
            x -= fx; y -= fy; z -= fz;
            double best = 1; // a point beyond the 27 cells is at least 1 away, so the limit leaves no steps
            for (int c = 0; c < 27; c++)
            {
                int a = c % 3 - 1, b = c / 3 % 3 - 1, d = c / 9 - 1;
                ulong h = unchecked(Rng.Mix(Rng.Mix(Rng.Mix(seed ^ (ulong)(i + a)) + (ulong)(j + b)) + (ulong)(k + d)));
                const double to = 1.0 / (1 << 21);
                double px = a + (h & 0x1FFFFF) * to - x, py = b + ((h >> 21) & 0x1FFFFF) * to - y, pz = d + ((h >> 42) & 0x1FFFFF) * to - z;
                best = Math.Min(best, px * px + py * py + pz * pz);
            }
            return 1 - 2 * Math.Sqrt(best);
        }

        private static double Corner(long i, long j, long k, double x, double y, double z, ulong seed)
        {
            double t = 0.5 - x * x - y * y - z * z;
            if (t <= 0) return 0;
            ulong h = unchecked(Rng.Mix(Rng.Mix(Rng.Mix(seed ^ (ulong)i) + (ulong)j) + (ulong)k));
            double dot;
            switch (h % 12)
            {
                case 0: dot = x + y; break;
                case 1: dot = -x + y; break;
                case 2: dot = x - y; break;
                case 3: dot = -x - y; break;
                case 4: dot = x + z; break;
                case 5: dot = -x + z; break;
                case 6: dot = x - z; break;
                case 7: dot = -x - z; break;
                case 8: dot = y + z; break;
                case 9: dot = -y + z; break;
                case 10: dot = y - z; break;
                default: dot = -y - z; break;
            }
            t *= t;
            return t * t * dot;
        }
    }
}
