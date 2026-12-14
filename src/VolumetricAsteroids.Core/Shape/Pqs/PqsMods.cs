using System;

namespace VolumetricAsteroids.Core.Pqs
{
    /// <summary>What KSP's PQS.VertexBuildData carries through the mods for one direction. One per thread, reused.</summary>
    public sealed class PqsVertex
    {
        public Double3 Dir;
        public double Height;
        /// <summary>PQS.BuildVertexMapCoords: latitude, longitude, u = sx, v = sy.</summary>
        public double Lat, Lon, U, V;
        public float R, G, B, A;
        public double U3, V3, U4, V4;
        public bool AllowScatter;
        /// <summary>What a mod keeps from its height pass for its colour pass (as KSP's mods keep fields).</summary>
        public double[] Slots = new double[0];
    }

    /// <summary>The sphere's constants the mods read.</summary>
    public sealed class PqsSphere
    {
        public double Radius, RadiusMin, RadiusMax, RadiusDelta;
        public bool MapCoords;
    }

    /// <summary>Directions within an angle of a unit direction.</summary>
    public readonly struct PqsCone
    {
        public readonly Double3 Dir;
        public readonly double Angle;
        public PqsCone(Double3 dir, double angle) { Dir = dir; Angle = angle; }
        /// <summary>Most distance between two unit vectors of the cone and its axis.</summary>
        public double Chord => Angle >= Math.PI ? 2 : 2 * Math.Sin(Angle / 2) * 1.000001 + 1e-12;
        public bool All => Angle >= Math.PI;

        /// <summary>The texture coordinates (u = longitude / 2 pi, v = latitude / pi + 0.5) the cone can reach.</summary>
        public void MapBox(out double u0, out double u1, out double v0, out double v1)
        {
            double lat = Math.Asin(Math.Max(-1, Math.Min(1, Dir.Y)));
            double a = Angle * 1.000001 + 1e-9;
            v0 = (lat - a) / Math.PI + 0.5; v1 = (lat + a) / Math.PI + 0.5;
            double c = Math.Cos(lat), s = Math.Sin(Math.Min(a, Math.PI / 2));
            if (lat + a >= Math.PI / 2 || lat - a <= -Math.PI / 2 || !(s < c) || Angle >= Math.PI / 2) { u0 = 0; u1 = 1; return; }
            double dl = Math.Asin(s / c) * 1.000001 + 1e-9;
            double xz = Math.Sqrt(Dir.X * Dir.X + Dir.Z * Dir.Z);
            double lon = xz > 0 ? (Dir.Z >= 0 ? Math.Asin(Dir.X / xz) : Math.PI - Math.Asin(Dir.X / xz)) : 0;
            u0 = (lon - dl) / Math.PI * 0.5; u1 = (lon + dl) / Math.PI * 0.5;
        }
    }

    /// <summary>One of KSP's PQS mods, ported: the same function of a direction, off any thread.</summary>
    public abstract class PqsMod
    {
        public string Name { get; protected set; }
        /// <summary>Doubles it keeps per vertex between passes.</summary>
        public virtual int SlotCount => 0;
        internal int Slot;
        public virtual bool ChangesHeight => false;
        public virtual bool Paints => false;
        public virtual void Height(PqsVertex v) { }
        /// <summary>As <see cref="Height"/> when only the height is wanted (no colour pass follows): may skip what is kept for it.</summary>
        public virtual void HeightOnly(PqsVertex v) => Height(v);
        public virtual void Paint(PqsVertex v) { }
        /// <summary>This mod as flat data for <see cref="Kernels.Pqs"/> (its height pass), or null when it has none.</summary>
        internal virtual PqsOpPlan Plan() => null;
        /// <summary>Heights after this mod over a cone, given heights before it there.</summary>
        public virtual Interval Bound(PqsCone c, Interval h) => h;

        protected static Interval Mul(Interval a, Interval b)
        {
            double p1 = a.Lo * b.Lo, p2 = a.Lo * b.Hi, p3 = a.Hi * b.Lo, p4 = a.Hi * b.Hi;
            return new Interval(Math.Min(Math.Min(p1, p2), Math.Min(p3, p4)), Math.Max(Math.Max(p1, p2), Math.Max(p3, p4)));
        }
        protected static Interval Add(Interval a, Interval b) => new Interval(a.Lo + b.Lo, a.Hi + b.Hi);
        protected static Interval Scale(Interval a, double s) => s >= 0 ? new Interval(a.Lo * s, a.Hi * s) : new Interval(a.Hi * s, a.Lo * s);
        protected static Interval Clamp(Interval a, double lo, double hi) => new Interval(Math.Max(lo, Math.Min(hi, a.Lo)), Math.Max(lo, Math.Min(hi, a.Hi)));
        protected static Interval Hull(Interval a, Interval b) => new Interval(Math.Min(a.Lo, b.Lo), Math.Max(a.Hi, b.Hi));
        /// <summary>Rounding slack for a value computed in single precision.</summary>
        protected static Interval Pad(Interval a) { double m = 1e-6 * Math.Max(1, Math.Max(Math.Abs(a.Lo), Math.Abs(a.Hi))); return new Interval(a.Lo - m, a.Hi + m); }

        /// <summary>Rounding slack for a height computed in double precision (whole radii: a relative pad there would be
        /// tens of centimetres, a floor under every small cone's bound).</summary>
        protected static Interval PadAbs(Interval a) => new Interval(a.Lo - 1e-6, a.Hi + 1e-6);

        protected static float Lerp(float a, float b, float t) { t = t < 0f ? 0f : t > 1f ? 1f : t; return a + (b - a) * t; }
        protected static void LerpColor(PqsVertex v, float r, float g, float b, float a, float t)
        {
            t = t < 0f ? 0f : t > 1f ? 1f : t;
            v.R = v.R + (r - v.R) * t; v.G = v.G + (g - v.G) * t; v.B = v.B + (b - v.B) * t; v.A = v.A + (a - v.A) * t;
        }
    }

    /// <summary>A mod that touches nothing we draw (KSP bookkeeping such as Kopernicus's on-demand loader or ROC control).</summary>
    public sealed class PqsNoOp : PqsMod { public PqsNoOp(string name) { Name = name; } }

    /// <summary>PQSMod_VertexSimplexHeightAbsolute and PQSMod_VertexSimplexHeight.</summary>
    public sealed class PqsSimplexHeight : PqsMod
    {
        private readonly PqsSimplex _s; private readonly double _deformity; private readonly bool _absolute;
        public PqsSimplexHeight(PqsSimplex s, double deformity, bool absolute) { _s = s; _deformity = deformity; _absolute = absolute; Name = absolute ? "VertexSimplexHeightAbsolute" : "VertexSimplexHeight"; }
        public override bool ChangesHeight => true;
        internal override PqsOpPlan Plan()
        {
            PqsNoisePlan n = _s.Plan();
            return n == null ? null : new PqsOpPlan { Kind = PqsOpKind.SimplexHeight, Deformity = _deformity, Absolute = _absolute, Noise = n };
        }
        public override void Height(PqsVertex v)
        {
            Double3 d = v.Dir;
            if (_absolute) v.Height += (_s.Value(d.X, d.Y, d.Z) + 1.0) * 0.5 * _deformity;
            else v.Height += _s.Value(d.X, d.Y, d.Z) * _deformity;
        }
        public override Interval Bound(PqsCone c, Interval h)
        {
            Interval n = _s.Near(c.Dir, c.Chord);
            if (_absolute) n = new Interval((n.Lo + 1) * 0.5, (n.Hi + 1) * 0.5);
            return Add(h, Pad(Scale(n, _deformity)));
        }
    }

    /// <summary>PQSMod_VertexHeightMap: offset + deformity * map(u, v).</summary>
    public sealed class PqsHeightMap : PqsMod
    {
        private readonly PqsMap _map; private readonly double _deformity, _offset;
        public PqsHeightMap(PqsMap map, double deformity, double offset) { _map = map; _deformity = deformity; _offset = offset; Name = "VertexHeightMap"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height += _offset + _deformity * (double)_map.Sample(v.U, v.V);
        internal override PqsOpPlan Plan() => _map.Plan(new PqsOpPlan { Kind = PqsOpKind.HeightMap, Deformity = _deformity, Offset = _offset });
        public override Interval Bound(PqsCone c, Interval h)
        {
            c.MapBox(out double u0, out double u1, out double v0, out double v1);
            Interval m = _map.Range(u0, u1, v0, v1);
            return Add(h, Pad(new Interval(_offset + Math.Min(_deformity * m.Lo, _deformity * m.Hi), _offset + Math.Max(_deformity * m.Lo, _deformity * m.Hi))));
        }
    }

    /// <summary>PQSMod_VertexVoronoi: LibNoise Voronoi times deformation.</summary>
    public sealed class PqsVertexVoronoi : PqsMod
    {
        private readonly PqsVoronoi _v; private readonly double _deformation;
        public PqsVertexVoronoi(PqsVoronoi v, double deformation) { _v = v; _deformation = deformation; Name = "VertexVoronoi"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) { Double3 d = v.Dir; v.Height += _v.Value(d.X, d.Y, d.Z) * _deformation; }
        internal override PqsOpPlan Plan() => new PqsOpPlan { Kind = PqsOpKind.VertexVoronoi, Deformity = _deformation, Noise = _v.Plan() };
        public override Interval Bound(PqsCone c, Interval h) => Add(h, Pad(Scale(_v.Near(c.Dir, c.Chord), _deformation)));
    }

    /// <summary>PQSMod_VertexHeightOffset.</summary>
    public sealed class PqsHeightOffset : PqsMod
    {
        private readonly double _offset;
        public PqsHeightOffset(double offset) { _offset = offset; Name = "VertexHeightOffset"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height += _offset;
        internal override PqsOpPlan Plan() => new PqsOpPlan { Kind = PqsOpKind.HeightOffset, Offset = _offset };
        public override Interval Bound(PqsCone c, Interval h) => new Interval(h.Lo + _offset, h.Hi + _offset);
    }

    /// <summary>PQSMod_FlattenOcean: nothing below the ocean radius (a float).</summary>
    public sealed class PqsFlattenOcean : PqsMod
    {
        private readonly double _oceanRad;
        public PqsFlattenOcean(double oceanRad) { _oceanRad = oceanRad; Name = "FlattenOcean"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) { if (v.Height < _oceanRad) v.Height = _oceanRad; }
        internal override PqsOpPlan Plan() => new PqsOpPlan { Kind = PqsOpKind.FlattenOcean, Offset = _oceanRad };
        public override Interval Bound(PqsCone c, Interval h) => new Interval(Math.Max(h.Lo, _oceanRad), Math.Max(h.Hi, _oceanRad));
    }

    /// <summary>PQSMod_VertexHeightNoise: a LibNoise module times deformity.</summary>
    public sealed class PqsHeightNoise : PqsMod
    {
        private readonly PqsNoise _n; private readonly float _deformity;
        public PqsHeightNoise(PqsNoise n, float deformity) { _n = n; _deformity = deformity; Name = "VertexHeightNoise"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height += _n.Value(v.Dir) * (double)_deformity;
        internal override PqsOpPlan Plan()
        {
            PqsNoisePlan n = _n.Plan();
            return n == null ? null : new PqsOpPlan { Kind = PqsOpKind.HeightNoise, Deformity = _deformity, Noise = n };
        }
        public override Interval Bound(PqsCone c, Interval h) => Add(h, Pad(Scale(_n.Near(c.Dir, c.Chord), _deformity)));
    }

    /// <summary>PQSMod_VertexHeightNoiseVertHeight: noise in a band of relative heights, growing across it.</summary>
    public sealed class PqsHeightNoiseVertHeight : PqsMod
    {
        private readonly PqsNoise _n; private readonly float _deformity, _start, _end; private readonly double _hDeltaR, _rMin, _rDelta;
        public PqsHeightNoiseVertHeight(PqsNoise n, float deformity, float start, float end, double hDeltaR, double radiusMin, double radiusDelta)
        { _n = n; _deformity = deformity; _start = start; _end = end; _hDeltaR = hDeltaR; _rMin = radiusMin; _rDelta = radiusDelta; Name = "VertexHeightNoiseVertHeight"; }
        internal override PqsOpPlan Plan()
        {
            PqsNoisePlan n = _n.Plan();
            if (n == null) return null;
            var op = new PqsOpPlan { Kind = PqsOpKind.NoiseVertHeight, Deformity = _deformity, Noise = n };
            op.Num[0] = _start; op.Num[1] = _end; op.Num[2] = _hDeltaR; op.Num[3] = _rMin; op.Num[4] = _rDelta;
            return op;
        }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v)
        {
            double h = (v.Height - _rMin) / _rDelta;
            if (!(h >= (double)_start) || !(h <= (double)_end)) return;
            h = (h - (double)_start) * _hDeltaR;
            double n = _n.Value(v.Dir);
            if (n < -1.0) n = -1.0;
            if (n > 1.0) n = 1.0;
            v.Height += (n + 1.0) * 0.5 * (double)_deformity * h;
        }
        public override Interval Bound(PqsCone c, Interval h)
        {
            Interval rel = new Interval((h.Lo - _rMin) / _rDelta, (h.Hi - _rMin) / _rDelta);
            if (_rDelta < 0) rel = new Interval(rel.Hi, rel.Lo);
            if (rel.Hi < _start || rel.Lo > _end) return h;
            Interval t = Scale(new Interval(Math.Max(rel.Lo, _start) - _start, Math.Min(rel.Hi, _end) - _start), _hDeltaR);
            if (rel.Lo < _start || rel.Hi > _end) t = new Interval(Math.Min(0, t.Lo), Math.Max(0, t.Hi)); // outside the band it adds nothing
            Interval n = Clamp(_n.Near(c.Dir, c.Chord), -1, 1);
            Interval add = Mul(Scale(new Interval((n.Lo + 1) * 0.5, (n.Hi + 1) * 0.5), _deformity), t);
            return Add(h, Pad(add));
        }
    }

    /// <summary>PQSMod_VertexHeightNoiseVertHeightCurve2: two ridged noises' difference, times simplex and a curve of height.</summary>
    public sealed class PqsHeightCurve2 : PqsMod
    {
        private readonly PqsRidged _add, _sub; private readonly PqsSimplex _s; private readonly PqsCurve _curve;
        private readonly float _deformity; private readonly double _start, _end, _hDeltaR, _rMin;
        public PqsHeightCurve2(PqsRidged add, PqsRidged sub, PqsSimplex s, PqsCurve curve, float deformity, double start, double end, double hDeltaR, double radiusMin)
        { _add = add; _sub = sub; _s = s; _curve = curve; _deformity = deformity; _start = start; _end = end; _hDeltaR = hDeltaR; _rMin = radiusMin; Name = "VertexHeightNoiseVertHeightCurve2"; }
        internal override PqsOpPlan Plan()
        {
            var op = new PqsOpPlan { Kind = PqsOpKind.Curve2, Deformity = _deformity, Noise = _add.Plan(), Noise2 = _sub.Plan(), Noise3 = _s.Plan(), Curve = _curve.Plan() };
            op.Num[0] = _start; op.Num[1] = _end; op.Num[2] = _hDeltaR; op.Num[3] = _rMin;
            return op;
        }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v)
        {
            double h = v.Height - _rMin;
            float t;
            if (h <= _start) t = 0f; else if (h >= _end) t = 1f; else t = (float)((h - _start) * _hDeltaR);
            double s = _s.Normalized(v.Dir) * (double)_curve.Evaluate(t);
            if (s == 0.0) return;
            double r = _add.Value(v.Dir) - _sub.Value(v.Dir);
            if (r < -1.0) r = -1.0;
            if (r > 1.0) r = 1.0;
            v.Height += (r + 1.0) * 0.5 * (double)_deformity * s;
        }
        public override Interval Bound(PqsCone c, Interval h)
        {
            Interval t = CurveTime(h, _rMin, _start, _end, _hDeltaR);
            Interval n = _s.Near(c.Dir, c.Chord);
            Interval s = Mul(new Interval((n.Lo + 1) * 0.5, (n.Hi + 1) * 0.5), _curve.Range(t.Lo, t.Hi));
            Interval a = _add.Near(c.Dir, c.Chord), b = _sub.Near(c.Dir, c.Chord);
            Interval r = Clamp(new Interval(a.Lo - b.Hi, a.Hi - b.Lo), -1, 1);
            Interval add = Mul(Scale(new Interval((r.Lo + 1) * 0.5, (r.Hi + 1) * 0.5), _deformity), s);
            // where s is 0 the mod adds nothing, which the formula gives too
            return Add(h, Pad(add));
        }

        internal static Interval CurveTime(Interval h, double rMin, double start, double end, double hDeltaR)
        {
            double T(double x) { double y = x - rMin; return y <= start ? 0 : y >= end ? 1 : (y - start) * hDeltaR; }
            double a = T(h.Lo), b = T(h.Hi);
            return new Interval(Math.Min(a, b), Math.Max(a, b));
        }
    }

    /// <summary>PQSMod_VertexRidgedAltitudeCurve.</summary>
    public sealed class PqsRidgedAltitudeCurve : PqsMod
    {
        private readonly PqsRidged _add; private readonly PqsSimplex _s; private readonly PqsCurve _curve;
        private readonly float _deformity, _ridgedMinimum; private readonly double _start, _end, _hDeltaR, _rMin;
        public PqsRidgedAltitudeCurve(PqsRidged add, PqsSimplex s, PqsCurve curve, float deformity, float ridgedMinimum, double start, double end, double hDeltaR, double radiusMin)
        { _add = add; _s = s; _curve = curve; _deformity = deformity; _ridgedMinimum = ridgedMinimum; _start = start; _end = end; _hDeltaR = hDeltaR; _rMin = radiusMin; Name = "VertexRidgedAltitudeCurve"; }
        internal override PqsOpPlan Plan()
        {
            var op = new PqsOpPlan { Kind = PqsOpKind.RidgedAltitudeCurve, Deformity = _deformity, Noise = _add.Plan(), Noise3 = _s.Plan(), Curve = _curve.Plan() };
            op.Num[0] = _start; op.Num[1] = _end; op.Num[2] = _hDeltaR; op.Num[3] = _rMin; op.Num[4] = _ridgedMinimum;
            return op;
        }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v)
        {
            double h = v.Height - _rMin;
            float t;
            if (h <= _start) t = 0f; else if (h >= _end) t = 1f; else t = (float)((h - _start) * _hDeltaR);
            double s = _s.Normalized(v.Dir);
            if (s == 0.0) return;
            double r = Math.Max((double)_ridgedMinimum, _add.Value(v.Dir)) * Math.Max(s, 0.0);
            if (r < -1.0) r = -1.0;
            if (r > 1.0) r = 1.0;
            v.Height += r * (double)_deformity * (double)_curve.Evaluate(t);
        }
        public override Interval Bound(PqsCone c, Interval h)
        {
            Interval t = PqsHeightCurve2.CurveTime(h, _rMin, _start, _end, _hDeltaR);
            Interval n = _s.Near(c.Dir, c.Chord);
            Interval s = new Interval(Math.Max(0, (n.Lo + 1) * 0.5), Math.Max(0, (n.Hi + 1) * 0.5));
            Interval a = _add.Near(c.Dir, c.Chord);
            a = new Interval(Math.Max(_ridgedMinimum, a.Lo), Math.Max(_ridgedMinimum, a.Hi));
            Interval r = Clamp(Mul(a, s), -1, 1);
            Interval add = Mul(Scale(r, _deformity), _curve.Range(t.Lo, t.Hi));
            // where s is 0 the mod adds nothing, which the formula gives too
            return Add(h, Pad(add));
        }
    }

    /// <summary>PQSMod_VertexSimplexHeightMap: simplex where the map is in a band.</summary>
    public sealed class PqsSimplexHeightMap : PqsMod
    {
        private readonly PqsSimplex _s; private readonly PqsMap _map; private readonly double _deformity, _hDeltaR; private readonly float _start, _end;
        public PqsSimplexHeightMap(PqsSimplex s, PqsMap map, double deformity, float start, float end, double hDeltaR)
        { _s = s; _map = map; _deformity = deformity; _start = start; _end = end; _hDeltaR = hDeltaR; Name = "VertexSimplexHeightMap"; }
        internal override PqsOpPlan Plan()
        {
            PqsOpPlan op = _map.Plan(new PqsOpPlan { Kind = PqsOpKind.SimplexHeightMap, Deformity = _deformity, Noise = _s.Plan() });
            op.Num[0] = _start; op.Num[1] = _end; op.Num[2] = _hDeltaR;
            return op;
        }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v)
        {
            double h = _map.Sample(v.U, v.V);
            if (!(h >= (double)_start) || !(h <= (double)_end)) return;
            h = (h - (double)_start) * _hDeltaR;
            Double3 d = v.Dir;
            v.Height += (_s.Value(d.X, d.Y, d.Z) + 1.0) * 0.5 * _deformity * h;
        }
        public override Interval Bound(PqsCone c, Interval h)
        {
            c.MapBox(out double u0, out double u1, out double v0, out double v1);
            Interval m = _map.Range(u0, u1, v0, v1);
            Interval t = Scale(new Interval(Math.Max(m.Lo, _start) - _start, Math.Min(m.Hi, _end) - _start), _hDeltaR);
            if (m.Lo < _start || m.Hi > _end) t = Hull(t, new Interval(0, 0)); // outside the band it adds nothing
            Interval n = _s.Near(c.Dir, c.Chord);
            return Add(h, Pad(Mul(Scale(new Interval((n.Lo + 1) * 0.5, (n.Hi + 1) * 0.5), _deformity), t)));
        }
    }

    /// <summary>PQSMod_FlattenArea, as when its quad is being built (inside its inclusion angle).</summary>
    public sealed class PqsFlattenArea : PqsMod
    {
        private readonly Double3 _pos; private readonly double _inner, _outer, _incl, _delta, _flatR, _smoothStart, _smoothEnd; private readonly bool _removeScatter;
        public PqsFlattenArea(Double3 posNorm, double angleInner, double angleOuter, double angleQuadInclusion, double angleDelta, double flattenToRadius, double smoothStart, double smoothEnd, bool removeScatter)
        { _pos = posNorm; _inner = angleInner; _outer = angleOuter; _incl = angleQuadInclusion; _delta = angleDelta; _flatR = flattenToRadius; _smoothStart = smoothStart; _smoothEnd = smoothEnd; _removeScatter = removeScatter; Name = "FlattenArea"; }
        internal override PqsOpPlan Plan()
        {
            var op = new PqsOpPlan { Kind = PqsOpKind.FlattenArea };
            double[] n = op.Num;
            n[0] = _pos.X; n[1] = _pos.Y; n[2] = _pos.Z; n[3] = _inner; n[4] = _outer; n[5] = _incl; n[6] = _delta; n[7] = _flatR; n[8] = _smoothStart; n[9] = _smoothEnd;
            return op;
        }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v)
        {
            double a = Math.Acos(Double3.Dot(v.Dir, _pos));
            if (!(a < _incl)) return;
            if (_removeScatter) v.AllowScatter = false;
            if (!(a < _outer)) return;
            if (a < _inner) { v.Height = _flatR; return; }
            double t = (a - _inner) / _delta;
            double t2 = t * t, t3 = t2 * t;
            v.Height = _flatR * (2.0 * t3 - 3.0 * t2 + 1.0) + _smoothStart * (t3 - 2.0 * t2 + t) + v.Height * (-2.0 * t3 + 3.0 * t2) + _smoothEnd * (t3 - t2);
        }
        public override Interval Bound(PqsCone c, Interval h)
        {
            double a = Math.Acos(Math.Max(-1, Math.Min(1, Double3.Dot(c.Dir, _pos))));
            if (a - c.Angle >= _outer) return h;
            // a blend of the flat radius and the height, plus the tangent terms (|t^3 - 2t^2 + t| and |t^3 - t^2| are at most 4/27)
            double lo = Math.Min(h.Lo, _flatR), hi = Math.Max(h.Hi, _flatR);
            double tang = 4.0 / 27 * (Math.Abs(_smoothStart) + Math.Abs(_smoothEnd));
            return PadAbs(new Interval(lo - tang, hi + tang));
        }
    }

    /// <summary>PQSMod_VoronoiCraters: height from a crater curve of Voronoi distance; colour from a ramp.</summary>
    public sealed class PqsVoronoiCraters : PqsMod
    {
        private readonly PqsVoronoi _vor; private readonly PqsSimplex _s; private readonly PqsCurve _crater, _jitterCurve;
        private readonly float _jitter, _jitterHeight, _rFactor, _rOffset, _opacity; private readonly double _deformation; private readonly bool _debug;
        private readonly float[] _rampT, _rampC, _alphaT, _alphaA; // gradient colour keys (time, rgb) and alpha keys (time, a)
        private readonly bool _fixed;
        private readonly Interval _craterAll, _jitterAll;
        public PqsVoronoiCraters(PqsVoronoi vor, PqsSimplex s, PqsCurve crater, PqsCurve jitterCurve, double deformation, float jitter, float jitterHeight,
            float rFactor, float rOffset, float opacity, bool debug, float[] rampTimes, float[] rampColors, float[] alphaTimes, float[] alphas, bool fixedMode)
        {
            _vor = vor; _s = s; _crater = crater; _jitterCurve = jitterCurve; _deformation = deformation; _jitter = jitter; _jitterHeight = jitterHeight;
            _rFactor = rFactor; _rOffset = rOffset; _opacity = opacity; _debug = debug; _rampT = rampTimes; _rampC = rampColors; _alphaT = alphaTimes; _alphaA = alphas; _fixed = fixedMode; Name = "VoronoiCraters";
            _jitterAll = jitterCurve.Range(vor.Lowest, vor.Highest);
            double jm = Math.Abs(1.05 * jitter) * Math.Max(Math.Abs(_jitterAll.Lo), Math.Abs(_jitterAll.Hi)) * 1.0001;
            _craterAll = crater.Range(vor.Lowest - jm, vor.Highest + jm);
            _jitterMax = jm;
        }
        private readonly double _jitterMax;
        internal override PqsOpPlan Plan()
        {
            var op = new PqsOpPlan { Kind = PqsOpKind.VoronoiCraters, Deformity = _deformation, Noise = _vor.Plan(), Noise3 = _s.Plan(), Curve = _crater.Plan(), Curve2 = _jitterCurve.Plan() };
            op.Num[0] = _jitter; op.Num[1] = _jitterHeight;
            return op;
        }
        public override int SlotCount => 1;
        public override bool ChangesHeight => true;
        public override bool Paints => true;
        public override void Height(PqsVertex v)
        {
            Double3 d = v.Dir;
            float vorH = (float)_vor.Value(d.X, d.Y, d.Z);
            float spxH = (float)_s.Value(d.X, d.Y, d.Z);
            float jtt = spxH * _jitter * _jitterCurve.Evaluate(vorH);
            float r = vorH + jtt;
            float h = _crater.Evaluate(r);
            v.Height += ((double)h + (double)(_jitterHeight * jtt * h)) * _deformation;
            v.Slots[Slot] = r;
        }
        public override void Paint(PqsVertex v)
        {
            float r = (float)v.Slots[Slot];
            r = r * _rFactor + _rOffset;
            if (_debug) { float t = Math.Max(0f, Math.Min(1f, r)); v.R = 1f + (v.R - 1f) * t; v.G = 0f + (v.G - 0f) * t; v.B = 1f + (v.B - 1f) * t; v.A = 1f + (v.A - 1f) * t; return; }
            Ramp(r, out float cr, out float cg, out float cb, out float ca);
            LerpColor(v, cr, cg, cb, ca, (1f - r) * _opacity);
        }
        private void Ramp(float t, out float r, out float g, out float b, out float a)
        {
            r = Key(_rampT, _rampC, 3, 0, t); g = Key(_rampT, _rampC, 3, 1, t); b = Key(_rampT, _rampC, 3, 2, t);
            a = Key(_alphaT, _alphaA, 1, 0, t);
        }

        /// <summary>Unity's Gradient: keys of one kind, blended (or held, in fixed mode) between their times.</summary>
        private float Key(float[] times, float[] values, int stride, int c, float t)
        {
            int n = times.Length;
            if (n == 0) return 1f;
            if (_fixed) { for (int i = 0; i < n; i++) if (t <= times[i]) return values[i * stride + c]; return values[(n - 1) * stride + c]; }
            if (t <= times[0]) return values[c];
            if (t >= times[n - 1]) return values[(n - 1) * stride + c];
            int k = 0; while (k < n - 2 && t >= times[k + 1]) k++;
            float f = (t - times[k]) / (times[k + 1] - times[k]);
            float v0 = values[k * stride + c], v1 = values[(k + 1) * stride + c];
            return v0 + (v1 - v0) * f;
        }

        public override Interval Bound(PqsCone c, Interval h)
        {
            // the generator's steps on intervals: vorH (the Voronoi over the cone, exact candidates), jtt = simplex * jitter *
            // curve(vorH), r = vorH + jtt, crater(r), then crater * (1 + jitterHeight * jtt); single-precision steps padded
            Interval vor = Pad(_vor.Near(c.Dir, c.Chord));
            Interval spx = Pad(_s.Near(c.Dir, c.Chord));
            Interval jtt = Pad(Mul(Scale(spx, _jitter), _jitterCurve.Range(vor.Lo, vor.Hi)));
            Interval r = Pad(Add(vor, jtt));
            Interval hc = _crater.Range(r.Lo, r.Hi);
            Interval add = Pad(Mul(hc, new Interval(1 + Math.Min(_jitterHeight * jtt.Lo, _jitterHeight * jtt.Hi), 1 + Math.Max(_jitterHeight * jtt.Lo, _jitterHeight * jtt.Hi))));
            // never wider than the whole-body range worked out at start
            double jh = Math.Abs(_jitterHeight) * _jitterMax * Math.Max(Math.Abs(_craterAll.Lo), Math.Abs(_craterAll.Hi));
            double lo = Math.Max(add.Lo, _craterAll.Lo - jh), hi = Math.Min(add.Hi, _craterAll.Hi + jh);
            if (lo <= hi) add = new Interval(lo, hi);
            return Add(h, Pad(Scale(add, _deformation)));
        }
    }

    /// <summary>
    /// PQSMod_MapDecal and PQSMod_MapDecalTangent, as when their quad is being built: a height (and colour) map laid on the
    /// surface around a place, rotated in single precision. Applies within the mod's inclusion angle (as its quad check does).
    /// </summary>
    public sealed class PqsMapDecal : PqsMod
    {
        private readonly bool _tangent, _cullBlack, _alphaSmoothing, _absolute, _removeScatter;
        private readonly float _qx, _qy, _qz, _qw, _smoothHeight, _smoothColor, _sH1M, _sHR, _sC1M, _sCR;
        private readonly Double3 _pos; private readonly double _inclusion, _sphereRadius, _radius, _deformity, _absoluteOffset;
        private readonly PqsMap _height, _color; // height: channels height, alpha; colour: rgba
        public PqsMapDecal(bool tangent, float[] rotation, Double3 posNorm, double inclusionAngle, double sphereRadius, double radius, PqsMap heightAlpha, double deformity,
            bool cullBlack, bool alphaSmoothing, bool absolute, double absoluteOffset, PqsMap color, float smoothHeight, float smoothColor, bool removeScatter,
            float smoothH1M, float smoothHR, float smoothC1M, float smoothCR)
        {
            _tangent = tangent; _qx = rotation[0]; _qy = rotation[1]; _qz = rotation[2]; _qw = rotation[3]; _pos = posNorm; _inclusion = inclusionAngle; _sphereRadius = sphereRadius;
            _radius = radius; _height = heightAlpha; _deformity = deformity; _cullBlack = cullBlack; _alphaSmoothing = alphaSmoothing; _absolute = absolute; _absoluteOffset = absoluteOffset;
            _color = color; _smoothHeight = smoothHeight; _smoothColor = smoothColor; _removeScatter = removeScatter; _sH1M = smoothH1M; _sHR = smoothHR; _sC1M = smoothC1M; _sCR = smoothCR;
            Name = tangent ? "MapDecalTangent" : "MapDecal";
        }
        internal override PqsOpPlan Plan()
        {
            if (_height == null) return null;
            PqsOpPlan op = _height.Plan(new PqsOpPlan { Kind = PqsOpKind.MapDecal, Deformity = _deformity });
            double[] n = op.Num;
            n[0] = _qx; n[1] = _qy; n[2] = _qz; n[3] = _qw; n[4] = _pos.X; n[5] = _pos.Y; n[6] = _pos.Z; n[7] = _inclusion; n[8] = _sphereRadius; n[9] = _radius;
            n[10] = _absoluteOffset; n[11] = _smoothHeight; n[12] = _sH1M; n[13] = _sHR;
            op.Flags = (_tangent ? 1 : 0) | (_cullBlack ? 2 : 0) | (_alphaSmoothing ? 4 : 0) | (_absolute ? 8 : 0);
            return op;
        }

        // u, v, active
        public override int SlotCount => 3;
        public override bool ChangesHeight => _height != null;
        public override bool Paints => _color != null;

        public override void Height(PqsVertex vb)
        {
            double[] s = vb.Slots; int b = Slot;
            s[b + 2] = 0;
            Double3 d = vb.Dir;
            if (Math.Acos(Double3.Dot(d, _pos)) > _inclusion) return;
            // Quaternion * Vector3 (Unity), on the direction cast to single precision
            float px = (float)d.X, py = (float)d.Y, pz = (float)d.Z;
            float n1 = _qx * 2f, n2 = _qy * 2f, n3 = _qz * 2f;
            float n4 = _qx * n1, n5 = _qy * n2, n6 = _qz * n3, n7 = _qx * n2, n8 = _qx * n3, n9 = _qy * n3, n10 = _qw * n1, n11 = _qw * n2, n12 = _qw * n3;
            float rx = (1f - (n5 + n6)) * px + (n7 - n12) * py + (n8 + n11) * pz;
            float rz = (n8 - n11) * px + (n9 + n10) * py + (1f - (n4 + n5)) * pz;
            float u = (float)(((double)rx * _sphereRadius / _radius + 1.0) * 0.5);
            float v = (float)(((double)rz * _sphereRadius / _radius + 1.0) * 0.5);
            if (u < 0f || u > 1f || v < 0f || v > 1f) return;
            s[b] = u; s[b + 1] = v; s[b + 2] = 1;
            if (_height == null) return;
            float ha = _height.SampleF(u, v, 0), alpha = _height.SampleF(u, v, 1);
            float sf = Smooth(u, v, _smoothHeight, _sH1M, _sHR);
            if (_alphaSmoothing) sf *= alpha;
            double num = 0;
            if (_tangent)
            {
                num = _deformity * (double)ha / Double3.Dot(d, _pos);
                if (_absolute) num += _sphereRadius + _absoluteOffset;
            }
            if (!(sf > 0f)) return;
            if (_removeScatter) vb.AllowScatter = false;
            if (_cullBlack && !(ha > 0f)) return;
            double target = _tangent ? num : _absolute ? _sphereRadius + _absoluteOffset + _deformity * (double)ha : vb.Height + _deformity * (double)ha;
            vb.Height = target * (double)sf + vb.Height * (1.0 - (double)sf);
        }

        private static float Smooth(float u, float v, float edge, float oneMinus, float reciprocal)
        {
            float su = u < edge ? u * reciprocal : u > oneMinus ? (1f - u) * reciprocal : 1f;
            float sv = v < edge ? v * reciprocal : v > oneMinus ? (1f - v) * reciprocal : 1f;
            return Math.Min(su, sv);
        }

        public override void Paint(PqsVertex vb)
        {
            double[] s = vb.Slots; int b = Slot;
            if (s[b + 2] == 0) return;
            float u = (float)s[b], v = (float)s[b + 1];
            float r = _color.SampleF(u, v, 0), g = _color.SampleF(u, v, 1), bl = _color.SampleF(u, v, 2), a = _color.SampleF(u, v, 3);
            float sf = a * Smooth(u, v, _smoothColor, _sC1M, _sCR);
            if (!(sf > 0f)) return;
            vb.R = Lerp(vb.R, r, sf); vb.G = Lerp(vb.G, g, sf); vb.B = Lerp(vb.B, bl, sf);
        }

        public override Interval Bound(PqsCone c, Interval h)
        {
            if (_height == null) return h;
            double a = Math.Acos(Math.Max(-1, Math.Min(1, Double3.Dot(c.Dir, _pos))));
            if (a - c.Angle > _inclusion) return h;
            Interval m = _height.All(0);
            if (!c.All && c.Angle < 0.5)
            {
                // u, v are linear in the direction (a rotation, scaled): within the chord times that scale of the cone's own,
                // plus single-precision rounding of the direction and the rotation
                double qx = _qx, qy = _qy, qz = _qz, qw = _qw, n1 = qx * 2, n2 = qy * 2, n3 = qz * 2;
                double n4 = qx * n1, n5 = qy * n2, n6 = qz * n3, n7 = qx * n2, n8 = qx * n3, n9 = qy * n3, n10 = qw * n1, n11 = qw * n2, n12 = qw * n3;
                Double3 d = c.Dir;
                double ax = 1 - (n5 + n6), ay = n7 - n12, az = n8 + n11, bx = n8 - n11, by = n9 + n10, bz = 1 - (n4 + n5);
                double rx = ax * d.X + ay * d.Y + az * d.Z, rz = bx * d.X + by * d.Y + bz * d.Z;
                double k = _sphereRadius / _radius * 0.5, gx = Math.Sqrt(ax * ax + ay * ay + az * az), gz = Math.Sqrt(bx * bx + by * by + bz * bz);
                double du = ((c.Chord + 1e-6) * gx + 1e-5) * k + 1e-5, dv = ((c.Chord + 1e-6) * gz + 1e-5) * k + 1e-5;
                double u0 = (rx * _sphereRadius / _radius + 1) * 0.5, v0 = (rz * _sphereRadius / _radius + 1) * 0.5;
                double a0 = Math.Max(0, u0 - du), a1 = Math.Min(1, u0 + du), b0 = Math.Max(0, v0 - dv), b1 = Math.Min(1, v0 + dv);
                if (a0 > a1 || b0 > b1) return h; // the cone is off the map: the mod leaves it
                if (a1 - a0 < 0.5 && b1 - b0 < 0.5) m = _height.Range(a0, a1, b0, b1, 0);
            }
            double lo = Math.Min(0, Math.Min(_deformity * m.Lo, _deformity * m.Hi)), hi = Math.Max(0, Math.Max(_deformity * m.Lo, _deformity * m.Hi));
            if (_tangent)
            {
                double cosMin = Math.Cos(Math.Min(Math.PI / 2 * 0.999, _inclusion));
                lo /= cosMin; hi /= cosMin;
                Interval t = _absolute ? new Interval(_sphereRadius + _absoluteOffset + lo, _sphereRadius + _absoluteOffset + hi) : new Interval(lo, hi);
                return PadAbs(Hull(h, t));
            }
            if (_absolute) return PadAbs(Hull(h, new Interval(_sphereRadius + _absoluteOffset + lo, _sphereRadius + _absoluteOffset + hi)));
            return PadAbs(new Interval(h.Lo + lo, h.Hi + hi));
        }
    }

    /// <summary>PQSMod_VertexPlanet (procedural continents, as on Minmus): height and land-class colours.</summary>
    public sealed class PqsVertexPlanet : PqsMod
    {
        public PqsSimplex Continental, Ruggedness, Smoothing, SharpnessMap, TerrainType;
        public PqsRidged Sharpness;
        public double ContinentalPersistance, ContinentalDeformity, RuggednessPersistance, RuggednessDeformity, SmoothingPersistance, SharpnessDeformity, SharpnessMapDeformity, TerrainTypeDeformity;
        public double Deformity, ColorDeformity, OceanLevel, OceanStep, OceanDepth, ShapeStart, ShapeEnd, RidgesMin, RidgesMax, RidgeBalance, Radius;
        public bool OceanSnap, BuildHeightColors;
        public double[] FractalStart, FractalEnd, NoiseAmount; public bool[] LerpToNext; public float[] BaseColor, NoiseColor; public PqsSimplex[] ColorNoise;
        private Interval _range;

        public PqsVertexPlanet() { Name = "VertexPlanet"; }

        /// <summary>Call once filled: works out the height range (and refuses persistences it cannot bound).</summary>
        public void Setup()
        {
            const double K = 1.05;
            Interval c2h = new Interval((Smoothing.Lowest + 1) * 0.5, (Smoothing.Highest + 1) * 0.5);
            double pLo = ContinentalPersistance - SmoothingPersistance * Math.Max(c2h.Hi, c2h.Lo), pHi = ContinentalPersistance - SmoothingPersistance * Math.Min(c2h.Lo, c2h.Hi);
            if (!(Math.Min(pLo, pHi) > 0) || !(RuggednessPersistance > 0)) throw new NotSupportedException("persistence may turn negative");
            _range = Range(new Interval(Smoothing.Lowest, Smoothing.Highest), new Interval(-K, K), new Interval(Sharpness.Lowest, Sharpness.Highest),
                new Interval(SharpnessMap.Lowest, SharpnessMap.Highest), new Interval(-K, K));
        }

        /// <summary>The height this mod adds, from enclosures of its noises' values (the continental and ruggedness ones over
        /// any persistence they may get): the generator's own steps on intervals.</summary>
        private Interval Delta(Interval smoothing, Interval continental, Interval sharpness, Interval sharpnessMap)
        {
            Range(smoothing, continental, sharpness, sharpnessMap, new Interval(-1.05, 1.05), out Interval delta);
            return delta;
        }

        private Interval Range(Interval smoothing, Interval continental, Interval sharpness, Interval sharpnessMap, Interval ruggedness) => Range(smoothing, continental, sharpness, sharpnessMap, ruggedness, out _);

        private Interval Range(Interval smoothing, Interval continental, Interval sharpness, Interval sharpnessMap, Interval ruggedness, out Interval deltaOut)
        {
            Interval c2h = new Interval((smoothing.Lo + 1) * 0.5, (smoothing.Hi + 1) * 0.5);
            Interval cont = new Interval((continental.Lo + 1) * 0.5, (continental.Hi + 1) * 0.5);
            Interval sv = new Interval((sharpness.Lo + 1) * 0.5, (sharpness.Hi + 1) * 0.5);
            Interval lerpT = Add(c2h, sv); lerpT = new Interval(lerpT.Lo * 0.5, lerpT.Hi * 0.5);
            // Lerp(a, b, t) = b t + a (1 - t)
            Interval w = Add(Mul(new Interval(SharpnessDeformity * RidgeBalance, SharpnessDeformity * RidgeBalance), lerpT), Mul(new Interval(SharpnessDeformity, SharpnessDeformity), new Interval(1 - lerpT.Hi, 1 - lerpT.Lo)));
            sv = Mul(sv, w);
            double m0 = Math.Max(RidgesMin, Math.Min(RidgesMax, (sharpnessMap.Lo + 1) * 0.5)), m1 = Math.Max(RidgesMin, Math.Min(RidgesMax, (sharpnessMap.Hi + 1) * 0.5));
            Interval smv = RidgesMax > RidgesMin ? Scale(new Interval((m0 - RidgesMin) / (RidgesMax - RidgesMin), (m1 - RidgesMin) / (RidgesMax - RidgesMin)), SharpnessMapDeformity)
                : Scale(new Interval(0, 1), SharpnessMapDeformity);
            sv = Add(sv, Mul(sv, smv));
            double cd = 1 + SharpnessDeformity * SharpnessMapDeformity;
            Interval ch = Scale(Add(cont, sv), 1 / cd);
            Interval delta = Scale(new Interval(ch.Lo - OceanLevel, ch.Hi - OceanLevel), 1 / (1 - OceanLevel));
            deltaOut = delta;
            bool wet = ch.Lo < OceanLevel, dry = ch.Hi >= OceanLevel;
            Interval ocean = OceanSnap ? new Interval(-OceanStep, -OceanStep) : new Interval(Math.Min(delta.Lo * OceanDepth, 0) - OceanStep, Math.Max(0, Math.Min(delta.Hi, 0) * OceanDepth) - OceanStep);
            Interval d = new Interval(Math.Max(0, delta.Lo), Math.Max(0, delta.Hi));
            Interval rh = Mul(Mul(new Interval((ruggedness.Lo + 1) * 0.5, (ruggedness.Hi + 1) * 0.5), d), d);
            Interval land = Scale(Add(Scale(d, ContinentalDeformity), Scale(rh, RuggednessDeformity)), 1 / (ContinentalDeformity + RuggednessDeformity));
            // cubic Hermite 0 -> 1 with tangents: bound each basis over t in land
            // as one cubic: (s + e - 2) t^3 + (3 - 2 s - e) t^2 + s t, its extremes over t in land at the ends and where its slope is 0
            Interval herm = Cubic(ShapeStart + ShapeEnd - 2, 3 - 2 * ShapeStart - ShapeEnd, ShapeStart, land);
            Interval vh = wet && dry ? Hull(ocean, herm) : wet ? ocean : herm;
            return Pad(Scale(new Interval(vh.Lo - 1e-5, vh.Hi + 1e-5), Deformity));
        }

        private static Interval Cubic(double a, double b, double c, Interval t)
        {
            double P(double x) => ((a * x + b) * x + c) * x;
            double lo = Math.Min(P(t.Lo), P(t.Hi)), hi = Math.Max(P(t.Lo), P(t.Hi));
            void Take(double x) { if (x > t.Lo && x < t.Hi) { double v = P(x); lo = Math.Min(lo, v); hi = Math.Max(hi, v); } }
            double qa = 3 * a, qb = 2 * b;
            if (Math.Abs(qa) < 1e-15) { if (Math.Abs(qb) > 1e-15) Take(-c / qb); }
            else { double disc = qb * qb - 4 * qa * c; if (disc >= 0) { double r = Math.Sqrt(disc); Take((-qb + r) / (2 * qa)); Take((-qb - r) / (2 * qa)); } }
            double m = 1e-12 * (1 + Math.Abs(lo) + Math.Abs(hi)) * (1 + Math.Abs(a) + Math.Abs(b) + Math.Abs(c)) * (1 + Math.Abs(t.Lo) + Math.Abs(t.Hi)) * (1 + Math.Abs(t.Lo) + Math.Abs(t.Hi));
            return new Interval(lo - m, hi + m);
        }

        internal override PqsOpPlan Plan()
        {
            PqsNoisePlan sharp = Sharpness.Plan();
            if (sharp == null) return null;
            var op = new PqsOpPlan { Kind = PqsOpKind.VertexPlanet, Deformity = Deformity, Noise = sharp, Flags = OceanSnap ? 1 : 0,
                Noises = new[] { Continental.Plan(), Ruggedness.Plan(), Smoothing.Plan(), SharpnessMap.Plan() } };
            double[] n = op.Num;
            n[0] = ContinentalPersistance; n[1] = SmoothingPersistance; n[2] = SharpnessDeformity; n[3] = RidgeBalance; n[4] = RidgesMin; n[5] = RidgesMax;
            n[6] = SharpnessMapDeformity; n[7] = OceanLevel; n[8] = OceanStep; n[9] = OceanDepth; n[10] = RuggednessPersistance; n[11] = ContinentalDeformity;
            n[12] = RuggednessDeformity; n[13] = ShapeStart; n[14] = ShapeEnd;
            return op;
        }

        public override int SlotCount => 1;
        public override bool ChangesHeight => true;
        public override bool Paints => true;

        private static double L(double v2, double v1, double dt) => v1 * dt + v2 * (1.0 - dt);

        public override void Height(PqsVertex v)
        {
            Double3 d = v.Dir;
            double cDef = 1.0;
            double c2h = Smoothing.Normalized(d);
            double pers = ContinentalPersistance - SmoothingPersistance * c2h;
            double ch = (Continental.Value(d.X, d.Y, d.Z, pers) + 1.0) * 0.5;
            double sv = (Sharpness.Value(d) + 1.0) * 0.5;
            sv *= L(SharpnessDeformity, SharpnessDeformity * RidgeBalance, (c2h + sv) * 0.5);
            double smv = (SharpnessMap.Value(d.X, d.Y, d.Z) + 1.0) * 0.5;
            smv = smv < RidgesMin ? RidgesMin : smv > RidgesMax ? RidgesMax : smv;
            smv = (smv - RidgesMin) / (RidgesMax - RidgesMin) * SharpnessMapDeformity;
            sv += L(0.0, sv, smv);
            ch += sv;
            cDef += SharpnessDeformity * SharpnessMapDeformity;
            ch /= cDef;
            double delta = (ch - OceanLevel) / (1.0 - OceanLevel);
            double vh, pre;
            if (ch < OceanLevel)
            {
                vh = OceanSnap ? 0.0 - OceanStep : delta * OceanDepth - OceanStep;
                pre = vh;
            }
            else
            {
                double rp = RuggednessPersistance * delta;
                double rh = (Ruggedness.Value(d.X, d.Y, d.Z, rp) + 1.0) * 0.5 * delta * delta;
                ch = delta * ContinentalDeformity + rh * RuggednessDeformity;
                ch /= ContinentalDeformity + RuggednessDeformity;
                pre = ch;
                double t2 = ch * ch, t3 = t2 * ch;
                ch = 0.0 * (2.0 * t3 - 3.0 * t2 + 1.0) + ShapeStart * (t3 - 2.0 * t2 + ch) + 1.0 * (-2.0 * t3 + 3.0 * t2) + ShapeEnd * (t3 - t2);
                vh = ch;
            }
            v.Height += Math.Round(vh, 5) * Deformity;
            v.Slots[Slot] = pre;
        }

        public override void Paint(PqsVertex v)
        {
            float num = (float)((v.Height - Radius) / ColorDeformity);
            if (BuildHeightColors) { v.R = num; v.G = num; v.B = num; return; }
            double pre = v.Slots[Slot];
            double d1 = TerrainType.Normalized(v.Dir);
            float th = (float)((pre + d1 * TerrainTypeDeformity) * (double)num);
            th = th < 0f ? 0f : th > 1f ? 1f : th;
            int sel = 0;
            for (int i = 0; i < FractalStart.Length; i++) if ((double)th >= FractalStart[i] && (double)th <= FractalEnd[i]) { sel = i; break; }
            Color(sel, v.Dir, out float r, out float g, out float b, out float a);
            if (LerpToNext[sel] && sel + 1 < FractalStart.Length)
            {
                Color(sel + 1, v.Dir, out float r2, out float g2, out float b2, out float a2);
                float t = (float)(((double)th - FractalStart[sel]) / (FractalEnd[sel] - FractalStart[sel]));
                r = Lerp(r, r2, t); g = Lerp(g, g2, t); b = Lerp(b, b2, t); a = Lerp(a, a2, t);
            }
            v.R = r; v.G = g; v.B = b; v.A = (float)pre;
        }

        private void Color(int i, Double3 d, out float r, out float g, out float b, out float a)
        {
            float t = (float)(NoiseAmount[i] * ColorNoise[i].Normalized(d));
            int p = i * 4;
            r = Lerp(BaseColor[p], NoiseColor[p], t); g = Lerp(BaseColor[p + 1], NoiseColor[p + 1], t); b = Lerp(BaseColor[p + 2], NoiseColor[p + 2], t); a = Lerp(BaseColor[p + 3], NoiseColor[p + 3], t);
        }

        public override Interval Bound(PqsCone c, Interval h)
        {
            if (c.All) return Add(h, _range);
            Double3 p = c.Dir; double k = c.Chord;
            Interval sm = Smoothing.Near(p, k);
            Interval c2h = new Interval((sm.Lo + 1) * 0.5, (sm.Hi + 1) * 0.5);
            // persistence = continental - smoothing persistence * c2h (Setup made sure it stays above 0)
            Interval pers = new Interval(ContinentalPersistance - SmoothingPersistance * (SmoothingPersistance >= 0 ? c2h.Hi : c2h.Lo), ContinentalPersistance - SmoothingPersistance * (SmoothingPersistance >= 0 ? c2h.Lo : c2h.Hi));
            Interval cont = Continental.Near(p, k, pers), sharp = Sharpness.Near(p, k), map = SharpnessMap.Near(p, k);
            // ruggedness persistence = its own times delta, delta >= 0 where it is used: from the land delta this cone can reach
            Interval dl = Delta(sm, cont, sharp, map);
            Interval rug = Ruggedness.Near(p, k, new Interval(RuggednessPersistance * Math.Max(0, dl.Lo), RuggednessPersistance * Math.Max(0, dl.Hi)));
            Interval r = Range(sm, cont, sharp, map, rug);
            double lo = Math.Max(r.Lo, _range.Lo), hi = Math.Min(r.Hi, _range.Hi);
            return Add(h, lo <= hi ? new Interval(lo, hi) : r);
        }
    }

    /// <summary>One of PQSLandControl's land classes: its weights by height, latitude and longitude, coverage noise, colours.</summary>
    public sealed class PqsLandClass
    {
        public double[] Alt, Lat, LatDouble, Lon; // LerpRange: startStart, startEnd, endStart, endEnd, startDelta, endDelta
        public bool LatitudeDouble;
        public float CoverageBlend, NoiseBlend, AlterApparentHeight;
        public PqsSimplex Coverage, Noise;
        public double MinimumRealHeight, AlterRealHeight;
        public float[] Color = new float[4], NoiseColor = new float[4];

        internal static double Lerp(double[] r, double p)
        {
            if (!(p <= r[0]))
            {
                if (!(p >= r[3]))
                {
                    if (p < r[1]) return (p - r[0]) * r[4];
                    if (p <= r[2]) return 1.0;
                    if (p < r[3]) return 1.0 - (p - r[2]) * r[5];
                    return 0.0;
                }
            }
            return 0.0;
        }
    }

    /// <summary>PQSLandControl: blends land classes per vertex. Heights: their real-height changes; colour: their colours and the
    /// apparent height in alpha. (Scatter is not ported here.)</summary>
    public sealed class PqsLandControl : PqsMod
    {
        private readonly PqsLandClass[] _lc; private readonly PqsSphere _sphere;
        private readonly bool _useHeightMap, _createColors; private readonly PqsMap _heightMap; private readonly float _vHeightMax, _altBlend, _latBlend, _lonBlend;
        private readonly PqsSimplex _alt, _lat, _lon;
        private readonly bool _altersHeight;
        /// <summary>Kopernicus's transpiler: longitude sx below 0 read as sx + 1.</summary>
        private readonly bool _wrapLongitude;
        public PqsLandControl(PqsLandClass[] lc, PqsSphere sphere, bool useHeightMap, PqsMap heightMap, float vHeightMax, float altitudeBlend, PqsSimplex altitude,
            float latitudeBlend, PqsSimplex latitude, float longitudeBlend, PqsSimplex longitude, bool createColors, bool wrapLongitude = false)
        {
            _wrapLongitude = wrapLongitude;
            _lc = lc; _sphere = sphere; _useHeightMap = useHeightMap; _heightMap = heightMap; _vHeightMax = vHeightMax; _altBlend = altitudeBlend; _alt = altitude;
            _latBlend = latitudeBlend; _lat = latitude; _lonBlend = longitudeBlend; _lon = longitude; _createColors = createColors; Name = "PQSLandControl";
            foreach (var c in lc) if (c.MinimumRealHeight != 0 || c.AlterRealHeight != 0) _altersHeight = true;
        }
        /// <summary>Most classes a kernel takes.</summary>
        public const int PlanClasses = 64;
        /// <summary>Per class in Table: Alt, Lat, LatDouble, Lon (6 each), LatitudeDouble, CoverageBlend, MinimumRealHeight, AlterRealHeight.</summary>
        public const int PlanStride = 28;

        internal override PqsOpPlan Plan()
        {
            if (_lc.Length > PlanClasses) return null;
            var op = new PqsOpPlan { Kind = PqsOpKind.LandControl, Noise = _alt.Plan(), Noise2 = _lat.Plan(), Noise3 = _lon.Plan(),
                Flags = (_useHeightMap ? 1 : 0) | (_wrapLongitude ? 2 : 0), Noises = new PqsNoisePlan[_lc.Length], Table = new double[_lc.Length * PlanStride] };
            if (_useHeightMap) _heightMap.Plan(op);
            double[] n = op.Num;
            n[0] = _sphere.Radius; n[1] = _vHeightMax; n[2] = _altBlend; n[3] = _latBlend; n[4] = _lonBlend; n[5] = _lc.Length;
            for (int i = 0; i < _lc.Length; i++)
            {
                PqsLandClass lc = _lc[i]; int b = i * PlanStride;
                op.Noises[i] = lc.Coverage.Plan();
                Array.Copy(lc.Alt, 0, op.Table, b, 6); Array.Copy(lc.Lat, 0, op.Table, b + 6, 6);
                if (lc.LatDouble != null) Array.Copy(lc.LatDouble, 0, op.Table, b + 12, 6);
                Array.Copy(lc.Lon, 0, op.Table, b + 18, 6);
                op.Table[b + 24] = lc.LatitudeDouble ? 1 : 0; op.Table[b + 25] = lc.CoverageBlend; op.Table[b + 26] = lc.MinimumRealHeight; op.Table[b + 27] = lc.AlterRealHeight;
            }
            return op;
        }

        // per class: delta; then vHeight
        public override int SlotCount => _lc.Length + 1;
        public override bool ChangesHeight => _altersHeight;
        public override bool Paints => _createColors;

        /// <summary>Only the classes that change the real height can change it, and only where their weight is above 0: if none
        /// is there, nothing else is worked out.</summary>
        public override void HeightOnly(PqsVertex v)
        {
            double vHeight = _useHeightMap ? (double)_heightMap.Sample(v.U, v.V) : (v.Height - _sphere.Radius) / (double)_vHeightMax;
            vHeight += (double)_altBlend * _alt.Value(v.Dir);
            if (vHeight > 1.0) vHeight = 1.0;
            double vLat = -1, vLon = -1;
            for (int i = 0; i < _lc.Length; i++)
            {
                PqsLandClass lc = _lc[i];
                if (lc.MinimumRealHeight == 0 && lc.AlterRealHeight == 0) continue;
                double alt = PqsLandClass.Lerp(lc.Alt, vHeight);
                if (alt == 0.0) continue;
                if (vLat < 0)
                {
                    vLat = v.V + (double)_latBlend * _lat.Value(v.Dir);
                    if (vLat > 1.0) vLat = 1.0; else if (vLat < 0.0) vLat = 0.0;
                    double sx = _wrapLongitude && v.U < 0.0 ? v.U + 1.0 : v.U;
                    vLon = sx + (double)_lonBlend * _lon.Value(v.Dir);
                    if (vLon > 1.0) vLon = 1.0; else if (vLon < 0.0) vLon = 0.0;
                }
                double lat = PqsLandClass.Lerp(lc.Lat, vLat);
                if (lc.LatitudeDouble) lat = Math.Max(PqsLandClass.Lerp(lc.LatDouble, vLat), lat);
                double delta = alt * lat * PqsLandClass.Lerp(lc.Lon, vLon);
                if (delta == 0.0) continue;
                double dt = lc.CoverageBlend;
                if (delta * lc.Coverage.Normalized(v.Dir) * dt + delta * (1.0 - dt) == 0.0) continue;
                Height(v); // this class is there: the whole of it
                return;
            }
        }

        public override void Height(PqsVertex v)
        {
            double[] s = v.Slots; int b = Slot;
            v.R = 0f; v.G = 0f; v.B = 0f; v.A = 1f; // Color.black
            double vHeight = _useHeightMap ? (double)_heightMap.Sample(v.U, v.V) : (v.Height - _sphere.Radius) / (double)_vHeightMax;
            vHeight += (double)_altBlend * _alt.Value(v.Dir);
            if (vHeight > 1.0) vHeight = 1.0;
            double vLat = v.V + (double)_latBlend * _lat.Value(v.Dir);
            if (vLat > 1.0) vLat = 1.0; else if (vLat < 0.0) vLat = 0.0;
            double sx = _wrapLongitude && v.U < 0.0 ? v.U + 1.0 : v.U;
            double vLon = sx + (double)_lonBlend * _lon.Value(v.Dir);
            if (vLon > 1.0) vLon = 1.0; else if (vLon < 0.0) vLon = 0.0;
            double total = 0.0;
            for (int i = 0; i < _lc.Length; i++)
            {
                PqsLandClass lc = _lc[i];
                double alt = PqsLandClass.Lerp(lc.Alt, vHeight);
                double lat = PqsLandClass.Lerp(lc.Lat, vLat);
                if (lc.LatitudeDouble) lat = Math.Max(PqsLandClass.Lerp(lc.LatDouble, vLat), lat);
                double lon = PqsLandClass.Lerp(lc.Lon, vLon);
                double delta = alt * lat * lon;
                double dt = lc.CoverageBlend;
                delta = delta * lc.Coverage.Normalized(v.Dir) * dt + delta * (1.0 - dt);
                s[b + i] = delta;
                if (delta != 0.0) total += delta;
            }
            for (int i = 0; i < _lc.Length; i++)
            {
                if (s[b + i] == 0.0) continue;
                PqsLandClass lc = _lc[i];
                double delta = s[b + i] /= total;
                if (delta > 0.0)
                {
                    if (lc.MinimumRealHeight != 0.0 && v.Height - _sphere.Radius < lc.MinimumRealHeight) v.Height = _sphere.Radius + delta * lc.MinimumRealHeight;
                    v.Height += delta * lc.AlterRealHeight;
                }
            }
            s[b + _lc.Length] = vHeight;
        }

        public override void Paint(PqsVertex v)
        {
            double[] s = v.Slots; int b = Slot;
            double altered = s[b + _lc.Length];
            for (int i = 0; i < _lc.Length; i++)
            {
                double delta = s[b + i];
                if (!(delta > 0.0)) continue;
                PqsLandClass lc = _lc[i];
                if (_createColors)
                {
                    float t = (float)((double)lc.NoiseBlend * lc.Noise.Normalized(v.Dir));
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float d = (float)delta;
                    v.R += (lc.Color[0] + (lc.NoiseColor[0] - lc.Color[0]) * t) * d;
                    v.G += (lc.Color[1] + (lc.NoiseColor[1] - lc.Color[1]) * t) * d;
                    v.B += (lc.Color[2] + (lc.NoiseColor[2] - lc.Color[2]) * t) * d;
                    v.A += (lc.Color[3] + (lc.NoiseColor[3] - lc.Color[3]) * t) * d;
                    altered += delta * (double)lc.AlterApparentHeight;
                }
            }
            if (!_createColors) return;
            if (altered > 1.0) altered = 1.0; else if (altered < 0.0) altered = 0.0;
            v.A = (float)altered;
        }

        public override Interval Bound(PqsCone c, Interval h)
        {
            Interval g = Global(h);
            if (!_altersHeight || c.All) return g;
            Interval l = Local(c, h);
            double lo = Math.Max(l.Lo, g.Lo), hi = Math.Min(l.Hi, g.Hi);
            return lo <= hi ? new Interval(lo, hi) : g;
        }

        /// <summary>For tests: each class's real-height changes.</summary>
        public string Describe() { var b = new System.Text.StringBuilder(); foreach (var c in _lc) b.Append(" min " + c.MinimumRealHeight + " alter " + c.AlterRealHeight + ";"); return b.ToString(); }

        /// <summary>The trapezoid weight over an interval: each linear piece at the ends of its part inside (one-sided limits too).</summary>
        private static Interval LerpRange(double[] r, Interval p)
        {
            double lo = double.MaxValue, hi = double.MinValue;
            void Take(double v) { if (v < lo) lo = v; if (v > hi) hi = v; }
            void Piece(double d0, double d1, Func<double, double> f) { double a = Math.Max(p.Lo, d0), b = Math.Min(p.Hi, d1); if (a <= b) { Take(f(a)); Take(f(b)); } }
            Piece(double.NegativeInfinity, r[0], x => 0); Piece(r[3], double.PositiveInfinity, x => 0);
            Piece(r[0], r[1], x => (x - r[0]) * r[4]); Piece(r[1], r[2], x => 1); Piece(r[2], r[3], x => 1 - (x - r[2]) * r[5]);
            if (lo > hi) return new Interval(0, 0);
            double m = 1e-9 * (1 + Math.Abs(lo) + Math.Abs(hi));
            return new Interval(lo - m, hi + m);
        }

        /// <summary>The class weights' steps on intervals over the cone, normalised as shares, then the height changes in order.</summary>
        private Interval Local(PqsCone c, Interval h)
        {
            c.MapBox(out double u0, out double u1, out double v0, out double v1);
            Double3 d = c.Dir; double k = c.Chord;
            Interval vh = _useHeightMap ? _heightMap.Range(u0, u1, v0, v1) : Scale(new Interval(h.Lo - _sphere.Radius, h.Hi - _sphere.Radius), 1.0 / _vHeightMax);
            vh = Add(vh, Scale(_alt.Near(d, k), _altBlend));
            vh = new Interval(Math.Min(1, vh.Lo), Math.Min(1, vh.Hi));
            Interval vlat = Clamp(Add(new Interval(Math.Max(0, v0), Math.Min(1, v1)), Scale(_lat.Near(d, k), _latBlend)), 0, 1);
            Interval u = (u1 - u0 < 0.5 && u0 >= -0.25 && u1 <= 0.75) ? new Interval(u0, u1) : new Interval(-0.25, 0.75);
            if (_wrapLongitude && u.Lo < 0) u = u.Hi < 0 ? new Interval(u.Lo + 1, u.Hi + 1) : new Interval(0, 1);
            Interval vlon = Clamp(Add(u, Scale(_lon.Near(d, k), _lonBlend)), 0, 1);
            int n = _lc.Length;
            var dl = new double[n]; var dh = new double[n];
            for (int i = 0; i < n; i++)
            {
                PqsLandClass lc = _lc[i];
                Interval a = LerpRange(lc.Alt, vh), la = LerpRange(lc.Lat, vlat), lo = LerpRange(lc.Lon, vlon);
                if (lc.LatitudeDouble) { Interval l2 = LerpRange(lc.LatDouble, vlat); la = new Interval(Math.Max(la.Lo, l2.Lo), Math.Max(la.Hi, l2.Hi)); }
                Interval del = Mul(Mul(a, la), lo);
                Interval cov = _lc[i].Coverage.Near(d, k);
                double dt = lc.CoverageBlend;
                Interval f = new Interval((cov.Lo + 1) * 0.5 * dt + (1 - dt), (cov.Hi + 1) * 0.5 * dt + (1 - dt));
                if (dt < 0) f = new Interval(f.Hi, f.Lo);
                del = Mul(del, f);
                if (del.Lo < -1e-6) return Global(h); // shares of possibly negative weights: no local bound
                dl[i] = Math.Max(0, del.Lo); dh[i] = del.Hi;
            }
            double sumL = 0, sumH = 0;
            for (int i = 0; i < n; i++) { sumL += dl[i]; sumH += dh[i]; }
            Interval r = h;
            for (int i = 0; i < n; i++)
            {
                if (!(dh[i] > 0)) continue;
                double restL = sumL - dl[i], restH = sumH - dh[i];
                double sLo = dl[i] + restH > 0 ? dl[i] / (dl[i] + restH) : 0, sHi = dh[i] + restL > 0 ? dh[i] / (dh[i] + restL) : 1;
                sLo = Math.Max(0, sLo - 1e-9); sHi = Math.Min(1, sHi + 1e-9);
                PqsLandClass lc = _lc[i];
                if (lc.MinimumRealHeight != 0 && r.Lo - _sphere.Radius < lc.MinimumRealHeight)
                {
                    Interval reset = Add(new Interval(_sphere.Radius, _sphere.Radius), Scale(new Interval(sLo, sHi), lc.MinimumRealHeight));
                    // certainly present and certainly below: certainly reset
                    r = dl[i] > 0 && r.Hi - _sphere.Radius < lc.MinimumRealHeight ? reset : Hull(r, reset);
                }
                r = Add(r, Hull(Scale(new Interval(sLo, sHi), lc.AlterRealHeight), new Interval(0, 0)));
            }
            return PadAbs(r);
        }

        private Interval Global(Interval h)
        {
            if (!_altersHeight) return h;
            // weights are shares of one: at most the sum of positive changes is added, the negative ones taken
            double up = 0, down = 0, floor = double.MaxValue, ceil = double.MinValue;
            foreach (var lc in _lc)
            {
                up += Math.Max(0, lc.AlterRealHeight); down += Math.Min(0, lc.AlterRealHeight);
                if (lc.MinimumRealHeight != 0) { floor = Math.Min(floor, _sphere.Radius + Math.Min(0, lc.MinimumRealHeight)); ceil = Math.Max(ceil, _sphere.Radius + Math.Max(0, lc.MinimumRealHeight)); }
            }
            Interval r = h;
            if (floor != double.MaxValue) r = Hull(r, new Interval(floor, ceil));
            return PadAbs(new Interval(r.Lo + down, r.Hi + up));
        }
    }

    /// <summary>PQSMod_VertexColorMap and PQSMod_VertexColorMapBlend.</summary>
    public sealed class PqsColorMap : PqsMod
    {
        private readonly PqsMap _map; private readonly float _blend; private readonly bool _isBlend;
        public PqsColorMap(PqsMap map, float blend, bool isBlend) { _map = map; _blend = blend; _isBlend = isBlend; Name = isBlend ? "VertexColorMapBlend" : "VertexColorMap"; }
        public override bool Paints => true;
        public override void Paint(PqsVertex v)
        {
            float r = _map.Sample(v.U, v.V, 0), g = _map.Sample(v.U, v.V, 1), b = _map.Sample(v.U, v.V, 2), a = _map.Sample(v.U, v.V, 3);
            if (_isBlend) LerpColor(v, r, g, b, a, _blend);
            else { v.R = r; v.G = g; v.B = b; v.A = a; }
        }
    }

    /// <summary>PQSMod_VertexSimplexNoiseColor.</summary>
    public sealed class PqsSimplexNoiseColor : PqsMod
    {
        private readonly PqsSimplex _s; private readonly float _blend; private readonly float[] _c0, _c1;
        public PqsSimplexNoiseColor(PqsSimplex s, float blend, float[] start, float[] end) { _s = s; _blend = blend; _c0 = start; _c1 = end; Name = "VertexSimplexNoiseColor"; }
        public override bool Paints => true;
        public override void Paint(PqsVertex v)
        {
            Double3 d = v.Dir;
            float n = (float)((_s.Value(d.X, d.Y, d.Z) + 1.0) / 2.0);
            float r = Lerp(_c0[0], _c1[0], n), g = Lerp(_c0[1], _c1[1], n), b = Lerp(_c0[2], _c1[2], n), a = Lerp(_c0[3], _c1[3], n);
            LerpColor(v, r, g, b, a, _blend);
        }
    }

    /// <summary>PQSMod_AltitudeAlpha.</summary>
    public sealed class PqsAltitudeAlpha : PqsMod
    {
        private readonly double _depth, _radius; private readonly bool _invert;
        public PqsAltitudeAlpha(double atmosphereDepth, double radius, bool invert) { _depth = atmosphereDepth; _radius = radius; _invert = invert; Name = "AltitudeAlpha"; }
        public override bool Paints => true;
        public override void Paint(PqsVertex v)
        {
            double h = (v.Height - _radius) / _depth;
            v.A = _invert ? (float)(1.0 - h) : (float)h;
        }
    }

    /// <summary>PQSMod_AltitudeUV: u3 from height over the atmosphere or ocean depth.</summary>
    public sealed class PqsAltitudeUV : PqsMod
    {
        private readonly double _atmo, _ocean, _radius; private readonly bool _invert;
        public PqsAltitudeUV(double atmosphereHeight, double oceanDepth, double radius, bool invert) { _atmo = atmosphereHeight; _ocean = oceanDepth; _radius = radius; _invert = invert; Name = "AltitudeUV"; }
        public override bool Paints => true;
        public override void Paint(PqsVertex v)
        {
            double h = v.Height - _radius;
            if (h >= 0.0) h /= _atmo; else h /= _ocean;
            h = h < -1.0 ? -1.0 : h > 1.0 ? 1.0 : h;
            v.U3 = _invert ? 1.0 - h : h;
        }
    }

    /// <summary>PQSMod_HeightColorMap: colour of the land class the relative height is in.</summary>
    public sealed class PqsHeightColorMap : PqsMod
    {
        private readonly double[] _start, _end; private readonly bool[] _lerpNext; private readonly float[] _color; private readonly float _blend; private readonly double _rMin, _rDelta;
        public PqsHeightColorMap(double[] altStart, double[] altEnd, bool[] lerpToNext, float[] colors, float blend, double radiusMin, double radiusDelta)
        { _start = altStart; _end = altEnd; _lerpNext = lerpToNext; _color = colors; _blend = blend; _rMin = radiusMin; _rDelta = radiusDelta; Name = "HeightColorMap"; }
        public override bool Paints => true;
        public override void Paint(PqsVertex v)
        {
            double h = (v.Height - _rMin) / _rDelta;
            int n = _start.Length, sel = n - 1;
            for (int i = 0; i < n; i++) if (h >= _start[i] && h <= _end[i]) { sel = i; break; }
            int p = sel * 4;
            if (_lerpNext[sel] && sel + 1 < n)
            {
                float t = (float)((h - _start[sel]) / (_end[sel] - _start[sel]));
                int q = p + 4;
                LerpColor(v, Lerp(_color[p], _color[q], t), Lerp(_color[p + 1], _color[q + 1], t), Lerp(_color[p + 2], _color[q + 2], t), Lerp(_color[p + 3], _color[q + 3], t), _blend);
            }
            else LerpColor(v, _color[p], _color[p + 1], _color[p + 2], _color[p + 3], _blend);
        }
    }
}

namespace VolumetricAsteroids.Core.Pqs
{
    /// <summary>VertexMitchellNetravaliHeightMap (Niako, Kopernicus expansion): PQSMod_VertexHeightMap with a 4x4 Mitchell-Netravali
    /// cubic filter over the map's pixels (x wraps, y clamps). Same arithmetic as the mod; its PX/PY scratch arrays are locals here.</summary>
    public sealed class PqsMitchellHeightMap : PqsMod
    {
        private readonly PqsMap _map; private readonly double _deformity, _offset, _c;
        private readonly double _n6BnC, _n32BnC2, _32BCn2, _6BC, _2B2C, _2BCn3, _n52Bn2C3, _n2BnC, _2BC, _6B, _n3B1;
        /// <summary>Most negative weight mass one 1D pass can put on its four pixels (weights sum to 1).</summary>
        private readonly double _neg;

        public PqsMitchellHeightMap(PqsMap map, double deformity, double offset, double b, double c)
        {
            _map = map; _deformity = deformity; _offset = offset; _c = c; Name = "VertexMitchellNetravaliHeightMap";
            _n6BnC = -1.0 / 6.0 * b - c; _n32BnC2 = -1.5 * b - c + 2.0; _32BCn2 = 0.0 - _n32BnC2; _6BC = 0.0 - _n6BnC;
            _2B2C = 0.5 * b + 2.0 * c; _2BCn3 = 2.0 * b + c - 3.0; _n52Bn2C3 = -2.5 * b - 2.0 * c + 3.0;
            _n2BnC = -0.5 * b - c; _2BC = 0.0 - _n2BnC; _6B = 1.0 / 6.0 * b; _n3B1 = -1.0 / 3.0 * b + 1.0;
            // the weight of each pixel is a cubic in d: its lowest value on d in [0, 1] (a little past for rounding)
            double[][] w =
            {
                new[] { _n6BnC, _2B2C, _n2BnC, _6B },
                new[] { _n32BnC2, _2BCn3, 0.0, _n3B1 },
                new[] { _32BCn2, _n52Bn2C3, _2BC, _6B },
                new[] { _6BC, -c, 0.0, 0.0 },
            };
            double neg = 0;
            foreach (double[] k in w) neg += Math.Max(0, -CubicMin(k[0], k[1], k[2], k[3], -1e-6, 1 + 1e-6));
            _neg = neg * (1 + 1e-9) + 1e-12;
            // most total |slope| of the four weights over d (each weight's slope is a quadratic)
            double ds = 0;
            foreach (double[] k in w)
            {
                Func<double, double> g = x => (3 * k[0] * x + 2 * k[1]) * x + k[2];
                double m = Math.Max(Math.Abs(g(0)), Math.Abs(g(1)));
                if (Math.Abs(k[0]) > 1e-15) { double x = -2 * k[1] / (6 * k[0]); if (x > 0 && x < 1) m = Math.Max(m, Math.Abs(g(x))); }
                ds += m;
            }
            _slope = ds * (1 + 1e-9) + 1e-12;
        }
        private readonly double _slope;

        private static double CubicMin(double a, double b, double c, double d, double lo, double hi)
        {
            Func<double, double> f = x => ((a * x + b) * x + c) * x + d;
            double m = Math.Min(f(lo), f(hi));
            // f' = 3a x^2 + 2b x + c
            double qa = 3 * a, qb = 2 * b, qc = c;
            if (Math.Abs(qa) < 1e-15) { if (Math.Abs(qb) > 1e-15) { double x = -qc / qb; if (x > lo && x < hi) m = Math.Min(m, f(x)); } }
            else
            {
                double disc = qb * qb - 4 * qa * qc;
                if (disc >= 0)
                    foreach (double x in new[] { (-qb + Math.Sqrt(disc)) / (2 * qa), (-qb - Math.Sqrt(disc)) / (2 * qa) })
                        if (x > lo && x < hi) m = Math.Min(m, f(x));
            }
            return m - 1e-12;
        }

        public override bool ChangesHeight => true;

        private double Run(double p0, double p1, double p2, double p3, double d) =>
            (_n6BnC * p0 + _n32BnC2 * p1 + _32BCn2 * p2 + _6BC * p3) * d * d * d + (_2B2C * p0 + _2BCn3 * p1 + _n52Bn2C3 * p2 - _c * p3) * d * d
            + (_n2BnC * p0 + _2BC * p2) * d + _6B * p0 + _n3B1 * p1 + _6B * p2;

        private static int ClampLoop(int value, int min, int max) { int n = max - min; return value >= min ? (value < max ? value : value - n) : value + n; }
        private static int ClampI(int value, int min, int max) => value >= min ? (value < max ? value : max - 1) : min;

        public double Interpolate(double u, double v)
        {
            int w = _map.Width, h = _map.Height;
            int x = (int)Math.Floor(u * (double)w), y = (int)Math.Floor(v * (double)h);
            double du = (u - (double)x / (double)w) * (double)w, dv = (v - (double)y / (double)h) * (double)h;
            double y0 = 0, y1 = 0, y2 = 0, y3 = 0;
            for (int i = -1; i < 3; i++)
            {
                int py = ClampI(y + i, 0, h);
                double r = Run(_map.Pixel(ClampLoop(x - 1, 0, w), py), _map.Pixel(ClampLoop(x, 0, w), py), _map.Pixel(ClampLoop(x + 1, 0, w), py), _map.Pixel(ClampLoop(x + 2, 0, w), py), du);
                if (i == -1) y0 = r; else if (i == 0) y1 = r; else if (i == 1) y2 = r; else y3 = r;
            }
            return Run(y0, y1, y2, y3, dv);
        }

        public override void Height(PqsVertex v) => v.Height += _offset + _deformity * Interpolate(v.U, v.V);

        public override Interval Bound(PqsCone c, Interval h)
        {
            c.MapBox(out double u0, out double u1, out double v0, out double v1);
            int w = _map.Width, hh = _map.Height;
            Interval p;
            if (!(u1 - u0 < 1) || !(v1 - v0 < 1)) p = _map.All();
            else
            {
                v0 = Math.Max(0, v0); v1 = Math.Min(1, v1);
                p = _map.PixelRange((int)Math.Floor(u0 * w) - 2, (int)Math.Floor(u1 * w) + 3, (int)Math.Floor(v0 * hh) - 2, (int)Math.Floor(v1 * hh) + 3);
            }
            // each pass keeps a weighted sum (weights summing to 1) within [lo - n W, hi + n W] for inputs of width W
            double e = ((1 + 2 * _neg) * (1 + 2 * _neg) - 1) * 0.5 * (p.Hi - p.Lo);
            Interval r = new Interval(p.Lo - e, p.Hi + e);
            if (u1 - u0 < 1 && v1 - v0 < 1 && (u1 - u0) * w < 64 && (v1 - v0) * hh < 64)
            {
                // the filtered map is continuous with slope per pixel at most S * (pixel half-range) along u and S * (row-result
                // half-range) along v, row results lying within r: from the box centre's value
                double lu = _slope * 0.5 * (p.Hi - p.Lo) * (1 + 2 * _neg), lv = _slope * 0.5 * (r.Hi - r.Lo);
                double ctr = Interpolate((u0 + u1) * 0.5, (v0 + v1) * 0.5);
                double rad = lu * (u1 - u0) * w * 0.5 + lv * (v1 - v0) * hh * 0.5;
                rad = rad * (1 + 1e-9) + 1e-9 * (Math.Abs(p.Lo) + Math.Abs(p.Hi) + 1);
                r = new Interval(Math.Max(r.Lo, ctr - rad), Math.Min(r.Hi, ctr + rad));
            }
            return Add(h, Pad(new Interval(_offset + Math.Min(_deformity * r.Lo, _deformity * r.Hi), _offset + Math.Max(_deformity * r.Lo, _deformity * r.Hi))));
        }
    }

    /// <summary>VertexHeightOblateAdvanced (Duckweed): radius * (deformity(u, v) - 1), the body stretched to an ellipsoid and/or a rotating
    /// equipotential. Constants as the mod's PrecalculateValues leaves them. Contact binaries are not ported.</summary>
    public sealed class PqsOblate : PqsMod
    {
        public enum Modes { PointEquipotential = 0, UniformEquipotential = 1, Blend = 2, CustomEllipsoid = 3, ContactBinary = 4 }
        private readonly Modes _mode; private readonly double _radius, _crit, _aSqr, _bSqr, _cSqr;
        private readonly double _primR, _secR, _primSlope, _secSlope, _primLim, _secLim;

        public PqsOblate(int mode, double radius, double criticality, double aSqr, double bSqr, double cSqr,
            double primaryRadius = 1.0, double secondaryRadius = 1.0, double primarySlope = 0.0, double secondarySlope = 0.0,
            double primarySlopeXLimit = 1.0, double secondarySlopeXLimit = -1.0)
        {
            if (mode < 0 || mode > 4) throw new NotSupportedException("oblate mode " + mode);
            _mode = (Modes)mode; _radius = radius; _crit = criticality; _aSqr = aSqr; _bSqr = bSqr; _cSqr = cSqr;
            _primR = primaryRadius; _secR = secondaryRadius; _primSlope = primarySlope; _secSlope = secondarySlope;
            _primLim = primarySlopeXLimit; _secLim = secondarySlopeXLimit;
            Name = "VertexHeightOblateAdvanced";
        }
        public override bool ChangesHeight => true;

        private static double Point(double theta, double k)
        {
            if (theta <= 0.0 || theta >= Math.PI || k == 0.0) return 1.0;
            double n = 3.0 * Math.Cos((Math.PI + Math.Acos(k * Math.Sin(theta))) / 3.0) / (k * Math.Sin(theta));
            return n > 1.5 ? 1.5 : n < 1.0 ? 1.0 : double.IsNaN(n) ? 1.0 : n;
        }

        private double Ellipsoid(double phi, double theta) =>
            1.0 / Math.Sqrt(Math.Pow(Math.Sin(theta), 2.0) * Math.Pow(Math.Cos(phi), 2.0) / _aSqr + Math.Pow(Math.Sin(theta), 2.0) * Math.Pow(Math.Sin(phi), 2.0) / _bSqr + Math.Pow(Math.Cos(theta), 2.0) / _cSqr);

        private double ContactBinaryAtX(double x)
        {
            if (x > 0.0)
            {
                double num = 1.0 - (1.0 + _primSlope) * x * x;
                if (num > 0.0 && x / Math.Sqrt(num) < _primLim) return Math.Sqrt(1.0 / num);
                return 2.0 * _primR * x;
            }
            if (x < 0.0)
            {
                double num = 1.0 - (1.0 + _secSlope) * x * x;
                if (num > 0.0 && x / Math.Sqrt(num) > _secLim) return Math.Sqrt(1.0 / num);
                return -2.0 * _secR * x;
            }
            return 1.0;
        }

        private double ContactBinary(double phi, double theta)
        {
            const double threeHalfPi = 4.71238898038469;
            double x = Math.Sin(theta) * Math.Cos(phi);
            if ((-Math.PI * 0.5 < phi && phi < Math.PI * 0.5) || (threeHalfPi < phi && phi < Math.PI * 2.0))
                return ContactBinaryAtX(Math.Abs(x));
            if ((Math.PI * 0.5 < phi && phi < threeHalfPi) || (-Math.PI < phi && phi < -Math.PI * 0.5))
                return ContactBinaryAtX(-Math.Abs(x));
            return 1.0;
        }

        public double Deformity(double u, double v)
        {
            double phi = Math.PI * 2.0 * u, theta = Math.PI * v;
            switch (_mode)
            {
                case Modes.PointEquipotential: return Point(theta, _crit);
                case Modes.Blend: return Point(theta, _crit) * Ellipsoid(phi, theta);
                case Modes.ContactBinary: return ContactBinary(phi, theta);
                default: return Ellipsoid(phi, theta);
            }
        }

        public override void Height(PqsVertex v) => v.Height += _radius * (Deformity(v.U, v.V) - 1.0);

        /// <summary>cos over [x0, x1].</summary>
        private static Interval Cos(double x0, double x1)
        {
            if (x1 - x0 >= 2 * Math.PI) return new Interval(-1, 1);
            double a = Math.Cos(x0), b = Math.Cos(x1), lo = Math.Min(a, b), hi = Math.Max(a, b);
            if (Math.Floor(x1 / (2 * Math.PI)) > Math.Floor(x0 / (2 * Math.PI)) || x0 % (2 * Math.PI) == 0) hi = 1;
            if (Math.Floor((x1 - Math.PI) / (2 * Math.PI)) > Math.Floor((x0 - Math.PI) / (2 * Math.PI))) lo = -1;
            return new Interval(lo, hi);
        }
        /// <summary>sin^2 over [x0, x1] as (1 - cos 2x) / 2.</summary>
        private static Interval Sin2(double x0, double x1) { Interval c = Cos(2 * x0, 2 * x1); return new Interval((1 - c.Hi) * 0.5, (1 - c.Lo) * 0.5); }

        public override Interval Bound(PqsCone c, Interval h)
        {
            c.MapBox(out double u0, out double u1, out double v0, out double v1);
            v0 = Math.Max(0, v0); v1 = Math.Min(1, v1);
            if (!(u1 - u0 < 1)) { u0 = 0; u1 = 1; }
            double t0 = Math.PI * v0, t1 = Math.PI * v1;
            Interval st2 = Sin2(t0, t1);
            Interval def = new Interval(1, 1);
            if (_mode == Modes.ContactBinary)
            {
                // Depends monotonically on |x| for x = sin(theta)*cos(phi) in each lobe; 1.0 at x = 0.
                double s0 = Math.Sqrt(Math.Max(0.0, st2.Lo)), s1 = Math.Sqrt(Math.Min(1.0, st2.Hi));
                Interval cp = Cos(Math.PI * 2.0 * u0, Math.PI * 2.0 * u1);
                Interval xIv = Mul(new Interval(s0, s1), cp);
                double loX = Math.Max(-1.0, Math.Min(1.0, xIv.Lo));
                double hiX = Math.Max(-1.0, Math.Min(1.0, xIv.Hi));
                double fLo = ContactBinaryAtX(loX), fHi = ContactBinaryAtX(hiX);
                double dLo = loX <= 0.0 && hiX >= 0.0 ? 1.0 : Math.Min(fLo, fHi);
                double dHi = Math.Max(fLo, fHi);
                def = new Interval(Math.Max(1.0, dLo - 1e-9), dHi + 1e-9);
                return Add(h, Pad(new Interval(_radius * (def.Lo - 1.0), _radius * (def.Hi - 1.0))));
            }
            if (_mode != Modes.PointEquipotential)
            {
                // q = sin^2 t (cos^2 p / a^2 + sin^2 p / b^2) + (1 - sin^2 t) / c^2 = sin^2 t (A - 1/c^2) + 1/c^2
                Interval cp2 = Sin2(Math.PI * 2 * u0 + Math.PI / 2, Math.PI * 2 * u1 + Math.PI / 2);
                Interval A = Add(Scale(cp2, 1 / _aSqr - 1 / _bSqr), new Interval(1 / _bSqr, 1 / _bSqr));
                Interval q = Add(Mul(st2, Add(A, new Interval(-1 / _cSqr, -1 / _cSqr))), new Interval(1 / _cSqr, 1 / _cSqr));
                double qlo = Math.Max(q.Lo, Math.Min(1 / _aSqr, Math.Min(1 / _bSqr, 1 / _cSqr)) * (1 - 1e-12));
                def = new Interval(1 / Math.Sqrt(Math.Max(q.Hi, qlo)), 1 / Math.Sqrt(qlo));
            }
            if (_mode == Modes.PointEquipotential || _mode == Modes.Blend)
            {
                // increasing in k sin(theta), between 1 and 1.5
                double s0 = Math.Sqrt(Math.Max(0, st2.Lo)), s1 = Math.Sqrt(Math.Min(1, st2.Hi));
                double p0 = s0 < 1e-6 ? 1.0 : Point(Math.Asin(s0), _crit), p1 = Point(Math.Asin(s1), _crit);
                def = Mul(def, new Interval(Math.Max(1.0, p0 - 1e-9), Math.Min(1.5, p1 + 1e-9)));
            }
            Interval add = new Interval(_radius * (def.Lo - 1.0), _radius * (def.Hi - 1.0));
            return Add(h, Pad(add));
        }
    }

    /// <summary>Stock PQSMod_VertexHeightOblate: height += sin(pi * v)^pow * height.</summary>
    public sealed class PqsVertexHeightOblate : PqsMod
    {
        private readonly double _height, _pow;
        public PqsVertexHeightOblate(double height, double pow) { _height = height; _pow = pow; Name = "VertexHeightOblate"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height += Math.Pow(Math.Sin(Math.PI * v.V), _pow) * _height;
        public override Interval Bound(PqsCone c, Interval h)
        {
            c.MapBox(out _, out _, out double v0, out double v1);
            v0 = Math.Max(0.0, v0); v1 = Math.Min(1.0, v1);
            double s0 = Math.Sin(Math.PI * v0), s1 = Math.Sin(Math.PI * v1);
            double lo = Math.Min(s0, s1);
            double hi = v0 <= 0.5 && v1 >= 0.5 ? 1.0 : Math.Max(s0, s1);
            double p0 = Math.Pow(Math.Max(0.0, lo), _pow), p1 = Math.Pow(Math.Max(0.0, hi), _pow);
            double a = p0 * _height, b = p1 * _height;
            return Add(h, Pad(new Interval(Math.Min(a, b), Math.Max(a, b))));
        }
    }

    /// <summary>Stock PQSMod_VertexColorMapBlend: blends vertex color toward a color map.</summary>
    public sealed class PqsColorMapBlend : PqsMod
    {
        private readonly PqsMap _map; private readonly float _blend;
        public PqsColorMapBlend(PqsMap map, float blend) { _map = map; _blend = blend; Name = "VertexColorMapBlend"; }
        public override bool Paints => true;
        public override void Paint(PqsVertex v)
        {
            float r = _map.Sample(v.U, v.V, 0), g = _map.Sample(v.U, v.V, 1), b = _map.Sample(v.U, v.V, 2), a = _map.Sample(v.U, v.V, 3);
            float t = _blend < 0f ? 0f : _blend > 1f ? 1f : _blend;
            v.R += (r - v.R) * t; v.G += (g - v.G) * t; v.B += (b - v.B) * t; v.A += (a - v.A) * t;
        }
    }

    /// <summary>
    /// KopernicusExpansion KEX-RegionalPQSMods wrapper: runs an inner PqsMod and blends its height delta by the red channel
    /// (and color delta by alpha, or red when !splitChannels) of a regional multiplier map.
    /// </summary>
    public sealed class PqsRegional : PqsMod
    {
        private readonly PqsMod _inner;
        private readonly PqsMap _map;
        private readonly bool _split;
        public PqsRegional(PqsMod inner, PqsMap multiplierMap, bool splitChannels)
        {
            _inner = inner; _map = multiplierMap; _split = splitChannels;
            Name = inner.Name + "Regional";
        }
        public override int SlotCount => _inner.SlotCount;
        public override bool ChangesHeight => _inner.ChangesHeight;
        public override bool Paints => _inner.Paints;

        public override void Height(PqsVertex v)
        {
            _inner.Slot = Slot;
            float mr = _map.Sample(v.U, v.V, 0);
            float ma = _split ? _map.Sample(v.U, v.V, 3) : mr;
            double h0 = v.Height;
            float r0 = v.R, g0 = v.G, b0 = v.B, a0 = v.A;
            _inner.Height(v);
            v.Height = h0 + (v.Height - h0) * mr;
            v.R = r0 + (v.R - r0) * ma; v.G = g0 + (v.G - g0) * ma; v.B = b0 + (v.B - b0) * ma; v.A = a0 + (v.A - a0) * ma;
        }

        public override void HeightOnly(PqsVertex v)
        {
            _inner.Slot = Slot;
            float mr = _map.Sample(v.U, v.V, 0);
            double h0 = v.Height;
            _inner.HeightOnly(v);
            v.Height = h0 + (v.Height - h0) * mr;
        }

        public override void Paint(PqsVertex v)
        {
            _inner.Slot = Slot;
            float mr = _map.Sample(v.U, v.V, 0);
            float ma = _split ? _map.Sample(v.U, v.V, 3) : mr;
            float r0 = v.R, g0 = v.G, b0 = v.B, a0 = v.A;
            _inner.Paint(v);
            v.R = r0 + (v.R - r0) * ma; v.G = g0 + (v.G - g0) * ma; v.B = b0 + (v.B - b0) * ma; v.A = a0 + (v.A - a0) * ma;
        }

        public override Interval Bound(PqsCone c, Interval h)
        {
            if (!_inner.ChangesHeight) return h;
            Interval ih = _inner.Bound(c, h);
            // Inner height delta is bounded by [ih.Lo - h.Hi, ih.Hi - h.Lo], scaled by multiplier in [0, 1]
            c.MapBox(out double u0, out double u1, out double v0, out double v1);
            Interval m = _map.Range(u0, u1, v0, v1);
            double dLo = Math.Min(0.0, ih.Lo - h.Lo);
            double dHi = Math.Max(0.0, ih.Hi - h.Hi);
            double lo = h.Lo + Math.Min(dLo * m.Lo, dLo * m.Hi);
            double hi = h.Hi + Math.Max(dHi * m.Lo, dHi * m.Hi);
            return Pad(new Interval(Math.Min(h.Lo, lo), Math.Max(h.Hi, hi)));
        }
    }
}
