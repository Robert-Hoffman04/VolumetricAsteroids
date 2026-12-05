using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Heights on a square grid in the plane touching the unit sphere at a direction (gnomonic projection). Coordinates are the
    /// tangents a = d.e1 / d.c, b = d.e2 / d.c; a cell is <see cref="Step"/> wide. Tiles of 8 cells keep lowest and highest heights.
    /// </summary>
    public sealed class HeightPatch
    {
        private const int Tile = 8;
        private readonly double[] _h;
        private readonly double[] _tileMin, _tileMax;
        private readonly int _tiles;
        private readonly float[] _attr; // Channels per sample, or null

        public Double3 Center { get; }
        public Double3 E1 { get; }
        public Double3 E2 { get; }
        /// <summary>Cells along an edge; n+1 samples.</summary>
        public int Cells { get; }
        public double Step { get; }
        /// <summary>Half the edge in tangent units.</summary>
        public double Half => Cells * 0.5 * Step;
        public double Min { get; }
        public double Max { get; }

        /// <param name="center">Direction the patch is centred on.</param>
        /// <param name="step">Cell edge in tangent units (metres over the radius).</param>
        /// <param name="cells">Cells along an edge; a multiple of 8.</param>
        /// <param name="height">Surface distance from the centre along a unit direction.</param>
        public HeightPatch(Double3 center, double step, int cells, Func<Double3, double> height) : this(center, step, cells, (d, _) => height(d), 0) { }

        /// <summary>Values carried along with the heights per sample (colours, texture coordinates), interpolated like them.</summary>
        public int Channels { get; }

        /// <param name="sample">Height along a unit direction; also fills the buffer with that many channels.</param>
        public HeightPatch(Double3 center, double step, int cells, Func<Double3, float[], double> sample, int channels)
        {
            Func<Double3, double> height;
            var buffer = new float[channels];
            Channels = channels;
            if (channels > 0) _attr = new float[(cells + 1) * (cells + 1) * channels];
            int at = 0;
            height = d =>
            {
                double h = sample(d, buffer);
                if (channels > 0) { Array.Copy(buffer, 0, _attr, at, channels); at += channels; }
                return h;
            };
            if (cells <= 0 || cells % Tile != 0) throw new ArgumentOutOfRangeException(nameof(cells));
            if (!(step > 0)) throw new ArgumentOutOfRangeException(nameof(step));
            Center = center.Normalized; Step = step; Cells = cells;
            Double3 any = Math.Abs(Center.X) < 0.9 ? new Double3(1, 0, 0) : new Double3(0, 1, 0);
            E1 = Double3.Cross(Center, any).Normalized;
            E2 = Double3.Cross(Center, E1);
            int w = cells + 1;
            _h = new double[w * w];
            double min = double.MaxValue, max = double.MinValue;
            for (int v = 0, p = 0; v < w; v++)
                for (int u = 0; u < w; u++, p++)
                {
                    double h = height(Direction(u, v));
                    if (double.IsNaN(h) || !(h > 0)) throw new ShapeException("planet height isn't positive");
                    _h[p] = h; min = Math.Min(min, h); max = Math.Max(max, h);
                }
            Min = min; Max = max;
            _tiles = cells / Tile;
            _tileMin = new double[_tiles * _tiles]; _tileMax = new double[_tiles * _tiles];
            for (int tv = 0; tv < _tiles; tv++)
                for (int tu = 0; tu < _tiles; tu++)
                {
                    double lo = double.MaxValue, hi = double.MinValue;
                    for (int v = tv * Tile; v <= (tv + 1) * Tile; v++)
                        for (int u = tu * Tile; u <= (tu + 1) * Tile; u++) { double h = _h[v * w + u]; lo = Math.Min(lo, h); hi = Math.Max(hi, h); }
                    _tileMin[tv * _tiles + tu] = lo; _tileMax[tv * _tiles + tu] = hi;
                }
        }

        /// <summary>Unit direction of a sample.</summary>
        public Double3 Direction(int u, int v)
        {
            double a = (u - Cells * 0.5) * Step, b = (v - Cells * 0.5) * Step;
            return (Center + E1 * a + E2 * b).Normalized;
        }

        /// <summary>Tangent coordinates; false behind the plane's hemisphere.</summary>
        public bool Project(Double3 d, out double a, out double b)
        {
            double c = Double3.Dot(d, Center);
            if (!(c > 1e-6 * d.Length)) { a = b = double.MaxValue; return false; }
            a = Double3.Dot(d, E1) / c; b = Double3.Dot(d, E2) / c;
            return true;
        }

        /// <summary>Bilinear height at tangent coordinates inside the patch.</summary>
        public double Sample(double a, double b)
        {
            double u = a / Step + Cells * 0.5, v = b / Step + Cells * 0.5;
            int iu = Math.Max(0, Math.Min((int)Math.Floor(u), Cells - 1)), iv = Math.Max(0, Math.Min((int)Math.Floor(v), Cells - 1));
            u -= iu; v -= iv;
            int w = Cells + 1, p = iv * w + iu;
            double lo = _h[p] + (_h[p + 1] - _h[p]) * u, hi = _h[p + w] + (_h[p + w + 1] - _h[p + w]) * u;
            return lo + (hi - lo) * v;
        }

        /// <summary>Adds the bilinear channels at tangent coordinates inside the patch, times a weight.</summary>
        public void SampleChannels(double a, double b, float[] into, float weight)
        {
            if (_attr == null) return;
            double u = a / Step + Cells * 0.5, v = b / Step + Cells * 0.5;
            int iu = Math.Max(0, Math.Min((int)Math.Floor(u), Cells - 1)), iv = Math.Max(0, Math.Min((int)Math.Floor(v), Cells - 1));
            float fu = (float)Math.Max(0, Math.Min(1, u - iu)), fv = (float)Math.Max(0, Math.Min(1, v - iv));
            int w = Cells + 1, c = Channels, p = (iv * w + iu) * c;
            float w00 = (1 - fu) * (1 - fv) * weight, w10 = fu * (1 - fv) * weight, w01 = (1 - fu) * fv * weight, w11 = fu * fv * weight;
            for (int k = 0; k < c; k++)
                into[k] += _attr[p + k] * w00 + _attr[p + c + k] * w10 + _attr[p + w * c + k] * w01 + _attr[p + (w + 1) * c + k] * w11;
        }

        /// <summary>Lowest and highest sample over the tiles a box of tangent coordinates touches (clamped to the patch).</summary>
        public void Range(double a0, double a1, double b0, double b1, out double min, out double max)
        {
            int u0 = Cell(a0, -1) / Tile, u1 = Cell(a1, 1) / Tile, v0 = Cell(b0, -1) / Tile, v1 = Cell(b1, 1) / Tile;
            min = double.MaxValue; max = double.MinValue;
            for (int tv = v0; tv <= v1; tv++)
                for (int tu = u0; tu <= u1; tu++) { min = Math.Min(min, _tileMin[tv * _tiles + tu]); max = Math.Max(max, _tileMax[tv * _tiles + tu]); }
        }

        private int Cell(double a, int margin)
        {
            double c = Math.Floor(a / Step + Cells * 0.5) + margin;
            return c < 0 ? 0 : c > Cells - 1 ? Cells - 1 : (int)c;
        }
    }

    /// <summary>
    /// A planet's surface height per direction, from samples a host took of the planet's own terrain (KSP's PQS, which can only
    /// be run on the main thread): nested patches around one place, each twice as coarse and twice as wide as the one inside it,
    /// then a cube map of the whole body. Each patch fades into the next coarser over its outer part, so heights are continuous.
    /// Immutable once built: read from any thread.
    /// </summary>
    public sealed class PlanetHeights
    {
        // a patch counts fully out to this share of its half edge, and fades to nothing at the second
        private const double Inner = 0.7, Outer = 0.95;
        private readonly HeightPatch[] _patches; // finest first
        private readonly HeightField _global;
        private readonly HeightPatch[] _faces; // channels over the whole body: one patch per cube face, or null

        public double Min { get; }
        public double Max { get; }
        public int Samples { get; }

        /// <summary>Channels carried per sample; see <see cref="Channels(Double3, float[])"/>.</summary>
        public int ChannelCount { get; }

        public PlanetHeights(HeightField global, IList<HeightPatch> patches, HeightPatch[] faces = null)
        {
            _faces = faces;
            ChannelCount = faces != null && faces.Length == 6 ? faces[0].Channels : 0;
            _global = global ?? throw new ArgumentNullException(nameof(global));
            _patches = new HeightPatch[patches?.Count ?? 0];
            double min = global.Min, max = global.Max;
            for (int i = 0; i < _patches.Length; i++)
            {
                _patches[i] = patches[i];
                min = Math.Min(min, patches[i].Min); max = Math.Max(max, patches[i].Max);
            }
            Min = min; Max = max;
        }

        /// <summary>
        /// Samples a body around a direction. Patches: 'levels' of them, the finest 'cells' cells of 'finest' metres (at the
        /// mean radius); the cube map 'globalCells' per face edge. Calls height on the calling thread only.
        /// </summary>
        public static PlanetHeights Bake(Func<Double3, double> height, double radius, Double3 around, double finest, int cells, int levels, int globalCells)
            => Bake((d, _) => height(d), 0, radius, around, finest, cells, levels, globalCells);

        /// <summary>As above, and also takes that many channels per sample (sample fills its buffer with them).</summary>
        public static PlanetHeights Bake(Func<Double3, float[], double> sample, int channels, double radius, Double3 around, double finest, int cells, int levels, int globalCells)
        {
            var scratch = new float[channels];
            var global = new HeightField(globalCells, d => sample(d, scratch));
            var patches = new List<HeightPatch>();
            double step = finest / radius;
            for (int i = 0; i < levels; i++, step *= 2)
            {
                if (step * cells * 0.5 > 1) break; // more than 45 degrees: the cube map does better
                patches.Add(new HeightPatch(around, step, cells, sample, channels));
            }
            HeightPatch[] faces = null;
            if (channels > 0)
            {
                // a gnomonic patch 2 wide in tangent units is exactly a cube face
                int fc = Math.Max(8, globalCells / 8 * 8);
                faces = new HeightPatch[6];
                for (int f = 0; f < 6; f++) faces[f] = new HeightPatch(FaceAxis(f), 2.0 / fc, fc, sample, channels);
            }
            return new PlanetHeights(global, patches, faces);
        }

        private static Double3 FaceAxis(int f) => f == 0 ? new Double3(1, 0, 0) : f == 1 ? new Double3(-1, 0, 0) : f == 2 ? new Double3(0, 1, 0)
            : f == 3 ? new Double3(0, -1, 0) : f == 4 ? new Double3(0, 0, 1) : new Double3(0, 0, -1);

        /// <summary>The channels along a direction, blended like the heights; zeros if none were taken.</summary>
        public void Channels(Double3 d, float[] into)
        {
            for (int k = 0; k < into.Length; k++) into[k] = 0;
            if (ChannelCount == 0) return;
            float left = 1;
            for (int i = 0; i < _patches.Length && left > 1e-6f; i++)
            {
                HeightPatch p = _patches[i];
                if (!p.Project(d, out double a, out double b)) break;
                float w = (float)Weight(p, a, b);
                if (w <= 0) continue;
                p.SampleChannels(a, b, into, left * w);
                left *= 1 - w;
            }
            if (left <= 1e-6f) return;
            double ax = Math.Abs(d.X), ay = Math.Abs(d.Y), az = Math.Abs(d.Z);
            int face = ax >= ay && ax >= az ? (d.X > 0 ? 0 : 1) : ay >= az ? (d.Y > 0 ? 2 : 3) : (d.Z > 0 ? 4 : 5);
            HeightPatch fp = _faces[face];
            fp.Project(d, out double fa, out double fb);
            fp.SampleChannels(fa, fb, into, left);
        }

        private static double Weight(HeightPatch p, double a, double b)
        {
            double t = Math.Max(Math.Abs(a), Math.Abs(b)) / p.Half;
            return t <= Inner ? 1 : t >= Outer ? 0 : (Outer - t) / (Outer - Inner);
        }

        /// <summary>Height along a direction; it need not be normalised.</summary>
        public double Sample(Double3 d) => Sample(d, 0);

        private double Sample(Double3 d, int from)
        {
            for (int i = from; i < _patches.Length; i++)
            {
                HeightPatch p = _patches[i];
                if (!p.Project(d, out double a, out double b)) return _global.Sample(d);
                double w = Weight(p, a, b);
                if (w <= 0) continue;
                double h = p.Sample(a, b);
                return w >= 1 ? h : h * w + Sample(d, i + 1) * (1 - w);
            }
            return _global.Sample(d);
        }

        /// <summary>
        /// Lowest and highest height over directions within an angle (given by its sine) of a direction. Exact bounds of the
        /// sampled surface: heights between samples are blends of samples.
        /// </summary>
        public void Local(Double3 d, double sinAngle, out double min, out double max)
        {
            min = double.MaxValue; max = double.MinValue;
            double l = d.Length;
            if (!(sinAngle < 0.999) || !(l > 0)) { min = Min; max = Max; return; }
            d = d * (1 / l);
            double theta = Math.Asin(sinAngle);
            foreach (HeightPatch p in _patches)
            {
                double phi = Math.Acos(Math.Max(-1, Math.Min(1, Double3.Dot(d, p.Center))));
                double far = phi + theta;
                if (far >= 1.2) { min = Math.Min(min, p.Min); max = Math.Max(max, p.Max); continue; } // may touch it anywhere
                p.Project(d, out double a, out double b);
                double c = Math.Cos(far), rho = theta / (c * c) * 1.000001 + 1e-12;
                double lim = p.Half * Outer;
                if (a + rho <= -lim || a - rho >= lim || b + rho <= -lim || b - rho >= lim) continue; // wholly where it has no weight
                p.Range(a - rho, a + rho, b - rho, b + rho, out double lo, out double hi);
                min = Math.Min(min, lo); max = Math.Max(max, hi);
                double inner = p.Half * Inner;
                if (Math.Abs(a) + rho < inner && Math.Abs(b) + rho < inner) return; // all of it from this patch
            }
            _global.Local(d, sinAngle, out double gmin, out double gmax, out _);
            min = Math.Min(min, gmin); max = Math.Max(max, gmax);
        }
    }

    /// <summary>Rock below a planet's surface: density = height(direction) - distance from the centre.</summary>
    public sealed class PlanetOperation : DensityOperation
    {
        private readonly PlanetHeights _heights;
        public PlanetOperation(PlanetHeights heights) { _heights = heights; }

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
            {
                var p = new Double3(b.X[i], b.Y[i], b.Z[i]);
                double s = _heights.Sample(p) - p.Length;
                if (s > b.D[i]) b.D[i] = s;
            }
        }

        public override Interval Bound(Interval incoming, Double3 c, double r)
        {
            double l = c.Length;
            Interval s;
            if (l - r < _heights.Min * 0.25) s = new Interval(_heights.Min - (l + r), _heights.Max - Math.Max(0, l - r));
            else
            {
                _heights.Local(c, r / l, out double min, out double max);
                s = new Interval(min - (l + r), max - (l - r));
            }
            return Combine.Apply(CombineMode.Union, incoming, s, 0);
        }
    }

    /// <summary>Builds a planet's shape and checks that the field can hold it.</summary>
    public static class PlanetShape
    {
        public static Shape Of(PlanetHeights heights) => new Shape(new DensityOperation[] { new PlanetOperation(heights) }, new ShapeNode("PLANET"));

        /// <summary>Whether a body this high fits in the edit range at this voxel size, with room to spare; why not if not.</summary>
        public static string Fits(double highest, double voxel)
        {
            double range = (double)(1 << EditTree.MaxLevel) * ChunkCoord.Size * voxel;
            if (!(highest > 0)) return "no surface";
            if (highest * 1.01 >= range) return "radius " + highest.ToString("F0") + " m is beyond the edit range " + range.ToString("F0") + " m";
            if (highest / voxel >= int.MaxValue / 4) return "too many voxels across";
            return null;
        }
    }
}
