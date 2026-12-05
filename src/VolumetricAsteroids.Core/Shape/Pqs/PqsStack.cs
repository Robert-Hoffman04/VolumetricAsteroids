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
        private readonly PqsMod[] _mods;
        private readonly PqsMod[] _heightMods, _paintMods, _heightOnly;
        private readonly int _slots;
        public PqsSphere Sphere { get; }
        public IReadOnlyList<PqsMod> Mods => _mods;
        public double Min { get; }
        public double Max { get; }

        [ThreadStatic] private static PqsVertex _vertex;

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
            Min = all.Lo; Max = all.Hi;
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

        /// <summary>Surface distance from the centre along a direction (need not be unit).</summary>
        public double Height(Double3 d)
        {
            PqsVertex v = Vertex();
            Start(v, d);
            // mods that only paint (or keep what they found for painting) cannot change a later mod's height
            for (int i = 0; i < _heightOnly.Length; i++) _heightOnly[i].Height(v);
            return v.Height;
        }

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
        public Interval Bound(PqsCone c)
        {
            var h = new Interval(Sphere.Radius, Sphere.Radius);
            for (int i = 0; i < _mods.Length; i++) if (_mods[i].ChangesHeight) h = _mods[i].Bound(c, h);
            return h;
        }
    }

    /// <summary>For <see cref="DensityField.Near"/>: the density within a ball from the height at its centre's direction, allowing
    /// the surface to rise or fall up to <see cref="Slope"/> metres per metre across it. The ported mods' own bounds hold for any
    /// cone and are loose for small ones, which made most nodes near the ground empty ones that were sampled in full.</summary>
    public static class PlanetNear
    {
        /// <summary>Steeper than any slope of the stock bodies' terrain, with room to spare.</summary>
        public const double Slope = 4;

        public static Func<Double3, double, Interval> For(PqsStack stack) => (c, r) =>
        {
            double l = c.Length;
            if (!(l - r > stack.Min * 0.5)) return new Interval(double.NegativeInfinity, double.PositiveInfinity);
            double h = stack.Height(c), m = Slope * r * h / (l - r) + 1;
            return new Interval(h - m - (l + r), h + m - (l - r));
        };
    }

    /// <summary>Rock below a planet's surface: density = height(direction) - distance from the centre.</summary>
    public sealed class PlanetOperation : DensityOperation
    {
        private readonly PqsStack _stack;
        public PlanetOperation(PqsStack stack) { _stack = stack; }

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
            {
                var p = new Double3(b.X[i], b.Y[i], b.Z[i]);
                double s = _stack.Height(p) - p.Length;
                if (s > b.D[i]) b.D[i] = s;
            }
        }

        public override Interval Bound(Interval incoming, Double3 c, double r)
        {
            double l = c.Length;
            Interval s;
            if (!(l - r > _stack.Min * 0.25)) s = new Interval(_stack.Min - (l + r), _stack.Max - Math.Max(0, l - r));
            else
            {
                Interval h = _stack.Bound(new PqsCone(c * (1 / l), Math.Asin(Math.Min(1, r / l))));
                s = new Interval(h.Lo - (l + r), h.Hi - (l - r));
            }
            return Combine.Apply(CombineMode.Union, incoming, s, 0);
        }
    }
}
