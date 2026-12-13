using System;
using System.Collections.Generic;
using System.Globalization;

namespace VolumetricAsteroids.Core
{
    /// <summary>A fixed value or a random range, such as "0.5", "0.8-1.2" "2-4m", "1.5km" or "0.5r". Plain lengths are in asteroid
    /// (or body) radii; "km" is read as metres times 1000.</summary>
    public readonly struct ValueRange
    {
        public readonly double Lo, Hi;
        public readonly bool Metres;
        /// <summary>Written with "r": times the asteroid's radius in metres.</summary>
        public readonly bool PerRadius;
        public ValueRange(double lo, double hi, bool metres, bool perRadius = false) { Lo = lo; Hi = hi; Metres = metres; PerRadius = perRadius; }

        public static bool TryParse(string text, out ValueRange range)
        {
            range = default;
            if (text == null) return false;
            string s = text.Trim();
            bool km = s.EndsWith("km", StringComparison.Ordinal);
            bool m = km || s.EndsWith("m", StringComparison.Ordinal), r = s.EndsWith("r", StringComparison.Ordinal);
            if (km) s = s.Substring(0, s.Length - 2).TrimEnd();
            else if (m || r) s = s.Substring(0, s.Length - 1).TrimEnd();
            double k = km ? 1000 : 1;
            int split = -1; // a '-' that separates two numbers: not at the start, not an exponent's or a second number's sign
            for (int i = 1; i < s.Length && split < 0; i++)
                if (s[i] == '-' && s[i - 1] != 'e' && s[i - 1] != 'E') split = i;
            double hi;
            if (split < 0) { if (!Number(s, out double v)) return false; range = new ValueRange(v * k, v * k, m, r); return true; }
            if (!Number(s.Substring(0, split), out double lo) || !Number(s.Substring(split + 1), out hi) || hi < lo) return false;
            range = new ValueRange(lo * k, hi * k, m, r);
            return true;
        }

        private static bool Number(string s, out double v) =>
            double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !double.IsNaN(v) && !double.IsInfinity(v);
    }

    /// <summary>What a shape is built for.</summary>
    public sealed class ShapeContext
    {
        public long Seed;
        /// <summary>Asteroid radius in metres, which plain lengths in recipes are multiples of.</summary>
        public double Radius;
        /// <summary>Heights of the stock mesh, for the stock source.</summary>
        public Func<HeightField> Stock;
        /// <summary>The body's PQS stack, for the pqs source of planet recipes; null for asteroids.</summary>
        public Pqs.PqsStack Pqs;
        /// <summary>Finds a height map by name, for the heightmap source. Called in the background.</summary>
        public Func<string, HeightMap> HeightMap;
    }

    /// <summary>Reads one operation's parameters, draws random ranges and remembers the drawn values.</summary>
    public sealed class OperationArgs
    {
        private readonly ShapeNode _node;
        private readonly int _index;
        private readonly string _where;
        private readonly IList<DensityOperation> _before;
        private readonly HashSet<string> _used = new HashSet<string> { "type" };

        public ShapeContext Context { get; }
        public double Radius => Context.Radius;
        /// <summary>The same operation with every random range replaced by what was drawn.</summary>
        internal ShapeNode Resolved { get; }

        internal OperationArgs(ShapeNode node, int index, string where, ShapeContext context, IList<DensityOperation> before)
        {
            _node = node; _index = index; _where = where; Context = context; _before = before;
            Resolved = new ShapeNode(node.Name).Add("type", node.Get("type"));
        }

        public ShapeException Error(string message) => new ShapeException(_where + ": " + message);

        /// <summary>Random stream that depends on the asteroid's seed, this operation's place and the key only.</summary>
        public Rng Random(string key) => Rng.For(Context.Seed, _index, key);

        private string Read(string key) { _used.Add(key); string s = _node.Get(key); return s == null ? null : s.Trim(); }

        private ValueRange Parse(string key, string text)
        {
            if (!ValueRange.TryParse(text, out ValueRange r)) throw Error("'" + text + "' is not a number or range for " + key);
            double most = Math.Max(Math.Abs(r.Lo), Math.Abs(r.Hi)) * Math.Max(1, Radius);
            if (!(most <= 1e12)) throw Error("'" + text + "' is too large for " + key);
            return r;
        }

        private static string Format(double v) => v.ToString("G17", CultureInfo.InvariantCulture);
        private double Draw(ValueRange r, string key) => r.Lo == r.Hi ? r.Lo : Random(key).Range(r.Lo, r.Hi);

        public string Text(string key, string fallback)
        {
            string s = Read(key);
            if (s != null) Resolved.Add(key, s);
            if (s == null && fallback == null) throw Error("missing " + key);
            return s ?? fallback;
        }

        public double Number(string key, double? fallback)
        {
            string s = Read(key);
            if (s == null) return fallback ?? throw Error("missing " + key);
            ValueRange r = Parse(key, s);
            if (r.Metres) throw Error(key + " can't be in metres");
            double v = Draw(r, key) * (r.PerRadius ? Radius : 1);
            Resolved.Add(key, Format(v));
            return v;
        }

        public int Integer(string key, int? fallback)
        {
            string s = Read(key);
            if (s == null) return fallback ?? throw Error("missing " + key);
            ValueRange r = Parse(key, s);
            if (r.Metres || !r.PerRadius && (r.Lo != Math.Floor(r.Lo) || r.Hi != Math.Floor(r.Hi) || Math.Abs(r.Lo) > int.MaxValue || Math.Abs(r.Hi) > int.MaxValue))
                throw Error(key + " must be a whole number");
            int v;
            if (r.PerRadius)
            {
                double n = Math.Floor(Draw(r, key) * Radius + 0.5);
                if (Math.Abs(n) > int.MaxValue) throw Error(key + " is too large");
                v = (int)n;
            }
            else v = (int)(r.Lo + Math.Floor((r.Hi - r.Lo + 1) * Random(key).NextDouble()));
            Resolved.Add(key, v.ToString(CultureInfo.InvariantCulture));
            return v;
        }

        /// <summary>A length in metres. Plain numbers are multiples of the asteroid's radius; "m" means metres.</summary>
        public double Length(string key, double? fallback)
        {
            string s = Read(key);
            if (s == null) return fallback ?? throw Error("missing " + key);
            ValueRange r = Parse(key, s);
            double v = Draw(r, key) * (r.Metres ? 1 : Radius);
            Resolved.Add(key, Format(v) + "m");
            return v;
        }

        /// <summary>A range of lengths in metres that the operation draws from itself, once per item.</summary>
        public ValueRange LengthRange(string key, ValueRange? fallback)
        {
            string s = Read(key);
            if (s == null) return fallback ?? throw Error("missing " + key);
            ValueRange r = Parse(key, s);
            double k = r.Metres ? 1 : Radius;
            r = new ValueRange(r.Lo * k, r.Hi * k, true);
            Resolved.Add(key, Format(r.Lo) + "-" + Format(r.Hi) + "m");
            return r;
        }

        /// <summary>A whole number of items.</summary>
        public int Count(string key, int most)
        {
            int n = Integer(key, null);
            if (n < 0) throw Error(key + " can't be negative");
            if (n > most) throw Error(key + " can be at most " + most);
            return n;
        }

        /// <summary>
        /// Lengths in metres, one per item: each drawn from the same range, or written one by one with commas, as the resolved recipe
        /// has them.
        /// </summary>
        public double[] LengthEach(string key, int count, double? fallback) => LengthEach(key, count, fallback, Random(key), null);

        internal double[] LengthEach(string key, int count, double? fallback, Rng rng, Action<int> after)
        {
            string s = Read(key);
            if (s == null && fallback == null) throw Error("missing " + key);
            string[] parts = s == null ? null : s.Split(',');
            if (parts != null && parts.Length != 1 && parts.Length != count) throw Error(key + " needs one value, or one for each of " + count);
            var v = new double[count];
            var fixedValues = new string[count];
            for (int i = 0; i < count; i++)
            {
                ValueRange r = parts == null ? new ValueRange(fallback.Value, fallback.Value, true) : Parse(key, parts[parts.Length == 1 ? 0 : i]);
                double k = r.Metres ? 1 : Radius;
                // draws even if there is nothing to choose, so that what comes after stays the same
                double lo = r.Lo * k, hi = r.Hi * k, drawn = rng.Range(lo, hi);
                v[i] = lo == hi ? lo : drawn;
                fixedValues[i] = Format(v[i]) + "m";
                after?.Invoke(i);
            }
            if (count > 0) Resolved.Add(key, string.Join(", ", fixedValues));
            else if (s != null) Parse(key, parts[0]);
            return v;
        }

        /// <summary>The operations before this one.</summary>
        internal DensityOperation[] OperationsBefore() { var a = new DensityOperation[_before.Count]; _before.CopyTo(a, 0); return a; }

        public Double3 Vector(string key, Double3 fallback) => Triple(key, fallback, false);
        public Double3 Lengths(string key, Double3 fallback) => Triple(key, fallback, true);

        private Double3 Triple(string key, Double3 fallback, bool length)
        {
            string s = Read(key);
            if (s == null) return fallback;
            string[] parts = s.Split(',');
            if (parts.Length != 3) throw Error(key + " needs three values");
            var v = new double[3];
            for (int i = 0; i < 3; i++)
            {
                ValueRange r = Parse(key, parts[i]);
                if (r.Metres && !length) throw Error(key + " can't be in metres");
                v[i] = Draw(r, key + i) * ((length || r.PerRadius) && !r.Metres ? Radius : 1);
            }
            string unit = length ? "m" : "";
            Resolved.Add(key, Format(v[0]) + unit + ", " + Format(v[1]) + unit + ", " + Format(v[2]) + unit);
            return new Double3(v[0], v[1], v[2]);
        }

        public CombineMode CombineMode(CombineMode fallback = Core.CombineMode.Union)
        {
            string s = Read("combine");
            if (s == null) return fallback;
            Resolved.Add("combine", s);
            switch (s)
            {
                case "union": return Core.CombineMode.Union;
                case "subtract": return Core.CombineMode.Subtract;
                case "intersect": return Core.CombineMode.Intersect;
                default: throw Error("unknown combine '" + s + "' (union, subtract, intersect)");
            }
        }

        /// <summary>Distance from the centre to the outermost surface that the operations before this one make.</summary>
        public double SurfaceDistance(Double3 dir)
        {
            var b = new SampleBlock();
            DensityOperation[] before = OperationsBefore();
            // a planet's height stage has one height per direction: no search needed
            if (before.Length == 1 && before[0] is PlanetHeightOperation planet) return planet.Height.Height(dir);
            if (before.Length == 1 && before[0] is Pqs.PlanetOperation pqs) return pqs.Stack.Height(dir);
            double At(double r)
            {
                b.SetPoint(dir * r);
                Shape.Run(before, b);
                return b.D[0];
            }
            double outer = Radius;
            for (int i = 0; At(outer) > 0 || At(outer * 2) > 0; i++)
            {
                if (i == 64) throw Error("the shape so far has no outer surface");
                outer *= 2;
            }
            double step = outer / 128, hi = outer, lo = hi - step;
            while (lo > 0 && At(lo) <= 0) { hi = lo; lo -= step; }
            if (lo <= 0) return 0;
            for (int i = 0; i < 50; i++) { double mid = (lo + hi) * 0.5; if (At(mid) > 0) lo = mid; else hi = mid; }
            return lo;
        }

        internal void CheckAllUsed()
        {
            foreach (var v in _node.Values)
                if (!_used.Contains(v.Key)) throw Error("unknown parameter '" + v.Key + "'");
        }
    }

    /// <summary>Height maps by name, for the heightmap source. Other mods register theirs before shapes are built.</summary>
    public static class HeightMaps
    {
        private static readonly Dictionary<string, HeightMap> Known = new Dictionary<string, HeightMap>(StringComparer.Ordinal);
        public static void Register(string name, HeightMap map)
        {
            if (string.IsNullOrEmpty(name) || map == null) throw new ArgumentException("a height map needs a name and pixels");
            lock (Known) Known[name] = map;
        }
        internal static HeightMap Find(string name) { lock (Known) return name != null && Known.TryGetValue(name, out HeightMap m) ? m : null; }
    }

    /// <summary>Operations that recipes can use. Other mods register theirs before shapes are built.</summary>
    public static class ShapeOperations
    {
        private static readonly Dictionary<string, Func<OperationArgs, DensityOperation>> Known =
            new Dictionary<string, Func<OperationArgs, DensityOperation>>(StringComparer.Ordinal);

        static ShapeOperations()
        {
            Register("sphere", a => new SphereOperation(a));
            Register("ellipsoid", a => new EllipsoidOperation(a));
            Register("capsule", a => new CapsuleOperation(a));
            Register("warp", a => new WarpOperation(a));
            Register("terrace", a => new TerraceOperation(a));
            Register("caves", a => new CavesOperation(a));
            Register("tunnels", a => new TunnelsOperation(a));
            Register("voids", a => new VoidsOperation(a));
            Register("shell", a => new ShellOperation(a));
            Register("noise", a => new NoiseOperation(a));
            Register("crater", a => new CraterOperation(a));
            Register("stock", a => a.Context.Pqs != null ? throw a.Error("stock is for asteroids; planet recipes use pqs")
                : new HeightOperation(a, (a.Context.Stock == null ? null : a.Context.Stock()) ?? throw a.Error("the stock mesh is not available")));
            Register("pqs", a => new PqsSourceOperation(a, a.Context.Pqs ?? throw a.Error("pqs is only for planet recipes")));
            Register("heightmap", a =>
            {
                string map = a.Text("map", null);
                HeightMap m = (a.Context.HeightMap == null ? null : a.Context.HeightMap(map)) ?? HeightMaps.Find(map) ?? throw a.Error("height map '" + map + "' not found");
                double low = a.Length("low", 0.8 * a.Radius), high = a.Length("high", 1.2 * a.Radius);
                if (!(low > 0.001 && high > 0.001)) throw a.Error("low and high must be greater than 0");
                return new HeightOperation(a, m.Bake(low, high));
            });
        }

        public static void Register(string type, Func<OperationArgs, DensityOperation> factory)
        {
            if (string.IsNullOrEmpty(type)) throw new ArgumentException("an operation needs a type name", nameof(type));
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            lock (Known)
            {
                if (Known.ContainsKey(type)) throw new ArgumentException("shape operation '" + type + "' is already registered", nameof(type));
                Known.Add(type, factory);
            }
        }

        internal static Func<OperationArgs, DensityOperation> Find(string type)
        {
            lock (Known) return type != null && Known.TryGetValue(type, out var f) ? f : null;
        }
    }
}
