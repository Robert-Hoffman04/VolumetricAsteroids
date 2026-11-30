using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>A volume to remove. Density inside is positive.</summary>
    public interface IDigShape
    {
        double Evaluate(Double3 p);
        /// <summary>Axis-aligned box around the volume.</summary>
        void Box(out Double3 min, out Double3 max);
        /// <summary>Largest density anywhere in a sphere, or more.</summary>
        double UpperBound(Double3 center, double radius);
        /// <summary>Least density anywhere in a sphere, or less. No more for a sphere than for one inside it.</summary>
        double LowerBound(Double3 center, double radius);
    }

    /// <summary>A capsule; a sphere when both ends are the same point.</summary>
    public sealed class DigCapsule : IDigShape
    {
        private readonly Double3 _a, _b;
        private readonly double _r;
        public DigCapsule(Double3 a, Double3 b, double radius) { _a = a; _b = b; _r = radius; }

        public double Evaluate(Double3 p)
        {
            Double3 ab = _b - _a, ap = p - _a;
            double l = ab.LengthSquared, t = l > 0 ? Double3.Dot(ap, ab) / l : 0;
            t = t < 0 ? 0 : t > 1 ? 1 : t;
            return _r - (ap - ab * t).Length;
        }

        public void Box(out Double3 min, out Double3 max)
        {
            min = new Double3(Math.Min(_a.X, _b.X) - _r, Math.Min(_a.Y, _b.Y) - _r, Math.Min(_a.Z, _b.Z) - _r);
            max = new Double3(Math.Max(_a.X, _b.X) + _r, Math.Max(_a.Y, _b.Y) + _r, Math.Max(_a.Z, _b.Z) + _r);
        }

        public double UpperBound(Double3 center, double radius) => Evaluate(center) + radius;
        public double LowerBound(Double3 center, double radius) => Evaluate(center) - radius;
    }

    /// <summary>Another volume without some protected spheres.</summary>
    public sealed class DigExcept : IDigShape
    {
        private readonly IDigShape _inner;
        private readonly Double3[] _keep;
        private readonly double _radius;
        public DigExcept(IDigShape inner, Double3[] keep, double radius) { _inner = inner; _keep = keep; _radius = radius; }

        public double Evaluate(Double3 p)
        {
            double d = _inner.Evaluate(p);
            foreach (Double3 k in _keep) d = Math.Min(d, (p - k).Length - _radius);
            return d;
        }

        public void Box(out Double3 min, out Double3 max) => _inner.Box(out min, out max);
        public double UpperBound(Double3 center, double radius) => _inner.UpperBound(center, radius);
        public double LowerBound(Double3 center, double radius)
        {
            double d = _inner.LowerBound(center, radius);
            foreach (Double3 k in _keep) d = Math.Min(d, (center - k).Length - _radius - radius);
            return d;
        }
    }
}
