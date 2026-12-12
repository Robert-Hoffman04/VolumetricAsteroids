using System;
using System.Collections.Concurrent;

namespace VolumetricAsteroids.Core
{
    /// <summary>Bends the shape made so far: its density is read at moved positions.</summary>
    public abstract class DomainOperation : DensityOperation
    {
        private readonly DensityOperation[] _before;
        private readonly ConcurrentBag<SampleBlock> _blocks = new ConcurrentBag<SampleBlock>();

        protected DomainOperation(OperationArgs args) { _before = args.OperationsBefore(); }

        protected abstract Double3 Map(Double3 p);
        /// <summary>No two mapped points are further apart than this many times their distance before.</summary>
        protected abstract double Stretch { get; }
        /// <summary>The furthest a point moves.</summary>
        protected abstract double Reach { get; }
        /// <summary>The furthest a point moves.</summary>
        internal double FurthestMove => Reach;

        private double Grown(double radius) => Math.Min(radius * Stretch, radius + 2 * Reach);

        public override void Apply(SampleBlock b)
        {
            if (!_blocks.TryTake(out SampleBlock moved)) moved = new SampleBlock();
            moved.SetPoints(b.Count, Map(b.Center), Grown(b.Radius) * 1.000001);
            for (int i = 0; i < b.Count; i++)
            {
                Double3 p = Map(new Double3(b.X[i], b.Y[i], b.Z[i]));
                moved.X[i] = p.X; moved.Y[i] = p.Y; moved.Z[i] = p.Z;
            }
            Shape.Run(_before, moved);
            Array.Copy(moved.D, b.D, b.Count);
            _blocks.Add(moved);
        }

        public override Interval Bound(Interval incoming, Double3 center, double radius) =>
            Shape.Run(_before, Map(center), Grown(radius) * 1.000001);
    }

    /// <summary>Bends the shape made so far with noise.</summary>
    public sealed class WarpOperation : DomainOperation
    {
        private readonly NoiseLayers _x, _y, _z;
        private readonly Placement _place;
        protected override double Stretch { get; }
        protected override double Reach { get; }

        public WarpOperation(OperationArgs args) : base(args)
        {
            double amplitude = args.Length("amplitude", null);
            var common = new NoiseLayers(args, "warp", amplitude, 3, out NoiseLayers[] all);
            _x = common; _y = all[1]; _z = all[2];
            _place = new Placement(args);
            Reach = Math.Abs(amplitude) * 1.7320508075688772;
            Stretch = 1 + _x.Slope / _place.Scale * 1.7320508075688772;
        }

        protected override Double3 Map(Double3 p)
        {
            Double3 q = _place.IsIdentity ? p : _place.ToLocal(p);
            return p + new Double3(_x.Value(q), _y.Value(q), _z.Value(q));
        }
    }

    /// <summary>Steps in the shape made so far, at even distances from a centre.</summary>
    public sealed class TerraceOperation : DomainOperation, IRadialOperation
    {
        private const double Tread = 0.25; // part of a step's height that its tread covers
        private readonly double _step, _flat, _steep;
        private readonly Double3 _offset;
        protected override double Stretch => _steep;
        protected override double Reach => _step * 0.5;

        public TerraceOperation(OperationArgs args) : base(args)
        {
            _step = args.Length("step", null);
            if (!(_step > 0)) throw args.Error("step must be greater than 0");
            double k = args.Number("sharpness", 0.8);
            if (!(k >= 0 && k <= 0.95)) throw args.Error("sharpness must be 0 to 0.95");
            _flat = 1 - k;
            _steep = (1 - (1 - Tread) * _flat) / Tread;
            _offset = args.Lengths("offset", new Double3(0, 0, 0));
        }

        protected override Double3 Map(Double3 p)
        {
            Double3 v = p - _offset;
            double r = v.Length;
            if (!(r > 0)) return p;
            double n = Math.Floor(r / _step + 0.5) * _step, t = r - n, h = _step * Tread * 0.5;
            double g = t > h ? h * _steep + (t - h) * _flat : t < -h ? -h * _steep + (t + h) * _flat : t * _steep;
            return _offset + v * ((n + g) / r);
        }

        public bool IsRadial => _offset.LengthSquared == 0;

        /// <summary>On a planet: the distance whose terraced value is the height (the step map is increasing and keeps each step's ends).</summary>
        public double Height(Double3 dir, double h)
        {
            double n = Math.Floor(h / _step + 0.5) * _step, u = h - n, a = _step * Tread * 0.5, top = a * _steep;
            double t = u > top ? a + (u - top) / _flat : u < -top ? -a + (u + top) / _flat : u / _steep;
            return n + t;
        }

        public Interval HeightBound(Pqs.PqsCone cone, Interval h) => new Interval(Height(cone.Dir, h.Lo), Height(cone.Dir, h.Hi));
    }
}
