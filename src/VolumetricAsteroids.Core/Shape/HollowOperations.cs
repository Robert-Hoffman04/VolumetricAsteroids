using System;
using VolumetricAsteroids.Core.Pqs;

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

    /// <summary>Many spheres or capsules as one source: the distance to the nearest. A bounding-box tree of the capsules lets a point
    /// or block visit only those that can be the nearest; the values are exactly those of visiting all of them.</summary>
    public abstract class CapsulesOperation : SourceOperation
    {
        protected struct Capsule { public Double3 A, Ab; public double R; }
        private Capsule[] _all = new Capsule[0];
        // tree nodes: box of the segments (radii left out), largest radius, and either two children or a run of _order
        private struct Node { public Double3 Lo, Hi; public double R; public int Left, Right, From, To; }
        private Node[] _nodes = new Node[0];
        private int[] _order = new int[0];
        private const int Leaf = 4;
        [ThreadStatic] private static int[] _near;
        [ThreadStatic] private static int[] _stack;

        protected CapsulesOperation(OperationArgs args) : base(args, CombineMode.Subtract) { }

        protected void Set(Capsule[] all)
        {
            _all = all;
            _order = new int[all.Length];
            for (int i = 0; i < all.Length; i++) _order[i] = i;
            var nodes = new System.Collections.Generic.List<Node>();
            if (all.Length > 0) Build(nodes, 0, all.Length);
            _nodes = nodes.ToArray();
        }

        private int Build(System.Collections.Generic.List<Node> nodes, int from, int to)
        {
            var n = new Node { Lo = new Double3(double.MaxValue, double.MaxValue, double.MaxValue), Hi = new Double3(double.MinValue, double.MinValue, double.MinValue), Left = -1, Right = -1, From = from, To = to };
            for (int k = from; k < to; k++)
            {
                Capsule c = _all[_order[k]];
                Double3 b = c.A + c.Ab;
                n.Lo = new Double3(Math.Min(n.Lo.X, Math.Min(c.A.X, b.X)), Math.Min(n.Lo.Y, Math.Min(c.A.Y, b.Y)), Math.Min(n.Lo.Z, Math.Min(c.A.Z, b.Z)));
                n.Hi = new Double3(Math.Max(n.Hi.X, Math.Max(c.A.X, b.X)), Math.Max(n.Hi.Y, Math.Max(c.A.Y, b.Y)), Math.Max(n.Hi.Z, Math.Max(c.A.Z, b.Z)));
                n.R = Math.Max(n.R, c.R);
            }
            int at = nodes.Count;
            nodes.Add(n);
            if (to - from <= Leaf) return at;
            // split at the median of the segments' midpoints along the box's longest side
            Double3 size = n.Hi - n.Lo;
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            double Mid(int i) { Capsule c = _all[i]; Double3 m = c.A + c.Ab * 0.5; return axis == 0 ? m.X : axis == 1 ? m.Y : m.Z; }
            Array.Sort(_order, from, to - from, System.Collections.Generic.Comparer<int>.Create((x, y) => { int r = Mid(x).CompareTo(Mid(y)); return r != 0 ? r : x.CompareTo(y); }));
            int half = (from + to) / 2;
            n.Left = Build(nodes, from, half);
            n.Right = Build(nodes, half, to);
            nodes[at] = n;
            return at;
        }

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

        // The most any capsule of a node can give at p, with slack for rounding in Distance (it never prunes one that matters).
        private static double Most(in Node n, Double3 p)
        {
            double dx = Math.Max(0, Math.Max(n.Lo.X - p.X, p.X - n.Hi.X)), dy = Math.Max(0, Math.Max(n.Lo.Y - p.Y, p.Y - n.Hi.Y)), dz = Math.Max(0, Math.Max(n.Lo.Z - p.Z, p.Z - n.Hi.Z));
            double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double scale = Math.Abs(p.X) + Math.Abs(p.Y) + Math.Abs(p.Z) + Math.Abs(n.Lo.X) + Math.Abs(n.Lo.Y) + Math.Abs(n.Lo.Z) + Math.Abs(n.Hi.X) + Math.Abs(n.Hi.Y) + Math.Abs(n.Hi.Z) + n.R + 1;
            return n.R - d + scale * 1e-9;
        }

        public override bool CanBeFirst => _all.Length > 0 && base.CanBeFirst;

        protected override double Evaluate(Double3 p)
        {
            double best = Empty;
            if (_nodes.Length == 0) return best;
            if (_stack == null) _stack = new int[128];
            int[] stack = _stack;
            int top = 0;
            stack[top++] = 0;
            while (top > 0)
            {
                Node n = _nodes[stack[--top]];
                if (Most(n, p) < best) continue;
                if (n.Left < 0) { for (int k = n.From; k < n.To; k++) best = Math.Max(best, Distance(_all[_order[k]], p)); continue; }
                // nearer child last, so it is visited first
                Node l = _nodes[n.Left], r = _nodes[n.Right];
                if (Most(l, p) >= Most(r, p)) { stack[top++] = n.Right; stack[top++] = n.Left; }
                else { stack[top++] = n.Left; stack[top++] = n.Right; }
            }
            return best;
        }

        // the capsules whose value at p is at least 'least', in index order
        private int Near(Double3 p, double least, int[] near)
        {
            int count = 0, top = 0;
            if (_nodes.Length == 0) return 0;
            int[] stack = _stack;
            stack[top++] = 0;
            while (top > 0)
            {
                Node n = _nodes[stack[--top]];
                if (Most(n, p) < least) continue;
                if (n.Left < 0) { for (int k = n.From; k < n.To; k++) if (Distance(_all[_order[k]], p) >= least) near[count++] = _order[k]; continue; }
                stack[top++] = n.Left; stack[top++] = n.Right;
            }
            Array.Sort(near, 0, count);
            return count;
        }

        protected override void EvaluateBlock(SampleBlock b, Double3 center, double radius, double[] result)
        {
            if (_near == null || _near.Length < _all.Length) _near = new int[_all.Length];
            if (_stack == null) _stack = new int[128];
            int[] near = _near;
            double best = Evaluate(center);
            double least = best - 2 * radius * 1.00001 - Math.Abs(best) * 1e-9;
            int n = Near(center, least, near);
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

        [ThreadStatic] private static int[] _idx, _tmp;

        /// <summary>
        /// As the base, but a part of the block that no capsule reaches deep enough to cut under its incoming densities (one tree
        /// query for its bounding ball) keeps them without per-sample work: a coarse level's node is kilometres across, almost all
        /// of it far from any tunnel. Values are exactly the base's (an unblended subtraction keeps d where d is under -s).
        /// </summary>
        public override void Apply(SampleBlock b)
        {
            if (Mode != CombineMode.Subtract || BlendWidth != 0 || b.Count < 512 || _nodes.Length == 0) { base.Apply(b); return; }
            if (_stack == null) _stack = new int[128];
            if (_idx == null || _idx.Length < b.Count) { _idx = new int[b.Count]; _tmp = new int[b.Count]; }
            for (int i = 0; i < b.Count; i++) _idx[i] = i;
            Cull(b, _idx, _tmp, 0, b.Count);
        }

        private void Cull(SampleBlock b, int[] idx, int[] tmp, int from, int to)
        {
            if (from >= to) return;
            double x0 = double.MaxValue, y0 = x0, z0 = x0, x1 = -x0, y1 = x1, z1 = x1, most = double.MinValue;
            for (int k = from; k < to; k++)
            {
                int i = idx[k];
                x0 = Math.Min(x0, b.X[i]); x1 = Math.Max(x1, b.X[i]); y0 = Math.Min(y0, b.Y[i]); y1 = Math.Max(y1, b.Y[i]); z0 = Math.Min(z0, b.Z[i]); z1 = Math.Max(z1, b.Z[i]);
                most = Math.Max(most, b.D[i]);
            }
            var c = new Double3((x0 + x1) * 0.5, (y0 + y1) * 0.5, (z0 + z1) * 0.5);
            double r = new Double3(x1 - x0, y1 - y0, z1 - z0).Length * 0.5 * 1.000001;
            Double3 lc = ToLocal(c);
            double lr = r / Scale, best = Evaluate(lc);
            // the most any capsule gives in the ball, with slack for rounding in Distance and the placement
            double hi = best + lr + (Math.Abs(lc.X) + Math.Abs(lc.Y) + Math.Abs(lc.Z) + lr + Math.Abs(best) + 1) * 1e-8;
            if (-(hi * Scale) > most) return; // Min(d, -s) is d for every sample
            if (to - from <= 256 || r == 0)
            {
                // as EvaluateBlock: the capsules that can give the most anywhere in the ball
                if (_near == null || _near.Length < _all.Length) _near = new int[_all.Length];
                int[] near = _near;
                double least = best - 2 * lr * 1.00001 - Math.Abs(best) * 1e-9;
                int n = Near(lc, least, near);
                for (int k = from; k < to; k++)
                {
                    int i = idx[k];
                    Double3 p = ToLocal(new Double3(b.X[i], b.Y[i], b.Z[i]));
                    double v = Empty;
                    for (int j = 0; j < n; j++) v = Math.Max(v, Distance(_all[near[j]], p));
                    b.D[i] = Combine.Apply(Mode, b.D[i], v * Scale, 0);
                }
                return;
            }
            // split at the box's middle into octants (in place)
            int[] start = new int[9], put = new int[8];
            for (int k = from; k < to; k++) put[Octant(b, idx[k], c)]++;
            start[0] = from;
            for (int o = 0; o < 8; o++) { start[o + 1] = start[o] + put[o]; put[o] = start[o]; }
            for (int k = from; k < to; k++) { int i = idx[k]; tmp[put[Octant(b, i, c)]++] = i; }
            Array.Copy(tmp, from, idx, from, to - from);
            for (int o = 0; o < 8; o++) Cull(b, idx, tmp, start[o], start[o + 1]);
        }

        private static int Octant(SampleBlock b, int i, Double3 m) => (b.X[i] > m.X ? 1 : 0) | (b.Y[i] > m.Y ? 2 : 0) | (b.Z[i] > m.Z ? 4 : 0);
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
    /// <summary>
    /// A hollow shell under the surface made so far: rock is removed between a ceiling 'top' and a floor 'bottom' below it, both
    /// depths under that surface along each direction, each roughened by its own noise. The ceiling stays at least 'crust' under
    /// the surface; where the floor would rise above the ceiling they meet and the rock stays.
    /// </summary>
    /// <summary>
    /// Two values that depend on direction only (a shell's ceiling and floor radii), baked once per body into an equal-angle cube map
    /// and read as a uniform cubic B-spline: smooth in value, slope and curvature (read bilinearly, flat facets with creases along the
    /// texels' edges showed as steps in the rock). Its weights are positive, so values stay within the 16 texels read. Every detail level reads the same function, so neighbouring levels agree at their shared borders; a
    /// min/max pyramid over the texels bounds a cone of directions without asking the terrain again.
    /// </summary>
    public sealed class DirectionMap
    {
        private const int Base = 8; // vertices per side of the pyramid's finest cell
        public readonly int N;
        private readonly double _offset;
        private readonly float[][] _a = new float[6][], _b = new float[6][];
        // per face and level: cells of Base << k vertices, four values each (a lo, a hi, b lo, b hi)
        private readonly float[][][] _mip = new float[6][][];
        public readonly double ALo, AHi, BLo, BHi;
        /// <summary>Milliseconds the last bake took (wall clock).</summary>
        public static long LastBakeMs;
        public long Bytes { get; }
        /// <summary>The stored values per face, (N + 3)^2 each, row j then column i, both from -1 to N + 1 (the spline reads one texel past
        /// each edge), less <see cref="Offset"/> (read only).</summary>
        public float[][] FacesA => _a;
        public float[][] FacesB => _b;
        public double Offset => _offset;

        /// <summary>fill(direction, out a, out b) for unit directions; n vertices-per-side minus one, a power of two at least 8.</summary>
        public DirectionMap(int n, double offset, Func<Double3, (double, double)> fill)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            N = n; _offset = offset;
            int m = n + 3;
            for (int f = 0; f < 6; f++) { _a[f] = new float[m * m]; _b[f] = new float[m * m]; }
            System.Threading.Tasks.Parallel.For(0, 6 * m, row =>
            {
                int f = row / m, j = row % m;
                float[] a = _a[f], b = _b[f];
                for (int i = 0; i < m; i++)
                {
                    (double va, double vb) = fill(Dir(f, i - 1, j - 1));
                    a[j * m + i] = (float)(va - offset); b[j * m + i] = (float)(vb - offset);
                }
            });
            long bytes = 2L * 6 * m * m * 4;
            double alo = double.MaxValue, ahi = double.MinValue, blo = alo, bhi = ahi;
            for (int f = 0; f < 6; f++)
            {
                var levels = new System.Collections.Generic.List<float[]>();
                int cells = n / Base;
                var c0 = new float[cells * cells * 4];
                for (int cj = 0; cj < cells; cj++)
                    for (int ci = 0; ci < cells; ci++)
                    {
                        float a0 = float.MaxValue, a1 = float.MinValue, b0 = a0, b1 = a1;
                        for (int j = cj * Base; j <= (cj + 1) * Base + 2; j++) // and the texel either side: the spline reads them
                            for (int i = ci * Base; i <= (ci + 1) * Base + 2; i++)
                            {
                                float va = _a[f][j * m + i], vb = _b[f][j * m + i];
                                if (va < a0) a0 = va; if (va > a1) a1 = va; if (vb < b0) b0 = vb; if (vb > b1) b1 = vb;
                            }
                        int q = (cj * cells + ci) * 4;
                        c0[q] = a0; c0[q + 1] = a1; c0[q + 2] = b0; c0[q + 3] = b1;
                    }
                levels.Add(c0);
                while (cells > 1)
                {
                    float[] prev = levels[levels.Count - 1];
                    int pc = cells; cells /= 2;
                    var c = new float[cells * cells * 4];
                    for (int cj = 0; cj < cells; cj++)
                        for (int ci = 0; ci < cells; ci++)
                        {
                            int q = (cj * cells + ci) * 4;
                            c[q] = c[q + 2] = float.MaxValue; c[q + 1] = c[q + 3] = float.MinValue;
                            for (int k = 0; k < 4; k++)
                            {
                                int p = ((cj * 2 + (k >> 1)) * pc + ci * 2 + (k & 1)) * 4;
                                c[q] = Math.Min(c[q], prev[p]); c[q + 1] = Math.Max(c[q + 1], prev[p + 1]);
                                c[q + 2] = Math.Min(c[q + 2], prev[p + 2]); c[q + 3] = Math.Max(c[q + 3], prev[p + 3]);
                            }
                        }
                    levels.Add(c);
                }
                _mip[f] = levels.ToArray();
                foreach (float[] l in _mip[f]) bytes += l.Length * 4L;
                float[] top = levels[levels.Count - 1];
                alo = Math.Min(alo, top[0]); ahi = Math.Max(ahi, top[1]); blo = Math.Min(blo, top[2]); bhi = Math.Max(bhi, top[3]);
            }
            ALo = alo + offset; AHi = ahi + offset; BLo = blo + offset; BHi = bhi + offset;
            Bytes = bytes;
            LastBakeMs = w.ElapsedMilliseconds;
        }

        private Double3 Dir(int f, int i, int j)
        {
            // a texel past an edge is the neighbouring face's own texel next to that edge, so both faces read the same spline along it
            bool iOut = i < 0 || i > N, jOut = j < 0 || j > N;
            if (iOut && (jOut || j == 0 || j == N) || jOut && (i == 0 || i == N)) { i = Math.Max(0, Math.Min(N, i)); j = Math.Max(0, Math.Min(N, j)); iOut = jOut = false; }
            double s = (f & 1) == 0 ? 1 : -1, u = Math.Tan((2.0 * i / N - 1) * Math.PI / 4), v = Math.Tan((2.0 * j / N - 1) * Math.PI / 4);
            double inside = Math.Tan((1 - 2.0 / N) * Math.PI / 4);
            if (iOut) { s *= inside; u = i < 0 ? -1 : 1; }
            if (jOut) { s *= inside; v = j < 0 ? -1 : 1; }
            int k = f >> 1;
            var p = new double[3];
            p[k] = s; p[(k + 1) % 3] = u; p[(k + 2) % 3] = v;
            return new Double3(p[0], p[1], p[2]).Normalized;
        }

        // face and continuous vertex coordinates (0..N) of a direction
        private void Coords(Double3 d, out int f, out double fu, out double fv)
        {
            double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z), m, u, v;
            if (ax >= ay && ax >= az) { f = d.X >= 0 ? 0 : 1; m = ax; u = d.Y; v = d.Z; }
            else if (ay >= az) { f = d.Y >= 0 ? 2 : 3; m = ay; u = d.Z; v = d.X; }
            else { f = d.Z >= 0 ? 4 : 5; m = az; u = d.X; v = d.Y; }
            fu = (Math.Atan(u / m) * (4 / Math.PI) + 1) * 0.5 * N;
            fv = (Math.Atan(v / m) * (4 / Math.PI) + 1) * 0.5 * N;
        }

        public void At(Double3 d, out double a, out double b)
        {
            Coords(d, out int f, out double fu, out double fv);
            int m = N + 3;
            int i = Math.Min(N - 1, Math.Max(0, (int)fu)), j = Math.Min(N - 1, Math.Max(0, (int)fv));
            double tu = Math.Min(1, Math.Max(0, fu - i)), tv = Math.Min(1, Math.Max(0, fv - j));
            Weights(tu, out double u0, out double u1, out double u2, out double u3);
            Weights(tv, out double v0, out double v1, out double v2, out double v3);
            int q = j * m + i; // the texel before (i, j) on both axes
            float[] A = _a[f], B = _b[f];
            double Row(float[] t, int p) => t[p] * u0 + t[p + 1] * u1 + t[p + 2] * u2 + t[p + 3] * u3;
            a = Row(A, q) * v0 + Row(A, q + m) * v1 + Row(A, q + 2 * m) * v2 + Row(A, q + 3 * m) * v3 + _offset;
            b = Row(B, q) * v0 + Row(B, q + m) * v1 + Row(B, q + 2 * m) * v2 + Row(B, q + 3 * m) * v3 + _offset;
        }

        /// <summary>The uniform cubic B-spline's weights of four texels in a row, t from the second to the third.</summary>
        private static void Weights(double t, out double w0, out double w1, out double w2, out double w3)
        {
            double s = 1 - t;
            w0 = s * s * s / 6; w3 = t * t * t / 6;
            w1 = (4 - 6 * t * t + 3 * t * t * t) / 6; w2 = (4 - 6 * s * s + 3 * s * s * s) / 6;
        }

        /// <summary>Lowest and highest of both values over a cone of directions (whole map when the cone is wide).</summary>
        public void Range(Double3 axis, double angle, out double alo, out double ahi, out double blo, out double bhi)
        {
            alo = ALo; ahi = AHi; blo = BLo; bhi = BHi;
            if (!(angle < 0.3)) return;
            // every face the cone may reach, each by its own texel rectangle (a cone over a face's edge reads both faces)
            double a0 = double.MaxValue, a1 = double.MinValue, b0 = a0, b1 = a1;
            double[] c = { axis.X, axis.Y, axis.Z };
            for (int f = 0; f < 6; f++)
            {
                int k = f >> 1;
                double dm = (f & 1) == 0 ? c[k] : -c[k];
                // a direction of the cone that falls on face f has that component at least cos(45 deg) * ... > 0.577 - angle
                if (dm < 0.577 - angle - 0.01) continue;
                double u = c[(k + 1) % 3], v = c[(k + 2) % 3];
                double fu = (Math.Atan(u / dm) * (4 / Math.PI) + 1) * 0.5 * N, fv = (Math.Atan(v / dm) * (4 / Math.PI) + 1) * 0.5 * N;
                // along an arc of the cone a face coordinate moves at most 1 / sqrt(1 - w^2) times as fast as the angle, w the
                // largest other component the arc reaches (on the face that is at most sqrt 2)
                double w = Math.Max(Math.Abs(u), Math.Abs(v)) + angle, g = 1 - w * w;
                if (!(g > 0.05)) { a0 = double.MaxValue; break; }
                double rad = angle * N * 2 / Math.PI * Math.Max(1.4143, 1 / Math.Sqrt(g)) + 1;
                int i0 = Math.Max(0, (int)Math.Floor(fu - rad)), i1 = Math.Min(N, (int)Math.Ceiling(fu + rad));
                int j0 = Math.Max(0, (int)Math.Floor(fv - rad)), j1 = Math.Min(N, (int)Math.Ceiling(fv + rad));
                if (i0 > i1 || j0 > j1) continue;
                Rect(f, i0, i1, j0, j1, ref a0, ref a1, ref b0, ref b1);
            }
            if (!(a0 <= a1)) { alo = ALo; ahi = AHi; blo = BLo; bhi = BHi; return; }
            // float rounding of the stored values: a hair of slack
            alo = a0 + _offset - 0.05; ahi = a1 + _offset + 0.05; blo = b0 + _offset - 0.05; bhi = b1 + _offset + 0.05;
        }

        private void Rect(int f, int i0, int i1, int j0, int j1, ref double a0, ref double a1, ref double b0, ref double b1)
        {
            if (Math.Max(i1 - i0, j1 - j0) <= 24)
            {
                // a small rectangle: the vertices themselves and one either side (the spline stays within them), far tighter than a pyramid cell
                int m = N + 3;
                float[] A = _a[f], B = _b[f];
                for (int j = j0; j <= j1 + 2; j++)
                    for (int i = i0, q = j * m + i0; i <= i1 + 2; i++, q++)
                    {
                        float va = A[q], vb = B[q];
                        if (va < a0) a0 = va; if (va > a1) a1 = va; if (vb < b0) b0 = vb; if (vb > b1) b1 = vb;
                    }
                return;
            }
            int k = 0, size = Base;
            while (Math.Max(i1 - i0, j1 - j0) > 2 * size && k < _mip[f].Length - 1) { k++; size *= 2; }
            int cells = N / size;
            int ci0 = Math.Min(cells - 1, i0 / size), ci1 = Math.Min(cells - 1, Math.Max(i0, i1 - 1) / size);
            int cj0 = Math.Min(cells - 1, j0 / size), cj1 = Math.Min(cells - 1, Math.Max(j0, j1 - 1) / size);
            float[] c = _mip[f][k];
            for (int cj = cj0; cj <= cj1; cj++)
                for (int ci = ci0; ci <= ci1; ci++)
                {
                    int q = (cj * cells + ci) * 4;
                    a0 = Math.Min(a0, c[q]); a1 = Math.Max(a1, c[q + 1]); b0 = Math.Min(b0, c[q + 2]); b1 = Math.Max(b1, c[q + 3]);
                }
        }
    }

    public sealed class ShellOperation : SourceOperation
    {
        private const int Lat = 16, Lon = 32;
        private readonly double _top, _bottom, _crust, _ceilAmp, _floorAmp, _noiseAt, _ceilAlt, _floorAlt, _bodyRadius;
        private readonly bool _absolute;
        private readonly NoiseLayers _ceil, _floor;
        private readonly Func<Double3, double> _height;
        private readonly double _min, _max;
        private readonly Lazy<DirectionMap> _map;

        public ShellOperation(OperationArgs args) : base(args, CombineMode.Subtract)
        {
            // absolute mode: ceiling and floor at altitudes over the body's radius instead of depths under the ground
            _ceilAlt = args.Length("ceilingAltitude", double.NaN);
            _floorAlt = args.Length("floorAltitude", double.NaN);
            _absolute = !double.IsNaN(_ceilAlt) || !double.IsNaN(_floorAlt);
            if (_absolute)
            {
                if (double.IsNaN(_ceilAlt) || double.IsNaN(_floorAlt)) throw args.Error("ceilingAltitude and floorAltitude go together");
                if (!(_floorAlt < _ceilAlt)) throw args.Error("floorAltitude must be under ceilingAltitude");
                if (!(args.Radius + _floorAlt > 0)) throw args.Error("floorAltitude is under the centre");
                _bodyRadius = args.Radius;
            }
            else
            {
                _top = args.Length("top", null);
                _bottom = args.Length("bottom", null);
                if (!(_top >= 0)) throw args.Error("top can't be negative");
                if (!(_bottom > _top)) throw args.Error("bottom must be deeper than top");
            }
            _ceilAmp = args.Length("amplitude", 0);
            _floorAmp = args.Length("floorAmplitude", _ceilAmp);
            if (!(_ceilAmp >= 0) || !(_floorAmp >= 0)) throw args.Error("amplitudes can't be negative");
            _crust = _absolute ? 0 : args.Length("crust", Math.Min(1000, _top * 0.5)); // a shallow ceiling keeps room for its bumps
            if (!(_crust >= 0)) throw args.Error("crust can't be negative");
            // one noise setting, two fields with their own random numbers: ceiling and floor never match
            _ceil = new NoiseLayers(args, "shell", 1, 2, out NoiseLayers[] all);
            _floor = all[1];
            _noiseAt = args.Radius;
            DensityOperation[] before = args.OperationsBefore();
            if (before.Length > 0 && before[0] is PlanetHeightOperation ph)
            {
                PlanetHeight h = ph.Height;
                _height = h.Height; _min = h.Min; _max = h.Max;
            }
            else if (before.Length > 0 && before[0] is Pqs.PlanetOperation po)
            {
                Pqs.PqsStack st = po.Stack;
                _height = st.Height; _min = st.Min; _max = st.Max;
            }
            else
            {
                // no height per direction to ask: a latitude / longitude table of the surface, read bilinearly
                var table = new double[(Lat + 1) * (Lon + 1)];
                double min = double.MaxValue, max = 0;
                for (int a = 0; a <= Lat; a++)
                    for (int o = 0; o <= Lon; o++)
                    {
                        double v = o == Lon ? table[a * (Lon + 1)] : args.SurfaceDistance(Dir(a * Math.PI / Lat - Math.PI / 2, o * 2 * Math.PI / Lon));
                        table[a * (Lon + 1) + o] = v;
                        min = Math.Min(min, v); max = Math.Max(max, v);
                    }
                _min = min; _max = max;
                _height = d =>
                {
                    Double3 u = d.Normalized;
                    double fa = (Math.Asin(Math.Max(-1, Math.Min(1, u.Y))) + Math.PI / 2) / Math.PI * Lat;
                    double fo = (Math.Atan2(u.Z, u.X) + Math.PI) / (2 * Math.PI) * Lon;
                    int a0 = Math.Min(Lat - 1, Math.Max(0, (int)fa)), o0 = Math.Min(Lon - 1, Math.Max(0, (int)fo));
                    double ta = Math.Min(1, Math.Max(0, fa - a0)), to = Math.Min(1, Math.Max(0, fo - o0));
                    double v0 = table[a0 * (Lon + 1) + o0] * (1 - to) + table[a0 * (Lon + 1) + o0 + 1] * to;
                    double v1 = table[(a0 + 1) * (Lon + 1) + o0] * (1 - to) + table[(a0 + 1) * (Lon + 1) + o0 + 1] * to;
                    return v0 * (1 - ta) + v1 * ta;
                };
            }
            // texels a 16th of the bumps' wavelength apart, at most 1024 per cube face side (about 50 MB)
            double arc = Math.PI / 2 * Math.Max(1, _max);
            int n = 8;
            while (n < MaxSide && arc / n > 1 / (16 * _ceil.Frequency)) n *= 2;
            _map = new Lazy<DirectionMap>(() => new DirectionMap(n, _min, d => { Exact(d, out double c, out double f); return (c, f); }), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
        }
        private const int MaxSide = 1024;

        private static Double3 Dir(double lat, double lon) =>
            new Double3(-Math.Cos(lat) * Math.Cos(lon), Math.Sin(lat), -Math.Cos(lat) * Math.Sin(lon));

        public override bool CanBeFirst => false;

        /// <summary>Value at the centre, where no direction is defined.</summary>
        public double CentreValue => -_min;

        /// <summary>The baked map of ceiling and floor radii (built on first use; ask early to bake it ahead of meshing).</summary>
        public DirectionMap Map => _map.Value;

        private void Exact(Double3 u, out double ceiling, out double floor)
        {
            Double3 q = u * _noiseAt;
            if (_absolute)
            {
                // the ceiling's bumps only go down from ceilingAltitude, so the thinnest crust is exactly what it says
                double v = Math.Max(-1, Math.Min(1, _ceil.Value(q)));
                ceiling = _bodyRadius + _ceilAlt - _ceilAmp * (1 + v) * 0.5;
                floor = Math.Min(_bodyRadius + _floorAlt + _floorAmp * _floor.Value(q), ceiling);
                return;
            }
            double s = _height(u);
            ceiling = Math.Min(s - _top + _ceilAmp * _ceil.Value(q), s - _crust);
            floor = Math.Min(s - _bottom + _floorAmp * _floor.Value(q), ceiling);
        }

        /// <summary>Ceiling and floor distances from the centre along a direction, as every detail level reads them.</summary>
        public double Surfaces(Double3 dir, out double ceiling, out double floor)
        {
            Map.At(dir.Normalized, out ceiling, out floor);
            floor = Math.Min(floor, ceiling);
            return ceiling;
        }

        protected override void EvaluateBlock(SampleBlock b, Double3 center, double radius, double[] result)
        {
            IShellKernel k = Kernels.Shell;
            if (k != null && b.Count >= Kernels.MinBlock) k.Evaluate(Map, Place, -_min, b.X, b.Y, b.Z, b.Count, result);
            else base.EvaluateBlock(b, center, radius, result);
        }

        protected override double Evaluate(Double3 p)
        {
            double r = p.Length;
            if (!(r > 0)) return -_min;
            Map.At(p * (1 / r), out double c, out double f);
            return Math.Min(c - r, r - Math.Min(f, c));
        }

        protected override Interval EvaluateBound(Double3 c, double r)
        {
            double l = c.Length;
            DirectionMap m = Map;
            // wholly above every ceiling (the crust over a subsurface ocean, where digs near the surface are): the map's own
            // extremes bound it without scanning its texels, which every chunk check near a dig asked millions of times
            if (l - r > m.AHi) return new Interval(Math.Min(m.ALo - (l + r), l - r - Math.Min(m.BHi, m.AHi)), m.AHi - (l - r));
            double cLo = m.ALo, cHi = m.AHi, fLo = m.BLo, fHi = m.BHi;
            if (l - r > _min * 0.25) m.Range(c * (1 / l), Math.Asin(Math.Min(1, r / l)), out cLo, out cHi, out fLo, out fHi);
            fLo = Math.Min(fLo, cLo); fHi = Math.Min(fHi, cHi);
            double near = Math.Max(0, l - r), far = l + r;
            return new Interval(Math.Min(cLo - far, near - fHi), Math.Min(cHi - near, far - fLo));
        }
    }
}
