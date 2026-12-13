using System;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroids.Core
{
    /// <summary>Base of shapes that are combined with what came before, with their own offset, rotation and scale.</summary>
    public abstract class SourceOperation : DensityOperation, IRadialOperation
    {
        private readonly double _blend, _scale;
        private readonly Placement _place;
        [ThreadStatic] private static double[] _result;

        public CombineMode Mode { get; }
        /// <summary>Whether a recipe can start with this: it adds rock, and has an end.</summary>
        public virtual bool CanBeFirst => Mode == CombineMode.Union;

        protected SourceOperation(OperationArgs args, CombineMode mode = CombineMode.Union)
        {
            Mode = args.CombineMode(mode);
            _blend = args.Length("blend", 0);
            if (_blend < 0) throw args.Error("blend can't be negative");
            _place = new Placement(args);
            _scale = _place.Scale;
        }

        /// <summary>Density of the unscaled, unrotated shape at a point.</summary>
        protected abstract double Evaluate(Double3 p);
        protected abstract Interval EvaluateBound(Double3 center, double radius);

        protected Double3 ToLocal(Double3 p) => _place.ToLocal(p);
        /// <summary>The operation's own scale, rotation and offset.</summary>
        public Placement Place => _place;
        protected double Blend => _blend;
        internal double BlendWidth => _blend;
        protected double Scale => _scale;

        /// <summary>
        /// Densities of the unscaled, unrotated shape at all of a block's samples, which are in the given sphere of its own space. An
        /// override may leave out what can't matter there, but must give exactly what <see cref="Evaluate"/> gives.
        /// </summary>
        protected virtual void EvaluateBlock(SampleBlock b, Double3 center, double radius, double[] result)
        {
            for (int i = 0; i < b.Count; i++) result[i] = Evaluate(ToLocal(new Double3(b.X[i], b.Y[i], b.Z[i])));
        }

        public override void Apply(SampleBlock b)
        {
            // taken while in use, in case an operation evaluates others
            double[] r = _result != null && _result.Length >= b.Count ? _result : new double[b.Count];
            _result = null;
            EvaluateBlock(b, ToLocal(b.Center), b.Radius / _scale, r);
            for (int i = 0; i < b.Count; i++) b.D[i] = Combine.Apply(Mode, b.D[i], r[i] * _scale, _blend);
            _result = r;
        }

        public override Interval Bound(Interval incoming, Double3 center, double radius)
        {
            Interval s = EvaluateBound(ToLocal(center), radius / _scale);
            return Combine.Apply(Mode, incoming, new Interval(s.Lo * _scale, s.Hi * _scale), _blend);
        }

        /// <summary>
        /// Whether combining this source can change the density anywhere in a ball (planet volume stage): only where its own rock
        /// reaches, within its blend. An intersection changes everything outside it, so always.
        /// </summary>
        /// <summary>
        /// Whether combining this source can lower any density in a ball to a value that rounds differently, with every value at or
        /// above <paramref name="full"/> rounding alike (saturated rock). A subtraction whose own value stays at or under
        /// -(full + blend) there leaves values under full exactly as they were and keeps the rest at or above full; anything else may.
        /// </summary>
        public bool MayLower(Double3 center, double radius, double full)
        {
            if (Mode != CombineMode.Subtract) return true;
            Interval s = EvaluateBound(ToLocal(center), radius / _scale);
            return !(s.Hi * _scale <= -(full + _blend));
        }

        public bool MayChange(Double3 center, double radius)
        {
            if (Mode == CombineMode.Intersect) return true;
            Interval s = EvaluateBound(ToLocal(center), radius / _scale);
            return !(s.Hi * _scale < -_blend - 1e-9);
        }

        // ---- planet height stage: a centred shape that has one surface distance per direction ----

        /// <summary>Whether the unscaled shape has one surface distance per direction from its own centre.</summary>
        protected virtual bool HasRadial => false;
        /// <summary>Surface distance of the unscaled shape along a unit direction of its own space.</summary>
        protected virtual double UnitRadial(Double3 dir) => throw new NotSupportedException();
        /// <summary>Lowest and highest surface distance of the unscaled shape over a cone of its own directions.</summary>
        protected virtual Interval UnitRadialBound(PqsCone cone) => throw new NotSupportedException();
        /// <summary>Farthest rock of the unscaled shape from its own centre; infinite if unknown.</summary>
        protected virtual double UnitExtent => double.PositiveInfinity;

        /// <summary>Union or intersection of heights is the same as of the densities h - r, blends included.</summary>
        public bool IsRadial => HasRadial && Mode != CombineMode.Subtract && _place.Offset.LengthSquared == 0;

        private Double3 LocalDir(Double3 dir) => _place.ToLocal(dir) * _scale;

        public double Height(Double3 dir, double h) => Combine.Apply(Mode, h, UnitRadial(LocalDir(dir)) * _scale, _blend);

        public Interval HeightBound(PqsCone cone, Interval h)
        {
            Interval s = UnitRadialBound(new PqsCone(LocalDir(cone.Dir), cone.Angle));
            return Combine.Apply(Mode, h, new Interval(s.Lo * _scale, s.Hi * _scale), _blend);
        }

        /// <summary>Farthest rock from the body's centre after this, given the farthest before.</summary>
        internal double Extent(double before) =>
            Mode == CombineMode.Union ? Math.Max(before, Math.Sqrt(_place.Offset.LengthSquared) + UnitExtent * _scale + _blend) : before;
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
        protected override bool HasRadial => true;
        protected override double UnitRadial(Double3 dir) => _radius;
        protected override Interval UnitRadialBound(PqsCone cone) => new Interval(_radius, _radius);
        protected override double UnitExtent => _radius;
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

        protected override bool HasRadial => true;
        protected override double UnitRadial(Double3 dir) => 1 / new Double3(dir.X * _inv.X, dir.Y * _inv.Y, dir.Z * _inv.Z).Length;
        protected override Interval UnitRadialBound(PqsCone cone) => new Interval(_min, _max);
        protected override double UnitExtent => _max;
    }

    /// <summary>Height per direction: the asteroid's stock mesh or a registered height map.</summary>
    public sealed class HeightOperation : SourceOperation
    {
        private readonly HeightField _field;
        /// <summary>
        /// Set by <see cref="ShapeExtent.Outer"/> on its thread: the extent is found from bounds and feeds derived data (voxel
        /// size, relative heights for colours), so it keeps the bounds it was first measured with.
        /// </summary>
        [ThreadStatic] internal static bool GlobalBounds;
        public HeightOperation(OperationArgs args, HeightField field) : base(args) { _field = field; }
        protected override double Evaluate(Double3 p) => _field.Sample(p) - p.Length;

        protected override Interval EvaluateBound(Double3 c, double r)
        {
            double l = c.Length;
            if (l - r < _field.Min * 0.25) return new Interval(_field.Min - (l + r), _field.Max - Math.Max(0, l - r));
            // heights and slope of the cells the sphere's directions fall in; the whole field's for the extent, which must not change
            double min = _field.Min, max = _field.Max, slope = _field.MaxSlope;
            if (!GlobalBounds) _field.Local(c, r / l, out min, out max, out slope);
            double spread = slope * Math.Min(Math.PI, r * 1.6 / l);
            double h = _field.Sample(c);
            return new Interval(Math.Max(min, h - spread) - (l + r), Math.Min(max, h + spread) - (l - r));
        }

        protected override bool HasRadial => true;
        protected override double UnitRadial(Double3 dir) => _field.Sample(dir);
        protected override Interval UnitRadialBound(PqsCone cone)
        {
            if (cone.Angle >= Math.PI / 2) return new Interval(_field.Min, _field.Max);
            _field.Local(cone.Dir, Math.Sin(cone.Angle), out double min, out double max, out _);
            return new Interval(Math.Max(min, _field.Min), Math.Min(max, _field.Max));
        }
        protected override double UnitExtent => _field.Max;
    }

    /// <summary>Straight along Y with round ends.</summary>
    public sealed class CapsuleOperation : SourceOperation
    {
        private readonly double _radius, _half;
        public CapsuleOperation(OperationArgs args) : base(args)
        {
            _radius = args.Length("radius", 0.5 * args.Radius);
            double length = args.Length("length", args.Radius);
            if (!(_radius > 0)) throw args.Error("radius must be greater than 0");
            if (length < 0) throw args.Error("length can't be negative");
            _half = length * 0.5;
        }
        protected override double Evaluate(Double3 p)
        {
            double y = Math.Max(0, Math.Abs(p.Y) - _half);
            return _radius - Math.Sqrt(p.X * p.X + y * y + p.Z * p.Z);
        }
        protected override Interval EvaluateBound(Double3 c, double r) => Interval.Around(Evaluate(c), r);
        protected override double UnitExtent => _half + _radius;
    }

    /// <summary>Layers of noise as a recipe describes them.</summary>
    public sealed class NoiseLayers
    {
        private enum Kind { Simplex, Ridged, Cellular }
        private readonly Kind _kind;
        private readonly double _lacunarity, _gain, _norm;
        private readonly ulong[] _seeds;

        /// <summary>Of the first layer, per metre.</summary>
        public double Frequency { get; }
        /// <summary>The most the value changes per metre.</summary>
        public double Slope { get; }

        /// <summary>Several fields with the same settings, this one first; each has random numbers of its own.</summary>
        internal NoiseLayers(OperationArgs args, string key, double amplitude, int fields, out NoiseLayers[] all)
        {
            string kind = args.Text("kind", "simplex");
            switch (kind)
            {
                case "simplex": _kind = Kind.Simplex; break;
                case "ridged": _kind = Kind.Ridged; break;
                case "cellular": _kind = Kind.Cellular; break;
                default: throw args.Error("unknown noise kind '" + kind + "' (simplex, ridged, cellular)");
            }
            double wavelength = args.Length("wavelength", null);
            if (!(wavelength > 0)) throw args.Error("wavelength must be greater than 0");
            int octaves = args.Integer("octaves", 1);
            if (octaves < 1 || octaves > 16) throw args.Error("octaves must be 1 to 16");
            _lacunarity = args.Number("lacunarity", 2);
            _gain = args.Number("gain", 0.5);
            if (!(_lacunarity > 0) || !(_gain > 0)) throw args.Error("lacunarity and gain must be greater than 0");
            Frequency = 1 / wavelength;
            Rng rng = args.Random(key);
            _seeds = new ulong[octaves];
            double a = 1, f = Frequency, sum = 0, slope = 0;
            double per = _kind == Kind.Simplex ? Noise.SimplexSlope : _kind == Kind.Ridged ? Noise.SimplexSlope * 2 : Noise.CellularSlope;
            for (int o = 0; o < octaves; o++)
            {
                _seeds[o] = rng.NextUInt64();
                sum += a; slope += a * f * per;
                a *= _gain; f *= _lacunarity;
            }
            _norm = amplitude / sum;
            Slope = Math.Abs(_norm) * slope;
            if (double.IsNaN(Slope) || double.IsInfinity(Slope)) throw args.Error("the noise is too fine");
            all = new NoiseLayers[fields];
            all[0] = this;
            for (int i = 1; i < fields; i++) all[i] = new NoiseLayers(this, rng);
        }

        private NoiseLayers(NoiseLayers like, Rng rng)
        {
            _kind = like._kind; _lacunarity = like._lacunarity; _gain = like._gain; _norm = like._norm; Frequency = like.Frequency; Slope = like.Slope;
            _seeds = new ulong[like._seeds.Length];
            for (int o = 0; o < _seeds.Length; o++) _seeds[o] = rng.NextUInt64();
        }

        public double Value(Double3 p)
        {
            double a = _norm, f = Frequency, n = 0;
            for (int o = 0; o < _seeds.Length; o++)
            {
                double v = _kind == Kind.Cellular ? Noise.Cellular(p.X * f, p.Y * f, p.Z * f, _seeds[o]) : Noise.Simplex(p.X * f, p.Y * f, p.Z * f, _seeds[o]);
                n += a * (_kind == Kind.Ridged ? 1 - 2 * Math.Abs(v) : v);
                a *= _gain; f *= _lacunarity;
            }
            return n;
        }
    }

    /// <summary>Adds layered noise to the density.</summary>
    public sealed class NoiseOperation : DensityOperation, IRadialOperation
    {
        private readonly double _amplitude;
        private readonly NoiseLayers _noise;
        private readonly Placement _place;

        public NoiseOperation(OperationArgs args)
        {
            _amplitude = args.Length("amplitude", null);
            _noise = new NoiseLayers(args, "noise", _amplitude, 1, out _);
            _place = new Placement(args);
        }

        private double Value(Double3 p) => _noise.Value(_place.IsIdentity ? p : _place.ToLocal(p));

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++) b.D[i] += Value(new Double3(b.X[i], b.Y[i], b.Z[i]));
        }

        public override Interval Bound(Interval d, Double3 c, double r)
        {
            Interval n = ValueBound(c, r);
            return new Interval(d.Lo + n.Lo, d.Hi + n.Hi);
        }

        private Interval ValueBound(Double3 c, double r)
        {
            double n = Value(c), s = _noise.Slope / _place.Scale * r, m = Math.Abs(_amplitude);
            return new Interval(Math.Max(-m, n - s), Math.Min(m, n + s));
        }

        public bool IsRadial => true;

        /// <summary>On a planet: the noise at the surface point is added to the height.</summary>
        public double Height(Double3 dir, double h) => h + Value(dir * h);

        public Interval HeightBound(PqsCone cone, Interval h)
        {
            // the surface points dir * h lie in a ball around the axis at the middle height
            double mid = (h.Lo + h.Hi) * 0.5, reach = (h.Hi - h.Lo) * 0.5 + Math.Max(Math.Abs(h.Lo), Math.Abs(h.Hi)) * cone.Chord;
            Interval n = ValueBound(cone.Dir * mid, reach);
            return new Interval(h.Lo + n.Lo, h.Hi + n.Hi);
        }
    }

    /// <summary>
    /// Spherical bowls cut into the surface made by the operations before this one. Density is first capped at the largest
    /// bowl's size: that lets bowls out of reach be skipped without changing any sample.
    /// </summary>
    public sealed class CraterOperation : DensityOperation, IRadialOperation
    {
        private readonly Double3[] _centers;
        private readonly double[] _radii;
        private readonly double _blend, _cap;

        public CraterOperation(OperationArgs args)
        {
            int count = args.Count("count", 10000);
            ValueRange radius = args.LengthRange("radius", null);
            double depth = args.Number("depth", 0.4); // of the radius
            if (!(radius.Lo > 0)) throw args.Error("radius must be greater than 0");
            if (!(depth > 0 && depth <= 1)) throw args.Error("depth must be above 0 and at most 1");
            if (args.CombineMode(Core.CombineMode.Subtract) != Core.CombineMode.Subtract) throw args.Error("craters can only subtract");
            _blend = args.Length("blend", 0);
            if (_blend < 0) throw args.Error("blend can't be negative");
            var place = new Placement(args);
            Rng rng = args.Random("crater");
            _centers = new Double3[count]; _radii = new double[count];
            _cap = radius.Hi * place.Scale + _blend;
            for (int i = 0; i < count; i++)
            {
                _radii[i] = rng.Range(radius.Lo, radius.Hi) * place.Scale;
                Double3 dir = rng.Direction();
                if (!place.IsIdentity) dir = place.Rotate(dir);
                _centers[i] = dir * (args.SurfaceDistance(dir) + _radii[i] * (1 - depth));
                if (!place.IsIdentity) _centers[i] = _centers[i] + place.Offset;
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

        public bool IsRadial => true;

        /// <summary>
        /// On a planet: where the ray from the centre meets a bowl's sphere and the ground lies inside the sphere along it, the
        /// ground drops to where the ray enters the sphere. Bowls wholly under the ground along the ray change nothing.
        /// </summary>
        public double Height(Double3 dir, double h)
        {
            for (int c = 0; c < _centers.Length; c++)
            {
                Double3 o = _centers[c];
                double b = Double3.Dot(dir, o), disc = b * b - (o.LengthSquared - _radii[c] * _radii[c]);
                if (disc <= 0) continue;
                double s = Math.Sqrt(disc), t2 = b + s;
                if (h >= t2 + _blend) continue;
                double t1 = b - s;
                if (h > t1 - _blend) h = Combine.Min(h, t1, _blend);
            }
            return h;
        }

        public Interval HeightBound(PqsCone cone, Interval h)
        {
            double lo = h.Lo;
            for (int c = 0; c < _centers.Length; c++)
            {
                Double3 o = _centers[c];
                double l = o.Length, near = l - _radii[c];
                if (near >= lo + _blend) continue; // bowl starts above anything it could lower
                if (near > 0 && !cone.All)
                {
                    // the bowl's cone of directions from the centre must meet the cone
                    double half = Math.Asin(Math.Min(1, _radii[c] / l)), between = Math.Acos(Math.Max(-1, Math.Min(1, Double3.Dot(cone.Dir, o) / l)));
                    if (between > cone.Angle + half + 1e-9) continue;
                }
                lo = Math.Min(lo, Math.Max(0, near) - _blend * 0.25);
            }
            return new Interval(lo, h.Hi);
        }
    }
}
