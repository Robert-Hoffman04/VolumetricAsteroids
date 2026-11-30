using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>Cave systems wherever noise is above a threshold. Subtracted unless the recipe says otherwise.</summary>
    public sealed class CavesOperation : SourceOperation
    {
        private readonly NoiseLayers _noise;
        private readonly double _threshold, _slope, _most;

        public CavesOperation(OperationArgs args) : base(args, CombineMode.Subtract)
        {
            _noise = new NoiseLayers(args, "caves", 1, 1, out _);
            _threshold = args.Number("threshold", 0.4);
            if (!(_threshold > -1 && _threshold < 1)) throw args.Error("threshold must be between -1 and 1");
            _most = 0.25 / _noise.Frequency; // metres per unit of noise, so that density is about a distance
            _slope = _noise.Slope * _most;
        }

        public override bool CanBeFirst => false; // it has no end
        protected override double Evaluate(Double3 p) => (_noise.Value(p) - _threshold) * _most;
        protected override Interval EvaluateBound(Double3 c, double r)
        {
            double v = Evaluate(c), s = _slope * r;
            return new Interval(Math.Max((-1 - _threshold) * _most, v - s), Math.Min((1 - _threshold) * _most, v + s));
        }
    }

    /// <summary>Many spheres or capsules as one source: the distance to the nearest. Those that can't be it are left out per block.</summary>
    public abstract class CapsulesOperation : SourceOperation
    {
        protected struct Capsule { public Double3 A, Ab; public double R; }
        private Capsule[] _all = new Capsule[0];
        [ThreadStatic] private static int[] _near;
        [ThreadStatic] private static double[] _values;

        protected CapsulesOperation(OperationArgs args) : base(args, CombineMode.Subtract) { }

        protected void Set(Capsule[] all) { _all = all; }

        private static double Distance(in Capsule c, Double3 p)
        {
            Double3 ap = p - c.A;
            double l = c.Ab.LengthSquared;
            if (l > 0)
            {
                double t = Double3.Dot(ap, c.Ab) / l;
                ap = ap - c.Ab * (t < 0 ? 0 : t > 1 ? 1 : t);
            }
            return c.R - ap.Length;
        }

        public override bool CanBeFirst => _all.Length > 0 && base.CanBeFirst;

        protected override double Evaluate(Double3 p)
        {
            double best = Empty;
            for (int i = 0; i < _all.Length; i++) best = Math.Max(best, Distance(_all[i], p));
            return best;
        }

        protected override void EvaluateBlock(SampleBlock b, Double3 center, double radius, double[] result)
        {
            if (_near == null || _near.Length < _all.Length) { _near = new int[_all.Length]; _values = new double[_all.Length]; }
            int[] near = _near;
            double[] values = _values;
            double best = Empty;
            for (int i = 0; i < _all.Length; i++) best = Math.Max(best, values[i] = Distance(_all[i], center));
            int n = 0;
            double least = best - 2 * radius * 1.00001 - Math.Abs(best) * 1e-9;
            for (int i = 0; i < _all.Length; i++) if (values[i] >= least) near[n++] = i;
            for (int i = 0; i < b.Count; i++)
            {
                Double3 p = ToLocal(new Double3(b.X[i], b.Y[i], b.Z[i]));
                double v = Empty;
                for (int k = 0; k < n; k++) v = Math.Max(v, Distance(_all[near[k]], p));
                result[i] = v;
            }
        }

        protected override Interval EvaluateBound(Double3 c, double r) =>
            _all.Length == 0 ? new Interval(Empty, Empty) : Interval.Around(Evaluate(c), r);
    }

    /// <summary>Tunnels through the shape made so far, each from one place on its surface to another.</summary>
    public sealed class TunnelsOperation : CapsulesOperation
    {
        public TunnelsOperation(OperationArgs args) : base(args)
        {
            int count = args.Count("count", 1000), segments = args.Integer("segments", 6);
            if (segments < 1 || segments > 64) throw args.Error("segments must be 1 to 64");
            double bend = args.Length("bend", 0.2 * args.Radius);
            if (bend < 0) throw args.Error("bend can't be negative");
            double[] radii = args.LengthEach("radius", count, null);
            var all = new Capsule[count * segments];
            for (int t = 0; t < count; t++)
            {
                if (!(radii[t] > 0)) throw args.Error("radius must be greater than 0");
                Rng rng = args.Random("tunnel" + t);
                Double3 da = rng.Direction(), db = rng.Direction();
                // the ends are a little outside, so that both are open
                Double3 a = da * (args.SurfaceDistance(da) + radii[t]), b = db * (args.SurfaceDistance(db) + radii[t]), from = a;
                for (int s = 1; s <= segments; s++)
                {
                    Double3 turn = rng.Direction() * rng.NextDouble();
                    double k = s / (double)segments;
                    Double3 to = s == segments ? b : a + (b - a) * k + turn * (bend * 4 * k * (1 - k));
                    all[t * segments + s - 1] = new Capsule { A = from, Ab = to - from, R = radii[t] };
                    from = to;
                }
            }
            Set(all);
        }
    }

    /// <summary>Closed spherical chambers inside the shape made so far.</summary>
    public sealed class VoidsOperation : CapsulesOperation
    {
        public VoidsOperation(OperationArgs args) : base(args)
        {
            int count = args.Count("count", 1000);
            double[] radii = args.LengthEach("radius", count, null), depths = args.LengthEach("depth", count, 0.1 * args.Radius);
            var all = new Capsule[count];
            for (int i = 0; i < count; i++)
            {
                if (!(radii[i] > 0)) throw args.Error("radius must be greater than 0");
                if (depths[i] < 0) throw args.Error("depth can't be negative");
                Double3 dir = args.Random("void" + i).Direction();
                // under the surface by 'depth' along this direction
                all[i] = new Capsule { A = dir * Math.Max(0, args.SurfaceDistance(dir) - depths[i] - radii[i]), R = radii[i] };
            }
            Set(all);
        }
    }
}
