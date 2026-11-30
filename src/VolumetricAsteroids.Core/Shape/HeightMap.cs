using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>A grey image around the whole asteroid: longitude across, latitude upwards from the first row.</summary>
    public sealed class HeightMap
    {
        private readonly int _w, _h;
        private readonly byte[] _grey;

        public HeightMap(int width, int height, byte[] grey)
        {
            if (width < 1 || height < 1 || grey == null || grey.Length != (long)width * height) throw new ShapeException("the height map has no pixels");
            _w = width; _h = height; _grey = grey;
        }

        /// <summary>Brightness along a direction, 0 to 1.</summary>
        public double Sample(Double3 d)
        {
            const double pi = 3.14159265358979323846;
            double lon = DeterministicMath.Atan2(d.Z, d.X), lat = DeterministicMath.Atan2(d.Y, Math.Sqrt(d.X * d.X + d.Z * d.Z));
            double u = (lon / (2 * pi) + 0.5) * _w - 0.5, v = (lat / pi + 0.5) * _h - 0.5;
            double fu = Math.Floor(u), fv = Math.Floor(v);
            int x = (int)fu, y = (int)fv;
            u -= fu; v -= fv;
            double lo = At(x, y) + (At(x + 1, y) - At(x, y)) * u, hi = At(x, y + 1) + (At(x + 1, y + 1) - At(x, y + 1)) * u;
            return (lo + (hi - lo) * v) / 255;
        }

        private double At(int x, int y)
        {
            x = (x % _w + _w) % _w;
            return _grey[Math.Max(0, Math.Min(_h - 1, y)) * _w + x];
        }

        internal HeightField Bake(double low, double high) => new HeightField(128, d => low + (high - low) * Sample(d));
    }
}
