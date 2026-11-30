using System;
using System.IO;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Height per direction, as a cube map whose edge samples are shared between faces. Fixed cost whatever the asteroid's
    /// size. Baked from a mesh that surrounds the origin, such as stock's asteroid.
    /// </summary>
    public sealed class HeightField
    {
        private readonly int _n; // cells along a face edge; n+1 samples
        private readonly float[] _h;

        public double Min { get; private set; }
        public double Max { get; private set; }
        /// <summary>Largest height change per radian between neighbouring samples, with a margin.</summary>
        public double MaxSlope { get; private set; }

        public HeightField(int cellsPerFace, Func<Double3, double> height)
        {
            _n = cellsPerFace;
            _h = new float[6 * (_n + 1) * (_n + 1)];
            for (int f = 0, p = 0; f < 6; f++)
                for (int v = 0; v <= _n; v++)
                    for (int u = 0; u <= _n; u++)
                        _h[p++] = Round(height(Direction(f, u, v)));
            Measure();
        }

        private HeightField(int n, float[] h, bool measure = true) { _n = n; _h = h; if (measure) Measure(); }

        // Rounding keeps tiny differences between the engines' meshes out of the field.
        private static float Round(double h) => (float)(Math.Floor(h * 1024 + 0.5) / 1024);

        // Heights are whole steps of 1/1024 m; each is saved as its difference from what its neighbours suggest.
        private int Step(int p, int u, int v)
        {
            int w = _n + 1;
            int S(int i) => (int)(_h[i] * 1024);
            return u == 0 ? v == 0 ? 0 : S(p - w) : v == 0 ? S(p - 1) : S(p - 1) + S(p - w) - S(p - w - 1);
        }

        internal void Write(Stream m)
        {
            AsteroidSave.UInt(m, (uint)_n);
            int w = _n + 1;
            for (int p = 0; p < _h.Length; p++) AsteroidSave.Int(m, (int)(_h[p] * 1024) - Step(p, p % w, p / w % w));
        }

        internal static HeightField Read(Stream m)
        {
            uint n = AsteroidSave.ReadUInt(m);
            if (n < 1 || n > 1024) throw new SaveException("damaged: height map size");
            int w = (int)n + 1;
            var f = new HeightField((int)n, new float[6 * w * w], false);
            for (int p = 0; p < f._h.Length; p++) f._h[p] = (float)((AsteroidSave.ReadInt(m) + (long)f.Step(p, p % w, p / w % w)) / 1024.0);
            f.Measure();
            return f;
        }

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
            double lo = _h[p] + ((double)_h[p + 1] - _h[p]) * u, hi = _h[p + w] + ((double)_h[p + w + 1] - _h[p + w]) * u;
            return lo + (hi - lo) * v;
        }

        private void Measure()
        {
            double min = double.MaxValue, max = double.MinValue, slope = 0;
            int w = _n + 1;
            for (int f = 0; f < 6; f++)
                for (int v = 0; v < w; v++)
                    for (int u = 0; u < w; u++)
                    {
                        double h = _h[(f * w + v) * w + u];
                        if (double.IsNaN(h) || h <= 0) throw new ShapeException("height map contains a height that isn't positive");
                        min = Math.Min(min, h); max = Math.Max(max, h);
                        if (u < _n) slope = Math.Max(slope, Math.Abs(_h[(f * w + v) * w + u + 1] - h));
                        if (v < _n) slope = Math.Max(slope, Math.Abs(_h[(f * w + v + 1) * w + u] - h));
                    }
            Min = min; Max = max;
            // A cell is 2/n wide on the face plane, where one unit is at least 1/3 rad (face corners); both axes combine.
            MaxSlope = slope * _n * 0.5 * 3 * 1.5;
        }

        /// <summary>Bakes a closed triangle mesh around the origin. Rays that hit nothing take the nearest vertex's height.</summary>
        public static HeightField FromMesh(double[] xyz, int[] triangles, int cellsPerFace)
        {
            int w = cellsPerFace + 1;
            var h = new float[6 * w * w];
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
