using System;

namespace VolumetricAsteroids.Core.Pqs
{
    /// <summary>
    /// A noise function of a point, as KSP's terrain mods use them: immutable once made, so any thread may call it. Each also
    /// says how far its value can be from what it is at a point (a Lipschitz constant) and the most it can ever be.
    /// </summary>
    public abstract class PqsNoise
    {
        public abstract double Value(double x, double y, double z);
        public double Value(Double3 p) => Value(p.X, p.Y, p.Z);
        /// <summary>Upper bound of how fast the value changes per unit distance.</summary>
        public abstract double Slope { get; }
        public abstract double Lowest { get; }
        public abstract double Highest { get; }

        /// <summary>The values within a distance of a point.</summary>
        public Interval Near(Double3 p, double distance)
        {
            if (!(distance < (Highest - Lowest) / Math.Max(Slope, 1e-300))) return new Interval(Lowest, Highest);
            double v = Value(p), r = Slope * distance;
            return new Interval(Math.Max(Lowest, v - r), Math.Min(Highest, v + r));
        }
    }

    /// <summary>KSP's Simplex class (Stefan Gustavson's 3D simplex noise, octaves normalised by their amplitude sum). The
    /// permutation table is the live object's, which KSP fills from Unity's random generator.</summary>
    public sealed class PqsSimplex : PqsNoise
    {
        private static readonly int[] Grad = { 1, 1, 0, -1, 1, 0, 1, -1, 0, -1, -1, 0, 1, 0, 1, -1, 0, 1, 1, 0, -1, -1, 0, -1, 0, 1, 1, 0, -1, 1, 0, 1, -1, 0, -1, -1 };
        // one lattice kernel's slope is at most 7.42 (32 * sqrt 2 * max of (0.6-r^2)^3 (0.6+7r^2)); four overlap. The sum's value
        // stays within Gustavson's documented [-1, 1] for the factor 32 (taken with 5% to spare; the in-game check tests it)
        private const double KernelSlope = 7.43, ValueMax = 1.05;
        private readonly int[] _perm;
        public readonly double Octaves, Persistence, Frequency;
        private readonly double _slope;

        public PqsSimplex(int[] perm, double octaves, double persistence, double frequency)
        {
            if (perm == null || perm.Length < 512) throw new ArgumentException("permutation table");
            _perm = (int[])perm.Clone();
            Octaves = octaves; Persistence = persistence; Frequency = frequency;
            double amp = 1, f = frequency, max = 0, s = 0;
            for (double i = 0; i < octaves; i += 1) { s += amp * Math.Abs(f); max += amp; f *= 2; amp *= persistence; }
            _slope = max > 0 ? 4 * KernelSlope * s / max : 0;
        }

        public override double Slope => _slope;
        public override double Lowest => -ValueMax;
        public override double Highest => ValueMax;

        private static int FastFloor(double x) => !(x > 0.0) ? (int)x - 1 : (int)x;

        private double Single(double xin, double yin, double zin)
        {
            const double F3 = 1.0 / 3.0, G3 = 1.0 / 6.0;
            double s = (xin + yin + zin) * F3;
            int i = FastFloor(xin + s), j = FastFloor(yin + s), k = FastFloor(zin + s);
            double t = (double)(i + j + k) * G3;
            double x0 = xin - ((double)i - t), y0 = yin - ((double)j - t), z0 = zin - ((double)k - t);
            int i1, j1, k1, i2, j2, k2;
            if (x0 >= y0)
            {
                if (y0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
                else if (x0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 0; k2 = 1; }
                else { i1 = 0; j1 = 0; k1 = 1; i2 = 1; j2 = 0; k2 = 1; }
            }
            else if (y0 < z0) { i1 = 0; j1 = 0; k1 = 1; i2 = 0; j2 = 1; k2 = 1; }
            else if (x0 < z0) { i1 = 0; j1 = 1; k1 = 0; i2 = 0; j2 = 1; k2 = 1; }
            else { i1 = 0; j1 = 1; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
            double x1 = x0 - (double)i1 + G3, y1 = y0 - (double)j1 + G3, z1 = z0 - (double)k1 + G3;
            double x2 = x0 - (double)i2 + 2.0 * G3, y2 = y0 - (double)j2 + 2.0 * G3, z2 = z0 - (double)k2 + 2.0 * G3;
            double x3 = x0 - 1.0 + 3.0 * G3, y3 = y0 - 1.0 + 3.0 * G3, z3 = z0 - 1.0 + 3.0 * G3;
            int ii = i & 0xFF, jj = j & 0xFF, kk = k & 0xFF;
            int[] p = _perm;
            int gi0 = p[ii + p[jj + p[kk]]] % 12;
            int gi1 = p[ii + i1 + p[jj + j1 + p[kk + k1]]] % 12;
            int gi2 = p[ii + i2 + p[jj + j2 + p[kk + k2]]] % 12;
            int gi3 = p[ii + 1 + p[jj + 1 + p[kk + 1]]] % 12;
            double n0, n1, n2, n3;
            double t0 = 0.6 - x0 * x0 - y0 * y0 - z0 * z0;
            if (t0 < 0.0) n0 = 0.0; else { t0 *= t0; n0 = t0 * t0 * Dot(gi0, x0, y0, z0); }
            double t1 = 0.6 - x1 * x1 - y1 * y1 - z1 * z1;
            if (t1 < 0.0) n1 = 0.0; else { t1 *= t1; n1 = t1 * t1 * Dot(gi1, x1, y1, z1); }
            double t2 = 0.6 - x2 * x2 - y2 * y2 - z2 * z2;
            if (t2 < 0.0) n2 = 0.0; else { t2 *= t2; n2 = t2 * t2 * Dot(gi2, x2, y2, z2); }
            double t3 = 0.6 - x3 * x3 - y3 * y3 - z3 * z3;
            if (t3 < 0.0) n3 = 0.0; else { t3 *= t3; n3 = t3 * t3 * Dot(gi3, x3, y3, z3); }
            return 32.0 * (n0 + n1 + n2 + n3);
        }

        private static double Dot(int g, double x, double y, double z) => (double)Grad[g * 3] * x + (double)Grad[g * 3 + 1] * y + (double)Grad[g * 3 + 2] * z;

        /// <summary>Simplex.noise: octaves over the amplitude sum.</summary>
        public override double Value(double x, double y, double z) => Value(x, y, z, Persistence);

        /// <summary>As if its persistence had been set to this (some mods change it per vertex).</summary>
        public double Value(double x, double y, double z, double persistence)
        {
            double total = 0.0, amplitude = 1.0, f = Frequency, maxAmplitude = 0.0;
            for (double itr = 0.0; itr < Octaves; itr += 1.0)
            {
                total += Single(x * f, y * f, z * f) * amplitude;
                f *= 2.0;
                maxAmplitude += amplitude;
                amplitude *= persistence;
            }
            return total / maxAmplitude;
        }

        /// <summary>Simplex.noiseNormalized.</summary>
        public double Normalized(Double3 p) => (Value(p.X, p.Y, p.Z) + 1.0) * 0.5;
    }

    public enum PqsNoiseQuality { Low = 0, Standard = 1, High = 2 }

    /// <summary>LibNoise's gradient coherent noise (as in KSP's LibNoise), with the game's own table of random vectors.</summary>
    public abstract class PqsGradientNoise : PqsNoise
    {
        protected readonly double[] Vectors;
        protected readonly PqsNoiseQuality Quality;
        /// <summary>Most a single octave's value can be: 2.12 times the longest table vector times the cell diagonal.</summary>
        protected readonly double OctaveMax, OctaveSlope;

        protected PqsGradientNoise(double[] vectors, PqsNoiseQuality quality)
        {
            if (vectors == null || vectors.Length < 1024) throw new ArgumentException("random vectors");
            Vectors = (double[])vectors.Clone();
            Quality = quality;
            double longest = 0;
            for (int i = 0; i < 256; i++) longest = Math.Max(longest, Math.Sqrt(vectors[i * 4] * vectors[i * 4] + vectors[i * 4 + 1] * vectors[i * 4 + 1] + vectors[i * 4 + 2] * vectors[i * 4 + 2]));
            // the value is 2.12 times a blend (weights >= 0, sum 1) of v.d over the cell's corners, so by Jensen at most
            // 2.12 |v|max sqrt(sum of weighted |d|^2) = 2.12 |v|max sqrt(sum over axes of (1-s) x^2 + s (1-x)^2), s the blend curve
            double worst = 0;
            for (int i = 0; i <= 100000; i++)
            {
                double x = i / 100000.0, sc = quality == PqsNoiseQuality.Low ? x : quality == PqsNoiseQuality.Standard ? S3(x) : S5(x);
                worst = Math.Max(worst, (1 - sc) * x * x + sc * (1 - x) * (1 - x));
            }
            OctaveMax = 2.12 * longest * Math.Sqrt(3 * (worst + 1e-4)) * 1.000001;
            double curve = quality == PqsNoiseQuality.Low ? 1 : quality == PqsNoiseQuality.Standard ? 1.5 : 1.875;
            // per axis: the gradient term plus the blend's slope times the most two corners differ; a vector's length is at most sqrt 3 of that
            OctaveSlope = Math.Sqrt(3) * (2.12 * longest + curve * 2 * OctaveMax) * 1.000001;
        }

        private static double Lerp(double n0, double n1, double a) => (1.0 - a) * n0 + a * n1;
        private static double S3(double a) => a * a * (3.0 - 2.0 * a);
        private static double S5(double a) { double a3 = a * a * a, a4 = a3 * a, a5 = a4 * a; return 6.0 * a5 - 15.0 * a4 + 10.0 * a3; }

        protected double Coherent(double x, double y, double z, int seed)
        {
            int x0 = !(x > 0.0) ? (int)x - 1 : (int)x, x1 = x0 + 1;
            int y0 = !(y > 0.0) ? (int)y - 1 : (int)y, y1 = y0 + 1;
            int z0 = !(z > 0.0) ? (int)z - 1 : (int)z, z1 = z0 + 1;
            double xs, ys, zs;
            switch (Quality)
            {
                case PqsNoiseQuality.Low: xs = x - (double)x0; ys = y - (double)y0; zs = z - (double)z0; break;
                case PqsNoiseQuality.Standard: xs = S3(x - (double)x0); ys = S3(y - (double)y0); zs = S3(z - (double)z0); break;
                case PqsNoiseQuality.High: xs = S5(x - (double)x0); ys = S5(y - (double)y0); zs = S5(z - (double)z0); break;
                default: xs = ys = zs = 0; break;
            }
            double n0 = G(x, y, z, x0, y0, z0, seed), n1 = G(x, y, z, x1, y0, z0, seed);
            double ix0 = Lerp(n0, n1, xs);
            n0 = G(x, y, z, x0, y1, z0, seed); n1 = G(x, y, z, x1, y1, z0, seed);
            double ix1 = Lerp(n0, n1, xs);
            double iy0 = Lerp(ix0, ix1, ys);
            n0 = G(x, y, z, x0, y0, z1, seed); n1 = G(x, y, z, x1, y0, z1, seed);
            ix0 = Lerp(n0, n1, xs);
            n0 = G(x, y, z, x0, y1, z1, seed); n1 = G(x, y, z, x1, y1, z1, seed);
            ix1 = Lerp(n0, n1, xs);
            double iy1 = Lerp(ix0, ix1, ys);
            return Lerp(iy0, iy1, zs);
        }

        private double G(double fx, double fy, double fz, int ix, int iy, int iz, long seed)
        {
            long n = (1619 * ix + 31337 * iy + 6971 * iz + 1013 * seed) & 0xFFFFFFFFu;
            n ^= n >> 8;
            n &= 0xFF;
            double vx = Vectors[n << 2], vy = Vectors[(n << 2) + 1], vz = Vectors[(n << 2) + 2];
            return (vx * (fx - (double)ix) + vy * (fy - (double)iy) + vz * (fz - (double)iz)) * 2.12;
        }
    }

    public sealed class PqsPerlin : PqsGradientNoise
    {
        private readonly double _frequency, _lacunarity, _persistence; private readonly int _octaves, _seed;
        private readonly double _slope, _max;
        public PqsPerlin(double[] vectors, double frequency, double lacunarity, double persistence, int octaves, int seed, PqsNoiseQuality q) : base(vectors, q)
        {
            _frequency = frequency; _lacunarity = lacunarity; _persistence = persistence; _octaves = octaves; _seed = seed;
            double amp = 1, f = Math.Abs(frequency);
            for (int i = 0; i < octaves; i++) { _slope += Math.Abs(amp) * f * OctaveSlope; _max += Math.Abs(amp) * OctaveMax; f *= Math.Abs(lacunarity); amp *= persistence; }
        }
        public override double Slope => _slope;
        public override double Lowest => -_max;
        public override double Highest => _max;
        public override double Value(double x, double y, double z)
        {
            double v = 0.0, amp = 1.0;
            x *= _frequency; y *= _frequency; z *= _frequency;
            for (int i = 0; i < _octaves; i++)
            {
                long s = (_seed + i) & 0xFFFFFFFFu;
                v += Coherent(x, y, z, (int)s) * amp;
                x *= _lacunarity; y *= _lacunarity; z *= _lacunarity;
                amp *= _persistence;
            }
            return v;
        }
    }

    public sealed class PqsBillow : PqsGradientNoise
    {
        private readonly double _frequency, _lacunarity, _persistence; private readonly int _octaves, _seed;
        private readonly double _slope, _max;
        public PqsBillow(double[] vectors, double frequency, double lacunarity, double persistence, int octaves, int seed, PqsNoiseQuality q) : base(vectors, q)
        {
            _frequency = frequency; _lacunarity = lacunarity; _persistence = persistence; _octaves = octaves; _seed = seed;
            double amp = 1, f = Math.Abs(frequency);
            for (int i = 0; i < octaves; i++) { _slope += Math.Abs(amp) * f * 2 * OctaveSlope; _max += Math.Abs(amp) * (2 * OctaveMax + 1); f *= Math.Abs(lacunarity); amp *= persistence; }
        }
        public override double Slope => _slope;
        public override double Lowest => -_max + 0.5;
        public override double Highest => _max + 0.5;
        public override double Value(double x, double y, double z)
        {
            double v = 0.0, amp = 1.0;
            x *= _frequency; y *= _frequency; z *= _frequency;
            for (int i = 0; i < _octaves; i++)
            {
                long s = (_seed + i) & 0xFFFFFFFFu;
                double n = Coherent(x, y, z, (int)s);
                n = 2.0 * Math.Abs(n) - 1.0;
                v += n * amp;
                x *= _lacunarity; y *= _lacunarity; z *= _lacunarity;
                amp *= _persistence;
            }
            return v + 0.5;
        }
    }

    public sealed class PqsRidged : PqsGradientNoise
    {
        private readonly double _frequency, _lacunarity; private readonly int _octaves, _seed;
        private readonly double[] _weights;
        private readonly double _slope, _lo, _hi;
        /// <param name="weights">The live object's spectral weights (KSP computes them with Math.Pow).</param>
        public PqsRidged(double[] vectors, double frequency, double lacunarity, int octaves, int seed, PqsNoiseQuality q, double[] weights) : base(vectors, q)
        {
            _frequency = frequency; _lacunarity = lacunarity; _octaves = octaves; _seed = seed;
            _weights = (double[])weights.Clone();
            // signal = (1 - |n|)^2 * weight, weight in [0, 1]; d signal <= 2 a L w + a^2 dw, dw_next <= 2 d signal
            double a = 1 + OctaveMax, f = Math.Abs(frequency), dw = 0, sum = 0, top = 0;
            for (int i = 0; i < octaves; i++)
            {
                double ds = 2 * a * OctaveSlope * f + a * a * dw;
                sum += ds * Math.Abs(_weights[i]); top += a * a * Math.Abs(_weights[i]);
                dw = 2 * ds; f *= Math.Abs(lacunarity);
            }
            _slope = sum * 1.25 * 1.000001; _lo = -1.25 * top - 1; _hi = 1.25 * top - 1;
        }
        public override double Slope => _slope;
        public override double Lowest => _lo;
        public override double Highest => _hi;
        public override double Value(double x, double y, double z)
        {
            x *= _frequency; y *= _frequency; z *= _frequency;
            double v = 0.0, weight = 1.0;
            for (int i = 0; i < _octaves; i++)
            {
                long s = (_seed + i) & 0x7FFFFFFF;
                double signal = Coherent(x, y, z, (int)s);
                signal = Math.Abs(signal);
                signal = 1.0 - signal;
                signal *= signal;
                signal *= weight;
                weight = signal * 2.0;
                if (weight > 1.0) weight = 1.0;
                if (weight < 0.0) weight = 0.0;
                v += signal * _weights[i];
                x *= _lacunarity; y *= _lacunarity; z *= _lacunarity;
            }
            return v * 1.25 - 1.0;
        }
    }

    /// <summary>LibNoise's Voronoi (KSP's copy): distance to the nearest jittered lattice point plus that cell's value.</summary>
    public sealed class PqsVoronoi : PqsNoise
    {
        private readonly double _frequency, _displacement; private readonly bool _distance; private readonly int _seed;
        public PqsVoronoi(double frequency, double displacement, int seed, bool distance) { _frequency = frequency; _displacement = displacement; _seed = seed; _distance = distance; }

        // the nearest seed is never further than the cell diagonal plus jitter (2 * sqrt 3); its value is in [-1, 1]
        public override double Slope => double.PositiveInfinity; // jumps between cells
        public override double Lowest => -1 - Math.Abs(_displacement) - 1e-9;
        public override double Highest => (_distance ? 2 * Math.Sqrt(3) * Math.Sqrt(3) - 1 : 0) + Math.Abs(_displacement) + 1e-9;

        private static int IntValue(int x, int y, int z, int seed)
        {
            unchecked
            {
                int n = (1619 * x + 31337 * y + 6971 * z + 1013 * seed) & 0x7FFFFFFF;
                n = (n >> 13) ^ n;
                return (n * (n * n * 60493 + 19990303) + 1376312589) & 0x7FFFFFFF;
            }
        }
        private static double ValueNoise(int x, int y, int z, int seed) => 1.0 - (double)IntValue(x, y, z, seed) / 1073741824.0;

        public override double Value(double x, double y, double z)
        {
            const double Sqrt3 = 1.7320508075688772;
            x *= _frequency; y *= _frequency; z *= _frequency;
            int xi = !(x > 0.0) ? (int)x - 1 : (int)x, yi = !(y > 0.0) ? (int)y - 1 : (int)y, zi = !(z > 0.0) ? (int)z - 1 : (int)z;
            double best = 2147483647.0, cx = 0, cy = 0, cz = 0;
            for (int i = zi - 2; i <= zi + 2; i++)
                for (int j = yi - 2; j <= yi + 2; j++)
                    for (int k = xi - 2; k <= xi + 2; k++)
                    {
                        double px = (double)k + ValueNoise(k, j, i, _seed);
                        double py = (double)j + ValueNoise(k, j, i, _seed + 1);
                        double pz = (double)i + ValueNoise(k, j, i, _seed + 2);
                        double dx = px - x, dy = py - y, dz = pz - z;
                        double d = dx * dx + dy * dy + dz * dz;
                        if (!(d < best)) continue;
                        best = d; cx = px; cy = py; cz = pz;
                    }
            double v;
            if (_distance)
            {
                double dx = cx - x, dy = cy - y, dz = cz - z;
                v = Math.Sqrt(dx * dx + dy * dy + dz * dz) * Sqrt3 - 1.0;
            }
            else v = 0.0;
            int x2 = !(cx > 0.0) ? (int)cx - 1 : (int)cx, y2 = !(cy > 0.0) ? (int)cy - 1 : (int)cy, z2 = !(cz > 0.0) ? (int)cz - 1 : (int)cz;
            return v + _displacement * ValueNoise(x2, y2, z2, 0);
        }
    }
}
