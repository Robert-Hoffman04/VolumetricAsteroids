using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Height per direction, as a cube map whose edge samples are shared between faces. Fixed cost whatever the asteroid's
    /// size. Baked from a mesh that surrounds the origin, such as stock's asteroid.
    /// </summary>
    public sealed class HeightField
    {
        // Heights are whole steps of 1/1024 m, stored as steps above the lowest one, so precision doesn't depend on the size.
        // A step count times 1/1024 is exact in a double, the value the earlier float field held for heights below 16 km.
        private const double Step = 1.0 / 1024;
        private const int Tile = 8; // cells along a tile's edge, for local bounds
        private readonly int _n; // cells along a face edge; n+1 samples
        private readonly long _base;
        private readonly int[] _h;
        private int _tiles; // along a face edge
        private double[] _tileMin, _tileMax, _tileSlope;

        public double Min { get; private set; }
        public double Max { get; private set; }
        /// <summary>Largest height change per radian between neighbouring samples, with a margin.</summary>
        public double MaxSlope { get; private set; }

        public HeightField(int cellsPerFace, Func<Double3, double> height)
        {
            _n = cellsPerFace;
            var steps = new double[6 * (_n + 1) * (_n + 1)];
            for (int f = 0, p = 0; f < 6; f++)
                for (int v = 0; v <= _n; v++)
                    for (int u = 0; u <= _n; u++)
                        steps[p++] = Round(height(Direction(f, u, v)));
            _h = Relative(steps, out _base);
            Measure();
        }

        private HeightField(int n, double[] steps) { _n = n; _h = Relative(steps, out _base); Measure(); }

        // Rounding keeps tiny differences between the engines' meshes out of the field. In steps.
        private static double Round(double h) => Math.Floor(h * 1024 + 0.5);

        private static int[] Relative(double[] steps, out long lowest)
        {
            double min = double.MaxValue, max = double.MinValue;
            foreach (double s in steps)
            {
                if (double.IsNaN(s) || s <= 0) throw new ShapeException("height map contains a height that isn't positive");
                min = Math.Min(min, s); max = Math.Max(max, s);
            }
            if (!(max < 1e15) || max - min > int.MaxValue) throw new ShapeException("height map's heights are too far apart");
            lowest = (long)min;
            var h = new int[steps.Length];
            for (int i = 0; i < h.Length; i++) h[i] = (int)((long)steps[i] - lowest);
            return h;
        }

        private double At(int p) => (_base + _h[p]) * Step;

        private Double3 Direction(int face, int u, int v)
        {
            double a = -1 + 2.0 * u / _n, b = -1 + 2.0 * v / _n;
            return FaceVector(face, a, b).Normalized;
        }

        private static Double3 FaceVector(int face, double a, double b)
        {
            double s = (face & 1) == 0 ? 1 : -1;
            switch (face >> 1)
            {
                case 0: return new Double3(s, a, b);
                case 1: return new Double3(a, s, b);
                default: return new Double3(a, b, s);
            }
        }

        private static int Face(Double3 d, out double a, out double b)
        {
            double x = Math.Abs(d.X), y = Math.Abs(d.Y), z = Math.Abs(d.Z);
            if (x >= y && x >= z) { if (x == 0) { a = b = 0; return 0; } a = d.Y / x; b = d.Z / x; return d.X > 0 ? 0 : 1; }
            if (y >= z) { a = d.X / y; b = d.Z / y; return d.Y > 0 ? 2 : 3; }
            a = d.X / z; b = d.Y / z; return d.Z > 0 ? 4 : 5;
        }

        /// <summary>Height along a direction; it need not be normalised.</summary>
        public double Sample(Double3 d)
        {
            int f = Face(d, out double a, out double b);
            double u = (a + 1) * 0.5 * _n, v = (b + 1) * 0.5 * _n;
            int iu = Math.Min((int)u, _n - 1), iv = Math.Min((int)v, _n - 1);
            u -= iu; v -= iv;
            int w = _n + 1, p = (f * w + iv) * w + iu;
            double h00 = At(p), h10 = At(p + 1), h01 = At(p + w), h11 = At(p + w + 1);
            double lo = h00 + (h10 - h00) * u, hi = h01 + (h11 - h01) * u;
            return lo + (hi - lo) * v;
        }

        private void Measure()
        {
            int w = _n + 1;
            _tiles = (_n + Tile - 1) / Tile;
            int count = 6 * _tiles * _tiles;
            _tileMin = new double[count]; _tileMax = new double[count]; _tileSlope = new double[count];
            long min = long.MaxValue, max = long.MinValue, slope = 0;
            for (int f = 0; f < 6; f++)
                for (int tv = 0; tv < _tiles; tv++)
                    for (int tu = 0; tu < _tiles; tu++)
                    {
                        // a tile's samples, its edges included, and the steps between them
                        long lo = long.MaxValue, hi = long.MinValue, s = 0;
                        for (int v = tv * Tile; v <= Math.Min(_n, (tv + 1) * Tile); v++)
                            for (int u = tu * Tile; u <= Math.Min(_n, (tu + 1) * Tile); u++)
                            {
                                int p = (f * w + v) * w + u;
                                long h = _h[p];
                                lo = Math.Min(lo, h); hi = Math.Max(hi, h);
                                if (u < Math.Min(_n, (tu + 1) * Tile)) s = Math.Max(s, Math.Abs(_h[p + 1] - h));
                                if (v < Math.Min(_n, (tv + 1) * Tile)) s = Math.Max(s, Math.Abs(_h[p + w] - h));
                            }
                        int t = (f * _tiles + tv) * _tiles + tu;
                        _tileMin[t] = (_base + lo) * Step; _tileMax[t] = (_base + hi) * Step; _tileSlope[t] = Slope(s);
                        min = Math.Min(min, lo); max = Math.Max(max, hi); slope = Math.Max(slope, s);
                    }
            Min = (_base + min) * Step; Max = (_base + max) * Step;
            MaxSlope = Slope(slope);
        }

        // A cell is 2/n wide on the face plane, where one unit is at least 1/3 rad (face corners); both axes combine.
        private double Slope(long steps) => steps * Step * _n * 0.5 * 3 * 1.5;

        /// <summary>
        /// Lowest and highest height, and largest slope as <see cref="MaxSlope"/> gives it, over the cells that directions within
        /// an angle of a direction can fall in. Errs large: whole tiles of cells, one cell of margin.
        /// </summary>
        public void Local(Double3 d, double sinAngle, out double min, out double max, out double slope)
        {
            min = double.MaxValue; max = double.MinValue; slope = 0;
            double l = d.Length;
            if (!(sinAngle < 0.999) || !(l > 0)) { min = Min; max = Max; slope = MaxSlope; return; }
            d = d * (1 / l);
            const double edge = Math.PI / 4 + 1e-9;
            for (int f = 0; f < 6; f++)
            {
                double s = (f & 1) == 0 ? 1 : -1, dw, da, db;
                switch (f >> 1)
                {
                    case 0: dw = d.X * s; da = d.Y; db = d.Z; break;
                    case 1: dw = d.Y * s; da = d.X; db = d.Z; break;
                    default: dw = d.Z * s; da = d.X; db = d.Y; break;
                }
                // A face's points lie within 45 degrees of its axis seen along either face axis; so must some of the cone's.
                if (!Span(dw, da, sinAngle, edge, out double a0, out double a1) || !Span(dw, db, sinAngle, edge, out double b0, out double b1)) continue;
                int t0 = Cell(a0, -1) / Tile, t1 = Cell(a1, 1) / Tile, s0 = Cell(b0, -1) / Tile, s1 = Cell(b1, 1) / Tile;
                for (int tv = s0; tv <= s1; tv++)
                    for (int tu = t0; tu <= t1; tu++)
                    {
                        int t = (f * _tiles + tv) * _tiles + tu;
                        min = Math.Min(min, _tileMin[t]); max = Math.Max(max, _tileMax[t]); slope = Math.Max(slope, _tileSlope[t]);
                    }
            }
            if (min > max) { min = Min; max = Max; slope = MaxSlope; }
        }

        // Face coordinate (tangent) range of a cone seen in the plane of the face's axis w and one face axis x: the angle around
        // the other axis lies within asin(sin angle / length in that plane) of the axis'.
        private static bool Span(double w, double x, double sinAngle, double edge, out double lo, out double hi)
        {
            lo = -1; hi = 1;
            double rho = Math.Sqrt(w * w + x * x);
            if (rho <= sinAngle * 1.000001 + 1e-9) return true;
            double mid = Math.Atan2(x, w), half = Math.Asin(Math.Min(1, sinAngle / rho)) + 1e-9;
            double a = Math.Max(mid - half, -edge), b = Math.Min(mid + half, edge);
            if (a > b) return false;
            lo = Math.Max(-1, Math.Tan(a)); hi = Math.Min(1, Math.Tan(b));
            return true;
        }

        // A face coordinate's cell, moved by a cell of margin.
        private int Cell(double a, int margin) => Math.Max(0, Math.Min(_n - 1, (int)Math.Floor((a + 1) * 0.5 * _n) + margin));

        /// <summary>Bakes a closed triangle mesh around the origin. Rays that hit nothing take the nearest vertex's height.</summary>
        public static HeightField FromMesh(double[] xyz, int[] triangles, int cellsPerFace)
        {
            int w = cellsPerFace + 1;
            var h = new double[6 * w * w];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                Double3 a = V(xyz, triangles[t]), b = V(xyz, triangles[t + 1]), c = V(xyz, triangles[t + 2]);
                Double3 n = Double3.Cross(b - a, c - a);
                double an = Double3.Dot(a, n);
                if (Math.Abs(an) < 1e-12) continue;
                Double3 eab = Double3.Cross(a, b), ebc = Double3.Cross(b, c), eca = Double3.Cross(c, a);
                double sign = an > 0 ? 1 : -1;
                for (int f = 0; f < 6; f++)
                {
                    if (!FaceBox(f, a, b, c, cellsPerFace, out int u0, out int u1, out int v0, out int v1)) continue;
                    for (int v = v0; v <= v1; v++)
                        for (int u = u0; u <= u1; u++)
                        {
                            Double3 d = FaceVector(f, -1 + 2.0 * u / cellsPerFace, -1 + 2.0 * v / cellsPerFace).Normalized;
                            double eps = -1e-9 * Math.Abs(an);
                            if (Double3.Dot(d, eab) * sign < eps || Double3.Dot(d, ebc) * sign < eps || Double3.Dot(d, eca) * sign < eps) continue;
                            double dn = Double3.Dot(d, n);
                            if (dn * sign <= 0) continue;
                            int p = (f * w + v) * w + u;
                            h[p] = Math.Max(h[p], Round(an / dn));
                        }
                }
            }
            for (int f = 0; f < 6; f++)
                for (int v = 0; v < w; v++)
                    for (int u = 0; u < w; u++)
                        if (h[(f * w + v) * w + u] <= 0)
                        {
                            Double3 d = FaceVector(f, -1 + 2.0 * u / cellsPerFace, -1 + 2.0 * v / cellsPerFace).Normalized;
                            double best = -2, height = 0;
                            for (int i = 0; i * 3 + 2 < xyz.Length; i++)
                            {
                                Double3 q = V(xyz, i);
                                double l = q.Length, c = l > 0 ? Double3.Dot(q, d) / l : -2;
                                if (c > best) { best = c; height = l; }
                            }
                            h[(f * w + v) * w + u] = Round(height);
                        }
            return new HeightField(cellsPerFace, h);
        }

        private static Double3 V(double[] xyz, int i) => new Double3(xyz[3 * i], xyz[3 * i + 1], xyz[3 * i + 2]);

        // Samples of a face that a triangle can cover. Vertices behind the face plane give the whole face.
        private static bool FaceBox(int f, Double3 a, Double3 b, Double3 c, int n, out int u0, out int u1, out int v0, out int v1)
        {
            double loA = 2, hiA = -2, loB = 2, hiB = -2;
            int behind = 0;
            for (int k = 0; k < 3; k++)
            {
                Double3 p = k == 0 ? a : k == 1 ? b : c;
                double s = (f & 1) == 0 ? 1 : -1, w, x, y;
                switch (f >> 1)
                {
                    case 0: w = p.X * s; x = p.Y; y = p.Z; break;
                    case 1: w = p.Y * s; x = p.X; y = p.Z; break;
                    default: w = p.Z * s; x = p.X; y = p.Y; break;
                }
                if (w <= 1e-9) { behind++; continue; }
                loA = Math.Min(loA, x / w); hiA = Math.Max(hiA, x / w);
                loB = Math.Min(loB, y / w); hiB = Math.Max(hiB, y / w);
            }
            u0 = v0 = 0; u1 = v1 = n;
            if (behind == 3) return false;
            if (behind > 0) return true;
            if (hiA < -1.0001 || loA > 1.0001 || hiB < -1.0001 || loB > 1.0001) return false;
            u0 = Math.Max(0, (int)Math.Floor((loA + 1) * 0.5 * n - 1e-6)); u1 = Math.Min(n, (int)Math.Ceiling((hiA + 1) * 0.5 * n + 1e-6));
            v0 = Math.Max(0, (int)Math.Floor((loB + 1) * 0.5 * n - 1e-6)); v1 = Math.Min(n, (int)Math.Ceiling((hiB + 1) * 0.5 * n + 1e-6));
            return true;
        }
    }
}
