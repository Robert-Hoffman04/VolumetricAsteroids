using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core.Pqs
{
    /// <summary>
    /// A body's terrain: its PQS mods, ported, in the order PQS runs them. Height and vertex attributes for any direction, on
    /// any thread, by the same arithmetic as the game; and bounds of the height over a cone of directions.
    /// </summary>
    public sealed class PqsStack
    {
        public const int Channels = 8;
        private static int _nextId;
        private readonly int _id = System.Threading.Interlocked.Increment(ref _nextId);
        private readonly PqsMod[] _mods;
        private readonly PqsMod[] _heightMods, _paintMods, _heightOnly;
        private readonly int _slots;
        public PqsSphere Sphere { get; }
        public IReadOnlyList<PqsMod> Mods => _mods;
        public double Min { get; }
        public double Max { get; }
        /// <summary>When positive, <see cref="Height"/> and <see cref="Densities"/> bilinearly interpolate heights sampled on stock
        /// KSP's cube-face PQS vertex grid (N = 14 * 2^maxLevel intervals per cube face), so unmodified terrain matches stock KSP's
        /// exact mesh smoothness without exposing sub-quad-spacing noise/decal bumps.</summary>
        public int StockGridCells { get; set; }

        [ThreadStatic] private static PqsVertex _vertex;
        [ThreadStatic] private static StockCache _stockCache;

        private sealed class StockCache
        {
            public const int Mask = 4095;
            public int StackId, Cells;
            public readonly ulong[] Keys = new ulong[Mask + 1];
            public readonly double[] Vals = new double[Mask + 1];
        }

        public PqsStack(PqsSphere sphere, IList<PqsMod> mods)
        {
            Sphere = sphere ?? throw new ArgumentNullException(nameof(sphere));
            _mods = new PqsMod[mods.Count];
            int slot = 0;
            var h = new List<PqsMod>(); var p = new List<PqsMod>(); var only = new List<PqsMod>();
            for (int i = 0; i < mods.Count; i++)
            {
                PqsMod m = mods[i];
                _mods[i] = m; m.Slot = slot; slot += m.SlotCount;
                // a mod with slots keeps what its height pass found for its colour pass, so it always runs in both
                if (m.ChangesHeight || m.SlotCount > 0) h.Add(m);
                if (m.ChangesHeight) only.Add(m);
                if (m.Paints) p.Add(m);
            }
            _heightMods = h.ToArray(); _heightOnly = only.ToArray(); _paintMods = p.ToArray(); _slots = slot;
            Interval all = Bound(new PqsCone(new Double3(0, 1, 0), Math.PI));
            // the whole body as cones covering the cube's faces (each cell of a face is a convex patch of directions, inside the
            // cap out to its farthest corner): the hull of their bounds, never wider than the one bound of everything
            double lo = double.MaxValue, hi = double.MinValue;
            const int N = 24;
            for (int f = 0; f < 6; f++)
                for (int i = 0; i < N; i++)
                    for (int j = 0; j < N; j++)
                    {
                        Double3 Dir(double a, double b) { double x = -1 + 2 * a / N, y = -1 + 2 * b / N; Double3 v = f / 2 == 0 ? new Double3(1, x, y) : f / 2 == 1 ? new Double3(x, 1, y) : new Double3(x, y, 1); return (f % 2 == 0 ? v : v * -1).Normalized; }
                        Double3 c = Dir(i + 0.5, j + 0.5);
                        double ang = 0;
                        for (int k = 0; k < 4; k++) ang = Math.Max(ang, Math.Acos(Math.Max(-1, Math.Min(1, Double3.Dot(c, Dir(i + k % 2, j + k / 2))))));
                        Interval b = Bound(new PqsCone(c, ang * 1.000001 + 1e-9));
                        lo = Math.Min(lo, b.Lo); hi = Math.Max(hi, b.Hi);
                    }
            Min = Math.Max(all.Lo, lo); Max = Math.Min(all.Hi, hi);
        }

        private PqsVertex Vertex()
        {
            PqsVertex v = _vertex ?? (_vertex = new PqsVertex());
            if (v.Slots.Length < _slots) v.Slots = new double[_slots];
            return v;
        }

        private void Start(PqsVertex v, Double3 d)
        {
            // Vector3d.normalized: each component over the length
            double l = Math.Sqrt(d.X * d.X + d.Y * d.Y + d.Z * d.Z);
            v.Dir = l > 0.0 ? new Double3(d.X / l, d.Y / l, d.Z / l) : d;
            v.Height = Sphere.Radius;
            v.R = v.G = v.B = v.A = 1f;
            v.U3 = v.V3 = v.U4 = v.V4 = 0;
            v.AllowScatter = false;
            if (Sphere.MapCoords) MapCoords(v);
        }

        /// <summary>PQS.BuildVertexMapCoords.</summary>
        public static void MapCoords(PqsVertex v)
        {
            double lat = Math.Asin(v.Dir.Y);
            if (double.IsNaN(lat)) lat = Math.PI / 2.0;
            double x = v.Dir.X, z = v.Dir.Z, m = Math.Sqrt(x * x + z * z);
            double nx = 0, ny = 0, nz = 0;
            if (m > 0.0) { nx = x / m; ny = 0.0 / m; nz = z / m; }
            double nm = Math.Sqrt(nx * nx + ny * ny + nz * nz);
            double lon;
            if (nm > 0.0) lon = !(nz < 0.0) ? Math.Asin(nx / nm) : Math.PI - Math.Asin(nx / nm);
            else lon = 0.0;
            v.Lat = lat; v.Lon = lon;
            v.V = lat / Math.PI + 0.5;
            v.U = lon / Math.PI * 0.5;
        }

        /// <summary>Exact continuous PQS mod stack height along a direction (without stock-grid interpolation).</summary>
        public double RawHeight(Double3 d)
        {
            PqsVertex v = Vertex();
            Start(v, d);
            for (int i = 0; i < _heightOnly.Length; i++) _heightOnly[i].HeightOnly(v);
            return v.Height;
        }

        private double StockCorner(StockCache cache, PqsVertex v, int face, int ix, int iy, int n)
        {
            ulong key = ((ulong)(uint)(face + 1) << 48) | ((ulong)(uint)ix << 24) | (ulong)(uint)iy;
            int slot = (int)((key * 0x9E3779B97F4A7C15UL) >> 52) & StockCache.Mask;
            if (cache.Keys[slot] == key) return cache.Vals[slot];
            double cu = -1.0 + 2.0 * ix / n, cv = -1.0 + 2.0 * iy / n;
            Double3 dir;
            switch (face)
            {
                case 0: dir = new Double3(1.0, cu, cv); break;
                case 1: dir = new Double3(-1.0, cu, cv); break;
                case 2: dir = new Double3(cu, 1.0, cv); break;
                case 3: dir = new Double3(cu, -1.0, cv); break;
                case 4: dir = new Double3(cu, cv, 1.0); break;
                default: dir = new Double3(cu, cv, -1.0); break;
            }
            double h;
            IPqsHeightKernel fast = Fast();
            if (fast != null) h = fast.Height(dir);
            else
            {
                Start(v, dir);
                PqsMod[] mods = _heightOnly;
                for (int i = 0; i < mods.Length; i++) mods[i].HeightOnly(v);
                h = v.Height;
            }
            cache.Keys[slot] = key;
            cache.Vals[slot] = h;
            return h;
        }

        private StockCache GetStockCache(int n)
        {
            StockCache c = _stockCache ?? (_stockCache = new StockCache());
            if (c.StackId != _id || c.Cells != n)
            {
                Array.Clear(c.Keys, 0, c.Keys.Length);
                c.StackId = _id;
                c.Cells = n;
            }
            return c;
        }

        private double StockGridHeight(StockCache cache, PqsVertex v, double x, double y, double z, int n)
        {
            double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z);
            int face;
            double u, w;
            if (ax >= ay && ax >= az)
            {
                if (ax == 0.0) return Sphere.Radius;
                face = x >= 0.0 ? 0 : 1;
                u = y / ax; w = z / ax;
            }
            else if (ay >= az)
            {
                face = y >= 0.0 ? 2 : 3;
                u = x / ay; w = z / ay;
            }
            else
            {
                face = z >= 0.0 ? 4 : 5;
                u = x / az; w = y / az;
            }
            double gx = (u + 1.0) * 0.5 * n;
            double gy = (w + 1.0) * 0.5 * n;
            if (gx < 0.0) gx = 0.0; else if (gx > n) gx = n;
            if (gy < 0.0) gy = 0.0; else if (gy > n) gy = n;
            int ix = (int)gx; if (ix >= n) ix = n - 1;
            int iy = (int)gy; if (iy >= n) iy = n - 1;
            double fx = gx - ix, fy = gy - iy;
            double h00 = StockCorner(cache, v, face, ix, iy, n);
            double h10 = StockCorner(cache, v, face, ix + 1, iy, n);
            double h01 = StockCorner(cache, v, face, ix, iy + 1, n);
            double h11 = StockCorner(cache, v, face, ix + 1, iy + 1, n);
            double h0 = h00 + (h10 - h00) * fx;
            double h1 = h01 + (h11 - h01) * fx;
            return h0 + (h1 - h0) * fy;
        }

        /// <summary>Surface distance from the centre along a direction (need not be unit).</summary>
        public double Height(Double3 d)
        {
            long t0 = Profile.Now();
            try { return HeightUntimed(d); } finally { Profile.Add(Profile.Height, t0); }
        }

        private double HeightUntimed(Double3 d)
        {
            PqsVertex v = Vertex();
            int n = StockGridCells;
            if (n > 0) return StockGridHeight(GetStockCache(n), v, d.X, d.Y, d.Z, n);
            IPqsHeightKernel k = Fast();
            if (k != null) return k.Height(d);
            Start(v, d);
            // mods that only paint (or keep what they found for painting) cannot change a later mod's height
            for (int i = 0; i < _heightOnly.Length; i++) _heightOnly[i].HeightOnly(v);
            return v.Height;
        }

        /// <summary>For a block of points: rock density height - distance, kept where it is above what the block has. One vertex
        /// for all of them (the thread-static lookup is not free under Mono).</summary>
        public void Densities(SampleBlock b)
        {
            long t0 = Profile.Now();
            try { DensitiesUntimed(b); } finally { Profile.Add(Profile.Densities, t0, b.Count); }
        }

        private void DensitiesUntimed(SampleBlock b)
        {
            PqsVertex v = Vertex();
            int n = StockGridCells;
            if (n > 0)
            {
                StockCache cache = GetStockCache(n);
                for (int i = 0; i < b.Count; i++)
                {
                    double x = b.X[i], y = b.Y[i], z = b.Z[i];
                    double s = StockGridHeight(cache, v, x, y, z, n) - Math.Sqrt(x * x + y * y + z * z);
                    if (s > b.D[i]) b.D[i] = s;
                }
                return;
            }
            PqsMod[] mods = _heightOnly;
            IPqsHeightKernel fast = Fast();
            if (fast != null)
            {
                for (int i = 0; i < b.Count; i++)
                {
                    double x = b.X[i], y = b.Y[i], z = b.Z[i];
                    double s = fast.Height(new Double3(x, y, z)) - Math.Sqrt(x * x + y * y + z * z);
                    if (s > b.D[i]) b.D[i] = s;
                }
                return;
            }
            for (int i = 0; i < b.Count; i++)
            {
                double x = b.X[i], y = b.Y[i], z = b.Z[i];
                Start(v, new Double3(x, y, z));
                for (int k = 0; k < mods.Length; k++) mods[k].HeightOnly(v);
                double s = v.Height - Math.Sqrt(x * x + y * y + z * z);
                if (s > b.D[i]) b.D[i] = s;
            }
        }

        /// <summary>The height pass as flat data (<see cref="PqsStackPlan"/>), or null when a height mod has none.</summary>
        public PqsStackPlan Plan()
        {
            var ops = new PqsOpPlan[_heightOnly.Length];
            for (int i = 0; i < ops.Length; i++) if ((ops[i] = _heightOnly[i].Plan()) == null) return null;
            return new PqsStackPlan { Radius = Sphere.Radius, MapCoords = Sphere.MapCoords, Ops = ops };
        }

        private readonly object _fastLock = new object();
        private IPqsHeightKernel _fast;
        private IPqsKernelCompiler _fastFrom;

        /// <summary>The installed kernel for this stack, compiled on first use once one is installed; null means managed.</summary>
        public IPqsHeightKernel Fast()
        {
            IPqsKernelCompiler c = Kernels.Pqs;
            if (c == null) return null;
            if (ReferenceEquals(c, _fastFrom)) return _fast;
            lock (_fastLock)
            {
                if (!ReferenceEquals(c, _fastFrom))
                {
                    PqsStackPlan plan = Plan();
                    _fast = plan != null ? c.Compile(plan) : null;
                    _fastFrom = c;
                }
                return _fast;
            }
        }

        /// <summary>Per height mod, for profiling: the mods that change height, in order.</summary>
        public IReadOnlyList<PqsMod> HeightMods => _heightOnly;
        public PqsVertex NewVertex() { var v = new PqsVertex(); v.Slots = new double[_slots]; return v; }
        public void Begin(PqsVertex v, Double3 d) => Start(v, d);

        /// <summary>Height and the vertex attributes: colour RGBA, then u3, v3, u4, v4.</summary>
        public double Sample(Double3 d, float[] into)
        {
            PqsVertex v = Vertex();
            Start(v, d);
            for (int i = 0; i < _heightMods.Length; i++) _heightMods[i].Height(v);
            for (int i = 0; i < _paintMods.Length; i++) _paintMods[i].Paint(v);
            into[0] = v.R; into[1] = v.G; into[2] = v.B; into[3] = v.A;
            into[4] = (float)v.U3; into[5] = (float)v.V3; into[6] = (float)v.U4; into[7] = (float)v.V4;
            return v.Height;
        }

        /// <summary>For tests: the colour after each painting mod, by name.</summary>
        public List<string> PaintSteps(Double3 d)
        {
            var r = new List<string>();
            PqsVertex v = Vertex();
            Start(v, d);
            for (int i = 0; i < _heightMods.Length; i++) _heightMods[i].Height(v);
            r.Add("start " + v.R + " " + v.G + " " + v.B + " " + v.A);
            for (int i = 0; i < _paintMods.Length; i++) { _paintMods[i].Paint(v); r.Add(_paintMods[i].Name + " " + v.R + " " + v.G + " " + v.B + " " + v.A); }
            r.Add("slots " + string.Join(" ", Array.ConvertAll(v.Slots, x => x.ToString("G6"))));
            return r;
        }

        /// <summary>Lowest and highest height over a cone of directions.</summary>
        // the last cones asked on this thread: a planet with a volume stage asks the stack for the same cone
        // more than once per box (volume stage, ground, undug ground)
        private sealed class ConeCache { public readonly PqsStack[] S = new PqsStack[4]; public readonly PqsCone[] C = new PqsCone[4]; public readonly Interval[] H = new Interval[4]; public int N; }
        [ThreadStatic] private static ConeCache _cones;
        public Interval Bound(PqsCone c)
        {
            ConeCache m = _cones ?? (_cones = new ConeCache());
            for (int i = 0; i < 4; i++)
                if (ReferenceEquals(m.S[i], this) && m.C[i].Angle == c.Angle && m.C[i].Dir.X == c.Dir.X && m.C[i].Dir.Y == c.Dir.Y && m.C[i].Dir.Z == c.Dir.Z) return m.H[i];
            Interval h = Bound0(c);
            int k = m.N++ & 3; m.S[k] = this; m.C[k] = c; m.H[k] = h;
            return h;
        }
        private Interval Bound0(PqsCone c)
        {
            int n = StockGridCells;
            if (n > 0) c = new PqsCone(c.Dir, Math.Min(Math.PI, c.Angle + 2.83 / n));
            var h = new Interval(Sphere.Radius, Sphere.Radius);
            for (int i = 0; i < _mods.Length; i++) if (_mods[i].ChangesHeight) h = _mods[i].Bound(c, h);
            return h;
        }
    }

    /// <summary>
    /// For <see cref="DensityField.Near"/>: the density within a ball from the stack's own proven cone bounds, refined. The
    /// ball's cone of directions is split (in the tangent plane at its axis, where every square is a convex patch of
    /// directions) into smaller cones while a piece cannot be told to lie wholly above or below the surface; each piece pairs
    /// the heights over it with the distances from the centre that the ball reaches along it. Nothing is assumed about slopes:
    /// every piece's heights come from <see cref="PqsStack.Bound"/>.
    /// </summary>
    public static class PlanetNear
    {
        /// <summary>Most halvings of the cone's square (4^n pieces at most, few in practice).</summary>
        public const int Depth = 5;
        /// <summary>Most cone bounds one call takes. Past it the ball is answered with its single-cone bound, which straddles the
        /// surface band (else no refinement was needed): "may have surface", never a wrong "empty". Keeps a body whose bounds
        /// are loose (every piece straddles down to the last depth, 4^5 pieces) from costing thousands of cone bounds a call.</summary>
        public static int MaxCones = 96;
        /// <summary>For tests: on this thread, stop refining (answer "may have surface") once Stopwatch.GetTimestamp passes this. 0: none.</summary>
        [ThreadStatic] public static long Deadline;

        public static Func<Double3, double, Interval> For(PqsStack stack, double band = 0) => (c, r) => Bound(stack.Bound, stack.Min, c, r, band);
        /// <summary>The same over a recipe's height stage.</summary>
        public static Func<Double3, double, Interval> For(PlanetHeight height, double band = 0) => (c, r) => Bound(height.Bound, height.Min, c, r, band);

        /// <summary>Statistics (approximate under threads): cone bounds taken.</summary>
        public static long Cones;

        /// <summary>The density over the ball. Decides only whether it may straddle [-band, band] (the surface test): an
        /// enclosure in all cases, the hull of the pieces when no piece straddles, else the ball's single-cone bound.</summary>
        public static Interval Bound(PqsStack stack, Double3 c, double r, double band) => Bound(stack.Bound, stack.Min, c, r, band);

        public static Interval Bound(Func<PqsCone, Interval> cones, double min, Double3 c, double r, double band)
        {
            double l = c.Length;
            var all = new Interval(double.NegativeInfinity, double.PositiveInfinity);
            if (!(l - r > min * 0.5)) return all;
            double sinA = Math.Min(1, r / l), A = Math.Asin(sinA);
            Double3 ax = c * (1 / l);
            Interval h = cones(new PqsCone(ax, A)); Cones++;
            var whole = new Interval(h.Lo - (l + r), h.Hi - (l - r));
            if (!(whole.Lo <= band && whole.Hi >= -band) || A > 1.0) return whole;
            Double3 e1 = Double3.Cross(ax, Math.Abs(ax.X) < 0.6 ? new Double3(1, 0, 0) : new Double3(0, 1, 0)).Normalized, e2 = Double3.Cross(ax, e1);
            double t = Math.Tan(A) * 1.000001 + 1e-12;
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            bool straddle = false;
            int budget = MaxCones;
            for (int q = 0; q < 4 && !straddle; q++)
                Piece(cones, ax, e1, e2, l, r, band, q % 2 == 0 ? -t : 0, q % 2 == 0 ? 0 : t, q / 2 == 0 ? -t : 0, q / 2 == 0 ? 0 : t, 1, ref lo, ref hi, ref straddle, ref budget);
            if (straddle || lo > hi) return whole;
            return new Interval(Math.Max(lo, whole.Lo), Math.Min(hi, whole.Hi));
        }

        private static void Piece(Func<PqsCone, Interval> cones, Double3 ax, Double3 e1, Double3 e2, double l, double r, double band,
            double x0, double x1, double y0, double y1, int depth, ref double lo, ref double hi, ref bool straddle, ref int budget)
        {
            if (--budget < 0 || Deadline != 0 && System.Diagnostics.Stopwatch.GetTimestamp() > Deadline) { straddle = true; return; }
            // nearest point of the square to the axis (the plane's origin): its angle is the least of the piece
            double nx = Math.Max(x0, Math.Min(0, x1)), ny = Math.Max(y0, Math.Min(0, y1));
            double tmin = Math.Sqrt(nx * nx + ny * ny), sinT = tmin / Math.Sqrt(1 + tmin * tmin), cosT = 1 / Math.Sqrt(1 + tmin * tmin);
            double ls = l * sinT;
            if (ls >= r) return; // no ray of the piece meets the ball
            double chord = Math.Sqrt(r * r - ls * ls);
            // along a ray at angle T from the axis the ball spans l cos T -+ sqrt(r^2 - l^2 sin^2 T): its widest at the least T
            double dmin = l * cosT - chord, dmax = l * cosT + chord;
            // the piece as a cone: around its centre's direction, out to its farthest corner (the gnomonic image of a cap is convex)
            double mx = (x0 + x1) * 0.5, my = (y0 + y1) * 0.5;
            Double3 d = (ax + e1 * mx + e2 * my).Normalized;
            double ang = 0;
            for (int k = 0; k < 4; k++)
            {
                Double3 corner = (ax + e1 * (k % 2 == 0 ? x0 : x1) + e2 * (k / 2 == 0 ? y0 : y1)).Normalized;
                ang = Math.Max(ang, Math.Acos(Math.Max(-1, Math.Min(1, Double3.Dot(d, corner)))));
            }
            ang = ang * 1.000001 + 1e-12;
            Interval h = cones(new PqsCone(d, ang)); Cones++;
            double a = h.Lo - Math.Max(0, dmax), b = h.Hi - Math.Max(0, dmin);
            if (!(a <= band && b >= -band))
            {
                if (a < lo) lo = a;
                if (b > hi) hi = b;
                return;
            }
            if (depth >= Depth) { straddle = true; return; }
            for (int q = 0; q < 4 && !straddle; q++)
                Piece(cones, ax, e1, e2, l, r, band, q % 2 == 0 ? x0 : mx, q % 2 == 0 ? mx : x1, q / 2 == 0 ? y0 : my, q / 2 == 0 ? my : y1, depth + 1, ref lo, ref hi, ref straddle, ref budget);
        }
    }

    /// <summary>Rock below a planet's surface: density = height(direction) - distance from the centre.</summary>
    public sealed class PlanetOperation : DensityOperation
    {
        private readonly PqsStack _stack;
        public PlanetOperation(PqsStack stack) { _stack = stack; }
        public PqsStack Stack => _stack;

        // Rock this deep under the ground reads exactly this deep: a pure function of the position. A sample this deep under the
        // lowest ground in its block's cone (the rock over and under a subsurface ocean's gap) takes it without paying a height.
        // What is cut later (a shell, tunnels) only lowers values, so everything within this distance of the final surface is
        // exact. Before, such a sample read its block's lowest ground instead, which differs between neighbouring nodes and
        // levels: coarse levels interpolate their vertices from those values, so shared border vertices split into cracks.
        public const double Deep = 64;
        [ThreadStatic] private static SampleBlock _part;
        [ThreadStatic] private static int[] _idx;

        public override void Apply(SampleBlock b)
        {
            double l = b.Center.Length, r = b.Radius;
            if (l + r <= _stack.Min - Deep)
            {
                // the whole block this deep under the lowest ground anywhere: every sample reads Deep, no bound needed
                for (int i = 0; i < b.Count; i++) if (Deep > b.D[i]) b.D[i] = Deep;
                return;
            }
            if (b.Count < 8 || !(l - r > _stack.Min * 0.25) || !(l - r < _stack.Max - Deep)) { Exact(b); return; }
            double lo = _stack.Bound(new PqsCone(b.Center * (1 / l), Math.Asin(Math.Min(1, r / l)))).Lo;
            if (_idx == null || _idx.Length < b.Count) _idx = new int[b.Count];
            int need = 0;
            for (int i = 0; i < b.Count; i++)
            {
                double x = b.X[i], y = b.Y[i], z = b.Z[i];
                double s = lo - Math.Sqrt(x * x + y * y + z * z);
                if (s >= Deep) { if (Deep > b.D[i]) b.D[i] = Deep; }
                else _idx[need++] = i;
            }
            if (need == 0) return;
            if (need == b.Count) { Exact(b); return; }
            SampleBlock part = _part ?? new SampleBlock();
            _part = null; // taken while in use
            part.SetPoints(need, b.Center, b.Radius);
            for (int k = 0; k < need; k++) { int i = _idx[k]; part.X[k] = b.X[i]; part.Y[k] = b.Y[i]; part.Z[k] = b.Z[i]; part.D[k] = b.D[i]; }
            Exact(part);
            for (int k = 0; k < need; k++) b.D[_idx[k]] = part.D[k];
            _part = part;
        }

        private void Exact(SampleBlock b)
        {
            _stack.Densities(b);
            for (int i = 0; i < b.Count; i++) if (b.D[i] > Deep) b.D[i] = Deep;
        }

        public override Interval Bound(Interval incoming, Double3 c, double r)
        {
            double l = c.Length;
            Interval s;
            // a ball this deep under the lowest ground anywhere reads Deep throughout: the cone bound would only be clamped to it
            if (l + r <= _stack.Min - Deep) s = new Interval(Deep, Deep);
            else if (!(l - r > _stack.Min * 0.25)) s = new Interval(_stack.Min - (l + r), _stack.Max - Math.Max(0, l - r));
            else
            {
                Interval h = _stack.Bound(new PqsCone(c * (1 / l), Math.Asin(Math.Min(1, r / l))));
                s = new Interval(h.Lo - (l + r), h.Hi - (l - r));
            }
            s = new Interval(Math.Min(s.Lo, Deep), Math.Min(s.Hi, Deep));
            return Combine.Apply(CombineMode.Union, incoming, s, 0);
        }
    }
}
