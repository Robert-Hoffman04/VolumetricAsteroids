using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>Base of shapes that are combined with what came before, with their own offset, rotation and scale.</summary>
    public abstract class SourceOperation : DensityOperation
    {
        private readonly CombineMode _mode;
        private readonly double _blend, _scale;
        private readonly Double3 _offset, _rx, _ry, _rz; // rows of the inverse rotation

        protected SourceOperation(OperationArgs args)
        {
            _mode = args.CombineMode();
            _blend = args.Length("blend", 0);
            _scale = args.Number("scale", 1);
            if (!(_scale > 0)) throw args.Error("scale must be greater than 0");
            if (_blend < 0) throw args.Error("blend can't be negative");
            _offset = args.Lengths("offset", new Double3(0, 0, 0));
            Double3 e = args.Vector("rotation", new Double3(0, 0, 0));
            double sx = DeterministicMath.Sin(e.X), cx = DeterministicMath.Cos(e.X), sy = DeterministicMath.Sin(e.Y),
                cy = DeterministicMath.Cos(e.Y), sz = DeterministicMath.Sin(e.Z), cz = DeterministicMath.Cos(e.Z);
            // columns of Rz*Ry*Rx are the rows of its inverse
            _rx = new Double3(cz * cy, sz * cy, -sy);
            _ry = new Double3(cz * sy * sx - sz * cx, sz * sy * sx + cz * cx, cy * sx);
            _rz = new Double3(cz * sy * cx + sz * sx, sz * sy * cx - cz * sx, cy * cx);
        }

        /// <summary>Density of the unscaled, unrotated shape at a point.</summary>
        protected abstract double Evaluate(Double3 p);
        protected abstract Interval EvaluateBound(Double3 center, double radius);

        private Double3 ToLocal(Double3 p)
        {
            p = (p - _offset) * (1 / _scale);
            return new Double3(Double3.Dot(p, _rx), Double3.Dot(p, _ry), Double3.Dot(p, _rz));
        }

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
                b.D[i] = Combine.Apply(_mode, b.D[i], Evaluate(ToLocal(new Double3(b.X[i], b.Y[i], b.Z[i]))) * _scale, _blend);
        }

        public override Interval Bound(Interval incoming, Double3 center, double radius)
        {
            Interval s = EvaluateBound(ToLocal(center), radius / _scale);
            return Combine.Apply(_mode, incoming, new Interval(s.Lo * _scale, s.Hi * _scale), _blend);
        }
    }

    public sealed class SphereOperation : SourceOperation
    {
        private readonly double _radius;
        public SphereOperation(OperationArgs args) : base(args)
        {
            _radius = args.Length("radius", args.Radius);
            if (!(_radius > 0)) throw args.Error("radius must be greater than 0");
        }
        protected override double Evaluate(Double3 p) => _radius - p.Length;
        protected override Interval EvaluateBound(Double3 c, double r) => Interval.Around(Evaluate(c), r);
    }

    public sealed class EllipsoidOperation : SourceOperation
    {
        private readonly Double3 _inv;
        private readonly double _min, _max;
        public EllipsoidOperation(OperationArgs args) : base(args)
        {
            Double3 s = args.Lengths("size", new Double3(args.Radius, args.Radius, args.Radius));
            if (!(s.X > 0 && s.Y > 0 && s.Z > 0)) throw args.Error("size must be greater than 0");
            _inv = new Double3(1 / s.X, 1 / s.Y, 1 / s.Z);
            _min = Math.Min(s.X, Math.Min(s.Y, s.Z)); _max = Math.Max(s.X, Math.Max(s.Y, s.Z));
        }

        protected override double Evaluate(Double3 p)
        {
            double k0 = new Double3(p.X * _inv.X, p.Y * _inv.Y, p.Z * _inv.Z).Length;
            double k1 = new Double3(p.X * _inv.X * _inv.X, p.Y * _inv.Y * _inv.Y, p.Z * _inv.Z * _inv.Z).Length;
            return k0 < 0.5 || k1 <= 0 ? (1 - k0) * _min : k0 * (1 - k0) / k1; // first-order distance, accurate near the surface
        }

        protected override Interval EvaluateBound(Double3 c, double r)
        {
            double k0 = new Double3(c.X * _inv.X, c.Y * _inv.Y, c.Z * _inv.Z).Length, dk = r / _min;
            double lo = Math.Max(0, k0 - dk), hi = k0 + dk; // range of k0; k0/k1 lies between min and max, its square root of sizes aside
            double a = (1 - hi) * (hi > 1 ? _max : _min), b = (1 - lo) * (lo > 1 ? _min : _max);
            return new Interval(a, b);
        }
    }

    /// <summary>Height per direction: the asteroid's stock mesh or a registered height map.</summary>
    public sealed class HeightOperation : SourceOperation
    {
        private readonly HeightField _field;
        public HeightOperation(OperationArgs args, HeightField field) : base(args) { _field = field; }
        protected override double Evaluate(Double3 p) => _field.Sample(p) - p.Length;

        protected override Interval EvaluateBound(Double3 c, double r)
        {
            double l = c.Length;
            if (l - r < _field.Min * 0.25) return new Interval(_field.Min - (l + r), _field.Max - Math.Max(0, l - r));
            double spread = _field.MaxSlope * Math.Min(Math.PI, r * 1.6 / l);
            double h = _field.Sample(c);
            return new Interval(Math.Max(_field.Min, h - spread) - (l + r), Math.Min(_field.Max, h + spread) - (l - r));
        }
    }

    /// <summary>Adds layered noise to the density.</summary>
    public sealed class NoiseOperation : DensityOperation
    {
        private readonly bool _ridged;
        private readonly double _amplitude, _frequency, _lacunarity, _gain, _norm, _slope;
        private readonly int _octaves;
        private readonly ulong[] _seeds;

        public NoiseOperation(OperationArgs args)
        {
            string kind = args.Text("kind", "simplex");
            if (kind != "simplex" && kind != "ridged") throw args.Error("unknown noise kind '" + kind + "' (simplex, ridged)");
            _ridged = kind == "ridged";
            _amplitude = args.Length("amplitude", null);
            double wavelength = args.Length("wavelength", null);
            if (!(wavelength > 0)) throw args.Error("wavelength must be greater than 0");
            _octaves = args.Integer("octaves", 1);
            if (_octaves < 1 || _octaves > 16) throw args.Error("octaves must be 1 to 16");
            _lacunarity = args.Number("lacunarity", 2);
            _gain = args.Number("gain", 0.5);
            if (!(_lacunarity > 0) || !(_gain > 0)) throw args.Error("lacunarity and gain must be greater than 0");
            _frequency = 1 / wavelength;
            Rng rng = args.Random("noise");
            _seeds = new ulong[_octaves];
            double a = 1, f = _frequency, sum = 0, slope = 0;
            for (int o = 0; o < _octaves; o++)
            {
                _seeds[o] = rng.NextUInt64();
                sum += a; slope += a * f * Noise.SimplexSlope * (_ridged ? 2 : 1);
                a *= _gain; f *= _lacunarity;
            }
            _norm = _amplitude / sum;
            _slope = Math.Abs(_norm) * slope;
        }

        private double Value(double x, double y, double z)
        {
            double a = _norm, f = _frequency, n = 0;
            for (int o = 0; o < _octaves; o++)
            {
                double v = Noise.Simplex(x * f, y * f, z * f, _seeds[o]);
                n += a * (_ridged ? 1 - 2 * Math.Abs(v) : v);
                a *= _gain; f *= _lacunarity;
            }
            return n;
        }

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++) b.D[i] += Value(b.X[i], b.Y[i], b.Z[i]);
        }

        public override Interval Bound(Interval d, Double3 c, double r)
        {
            double n = Value(c.X, c.Y, c.Z), s = _slope * r, m = Math.Abs(_amplitude);
            return new Interval(d.Lo + Math.Max(-m, n - s), d.Hi + Math.Min(m, n + s));
        }
    }

    /// <summary>
    /// Spherical bowls cut into the surface made by the operations before this one. Density is first capped at the largest
    /// bowl's size: that lets bowls out of reach be skipped without changing any sample.
    /// </summary>
    public sealed class CraterOperation : DensityOperation
    {
        private readonly Double3[] _centers;
        private readonly double[] _radii;
        private readonly double _blend, _cap;

        public CraterOperation(OperationArgs args)
        {
            int count = args.Integer("count", null);
            if (count < 0) throw args.Error("count can't be negative");
            ValueRange radius = args.LengthRange("radius", null);
            double depth = args.Number("depth", 0.4); // of the radius
            if (!(radius.Lo > 0)) throw args.Error("radius must be greater than 0");
            if (!(depth > 0 && depth <= 1)) throw args.Error("depth must be above 0 and at most 1");
            if (args.CombineMode(Core.CombineMode.Subtract) != Core.CombineMode.Subtract) throw args.Error("craters can only subtract");
            _blend = args.Length("blend", 0);
            if (_blend < 0) throw args.Error("blend can't be negative");
            Rng rng = args.Random("crater");
            _centers = new Double3[count]; _radii = new double[count];
            _cap = radius.Hi + _blend;
            for (int i = 0; i < count; i++)
            {
                _radii[i] = rng.Range(radius.Lo, radius.Hi);
                Double3 dir = rng.Direction();
                _centers[i] = dir * (args.SurfaceDistance(dir) + _radii[i] * (1 - depth));
            }
        }

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++) if (b.D[i] > _cap) b.D[i] = _cap;
            for (int c = 0; c < _centers.Length; c++)
            {
                Double3 o = _centers[c];
                double reach = _radii[c] + _cap + _blend + b.Radius;
                if ((o - b.Center).LengthSquared > reach * reach) continue;
                for (int i = 0; i < b.Count; i++)
                {
                    double x = b.X[i] - o.X, y = b.Y[i] - o.Y, z = b.Z[i] - o.Z;
                    b.D[i] = Combine.Min(b.D[i], Math.Sqrt(x * x + y * y + z * z) - _radii[c], _blend);
                }
            }
        }

        public override Interval Bound(Interval d, Double3 center, double radius)
        {
            d = new Interval(Math.Min(d.Lo, _cap), Math.Min(d.Hi, _cap));
            for (int c = 0; c < _centers.Length; c++)
            {
                double v = (center - _centers[c]).Length - _radii[c];
                if (v - radius > _cap + _blend) continue;
                d = Combine.Apply(Core.CombineMode.Intersect, d, Interval.Around(v, radius), _blend);
            }
            return d;
        }
    }
}
