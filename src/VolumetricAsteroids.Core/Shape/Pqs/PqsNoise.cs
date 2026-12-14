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
        /// <summary>This generator's constants for <see cref="Kernels.Pqs"/>, or null when it has none.</summary>
        internal virtual PqsNoisePlan Plan() => null;
        /// <summary>Upper bound of how fast the value changes per unit distance.</summary>
        public abstract double Slope { get; }
        public abstract double Lowest { get; }
        public abstract double Highest { get; }

        /// <summary>The values within a distance of a point.</summary>
        public virtual Interval Near(Double3 p, double distance)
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

        internal override PqsNoisePlan Plan() => new PqsNoisePlan { Kind = PqsNoiseKind.Simplex, Perm = _perm, Octaves = Octaves, Persistence = Persistence, Frequency = Frequency };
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

        /// <summary>Per octave: its value at the point plus or minus its own slope times the distance, never past its own range;
        /// summed with the octave weights. Each term is a proven bound of that octave, so the sum is one of the noise.</summary>
        public override Interval Near(Double3 p, double distance)
        {
            double lo = 0, hi = 0, amplitude = 1.0, f = Frequency, maxAmplitude = 0.0;
            for (double itr = 0.0; itr < Octaves; itr += 1.0)
            {
                Interval o = Octave(p, f, distance);
                if (amplitude >= 0) { lo += o.Lo * amplitude; hi += o.Hi * amplitude; } else { lo += o.Hi * amplitude; hi += o.Lo * amplitude; }
                f *= 2.0; maxAmplitude += amplitude; amplitude *= Persistence;
            }
            if (!(maxAmplitude > 0)) return base.Near(p, distance);
            double m = 1e-12 * (Math.Abs(lo) + Math.Abs(hi)) + 1e-15;
            return new Interval(Math.Max(Lowest, lo / maxAmplitude - m), Math.Min(Highest, hi / maxAmplitude + m));
        }

        /// <summary>One octave's values within a distance of a point.</summary>
        private Interval Octave(Double3 p, double f, double distance)
        {
            double sd = Math.Abs(f) * distance, r = 4 * KernelSlope * sd;
            if (!(r < 2 * ValueMax)) return new Interval(-ValueMax, ValueMax);
            SingleGrad(p.X * f, p.Y * f, p.Z * f, out double gx, out double gy, out double gz);
            double v = Single(p.X * f, p.Y * f, p.Z * f);
            // second order: |value - v| <= |grad v| d + K d^2 / 2 (Taylor with the Hessian's norm bounded by K everywhere)
            double r2 = Math.Sqrt(gx * gx + gy * gy + gz * gz) * sd + 0.5 * KernelCurvature * sd * sd;
            r = Math.Min(r, r2 * (1 + 1e-9) + 1e-12);
            // KSP's kernels reach 0.6 (squared), past the simplex's own corners, so the noise jumps where the ball leaves the
            // simplex: there the value is the other simplex's kernel sum, which differs from this one's smooth sum by at most
            // three corners each way, every one at least sqrt(0.5) - d from the ball's points.
            double px = p.X * f, py = p.Y * f, pz = p.Z * f;
            if (!(sd * (1 + 1e-9) + 1e-12 < FaceDistance(px, py, pz)))
            {
                double r0 = Math.Sqrt(0.5) - sd * (1 + 1e-9) - 1e-12;
                if (!(r0 > 0.27)) return new Interval(-ValueMax, ValueMax);
                double t = 0.6 - r0 * r0;
                r += 6 * 32 * Math.Sqrt(2) * t * t * t * t * r0 * (1 + 1e-9);
            }
            return new Interval(Math.Max(-ValueMax, v - r), Math.Min(ValueMax, v + r));
        }

        /// <summary>Bound of the Hessian's spectral norm of one octave (unit frequency). Per kernel f = 32 t^4 (g.x), t = 0.6 - |x|^2
        /// (C^3: t^4 and its first three derivatives vanish where it is cut off): H = 32 (-8 t^3 (g x' + x g') - 8 t^3 (g.x) I +
        /// 48 t^2 (g.x) x x'), so |H| <= 32 sqrt2 (24 t^3 r + 48 t^2 r^3), |g| <= sqrt 2; at most four kernels are non-zero at a point.</summary>
        private static readonly double KernelCurvature = ComputeCurvature();
        private static double ComputeCurvature()
        {
            double worst = 0;
            for (int i = 0; i <= 200000; i++)
            {
                double r = Math.Sqrt(0.6) * i / 200000.0, t = 0.6 - r * r;
                worst = Math.Max(worst, 24 * t * t * t * r + 48 * t * t * r * r * r);
            }
            return 4 * 32 * Math.Sqrt(2) * (worst + 1e-6) * 1.0001;
        }

        /// <summary>Distance from a point (unit frequency) to the nearest face of its simplex: the skewed cube's faces and the
        /// planes that order its corners, each sqrt 2 times the skewed-coordinate gap.</summary>
        private static double FaceDistance(double xin, double yin, double zin)
        {
            double s = (xin + yin + zin) * (1.0 / 3.0);
            double u = xin + s - FastFloor(xin + s), v = yin + s - FastFloor(yin + s), w = zin + s - FastFloor(zin + s);
            double m = Math.Min(Math.Min(Math.Min(u, 1 - u), Math.Min(v, 1 - v)), Math.Min(w, 1 - w));
            m = Math.Min(m, Math.Min(Math.Abs(u - v), Math.Min(Math.Abs(v - w), Math.Abs(u - w))));
            return m / Math.Sqrt(2) - 1e-9;
        }

        /// <summary><see cref="Single"/> and its exact gradient.</summary>
        private double SingleGrad(double xin, double yin, double zin, out double gx, out double gy, out double gz)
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
            int ii = i & 0xFF, jj = j & 0xFF, kk = k & 0xFF;
            int[] p = _perm;
            double v = 0; gx = gy = gz = 0;
            Kernel(p[ii + p[jj + p[kk]]] % 12, x0, y0, z0, ref v, ref gx, ref gy, ref gz);
            Kernel(p[ii + i1 + p[jj + j1 + p[kk + k1]]] % 12, x0 - i1 + G3, y0 - j1 + G3, z0 - k1 + G3, ref v, ref gx, ref gy, ref gz);
            Kernel(p[ii + i2 + p[jj + j2 + p[kk + k2]]] % 12, x0 - i2 + 2.0 * G3, y0 - j2 + 2.0 * G3, z0 - k2 + 2.0 * G3, ref v, ref gx, ref gy, ref gz);
            Kernel(p[ii + 1 + p[jj + 1 + p[kk + 1]]] % 12, x0 - 1.0 + 3.0 * G3, y0 - 1.0 + 3.0 * G3, z0 - 1.0 + 3.0 * G3, ref v, ref gx, ref gy, ref gz);
            v *= 32.0; gx *= 32.0; gy *= 32.0; gz *= 32.0;
            return v;
        }

        private static void Kernel(int g, double x, double y, double z, ref double v, ref double gx, ref double gy, ref double gz)
        {
            double t = 0.6 - x * x - y * y - z * z;
            if (t < 0.0) return;
            double d = Dot(g, x, y, z), t2 = t * t, t3 = t2 * t, t4 = t2 * t2;
            v += t4 * d;
            gx += t4 * Grad[g * 3] - 8 * t3 * d * x;
            gy += t4 * Grad[g * 3 + 1] - 8 * t3 * d * y;
            gz += t4 * Grad[g * 3 + 2] - 8 * t3 * d * z;
        }

        /// <summary>As <see cref="Near"/>, for a persistence anywhere in a range (not below 0): the octaves' weighted sum over the
        /// sum of the weights, on intervals.</summary>
        public Interval Near(Double3 p, double distance, Interval persistence)
        {
            double pl = Math.Max(0, persistence.Lo), ph = Math.Max(pl, persistence.Hi);
            double nl = 0, nh = 0, al = 1, ah = 1, sl = 0, sh = 0, f = Frequency;
            for (double itr = 0.0; itr < Octaves; itr += 1.0)
            {
                Interval o = Octave(p, f, distance);
                // weight in [al, ah], both >= 0
                nl += Math.Min(o.Lo * al, o.Lo * ah); nh += Math.Max(o.Hi * al, o.Hi * ah);
                sl += al; sh += ah;
                f *= 2.0; al *= pl; ah *= ph;
            }
            if (!(sl > 0)) return new Interval(Lowest, Highest);
            // numerator over a positive denominator
            double lo = Math.Min(nl / sl, nl / sh), hi = Math.Max(nh / sl, nh / sh);
            double m = 1e-9 * (1 + Math.Abs(lo) + Math.Abs(hi));
            return new Interval(Math.Max(Lowest, lo - m), Math.Min(Highest, hi + m));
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

        protected PqsNoisePlan GradientPlan(PqsNoiseKind kind) =>
            new PqsNoisePlan { Kind = kind, Vectors = Vectors, Quality = Quality == PqsNoiseQuality.Low ? 0 : Quality == PqsNoiseQuality.Standard ? 1 : 2 };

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

        /// <summary>One octave (coherent noise at a scaled point): its value plus or minus its slope times the scaled distance,
        /// within its range.</summary>
        protected Interval OctaveNear(double x, double y, double z, double scaledDistance, int seed)
        {
            double r = OctaveSlope * scaledDistance;
            if (!(r < 2 * OctaveMax)) return new Interval(-OctaveMax, OctaveMax);
            double v;
            // Low quality is only continuous: its gradient jumps at cell faces, so second order only within one cell
            bool oneCell = Math.Floor(x - scaledDistance) == Math.Floor(x + scaledDistance) && Math.Floor(y - scaledDistance) == Math.Floor(y + scaledDistance)
                && Math.Floor(z - scaledDistance) == Math.Floor(z + scaledDistance);
            if (Quality == PqsNoiseQuality.Low && !oneCell) v = Coherent(x, y, z, seed);
            else
            {
                CoherentGrad(x, y, z, seed, out double gx, out double gy, out double gz);
                v = Coherent(x, y, z, seed);
                // C^1 (the blend curve's slope is 0 at the faces), gradient Lipschitz with constant OctaveCurvature
                double r2 = Math.Sqrt(gx * gx + gy * gy + gz * gz) * scaledDistance + 0.5 * OctaveCurvature * scaledDistance * scaledDistance;
                r = Math.Min(r, r2 * (1 + 1e-9) + 1e-12);
            }
            return new Interval(Math.Max(-OctaveMax, v - r), Math.Min(OctaveMax, v + r));
        }

        /// <summary>
        /// Bound of the Hessian's spectral norm inside a cell (Low quality: blend slope 1, curvature 0). With d_c = v_c.(x - c), |d_c| <= D =
        /// |v|max sqrt 3, blend slope <= c1 and curvature <= c2: a diagonal entry is 2.12 (s'' times a blend of corner differences
        /// along that axis, plus 2 s' times a blend of differences of a vector component) <= 2.12 (2 c2 D + 4 c1 |v|max); an
        /// off-diagonal one is 2.12 (s'a s'b times a blend of second differences, plus two slope terms) <= 2.12 (4 c1^2 D + 4 c1
        /// |v|max). The spectral norm is at most the Frobenius norm.
        /// </summary>
        private double OctaveCurvature
        {
            get
            {
                if (_curvature > 0) return _curvature;
                double vmax = 0;
                for (int i = 0; i < 256; i++) vmax = Math.Max(vmax, Math.Sqrt(Vectors[i * 4] * Vectors[i * 4] + Vectors[i * 4 + 1] * Vectors[i * 4 + 1] + Vectors[i * 4 + 2] * Vectors[i * 4 + 2]));
                double c1 = Quality == PqsNoiseQuality.Low ? 1 : Quality == PqsNoiseQuality.Standard ? 1.5 : 1.875;
                double c2 = Quality == PqsNoiseQuality.Low ? 0 : Quality == PqsNoiseQuality.Standard ? 6.0 : 5.7735026919 * 1.0001;
                double D = vmax * Math.Sqrt(3), hd = 2.12 * (2 * c2 * D + 4 * c1 * vmax), ho = 2.12 * (4 * c1 * c1 * D + 4 * c1 * vmax);
                return _curvature = Math.Sqrt(3 * hd * hd + 6 * ho * ho) * 1.000001;
            }
        }
        private double _curvature;

        private static double S3d(double a) => 6.0 * a * (1.0 - a);
        private static double S5d(double a) { double a2 = a * a; return 30.0 * a2 * (a2 - 2.0 * a + 1.0); }

        /// <summary><see cref="Coherent"/> and its exact gradient (within a cell, for Low quality).</summary>
        protected double CoherentGrad(double x, double y, double z, int seed, out double gx, out double gy, out double gz)
        {
            int x0 = !(x > 0.0) ? (int)x - 1 : (int)x;
            int y0 = !(y > 0.0) ? (int)y - 1 : (int)y;
            int z0 = !(z > 0.0) ? (int)z - 1 : (int)z;
            double fx = x - x0, fy = y - y0, fz = z - z0;
            bool hi = Quality == PqsNoiseQuality.High, low = Quality == PqsNoiseQuality.Low;
            double sx = low ? fx : hi ? S5(fx) : S3(fx), sy = low ? fy : hi ? S5(fy) : S3(fy), sz = low ? fz : hi ? S5(fz) : S3(fz);
            double dx = low ? 1 : hi ? S5d(fx) : S3d(fx), dy = low ? 1 : hi ? S5d(fy) : S3d(fy), dz = low ? 1 : hi ? S5d(fz) : S3d(fz);
            double v = 0; gx = gy = gz = 0;
            for (int c = 0; c < 8; c++)
            {
                int ox = c & 1, oy = (c >> 1) & 1, oz = (c >> 2) & 1;
                int ix = x0 + ox, iy = y0 + oy, iz = z0 + oz;
                long n = (1619 * ix + 31337 * iy + 6971 * iz + 1013 * (long)seed) & 0xFFFFFFFFu;
                n ^= n >> 8; n &= 0xFF;
                double vx = Vectors[n << 2], vy = Vectors[(n << 2) + 1], vz = Vectors[(n << 2) + 2];
                double d = (vx * (x - ix) + vy * (y - iy) + vz * (z - iz)) * 2.12;
                double wx = ox == 1 ? sx : 1 - sx, wy = oy == 1 ? sy : 1 - sy, wz = oz == 1 ? sz : 1 - sz;
                double ex = ox == 1 ? dx : -dx, ey = oy == 1 ? dy : -dy, ez = oz == 1 ? dz : -dz;
                double w = wx * wy * wz;
                v += w * d;
                gx += ex * wy * wz * d + w * vx * 2.12;
                gy += wx * ey * wz * d + w * vy * 2.12;
                gz += wx * wy * ez * d + w * vz * 2.12;
            }
            return v;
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
        internal override PqsNoisePlan Plan()
        {
            PqsNoisePlan p = GradientPlan(PqsNoiseKind.Perlin);
            p.Frequency = _frequency; p.Lacunarity = _lacunarity; p.Persistence = _persistence; p.OctaveCount = _octaves; p.Seed = _seed;
            return p;
        }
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
        public override Interval Near(Double3 p, double distance)
        {
            double lo = 0, hi = 0, amp = 1.0, x = p.X * _frequency, y = p.Y * _frequency, z = p.Z * _frequency, d = distance * Math.Abs(_frequency);
            for (int i = 0; i < _octaves; i++)
            {
                long s = (_seed + i) & 0xFFFFFFFFu;
                Interval o = OctaveNear(x, y, z, d, (int)s);
                if (amp >= 0) { lo += o.Lo * amp; hi += o.Hi * amp; } else { lo += o.Hi * amp; hi += o.Lo * amp; }
                x *= _lacunarity; y *= _lacunarity; z *= _lacunarity; d *= Math.Abs(_lacunarity);
                amp *= _persistence;
            }
            double m = 1e-12 * (Math.Abs(lo) + Math.Abs(hi)) + 1e-15;
            return new Interval(Math.Max(Lowest, lo - m), Math.Min(Highest, hi + m));
        }
    }

    public sealed class PqsBillow : PqsGradientNoise
    {
        private readonly double _frequency, _lacunarity, _persistence; private readonly int _octaves, _seed;
        private readonly double _slope, _max;
        internal override PqsNoisePlan Plan()
        {
            PqsNoisePlan p = GradientPlan(PqsNoiseKind.Billow);
            p.Frequency = _frequency; p.Lacunarity = _lacunarity; p.Persistence = _persistence; p.OctaveCount = _octaves; p.Seed = _seed;
            return p;
        }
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
        public override Interval Near(Double3 p, double distance)
        {
            double lo = 0, hi = 0, amp = 1.0, x = p.X * _frequency, y = p.Y * _frequency, z = p.Z * _frequency, d = distance * Math.Abs(_frequency);
            for (int i = 0; i < _octaves; i++)
            {
                long s = (_seed + i) & 0xFFFFFFFFu;
                Interval o = OctaveNear(x, y, z, d, (int)s);
                // 2 |n| - 1
                double a0 = o.Lo <= 0 && o.Hi >= 0 ? 0 : Math.Min(Math.Abs(o.Lo), Math.Abs(o.Hi)), a1 = Math.Max(Math.Abs(o.Lo), Math.Abs(o.Hi));
                double nl = 2 * a0 - 1, nh = 2 * a1 - 1;
                if (amp >= 0) { lo += nl * amp; hi += nh * amp; } else { lo += nh * amp; hi += nl * amp; }
                x *= _lacunarity; y *= _lacunarity; z *= _lacunarity; d *= Math.Abs(_lacunarity);
                amp *= _persistence;
            }
            double m = 1e-12 * (Math.Abs(lo) + Math.Abs(hi)) + 1e-15;
            return new Interval(Math.Max(Lowest, lo + 0.5 - m), Math.Min(Highest, hi + 0.5 + m));
        }
    }

    public sealed class PqsRidged : PqsGradientNoise
    {
        private readonly double _frequency, _lacunarity; private readonly int _octaves, _seed;
        private readonly double[] _weights;
        private readonly double _slope, _lo, _hi;
        /// <param name="weights">The live object's spectral weights (KSP computes them with Math.Pow).</param>
        internal override PqsNoisePlan Plan()
        {
            PqsNoisePlan p = GradientPlan(PqsNoiseKind.Ridged);
            p.Frequency = _frequency; p.Lacunarity = _lacunarity; p.OctaveCount = _octaves; p.Seed = _seed; p.Weights = _weights;
            return p;
        }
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
        /// <summary>The same recurrence on intervals: each octave's coherent noise within its slope bound, then |n|, square,
        /// weight and clamp as the generator does (all monotone pieces, taken at their ends).</summary>
        public override Interval Near(Double3 p, double distance)
        {
            double x = p.X * _frequency, y = p.Y * _frequency, z = p.Z * _frequency, d = distance * Math.Abs(_frequency);
            double lo = 0, hi = 0, wl = 1, wh = 1;
            for (int i = 0; i < _octaves; i++)
            {
                long s = (_seed + i) & 0x7FFFFFFF;
                Interval o = OctaveNear(x, y, z, d, (int)s);
                double n0 = o.Lo <= 0 && o.Hi >= 0 ? 0 : Math.Min(Math.Abs(o.Lo), Math.Abs(o.Hi)), n1 = Math.Max(Math.Abs(o.Lo), Math.Abs(o.Hi));
                double a0 = 1 - n1, a1 = 1 - n0; // 1 - |n|
                double q0 = a0 <= 0 && a1 >= 0 ? 0 : Math.Min(a0 * a0, a1 * a1), q1 = Math.Max(a0 * a0, a1 * a1);
                double sl = q0 * wl, sh = q1 * wh; // both factors are never negative
                wl = Math.Max(0, Math.Min(1, sl * 2)); wh = Math.Max(0, Math.Min(1, sh * 2));
                double k = _weights[i];
                if (k >= 0) { lo += sl * k; hi += sh * k; } else { lo += sh * k; hi += sl * k; }
                x *= _lacunarity; y *= _lacunarity; z *= _lacunarity; d *= Math.Abs(_lacunarity);
            }
            double m = 1e-12 * (Math.Abs(lo) + Math.Abs(hi)) + 1e-15;
            return new Interval(Math.Max(Lowest, lo * 1.25 - 1 - m), Math.Min(Highest, hi * 1.25 - 1 + m));
        }
    }

    /// <summary>LibNoise's Voronoi (KSP's copy): distance to the nearest jittered lattice point plus that cell's value.</summary>
    public sealed class PqsVoronoi : PqsNoise
    {
        private readonly double _frequency, _displacement; private readonly bool _distance; private readonly int _seed;
        public PqsVoronoi(double frequency, double displacement, int seed, bool distance) { _frequency = frequency; _displacement = displacement; _seed = seed; _distance = distance; }
        internal override PqsNoisePlan Plan() => new PqsNoisePlan { Kind = PqsNoiseKind.Voronoi, Frequency = _frequency, Displacement = _displacement, Seed = _seed, Distance = _distance };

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

        /// <summary>
        /// Exact enclosure over a ball: a point's result is the nearest seed of the 5x5x5 cells around its own cell (cell
        /// index floor(x) or floor(x) - 1, as the generator rounds). Every such window, for every point of the ball, lies in the
        /// union box; cells in every window lie in the common box. A seed can be a point's nearest only if its least distance
        /// to the ball is at most the largest distance to the ball of some seed in every window. Each candidate contributes its
        /// distance range (capped by that largest distance) and its own cell value.
        /// </summary>
        public override Interval Near(Double3 p, double distance)
        {
            const double Sqrt3 = 1.7320508075688772;
            double f = Math.Abs(_frequency), rho = distance * f;
            if (!(rho < 2) || !(f > 0)) return new Interval(Lowest, Highest);
            double qx = p.X * _frequency, qy = p.Y * _frequency, qz = p.Z * _frequency;
            rho = rho * 1.000001 + 1e-9;
            Cells(qx, rho, out int ux0, out int ux1, out int cx0, out int cx1);
            Cells(qy, rho, out int uy0, out int uy1, out int cy0, out int cy1);
            Cells(qz, rho, out int uz0, out int uz1, out int cz0, out int cz1);
            int nx = ux1 - ux0 + 1, ny = uy1 - uy0 + 1, nz = uz1 - uz0 + 1, n = nx * ny * nz;
            var dc = new double[n]; var dv = new double[n];
            double best = double.MaxValue;
            for (int i = uz0, idx = 0; i <= uz1; i++)
                for (int j = uy0; j <= uy1; j++)
                    for (int k = ux0; k <= ux1; k++, idx++)
                    {
                        double px = (double)k + ValueNoise(k, j, i, _seed), py = (double)j + ValueNoise(k, j, i, _seed + 1), pz = (double)i + ValueNoise(k, j, i, _seed + 2);
                        double dx = px - qx, dy = py - qy, dz = pz - qz, c = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                        dc[idx] = c;
                        int x2 = !(px > 0.0) ? (int)px - 1 : (int)px, y2 = !(py > 0.0) ? (int)py - 1 : (int)py, z2 = !(pz > 0.0) ? (int)pz - 1 : (int)pz;
                        dv[idx] = ValueNoise(x2, y2, z2, 0);
                        if (k >= cx0 && k <= cx1 && j >= cy0 && j <= cy1 && i >= cz0 && i <= cz1) best = Math.Min(best, c + rho);
                    }
            if (best == double.MaxValue) return new Interval(Lowest, Highest);
            double lo = double.MaxValue, hi = double.MinValue;
            for (int idx = 0; idx < n; idx++)
            {
                double dmin = Math.Max(0, dc[idx] - rho);
                if (dmin > best * (1 + 1e-12) + 1e-12) continue;
                double dmax = Math.Min(dc[idx] + rho, best);
                double a = _displacement * dv[idx];
                double l = _distance ? dmin * Sqrt3 - 1.0 + a : a, h = _distance ? dmax * Sqrt3 - 1.0 + a : a;
                if (l < lo) lo = l;
                if (h > hi) hi = h;
            }
            double m = 1e-9 * (1 + Math.Abs(lo) + Math.Abs(hi));
            return new Interval(lo - m, hi + m);
        }

        /// <summary>Along one axis, for coordinates in [q - rho, q + rho]: the union and the common part of the search windows
        /// (the cell index is floor(x), or floor(x) - 1 where x is a whole number not above 0).</summary>
        private static void Cells(double q, double rho, out int u0, out int u1, out int c0, out int c1)
        {
            double a = q - rho, b = q + rho;
            int lo = (int)Math.Floor(a), hi = (int)Math.Floor(b);
            if (Math.Ceiling(a) <= Math.Min(0, b)) lo--; // a whole number not above 0 in the range
            u0 = lo - 2; u1 = hi + 2; c0 = hi - 2; c1 = lo + 2;
        }

        /// <summary>Least squared distance along an axis from a coordinate to a seed of cell k (the seed lies in (k - 1, k + 1]).</summary>
        private static double Gap(int k, double x) { double g = Math.Max(0, Math.Max(k - 1 - x, x - (k + 1))); return g * g; }

        public override double Value(double x, double y, double z)
        {
            const double Sqrt3 = 1.7320508075688772;
            x *= _frequency; y *= _frequency; z *= _frequency;
            int xi = !(x > 0.0) ? (int)x - 1 : (int)x, yi = !(y > 0.0) ? (int)y - 1 : (int)y, zi = !(z > 0.0) ? (int)z - 1 : (int)z;
            double best = 2147483647.0, cx = 0, cy = 0, cz = 0;
            // a probe: the own cell's seed. A cell whose seed (within one of its corner, per axis) is certainly farther than
            // that can be neither the nearest nor change which one is found first, so it is not looked at.
            double probe;
            {
                double dx = (double)xi + ValueNoise(xi, yi, zi, _seed) - x, dy = (double)yi + ValueNoise(xi, yi, zi, _seed + 1) - y, dz = (double)zi + ValueNoise(xi, yi, zi, _seed + 2) - z;
                probe = (dx * dx + dy * dy + dz * dz) * (1 + 1e-9) + 1e-12;
            }
            for (int i = zi - 2; i <= zi + 2; i++)
            {
                double lz = Gap(i, z); if (lz > probe) continue;
                for (int j = yi - 2; j <= yi + 2; j++)
                {
                    double ly = lz + Gap(j, y); if (ly > probe) continue;
                    for (int k = xi - 2; k <= xi + 2; k++)
                    {
                        if (ly + Gap(k, x) > probe) continue;
                        double px = (double)k + ValueNoise(k, j, i, _seed);
                        double py = (double)j + ValueNoise(k, j, i, _seed + 1);
                        double pz = (double)i + ValueNoise(k, j, i, _seed + 2);
                        double dx = px - x, dy = py - y, dz = pz - z;
                        double d = dx * dx + dy * dy + dz * dz;
                        if (!(d < best)) continue;
                        best = d; cx = px; cy = py; cz = pz;
                    }
                }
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
