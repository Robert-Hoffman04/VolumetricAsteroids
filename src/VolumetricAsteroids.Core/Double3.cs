using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>Double-precision vector in asteroid-local metres.</summary>
    public readonly struct Double3
    {
        public readonly double X, Y, Z;
        public Double3(double x, double y, double z) { X = x; Y = y; Z = z; }

        public double LengthSquared => X * X + Y * Y + Z * Z;
        public double Length => Math.Sqrt(LengthSquared);
        public Double3 Normalized { get { double l = Length; return l > 0 ? this * (1 / l) : this; } }

        public static Double3 operator +(Double3 a, Double3 b) => new Double3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Double3 operator -(Double3 a, Double3 b) => new Double3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Double3 operator *(Double3 a, double s) => new Double3(a.X * s, a.Y * s, a.Z * s);
        public static double Dot(Double3 a, Double3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static Double3 Cross(Double3 a, Double3 b) =>
            new Double3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    }

    /// <summary>Range that a density value is guaranteed to lie in.</summary>
    public readonly struct Interval
    {
        public readonly double Lo, Hi;
        public Interval(double lo, double hi) { Lo = lo; Hi = hi; }
        public static Interval Around(double v, double r) => new Interval(v - r, v + r);
    }
}
