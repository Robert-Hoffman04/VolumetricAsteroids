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
        public virtual void Paint(PqsVertex v) { }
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
        public override Interval Bound(PqsCone c, Interval h) => Add(h, Pad(Scale(new Interval(_v.Lowest, _v.Highest), _deformation)));
    }

    /// <summary>PQSMod_VertexHeightOffset.</summary>
    public sealed class PqsHeightOffset : PqsMod
    {
        private readonly double _offset;
        public PqsHeightOffset(double offset) { _offset = offset; Name = "VertexHeightOffset"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height += _offset;
        public override Interval Bound(PqsCone c, Interval h) => new Interval(h.Lo + _offset, h.Hi + _offset);
    }

    /// <summary>PQSMod_FlattenOcean: nothing below the ocean radius (a float).</summary>
    public sealed class PqsFlattenOcean : PqsMod
    {
        private readonly double _oceanRad;
        public PqsFlattenOcean(double oceanRad) { _oceanRad = oceanRad; Name = "FlattenOcean"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) { if (v.Height < _oceanRad) v.Height = _oceanRad; }
        public override Interval Bound(PqsCone c, Interval h) => new Interval(Math.Max(h.Lo, _oceanRad), Math.Max(h.Hi, _oceanRad));
    }

    /// <summary>PQSMod_VertexHeightNoise: a LibNoise module times deformity.</summary>
    public sealed class PqsHeightNoise : PqsMod
    {
        private readonly PqsNoise _n; private readonly float _deformity;
        public PqsHeightNoise(PqsNoise n, float deformity) { _n = n; _deformity = deformity; Name = "VertexHeightNoise"; }
        public override bool ChangesHeight => true;
        public override void Height(PqsVertex v) => v.Height += _n.Value(v.Dir) * (double)_deformity;
        public override Interval Bound(PqsCone c, Interval h) => Add(h, Pad(Scale(_n.Near(c.Dir, c.Chord), _deformity)));
    }

    /// <summary>PQSMod_VertexHeightNoiseVertHeight: noise in a band of relative heights, growing across it.</summary>
    public sealed class PqsHeightNoiseVertHeight : PqsMod
    {
        private readonly PqsNoise _n; private readonly float _deformity, _start, _end; private readonly double _hDeltaR, _rMin, _rDelta;
        public PqsHeightNoiseVertHeight(PqsNoise n, float deformity, float start, float end, double hDeltaR, double radiusMin, double radiusDelta)
        { _n = n; _deformity = deformity; _start = start; _end = end; _hDeltaR = hDeltaR; _rMin = radiusMin; _rDelta = radiusDelta; Name = "VertexHeightNoiseVertHeight"; }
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
            t = new Interval(Math.Min(0, t.Lo), Math.Max(0, t.Hi)); // outside the band it adds nothing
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
            return Add(h, Pad(Hull(add, new Interval(0, 0))));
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
            return Add(h, Pad(Hull(add, new Interval(0, 0))));
        }
    }

    /// <summary>PQSMod_VertexSimplexHeightMap: simplex where the map is in a band.</summary>
    public sealed class PqsSimplexHeightMap : PqsMod
    {
        private readonly PqsSimplex _s; private readonly PqsMap _map; private readonly double _deformity, _hDeltaR; private readonly float _start, _end;
        public PqsSimplexHeightMap(PqsSimplex s, PqsMap map, double deformity, float start, float end, double hDeltaR)
        { _s = s; _map = map; _deformity = deformity; _start = start; _end = end; _hDeltaR = hDeltaR; Name = "VertexSimplexHeightMap"; }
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
            t = Hull(t, new Interval(0, 0));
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
            return Pad(new Interval(lo - tang, hi + tang));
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
            // r = vorH + jitter; the crater curve over every r it can reach (Voronoi jumps between cells, so no local slope)
            Interval hh = _craterAll;
            Interval add = new Interval(hh.Lo, hh.Hi);
            double jh = Math.Abs(_jitterHeight) * _jitterMax * Math.Max(Math.Abs(hh.Lo), Math.Abs(hh.Hi));
            return Add(h, Pad(Scale(new Interval(add.Lo - jh, add.Hi + jh), _deformation)));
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
            double lo = Math.Min(0, Math.Min(_deformity * m.Lo, _deformity * m.Hi)), hi = Math.Max(0, Math.Max(_deformity * m.Lo, _deformity * m.Hi));
            if (_tangent)
            {
                double cosMin = Math.Cos(Math.Min(Math.PI / 2 * 0.999, _inclusion));
                lo /= cosMin; hi /= cosMin;
                Interval t = _absolute ? new Interval(_sphereRadius + _absoluteOffset + lo, _sphereRadius + _absoluteOffset + hi) : new Interval(lo, hi);
                return Pad(Hull(h, t));
            }
            if (_absolute) return Pad(Hull(h, new Interval(_sphereRadius + _absoluteOffset + lo, _sphereRadius + _absoluteOffset + hi)));
            return Pad(new Interval(h.Lo + lo, h.Hi + hi));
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
            // continental height before ocean / land: every term at its widest
            Interval cont = new Interval((-K + 1) * 0.5, (K + 1) * 0.5);
            Interval sv = new Interval((Sharpness.Lowest + 1) * 0.5, (Sharpness.Highest + 1) * 0.5);
            Interval lerpT = Add(c2h, sv); lerpT = new Interval(lerpT.Lo * 0.5, lerpT.Hi * 0.5);
            // Lerp(a, b, t) = b t + a (1 - t)
            Interval w = Add(Mul(new Interval(SharpnessDeformity * RidgeBalance, SharpnessDeformity * RidgeBalance), lerpT), Mul(new Interval(SharpnessDeformity, SharpnessDeformity), new Interval(1 - lerpT.Hi, 1 - lerpT.Lo)));
            sv = Mul(sv, w);
            Interval smv = new Interval(0, SharpnessMapDeformity); if (SharpnessMapDeformity < 0) smv = new Interval(SharpnessMapDeformity, 0);
            sv = Add(sv, Mul(sv, smv));
            double cd = 1 + SharpnessDeformity * SharpnessMapDeformity;
            Interval ch = Scale(Add(cont, sv), 1 / cd);
            Interval delta = Scale(new Interval(ch.Lo - OceanLevel, ch.Hi - OceanLevel), 1 / (1 - OceanLevel));
            Interval ocean = OceanSnap ? new Interval(-OceanStep, -OceanStep) : new Interval(Math.Min(delta.Lo * OceanDepth, 0) - OceanStep, Math.Max(0, Math.Min(delta.Hi, 0) * OceanDepth) - OceanStep);
            Interval d = new Interval(Math.Max(0, delta.Lo), Math.Max(0, delta.Hi));
            Interval rh = Mul(Mul(new Interval((-K + 1) * 0.5, (K + 1) * 0.5), d), d);
            Interval land = Scale(Add(Scale(d, ContinentalDeformity), Scale(rh, RuggednessDeformity)), 1 / (ContinentalDeformity + RuggednessDeformity));
            // cubic Hermite 0 -> 1 with tangents: bound each basis over t in land
            Interval t = land, t2 = Mul(t, t), t3 = Mul(t2, t);
            Interval h01 = Add(Scale(t3, -2), Scale(t2, 3)), h10 = Add(Add(t3, Scale(t2, -2)), t), h11 = Add(t3, Scale(t2, -1));
            Interval herm = Add(Add(h01, Scale(h10, ShapeStart)), Scale(h11, ShapeEnd));
            Interval vh = Hull(ocean, herm);
            _range = Pad(Scale(new Interval(vh.Lo - 1e-5, vh.Hi + 1e-5), Deformity));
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

        public override Interval Bound(PqsCone c, Interval h) => Add(h, _range);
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
        // per class: delta; then vHeight
        public override int SlotCount => _lc.Length + 1;
        public override bool ChangesHeight => _altersHeight;
        public override bool Paints => _createColors;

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
            return Pad(new Interval(r.Lo + down, r.Hi + up));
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
