using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Random numbers and trigonometry that give the same bits on every runtime. Only basic arithmetic and square roots are
    /// used, because libm functions differ between Mono and CoreCLR in the last bit.
    /// </summary>
    public sealed class Rng
    {
        private ulong _state;
        public Rng(ulong seed) { _state = seed; }

        /// <summary>Stream that depends only on its inputs, so adding a parameter never changes the others.</summary>
        public static Rng For(long seed, int index, string key)
        {
            ulong h = Mix(unchecked((ulong)seed) ^ 0x9E3779B97F4A7C15UL) + unchecked((ulong)index * 0xD1B54A32D192ED03UL);
            foreach (char c in key) h = Mix(h ^ c);
            return new Rng(h);
        }

        public static ulong Mix(ulong z)
        {
            unchecked
            {
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
        }

        public ulong NextUInt64() { unchecked { _state += 0x9E3779B97F4A7C15UL; } return Mix(_state); }

        /// <summary>Uniform in [0, 1).</summary>
        public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));
        public double Range(double lo, double hi) => lo + (hi - lo) * NextDouble();

        public Double3 Direction()
        {
            for (;;)
            {
                var v = new Double3(Range(-1, 1), Range(-1, 1), Range(-1, 1));
                double l = v.LengthSquared;
                if (l <= 1 && l > 1e-4) return v * (1 / Math.Sqrt(l));
            }
        }
    }

    public static class DeterministicMath
    {
        public static double Sin(double degrees)
        {
            double d = degrees - 360.0 * Math.Floor(degrees / 360.0 + 0.5);
            if (d > 90) d = 180 - d; else if (d < -90) d = -180 - d;
            double x = d * (3.14159265358979323846 / 180), x2 = x * x, term = x, sum = x;
            for (int k = 1; k < 13; k++) { term *= -x2 / ((2 * k) * (2 * k + 1)); sum += term; }
            return sum;
        }

        /// <summary>In radians.</summary>
        public static double Atan2(double y, double x)
        {
            const double pi = 3.14159265358979323846;
            double ax = Math.Abs(x), ay = Math.Abs(y);
            if (ax == 0 && ay == 0) return 0;
            double t = ax > ay ? ay / ax : ax / ay;
            for (int i = 0; i < 3; i++) t = t / (1 + Math.Sqrt(1 + t * t)); // halves the angle
            double t2 = t * t, term = t, sum = t;
            for (int k = 1; k < 12; k++) { term *= -t2; sum += term / (2 * k + 1); }
            sum *= 8;
            if (ax <= ay) sum = pi / 2 - sum;
            if (x < 0) sum = pi - sum;
            return y < 0 ? -sum : sum;
        }

        public static double Cos(double degrees) => Sin(degrees + 90);
    }
}
