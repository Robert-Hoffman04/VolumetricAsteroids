using System;

namespace VolumetricAsteroids.Core.Pqs
{
    /// <summary>
    /// A Unity AnimationCurve with unweighted keys and clamped ends, evaluated as Unity does (per segment, a cubic in single
    /// precision; an infinite tangent holds the left key's value).
    /// </summary>
    public sealed class PqsCurve
    {
        private readonly float[] _t, _v, _in, _out;
        public int Keys => _t.Length;

        public PqsCurve(float[] time, float[] value, float[] inTangent, float[] outTangent)
        {
            _t = (float[])time.Clone(); _v = (float[])value.Clone(); _in = (float[])inTangent.Clone(); _out = (float[])outTangent.Clone();
        }

        internal float[] Plan()
        {
            int n = _t.Length;
            var a = new float[1 + 4 * n];
            a[0] = n;
            Array.Copy(_t, 0, a, 1, n); Array.Copy(_v, 0, a, 1 + n, n); Array.Copy(_in, 0, a, 1 + 2 * n, n); Array.Copy(_out, 0, a, 1 + 3 * n, n);
            return a;
        }

        public float Evaluate(float t)
        {
            int n = _t.Length;
            if (n == 0) return 0f;
            if (n == 1 || t <= _t[0]) return _v[0];
            if (t >= _t[n - 1]) return _v[n - 1];
            int i = 0;
            while (i < n - 2 && t >= _t[i + 1]) i++;
            return Segment(i, t);
        }

        private float Segment(int i, float t)
        {
            float t0 = _t[i], t1 = _t[i + 1];
            float m0 = _out[i], m1 = _in[i + 1];
            if (float.IsInfinity(m0) || float.IsInfinity(m1)) return _v[i];
            float dx = t1 - t0;
            if (dx < 0.0001f) dx = 0.0001f;
            float dy = _v[i + 1] - _v[i];
            float length = 1f / (dx * dx);
            float d1 = m0 * dx, d2 = m1 * dx;
            float c0 = (d1 + d2 - dy - dy) * length / dx;
            float c1 = (dy + dy + dy - d1 - d1 - d2) * length;
            float c2 = m0, c3 = _v[i];
            float x = t - t0;
            return x * (x * (x * c0 + c1) + c2) + c3;
        }

        /// <summary>Lowest and highest value for times in [a, b], with a margin for rounding.</summary>
        public Interval Range(double a, double b)
        {
            int n = _t.Length;
            if (n == 0) return new Interval(0, 0);
            if (double.IsNaN(a) || double.IsNaN(b)) return All();
            double lo = double.MaxValue, hi = double.MinValue;
            void Take(double v) { if (v < lo) lo = v; if (v > hi) hi = v; }
            Take(Evaluate((float)a)); Take(Evaluate((float)b));
            for (int i = 0; i < n - 1; i++)
            {
                double s0 = Math.Max(a, _t[i]), s1 = Math.Min(b, _t[i + 1]);
                if (s0 > s1) continue;
                Take(Evaluate((float)s0)); Take(Evaluate((float)s1));
                if (float.IsInfinity(_out[i]) || float.IsInfinity(_in[i + 1])) { Take(_v[i]); continue; }
                // extremes of the cubic inside: roots of its derivative 3 c0 x^2 + 2 c1 x + c2
                double dx = Math.Max(_t[i + 1] - _t[i], 0.0001), dy = _v[i + 1] - _v[i], d1 = _out[i] * dx, d2 = _in[i + 1] * dx;
                double c0 = (d1 + d2 - 2 * dy) / (dx * dx * dx), c1 = (3 * dy - 2 * d1 - d2) / (dx * dx), c2 = _out[i];
                double qa = 3 * c0, qb = 2 * c1, qc = c2;
                if (Math.Abs(qa) < 1e-12) { if (Math.Abs(qb) > 1e-12) Root(-qc / qb); }
                else
                {
                    double disc = qb * qb - 4 * qa * qc;
                    if (disc >= 0) { double r = Math.Sqrt(disc); Root((-qb + r) / (2 * qa)); Root((-qb - r) / (2 * qa)); }
                }
                void Root(double x) { double tt = _t[i] + x; if (tt > s0 && tt < s1) Take(Evaluate((float)tt)); }
            }
            double m = 1e-5 * Math.Max(1, Math.Max(Math.Abs(lo), Math.Abs(hi)));
            return new Interval(lo - m, hi + m);
        }

        private Interval All() { double lo = double.MaxValue, hi = double.MinValue; foreach (float v in _v) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); } return Range(_t[0], _t[_t.Length - 1]); }
    }

    /// <summary>
    /// A MapSO's samples copied once into an array (its own per-pixel values: grey, float or colour), sampled bilinearly as
    /// MapSO does it with double coordinates. Keeps per-tile lowest and highest values for bounds.
    /// </summary>
    public sealed class PqsMap
    {
        private const int Tile = 16;
        public readonly int Width, Height, Channels;
        private readonly float[] _px; // row-major, channels per pixel
        private readonly float[][] _tmin, _tmax; // per channel, per tile
        private readonly int _tw, _th;
        private readonly float[] _row0Min, _row0Max;

        /// <summary>How the game turns u, v into pixels and blend weights.</summary>
        public enum CoordMode
        {
            /// <summary>MapSO.ConstructBilinearCoords(double, double): both wrap, weights from the double difference.</summary>
            Stock,
            /// <summary>Kopernicus's Harmony prefix on it: v clamped to [0, 0.99999] with no wrap to row 0, weights as the float of
            /// the centre minus the pixel index.</summary>
            Kopernicus,
        }

        public CoordMode Mode { get; }

        public PqsMap(int width, int height, int channels, float[] pixels, CoordMode mode = CoordMode.Stock)
        {
            Mode = mode;
            if (width <= 0 || height <= 0 || pixels == null || pixels.Length < width * height * channels) throw new ArgumentException("map size");
            Width = width; Height = height; Channels = channels; _px = pixels;
            _tw = (width + Tile - 1) / Tile; _th = (height + Tile - 1) / Tile;
            _tmin = new float[channels][]; _tmax = new float[channels][];
            _row0Min = new float[channels]; _row0Max = new float[channels];
            for (int c = 0; c < channels; c++)
            {
                _row0Min[c] = float.MaxValue; _row0Max[c] = float.MinValue;
                for (int x = 0; x < width; x++) { float v = pixels[x * channels + c]; _row0Min[c] = Math.Min(_row0Min[c], v); _row0Max[c] = Math.Max(_row0Max[c], v); }
                _tmin[c] = new float[_tw * _th]; _tmax[c] = new float[_tw * _th];
                for (int i = 0; i < _tw * _th; i++) { _tmin[c][i] = float.MaxValue; _tmax[c][i] = float.MinValue; }
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        float v = pixels[(y * width + x) * channels + c];
                        int t = (y / Tile) * _tw + x / Tile;
                        if (v < _tmin[c][t]) _tmin[c][t] = v;
                        if (v > _tmax[c][t]) _tmax[c][t] = v;
                    }
            }
        }

        private float Px(int x, int y, int c)
        {
            // MapSO's index arithmetic, kept inside the array
            int i = x + y * Width;
            if (i < 0) i = 0; else if (i >= Width * Height) i = Width * Height - 1;
            return _px[i * Channels + c];
        }

        private static float Clamp01(float t) => t < 0f ? 0f : t > 1f ? 1f : t;
        private static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);

        private void Coords(double x, double y, out int minX, out int maxX, out float midX, out int minY, out int maxY, out float midY)
        {
            if (Mode == CoordMode.Kopernicus)
            {
                x = Math.Abs(x - Math.Floor(x));
                double kx = x * Width;
                minX = (int)Math.Floor(kx); maxX = (int)Math.Ceiling(kx); midX = (float)kx - minX;
                if (maxX == Width) maxX = 0;
                y = Math.Min(Math.Max(y, 0), 0.99999);
                double ky = y * Height;
                minY = (int)Math.Floor(ky); maxY = (int)Math.Ceiling(ky); midY = (float)ky - minY;
                if (maxY >= Height) maxY = Height - 1;
                return;
            }
            x = Math.Abs(x - Math.Floor(x));
            y = Math.Abs(y - Math.Floor(y));
            double cx = x * (double)Width;
            minX = (int)Math.Floor(cx); maxX = (int)Math.Ceiling(cx); midX = (float)(cx - (double)minX);
            if (maxX == Width) maxX = 0;
            double cy = y * (double)Height;
            minY = (int)Math.Floor(cy); maxY = (int)Math.Ceiling(cy); midY = (float)(cy - (double)minY);
            if (maxY == Height) maxY = 0;
        }

        internal PqsOpPlan Plan(PqsOpPlan op)
        {
            op.Map = _px; op.MapWidth = Width; op.MapHeight = Height; op.MapChannels = Channels; op.MapKopernicus = Mode == CoordMode.Kopernicus;
            return op;
        }

        /// <summary>MapSO.GetPixelFloat(double, double) (and GetPixelColor per channel: the same bilinear blend).</summary>
        public float Sample(double u, double v, int channel = 0)
        {
            Coords(u, v, out int x0, out int x1, out float mx, out int y0, out int y1, out float my);
            return Lerp(Lerp(Px(x0, y0, channel), Px(x1, y0, channel), mx), Lerp(Px(x0, y1, channel), Px(x1, y1, channel), mx), my);
        }

        private static int FloorToInt(float f) => (int)Math.Floor((double)f);
        private static int CeilToInt(float f) => (int)Math.Ceiling((double)f);

        /// <summary>MapSO's single-precision sampling (GetPixelHeightAlpha / GetPixelColor with float u, v): its float
        /// ConstructBilinearCoords, or Kopernicus's prefix on that one.</summary>
        public float SampleF(float x, float y, int channel = 0)
        {
            int minX, maxX, minY, maxY; float midX, midY;
            x = Math.Abs(x - (float)Math.Floor(x));
            float cx = x * (float)Width;
            minX = FloorToInt(cx); maxX = CeilToInt(cx); midX = cx - (float)minX;
            if (maxX == Width) maxX = 0;
            if (Mode == CoordMode.Kopernicus)
            {
                y = y < 0f ? 0f : y > 0.99999f ? 0.99999f : y;
                float cy = y * (float)Height;
                minY = FloorToInt(cy); maxY = CeilToInt(cy); midY = cy - (float)minY;
                if (maxY >= Height) maxY = Height - 1;
            }
            else
            {
                y = Math.Abs(y - (float)Math.Floor(y));
                float cy = y * (float)Height;
                minY = FloorToInt(cy); maxY = CeilToInt(cy); midY = cy - (float)minY;
                if (maxY == Height) maxY = 0;
            }
            return Lerp(Lerp(Px(minX, minY, channel), Px(maxX, minY, channel), midX), Lerp(Px(minX, maxY, channel), Px(maxX, maxY, channel), midX), midY);
        }

        /// <summary>Lowest and highest of a channel over u in [u0, u1] (may wrap past 1) and v in [v0, v1].</summary>
        public Interval Range(double u0, double u1, double v0, double v1, int channel = 0)
        {
            if (!(u1 - u0 < 1)) { u0 = 0; u1 = 1; }
            double fu = Math.Floor(u0); u0 -= fu; u1 -= fu;
            v0 = Math.Max(0, v0); v1 = Math.Min(1, v1);
            int px0 = (int)Math.Floor(u0 * Width) - 1, px1 = (int)Math.Ceiling(u1 * Width) + 1;
            int py0 = Math.Max(0, (int)Math.Floor(v0 * Height) - 1), py1 = Math.Min(Height - 1, (int)Math.Ceiling(v1 * Height) + 1);
            float lo = float.MaxValue, hi = float.MinValue;
            if ((long)(px1 - px0 + 1) * (py1 - py0 + 1) <= 4096)
            {
                // a small box: its pixels themselves (x wraps around as MapSO's maxX does)
                for (int y = py0; y <= py1; y++)
                    for (int x = px0; x <= px1; x++)
                    {
                        float v = _px[(y * Width + ((x % Width) + Width) % Width) * Channels + channel];
                        if (v < lo) lo = v;
                        if (v > hi) hi = v;
                    }
                if (py1 >= Height - 1) { lo = Math.Min(lo, _row0Min[channel]); hi = Math.Max(hi, _row0Max[channel]); }
                else if (px1 - px0 <= 8 && py1 - py0 <= 8)
                {
                    // bilinear blending changes by at most the largest step between neighbouring pixels per pixel moved, along
                    // each axis: from the value at the box's centre
                    double gx = 0, gy = 0;
                    for (int y = py0; y <= py1; y++)
                        for (int x = px0; x <= px1; x++)
                        {
                            float v = _px[(y * Width + ((x % Width) + Width) % Width) * Channels + channel];
                            if (x < px1) gx = Math.Max(gx, Math.Abs(_px[(y * Width + (((x + 1) % Width) + Width) % Width) * Channels + channel] - v));
                            if (y < py1) gy = Math.Max(gy, Math.Abs(_px[((y + 1) * Width + ((x % Width) + Width) % Width) * Channels + channel] - v));
                        }
                    double c = Sample((u0 + u1) * 0.5, (v0 + v1) * 0.5, channel);
                    double r = gx * Width * (u1 - u0) * 0.5 + gy * Height * (v1 - v0) * 0.5 + 1e-5 * (Math.Abs(lo) + Math.Abs(hi) + 1e-3);
                    return new Interval(Math.Max(lo, c - r), Math.Min(hi, c + r));
                }
                return new Interval(lo, hi);
            }
            int ty0 = py0 / Tile, ty1 = py1 / Tile;
            int tx0 = (int)Math.Floor((double)px0 / Tile), tx1 = (int)Math.Floor((double)px1 / Tile);
            if (tx1 - tx0 + 1 >= _tw) { tx0 = 0; tx1 = _tw - 1; }
            for (int ty = ty0; ty <= ty1; ty++)
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    int w = ((tx % _tw) + _tw) % _tw, t = ty * _tw + w;
                    if (_tmin[channel][t] < lo) lo = _tmin[channel][t];
                    if (_tmax[channel][t] > hi) hi = _tmax[channel][t];
                }
            // at v near 1 MapSO blends with row 0
            if (py1 >= Height - 1) { lo = Math.Min(lo, _row0Min[channel]); hi = Math.Max(hi, _row0Max[channel]); }
            return new Interval(lo, hi);
        }

        /// <summary>MapSO.GetPixelFloat(int, int): one pixel by MapSO's index arithmetic.</summary>
        public float Pixel(int x, int y, int channel = 0) => Px(x, y, channel);

        /// <summary>Lowest and highest pixel over columns x0..x1 (wrapping) and rows y0..y1 (clamped to the map).</summary>
        public Interval PixelRange(int x0, int x1, int y0, int y1, int channel = 0)
        {
            y0 = Math.Max(0, y0); y1 = Math.Min(Height - 1, y1);
            if (x1 - x0 + 1 >= Width) { x0 = 0; x1 = Width - 1; }
            float lo = float.MaxValue, hi = float.MinValue;
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) <= 4096)
            {
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float v = _px[(y * Width + ((x % Width) + Width) % Width) * Channels + channel];
                        if (v < lo) lo = v;
                        if (v > hi) hi = v;
                    }
                return new Interval(lo, hi);
            }
            int tx0 = (int)Math.Floor((double)x0 / Tile), tx1 = (int)Math.Floor((double)x1 / Tile);
            if (tx1 - tx0 + 1 >= _tw) { tx0 = 0; tx1 = _tw - 1; }
            for (int ty = y0 / Tile; ty <= y1 / Tile; ty++)
                for (int tx = tx0; tx <= tx1; tx++)
                {
                    int t = ty * _tw + ((tx % _tw) + _tw) % _tw;
                    if (_tmin[channel][t] < lo) lo = _tmin[channel][t];
                    if (_tmax[channel][t] > hi) hi = _tmax[channel][t];
                }
            return new Interval(lo, hi);
        }

        public Interval All(int channel = 0)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            for (int i = 0; i < _tmin[channel].Length; i++) { lo = Math.Min(lo, _tmin[channel][i]); hi = Math.Max(hi, _tmax[channel][i]); }
            return new Interval(lo, hi);
        }
    }
}
