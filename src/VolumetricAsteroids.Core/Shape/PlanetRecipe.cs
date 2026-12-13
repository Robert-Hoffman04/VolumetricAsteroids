using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// An operation that a planet recipe can use in its height stage: it changes one surface distance per direction (from the
    /// body's centre) into another, so the planet keeps a single height for every direction.
    /// </summary>
    public interface IRadialOperation
    {
        /// <summary>Whether this instance, as configured, works on heights (else it belongs to the volume stage).</summary>
        bool IsRadial { get; }
        /// <summary>The new height along a unit direction, given the height so far.</summary>
        double Height(Double3 dir, double h);
        /// <summary>Lowest and highest new height over a cone of directions, given those so far.</summary>
        Interval HeightBound(PqsCone cone, Interval h);
    }

    /// <summary>The body's stock terrain: the ported PQS stack exactly as it is rendered. Planet recipes only.</summary>
    public sealed class PqsSourceOperation : DensityOperation, IRadialOperation
    {
        private readonly double _blend;
        public PqsStack Stack { get; }
        public CombineMode Mode { get; }
        /// <summary>Plain stock terrain added to nothing: the shape is then exactly <see cref="PlanetOperation"/>.</summary>
        internal bool IsPlain => Mode == CombineMode.Union && _blend == 0;

        public PqsSourceOperation(OperationArgs args, PqsStack stack)
        {
            Stack = stack;
            Mode = args.CombineMode();
            _blend = args.Length("blend", 0);
            if (_blend < 0) throw args.Error("blend can't be negative");
        }

        public bool IsRadial => Mode != CombineMode.Subtract;
        public double Height(Double3 dir, double h) => Combine.Apply(Mode, h, Stack.Height(dir), _blend);
        public Interval HeightBound(PqsCone cone, Interval h) => Combine.Apply(Mode, h, Stack.Bound(cone), _blend);

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
            {
                var p = new Double3(b.X[i], b.Y[i], b.Z[i]);
                b.D[i] = Combine.Apply(Mode, b.D[i], Stack.Height(p) - p.Length, _blend);
            }
        }

        public override Interval Bound(Interval incoming, Double3 c, double r) =>
            Combine.Apply(Mode, incoming, PlanetHeight.DensityBound(Stack.Min, Stack.Max, Stack.Bound, c, r), _blend);
    }

    /// <summary>A planet's compiled height stage: one surface distance per direction, used where the PQS stack's height was.</summary>
    public sealed class PlanetHeight
    {
        private readonly IRadialOperation[] _steps;

        public PqsStack Stack { get; }
        /// <summary>Just the stock terrain: heights and bounds are the stack's own.</summary>
        public bool IsPlain { get; }
        /// <summary>Lowest and highest height anywhere.</summary>
        public double Min { get; }
        public double Max { get; }

        internal PlanetHeight(PqsStack stack, IRadialOperation[] steps)
        {
            Stack = stack; _steps = steps;
            IsPlain = steps.Length == 1 && steps[0] is PqsSourceOperation p && p.IsPlain && p.Stack == stack;
            if (IsPlain) { Min = stack.Min; Max = stack.Max; return; }
            Interval all = Bound(new PqsCone(new Double3(0, 1, 0), Math.PI));
            Min = all.Lo; Max = all.Hi;
        }

        /// <summary>Surface distance from the centre along a direction (need not be unit).</summary>
        public double Height(Double3 d)
        {
            if (IsPlain) return Stack.Height(d);
            double l = d.Length;
            if (!(l > 0)) return Min;
            Double3 u = d * (1 / l);
            double h = DensityOperation.Empty;
            for (int i = 0; i < _steps.Length; i++) h = _steps[i].Height(u, h);
            return h;
        }

        /// <summary>Lowest and highest height over a cone of directions.</summary>
        public Interval Bound(PqsCone c)
        {
            if (IsPlain) return Stack.Bound(c);
            var h = new Interval(DensityOperation.Empty, DensityOperation.Empty);
            for (int i = 0; i < _steps.Length; i++) h = _steps[i].HeightBound(c, h);
            return h;
        }

        /// <summary>Bounds of height(direction) - distance over a ball, as <see cref="PlanetOperation"/> takes them.</summary>
        internal static Interval DensityBound(double min, double max, Func<PqsCone, Interval> heights, Double3 c, double r)
        {
            double l = c.Length;
            if (!(l - r > min * 0.25)) return new Interval(min - (l + r), max - Math.Max(0, l - r));
            Interval h = heights(new PqsCone(c * (1 / l), Math.Asin(Math.Min(1, r / l))));
            return new Interval(h.Lo - (l + r), h.Hi - (l - r));
        }
    }

    /// <summary>Rock below a recipe's height stage: density = height(direction) - distance from the centre.</summary>
    public sealed class PlanetHeightOperation : DensityOperation
    {
        public PlanetHeight Height { get; }
        public PlanetHeightOperation(PlanetHeight height) { Height = height; }

        public override void Apply(SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
            {
                double x = b.X[i], y = b.Y[i], z = b.Z[i];
                double s = Height.Height(new Double3(x, y, z)) - Math.Sqrt(x * x + y * y + z * z);
                if (s > b.D[i]) b.D[i] = s;
            }
        }

        public override Interval Bound(Interval incoming, Double3 c, double r) =>
            Combine.Apply(CombineMode.Union, incoming, PlanetHeight.DensityBound(Height.Min, Height.Max, Height.Bound, c, r), 0);
    }

    /// <summary>An OCEAN block: sea level in metres above the body's radius, and the body whose ocean material to use.</summary>
    public sealed class PlanetOcean
    {
        public double Altitude { get; }
        public string Material { get; }
        public PlanetOcean(double altitude, string material) { Altitude = altitude; Material = material; }
    }

    /// <summary>A built planet recipe.</summary>
    public sealed class PlanetBuild
    {
        public Shape Shape { get; internal set; }
        /// <summary>The height stage, for every query that wants one height per direction.</summary>
        public PlanetHeight Height { get; internal set; }
        /// <summary>Whether caves, tunnels, voids, warps or off-centre sources follow the height stage.</summary>
        public bool HasVolume { get; internal set; }
        /// <summary>The height stage alone as a shape: the ground before caves, for the dug-wall look of exposed cave walls.</summary>
        public Shape HeightShape { get; internal set; }
        /// <summary>Whether a volume operation may change the density within a ball; null without a volume stage.</summary>
        public Func<Double3, double, bool> VolumeNear { get; internal set; }
        /// <summary>(centre, radius, full): whether the volume stage leaves every rounded value in the ball as the ground has it, every
        /// value at or above full rounding alike. Decides a box by bounds where the ground's own bound can't.</summary>
        public Func<Double3, double, double, bool> VolumeKeeps { get; internal set; }
        /// <summary>Farthest rock from the centre, for <see cref="PlanetShape.Fits"/>.</summary>
        public double MaxHeight { get; internal set; }
        public PlanetOcean Ocean { get; internal set; }
        /// <summary>The recipe with every random value fixed, and its hash for the save check.</summary>
        public ShapeNode Resolved { get; internal set; }
        public ulong Hash { get; internal set; }
    }

    /// <summary>
    /// A VOLUMETRIC_PLANET_SHAPE: the bodies it is for and an ordered list of operations. The height stage (sources, noise,
    /// crater, terrace, heightmap) compiles into one height per direction; the volume stage (caves, tunnels, voids, warp,
    /// off-centre or subtracted sources) changes only the density. A height operation can't follow a volume one.
    /// </summary>
    public sealed class PlanetRecipe
    {
        public const string NodeName = "VOLUMETRIC_PLANET_SHAPE";

        private readonly HashSet<string> _bodies;
        private readonly List<ShapeNode> _operations;

        public string Name { get; }
        public PlanetOcean Ocean { get; }
        public IEnumerable<string> Bodies => _bodies;

        private PlanetRecipe(string name, HashSet<string> bodies, List<ShapeNode> operations, PlanetOcean ocean)
        {
            Name = name; _bodies = bodies; _operations = operations; Ocean = ocean;
        }

        /// <summary>Stock terrain alone: what a body without a recipe has.</summary>
        public static PlanetRecipe Default { get; } = new PlanetRecipe("pqs", new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            new List<ShapeNode> { new ShapeNode("OP").Add("type", "pqs") }, null);

        public static PlanetRecipe Parse(ShapeNode node)
        {
            string name = node.Get("name");
            if (string.IsNullOrEmpty(name)) throw new ShapeException("a planet shape recipe has no name");
            string where = "planet shape '" + name + "'";
            foreach (var v in node.Values)
                if (v.Key != "name" && v.Key != "bodies") throw new ShapeException(where + ": unknown parameter '" + v.Key + "'");
            var bodies = new HashSet<string>((node.Get("bodies") ?? "").Split(',').Select(x => x.Trim()).Where(x => x.Length > 0), StringComparer.OrdinalIgnoreCase);
            if (bodies.Count == 0) throw new ShapeException(where + ": bodies is required");
            PlanetOcean ocean = null;
            var ops = new List<ShapeNode>();
            foreach (ShapeNode n in node.Nodes)
                if (n.Name == "OP") ops.Add(n);
                else if (n.Name == "OCEAN")
                {
                    if (ocean != null) throw new ShapeException(where + ": more than one OCEAN");
                    ocean = ParseOcean(n, where + ", OCEAN");
                }
                else throw new ShapeException(where + ": unknown node '" + n.Name + "'");
            if (ops.Count == 0) throw new ShapeException(where + " has no operations");
            return new PlanetRecipe(name, bodies, ops, ocean);
        }

        private static PlanetOcean ParseOcean(ShapeNode n, string where)
        {
            foreach (var v in n.Values)
                if (v.Key != "altitude" && v.Key != "material") throw new ShapeException(where + ": unknown parameter '" + v.Key + "'");
            if (n.Nodes.Count > 0) throw new ShapeException(where + ": unknown node '" + n.Nodes[0].Name + "'");
            string alt = n.Get("altitude"), material = n.Get("material");
            if (alt == null) throw new ShapeException(where + ": missing altitude");
            if (!ValueRange.TryParse(alt, out ValueRange r) || r.Lo != r.Hi || r.PerRadius || !(Math.Abs(r.Lo) <= 1e9))
                throw new ShapeException(where + ": altitude '" + alt + "' is not a number of metres");
            if (string.IsNullOrWhiteSpace(material)) throw new ShapeException(where + ": missing material (the body whose ocean to use)");
            return new PlanetOcean(r.Lo, material.Trim());
        }

        /// <summary>Whether the recipe names this body (case is ignored).</summary>
        public bool AppliesTo(string body) => body != null && _bodies.Contains(body);

        /// <summary>The recipes for a body, first by name; the caller logs when there is more than one. Empty: stock terrain.</summary>
        public static List<PlanetRecipe> For(IEnumerable<PlanetRecipe> recipes, string body) =>
            recipes.Where(r => r.AppliesTo(body)).OrderBy(r => r.Name, StringComparer.Ordinal).ToList();

        /// <summary>The seed of a body's recipe: the same recipe always resolves the same on the same body.</summary>
        public static long BodySeed(string body) => unchecked((long)Fnv(body ?? ""));

        /// <summary>Draws the random values and builds the body's shape and height function.</summary>
        public PlanetBuild Build(PqsStack stack, string body, Func<string, HeightMap> heightMaps = null)
        {
            if (stack == null) throw new ArgumentNullException(nameof(stack));
            string recipe = "planet shape '" + Name + "'";
            if (!(stack.Sphere.Radius > 0)) throw new ShapeException(recipe + ": the body has no radius");
            var context = new ShapeContext { Seed = BodySeed(body), Radius = stack.Sphere.Radius, Pqs = stack, HeightMap = heightMaps };
            var resolved = new ShapeNode(NodeName).Add("name", Name).Add("bodies", body ?? "");
            var steps = new List<IRadialOperation>();
            var ops = new List<DensityOperation>(); // during the height stage: the height so far, as one density operation
            PlanetHeight height = null;
            bool volume = false;
            double extent = 0;
            for (int i = 0; i < _operations.Count; i++)
            {
                ShapeNode n = _operations[i];
                string type = n.Get("type"), where = recipe + ", operation " + (i + 1) + " (" + (type ?? "no type") + ")";
                var factory = ShapeOperations.Find(type) ?? throw new ShapeException(where + ": unknown operation type");
                if (n.Nodes.Count > 0) throw new ShapeException(where + ": unknown node '" + n.Nodes[0].Name + "'");
                var args = new OperationArgs(n, i, where, context, ops);
                DensityOperation op = factory(args);
                args.CheckAllUsed();
                bool radial = op is IRadialOperation ro && ro.IsRadial;
                if (i == 0 && !(radial && (op is PqsSourceOperation p ? p.Mode == CombineMode.Union : op is SourceOperation s && s.CanBeFirst)))
                    throw new ShapeException(where + ": the first operation must be a centred source that is added (pqs, sphere, ellipsoid, heightmap)");
                if (radial && volume)
                    throw new ShapeException(where + ": a height operation can't follow caves, tunnels, voids, warps or off-centre sources");
                resolved.Add(args.Resolved);
                if (radial)
                {
                    steps.Add((IRadialOperation)op);
                    height = new PlanetHeight(stack, steps.ToArray());
                    ops.Clear();
                    ops.Add(height.IsPlain ? (DensityOperation)new PlanetOperation(stack) : new PlanetHeightOperation(height));
                    continue;
                }
                if (!volume) extent = height.Max;
                volume = true;
                if (op is SourceOperation src)
                {
                    extent = src.Extent(extent);
                    if (double.IsInfinity(extent)) throw new ShapeException(where + ": can't tell how far this reaches when it adds rock; use combine = subtract");
                }
                else if (op is DomainOperation dom) extent += 2 * dom.FurthestMove;
                else throw new ShapeException(where + ": this operation can't be used on a planet");
                ops.Add(op);
            }
            if (!volume) extent = height.Max;
            if (!(height.Min > 0)) throw new ShapeException(recipe + ": the ground reaches the body's centre");
            if (Ocean != null)
                resolved.Add(new ShapeNode("OCEAN").Add("altitude", Ocean.Altitude.ToString("R", CultureInfo.InvariantCulture) + "m").Add("material", Ocean.Material));
            DensityOperation[] volumeOps = ops.Skip(1).ToArray();
            Func<Double3, double, bool> near = null;
            Func<Double3, double, double, bool> keeps = null;
            if (volume)
                keeps = (c, r, full) =>
                {
                    foreach (DensityOperation o in volumeOps)
                        if (!(o is SourceOperation so) || so.MayLower(c, r, full)) return false;
                    return true;
                };
            if (volume)
                near = (c, r) =>
                {
                    foreach (DensityOperation o in volumeOps)
                        if (!(o is SourceOperation so) || so.MayChange(c, r)) return true;
                    return false;
                };
            return new PlanetBuild
            {
                HeightShape = volume ? new Shape(new[] { ops[0] }, resolved) : null, VolumeNear = near, VolumeKeeps = keeps,
                Shape = new Shape(ops.ToArray(), resolved), Height = height, HasVolume = volume, MaxHeight = extent, Ocean = Ocean,
                Resolved = resolved, Hash = HashOf(resolved),
            };
        }

        /// <summary>
        /// Hash of what a resolved recipe builds: its operations and ocean, not its name, so renaming a recipe or moving a body to
        /// an identical one keeps the body's digs.
        /// </summary>
        public static ulong HashOf(ShapeNode resolved)
        {
            var shape = new ShapeNode(NodeName);
            foreach (ShapeNode n in resolved.Nodes) shape.Add(n);
            return Fnv(Canonical(shape));
        }

        /// <summary>A node as text with every value in order, for hashing.</summary>
        public static string Canonical(ShapeNode node)
        {
            var sb = new StringBuilder();
            void Write(ShapeNode n)
            {
                sb.Append(n.Name).Append('{');
                foreach (var v in n.Values) sb.Append(v.Key).Append('=').Append(v.Value).Append(';');
                foreach (ShapeNode c in n.Nodes) Write(c);
                sb.Append('}');
            }
            Write(node);
            return sb.ToString();
        }

        /// <summary>FNV-1a, 64 bits, over UTF-16 code units: the same on every runtime, unlike string.GetHashCode.</summary>
        public static ulong Fnv(string s)
        {
            ulong h = 14695981039346656037UL;
            unchecked { foreach (char c in s) { h ^= c; h *= 1099511628211UL; } }
            return h;
        }
    }
}
