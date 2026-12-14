using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace VolumetricAsteroids.Core
{
    /// <summary>A VOLUMETRIC_ASTEROID_SHAPE: which asteroids it is for, and an ordered list of density operations.</summary>
    public sealed class ShapeRecipe
    {
        public const string NodeName = "VOLUMETRIC_ASTEROID_SHAPE";

        private readonly HashSet<string> _classes, _types, _groups, _bodies; // null = any
        private readonly List<ShapeNode> _operations;

        public string Name { get; }
        public double Weight { get; }

        private ShapeRecipe(string name, double weight, HashSet<string> classes, HashSet<string> types, HashSet<string> groups, HashSet<string> bodies,
            List<ShapeNode> operations)
        {
            Name = name; Weight = weight; _classes = classes; _types = types; _groups = groups; _bodies = bodies; _operations = operations;
        }

        /// <summary>The close approximation of the game's own shape, used when no other recipe applies.</summary>
        public static ShapeRecipe Default { get; } =
            new ShapeRecipe("stock", 1, null, null, null, null, new List<ShapeNode> { new ShapeNode("OP").Add("type", "stock") });

        /// <summary>The word in <c>classes</c> that stands for every class after stock's E (F, L, M, R, V and on, with no upper limit).</summary>
        public const string AllGiants = "giant";

        /// <summary>A class after stock's E: one letter past E.</summary>
        public static bool IsGiant(string sizeClass) =>
            sizeClass != null && sizeClass.Length == 1 && char.IsLetter(sizeClass[0]) && char.ToUpperInvariant(sizeClass[0]) > 'E' && char.ToUpperInvariant(sizeClass[0]) <= 'Z';

        public static ShapeRecipe Parse(ShapeNode node)
        {
            string name = node.Get("name");
            if (string.IsNullOrEmpty(name)) throw new ShapeException("a shape recipe has no name");
            string where = "shape '" + name + "'";
            double weight = 1;
            foreach (var v in node.Values)
                switch (v.Key)
                {
                    case "name": case "classes": case "types": case "groups": case "bodies": break;
                    case "weight":
                        if (!double.TryParse(v.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out weight) || !(weight >= 0) || double.IsInfinity(weight))
                            throw new ShapeException(where + ": weight must be 0 or more");
                        break;
                    default: throw new ShapeException(where + ": unknown parameter '" + v.Key + "'");
                }
            foreach (ShapeNode n in node.Nodes)
                if (n.Name != "OP") throw new ShapeException(where + ": unknown node '" + n.Name + "'");
            if (node.Nodes.Count == 0) throw new ShapeException(where + " has no operations");
            HashSet<string> types = Set(node.Get("types"));
            if (types != null)
                foreach (string t in types)
                    if (t != "primary" && t != "secondary") throw new ShapeException(where + ": unknown type '" + t + "' (primary, secondary)");
            return new ShapeRecipe(name, weight, Set(node.Get("classes")), types, Set(node.Get("groups"), true), Set(node.Get("bodies"), true), node.Nodes.ToList());
        }

        private static HashSet<string> Set(string s, bool anyCase = false)
        {
            if (string.IsNullOrEmpty(s)) return null;
            var set = new HashSet<string>(s.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0), anyCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            return set.Count == 0 ? null : set;
        }

        /// <summary>Names of the height maps that the recipe uses.</summary>
        public IEnumerable<string> HeightMaps =>
            _operations.Where(o => o.Get("type") == "heightmap" && o.Get("map") != null).Select(o => o.Get("map").Trim());

        /// <summary>
        /// Whether the recipe is for this asteroid. <paramref name="group"/> is the spawn group that made it (Kopernicus's asteroid groups), null
        /// for none; <paramref name="body"/> the body it orbited when it appeared. A recipe that names groups or bodies is only for those.
        /// </summary>
        public bool AppliesTo(string sizeClass, string type, string group = null, string body = null) =>
            (_classes == null || _classes.Contains(sizeClass) || _classes.Contains(AllGiants) && IsGiant(sizeClass)) && (_types == null || _types.Contains(type))
            && (_groups == null || group != null && _groups.Contains(group)) && (_bodies == null || body != null && _bodies.Contains(body));

        /// <summary>
        /// Picks a recipe by class, type ("primary" or "secondary"), spawn group, body, weight and seed. The order of the list doesn't matter.
        /// </summary>
        public static ShapeRecipe Select(IEnumerable<ShapeRecipe> recipes, string sizeClass, string type, long seed, string group = null, string body = null)
        {
            List<ShapeRecipe> fit = recipes.Where(r => r.Weight > 0 && r.AppliesTo(sizeClass, type, group, body)).OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
            double total = fit.Sum(r => r.Weight), pick = Rng.For(seed, -1, "recipe").NextDouble() * total;
            foreach (ShapeRecipe r in fit) { pick -= r.Weight; if (pick < 0) return r; }
            return fit.Count > 0 ? fit[fit.Count - 1] : Default;
        }

        /// <summary>Draws the random values and builds the shape.</summary>
        public Shape Build(ShapeContext context)
        {
            if (!(context.Radius > 0)) throw new ShapeException("shape '" + Name + "': the asteroid has no radius");
            var ops = new List<DensityOperation>();
            var resolved = new ShapeNode(NodeName).Add("name", Name);
            for (int i = 0; i < _operations.Count; i++)
            {
                ShapeNode n = _operations[i];
                string type = n.Get("type"), where = "shape '" + Name + "', operation " + (i + 1) + " (" + (type ?? "no type") + ")";
                var factory = ShapeOperations.Find(type) ?? throw new ShapeException(where + ": unknown operation type");
                if (n.Nodes.Count > 0) throw new ShapeException(where + ": unknown node '" + n.Nodes[0].Name + "'");
                var args = new OperationArgs(n, i, where, context, ops);
                DensityOperation op = factory(args);
                args.CheckAllUsed();
                if (i == 0 && !(op is SourceOperation first && first.CanBeFirst))
                    throw new ShapeException(where + ": the first operation must be a source that is added");
                ops.Add(op);
                resolved.Add(args.Resolved);
            }
            return new Shape(ops.ToArray(), resolved);
        }
    }

    /// <summary>A built shape: density at any position, computed on demand and never stored.</summary>
    public sealed class Shape
    {
        private readonly DensityOperation[] _ops;

        /// <summary>The recipe with every random value fixed; building it again with the same seed gives the same shape.</summary>
        public ShapeNode Resolved { get; }

        internal Shape(DensityOperation[] ops, ShapeNode resolved) { _ops = ops; Resolved = resolved; }

        /// <summary>Builds what the operations bake once per shape (a shell's direction map) now, before any meshing asks for it;
        /// milliseconds taken.</summary>
        public long Prepare()
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            foreach (DensityOperation o in _ops) if (o is ShellOperation s) _ = s.Map;
            return w.ElapsedMilliseconds;
        }

        /// <summary>The operations in order (read only).</summary>
        public System.Collections.Generic.IReadOnlyList<DensityOperation> Operations => _ops;

        public void Evaluate(SampleBlock block) => Run(_ops, block);

        /// <summary>Whether this shape is 'start' (one operation) followed by more operations, all evaluated in order, so that
        /// <see cref="Evaluate(SampleBlock, Shape, double[])"/> can give both from one evaluation of 'start' (a planet's ground and
        /// ground-with-caves).</summary>
        public bool StartsWith(Shape start) => start != null && start._ops.Length == 1 && _ops.Length > 0 && ReferenceEquals(_ops[0], start._ops[0]) && Start(_ops) == 0;

        /// <summary>As <see cref="Evaluate(SampleBlock)"/>, also writing to 'start' the values of 'start' (see <see cref="StartsWith"/>)
        /// at the same positions: the very values its own evaluation gives, as operations read only their position.</summary>
        public void Evaluate(SampleBlock block, Shape start, double[] values)
        {
            if (!StartsWith(start)) throw new ArgumentException("the shape doesn't start with that one");
            Apply(_ops[0], block);
            Array.Copy(block.D, values, block.Count);
            for (int i = 1; i < _ops.Length; i++) Apply(_ops[i], block);
        }

        /// <summary>The operations after the start (see <see cref="StartsWith"/>) on a block whose densities hold the start's values,
        /// wherever they came from.</summary>
        public void EvaluateAfterStart(SampleBlock block)
        {
            for (int i = 1; i < _ops.Length; i++) Apply(_ops[i], block);
        }

        /// <summary>Whether this shape is 'start' followed only by unblended subtractions (tunnels, voids, caves): then its value is
        /// exactly the least of the start's and <see cref="EvaluateCuts"/>'s.</summary>
        public bool CutsOnly(Shape start)
        {
            if (!StartsWith(start)) return false;
            for (int i = 1; i < _ops.Length; i++)
                if (!(_ops[i] is SourceOperation s) || s.Mode != CombineMode.Subtract || s.BlendWidth != 0) return false;
            return true;
        }

        /// <summary>The operations after the first alone, on solid rock (see <see cref="CutsOnly"/>): the least of the cuts.</summary>
        public void EvaluateCuts(SampleBlock block)
        {
            for (int i = 0; i < block.Count; i++) block.D[i] = double.PositiveInfinity;
            for (int i = 1; i < _ops.Length; i++) Apply(_ops[i], block);
        }

        internal static void Run(DensityOperation[] ops, SampleBlock block)
        {
            for (int i = Start(ops); i < ops.Length; i++) Apply(ops[i], block);
        }

        private static void Apply(DensityOperation op, SampleBlock block)
        {
            long t0 = Profile.Now();
            try { op.Apply(block); } finally { Profile.Add(Profile.OpStep(op), t0, block.Count); }
        }

        internal static Interval Run(DensityOperation[] ops, Double3 center, double radius)
        {
            var d = new Interval(DensityOperation.Empty, DensityOperation.Empty);
            for (int i = Start(ops); i < ops.Length; i++) d = ops[i].Bound(d, center, radius);
            return d;
        }

        // the last bend evaluates everything before it by itself
        private static int Start(DensityOperation[] ops)
        {
            int i = ops.Length - 1;
            while (i > 0 && !(ops[i] is DomainOperation)) i--;
            return Math.Max(i, 0);
        }

        public double Evaluate(Double3 p)
        {
            var b = new SampleBlock();
            b.SetPoint(p);
            Evaluate(b);
            return b.D[0];
        }

        public Interval Bound(Double3 center, double radius) => Run(_ops, center, radius);
    }
}
