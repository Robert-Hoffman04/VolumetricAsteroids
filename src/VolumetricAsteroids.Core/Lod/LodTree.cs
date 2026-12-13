using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// A cube of 16 x 16 x 16 cells at a detail level, and which of its 26 neighbours have twice or half its detail. The mesh
    /// depends on nothing else, so it can be reused wherever the same key comes up.
    /// </summary>
    public readonly struct LodKey : IEquatable<LodKey>
    {
        public readonly int Level;
        public readonly ChunkCoord Coord;
        /// <summary>Bit (z+1)*9 + (y+1)*3 + x+1 per neighbour.</summary>
        public readonly int Coarser, Finer;

        public LodKey(int level, ChunkCoord coord, int coarser, int finer) { Level = level; Coord = coord; Coarser = coarser; Finer = finer; }

        public static int Bit(int x, int y, int z) => 1 << ((z + 1) * 9 + (y + 1) * 3 + x + 1);

        public bool Equals(LodKey o) => Level == o.Level && Coord.Equals(o.Coord) && Coarser == o.Coarser && Finer == o.Finer;
        public override bool Equals(object obj) => obj is LodKey k && Equals(k);
        public override int GetHashCode() => unchecked(((Coord.GetHashCode() * 31 + Level) * 31 + Coarser) * 31 + Finer);
    }

    /// <summary>
    /// Chooses which nodes to draw for some viewpoints. A node is split while a viewpoint is nearer than a multiple of its size,
    /// which keeps touching nodes within one level of each other. Only nodes that may have a surface are visited, so cost
    /// follows the surface nearby plus the logarithm of the asteroid's size.
    /// </summary>
    public sealed class LodTree
    {
        private readonly DensityField _field;
        private readonly double _factor;
        private readonly double _extent;
        private readonly Double3[] _eyes;

        public int MaxLevel { get; }
        /// <summary>The finest level drawn: nodes of this level are never split. 0 for full detail.</summary>
        public int Floor { get; set; }
        /// <summary>Levels up to this one split only within <see cref="NearRadius"/> (graded, see <see cref="Splits"/>). -1: none.</summary>
        public int CoarseFloor { get; set; } = -1;
        /// <summary>For levels up to <see cref="CoarseFloor"/>: a node is split only nearer than min(factor, 2 + radius / size) times
        /// its size. Negative: never split. Each level's reach still exceeds the next finer one's by twice that one's size (more
        /// than the √3 diagonal a neighbour can add), so touching nodes stay within one level of each other.</summary>
        public double NearRadius { get; set; } = -1;
        /// <summary>For tests: <see cref="Select"/> stops after this many visited nodes, or this many milliseconds, and returns
        /// null. 0: no limit.</summary>
        public int Limit { get; set; }
        public long TimeLimit { get; set; }
        private int _visits;
        /// <summary>Nodes visited by the last <see cref="Select"/> (counted only with a <see cref="Limit"/> or <see cref="TimeLimit"/>).</summary>
        public int Visits => _visits;
        private bool _over;
        private System.Diagnostics.Stopwatch _clock;

        /// <param name="extent">Distance from the centre that the rock stays within.</param>
        /// <param name="factor">A node is split nearer than this many times its own size. At least 2.</param>
        public LodTree(DensityField field, double extent, double factor, Double3[] eyes)
        {
            if (!(factor >= 2)) throw new ArgumentOutOfRangeException(nameof(factor));
            _field = field; _extent = extent; _factor = factor; _eyes = eyes;
            MaxLevel = TopLevel(extent, field.VoxelSize);
        }

        /// <summary>The coarsest level still has 24 cells from the centre to the edge, so the whole rock keeps its outline.</summary>
        public static int TopLevel(double extent, double voxel)
        {
            int l = 0;
            while (l < 20 && voxel * (2 << l) <= extent / 24) l++;
            return l;
        }

        private double Size(int level) => _field.ChunkSize * (1 << level);

        /// <summary>Hysteresis: nodes split by the previous selection (from its <see cref="SplitNodes"/>). Such a node stays split
        /// until a viewpoint is <see cref="Hold"/> of its size farther than the split distance, so small camera moves don't flip
        /// levels back and forth. Null: none. <see cref="Select"/> stays a pure function of (eyes, previous set).</summary>
        public HashSet<LodCache.Key> Previous { get; set; }
        /// <summary>Extra reach, in node sizes, of a node split last time. At most 2 - √3 (0.268): each level's reach exceeds the
        /// next finer one's by at least twice that one's size, a touching node adds at most √3 of it, so a held split still
        /// keeps touching nodes within one level of each other.</summary>
        public const double Hold = 0.25;
        /// <summary>Nodes split by the last <see cref="Select"/>: the next selection's <see cref="Previous"/>.</summary>
        public HashSet<LodCache.Key> SplitNodes { get; } = new HashSet<LodCache.Key>();

        /// <summary>Whether the node's half-size children are drawn instead, if it is reached at all.</summary>
        public bool Splits(int level, ChunkCoord c)
        {
            if (level <= Floor) return false;
            if (level > MaxLevel) return true;
            double s = Size(level), reach = s * _factor;
            if (level <= CoarseFloor)
            {
                if (NearRadius < 0) return false;
                reach = Math.Min(reach, NearRadius + 2 * s);
            }
            if (Previous != null && Previous.Contains(new LodCache.Key(level, c))) reach += Hold * s;
            foreach (Double3 e in _eyes)
            {
                double x = Away(e.X, c.X * s, s), y = Away(e.Y, c.Y * s, s), z = Away(e.Z, c.Z * s, s);
                if (x * x + y * y + z * z < reach * reach) return true;
            }
            return false;
        }

        private static double Away(double p, double lo, double size) => p < lo ? lo - p : p > lo + size ? p - lo - size : 0;

        private static ChunkCoord Parent(ChunkCoord c) => new ChunkCoord(c.X >> 1, c.Y >> 1, c.Z >> 1);

        /// <summary>For a planet: each selected node's direction-grid heights, from the listing's check, for its mesher. Filled by
        /// <see cref="Select"/>.</summary>
        public System.Collections.Concurrent.ConcurrentDictionary<LodKey, GridPatch> Patches { get; } = new System.Collections.Concurrent.ConcurrentDictionary<LodKey, GridPatch>();
        /// <summary>Visit each level's nodes on several threads (a planet's grid checks cost hundreds of height evaluations each).</summary>
        public bool Parallel { get; set; }
        /// <summary>Upper bound on threads used when <see cref="Parallel"/> is set, so listing doesn't starve the game's main thread.</summary>
        public int MaxParallelism { get; set; } = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
        /// <summary>Optional cross-request cache of undug node surface presence and coarse grid patches.</summary>
        public LodCache Cache { get; set; }

        public List<LodKey> Select()
        {
            var result = new List<LodKey>();
            SplitNodes.Clear();
            _visits = 0; _over = false;
            _clock = TimeLimit > 0 ? System.Diagnostics.Stopwatch.StartNew() : null;
            int r = (int)Math.Floor((_extent + 2 * _field.VoxelSize) / Size(MaxLevel));
            var level = new List<KeyValuePair<ChunkCoord, GridPatch>>();
            for (int z = -r - 1; z <= r; z++)
                for (int y = -r - 1; y <= r; y++)
                    for (int x = -r - 1; x <= r; x++) level.Add(new KeyValuePair<ChunkCoord, GridPatch>(new ChunkCoord(x, y, z), null));
            // level by level: what one level splits is the next one's work
            var grids = new System.Threading.ThreadLocal<RadialGrid>(() => new RadialGrid());
            LodCache cache = Cache;
            var opts = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, MaxParallelism) };
            for (int l = MaxLevel; l >= 0 && level.Count > 0 && !_over; l--)
            {
                var next = new List<KeyValuePair<ChunkCoord, GridPatch>>();
                int lv = l;
                Action<KeyValuePair<ChunkCoord, GridPatch>> visit = e =>
                {
                    ChunkCoord c = e.Key;
                    if (_over) return;
                    if ((Limit > 0 || TimeLimit > 0) && System.Threading.Interlocked.Increment(ref _visits) > Limit && Limit > 0 || _clock != null && _clock.ElapsedMilliseconds > TimeLimit) { _over = true; return; }
                    bool edits = _field.HasEditsNear(lv, c);
                    GridPatch patch = null;
                    if (!edits && cache != null && cache.TryGet(lv, c, out LodCache.Entry cached))
                    {
                        if (!cached.MayHaveSurface) return;
                        patch = cached.Patch;
                    }
                    else
                    {
                        bool may = _field.MayHaveSurface(lv, c, grids.Value, e.Value, out patch);
                        if (!edits && cache != null) cache.Put(lv, c, may, patch);
                        if (!may) return;
                    }
                    if (Splits(lv, c))
                    {
                        lock (SplitNodes) SplitNodes.Add(new LodCache.Key(lv, c));
                        lock (next) for (int i = 0; i < 8; i++) next.Add(new KeyValuePair<ChunkCoord, GridPatch>(new ChunkCoord(c.X * 2 + (i & 1), c.Y * 2 + (i >> 1 & 1), c.Z * 2 + (i >> 2)), patch));
                        return;
                    }
                    LodKey k = Leaf(lv, c);
                    if (patch != null) Patches[k] = patch;
                    lock (result) result.Add(k);
                };
                if (Parallel && level.Count > 8) System.Threading.Tasks.Parallel.ForEach(level, opts, visit);
                else foreach (var e in level) visit(e);
                level = next;
            }
            grids.Dispose();
            return _over ? null : result;
        }

        private LodKey Leaf(int level, ChunkCoord c)
        {
            int coarser = 0, finer = 0;
            for (int z = -1; z <= 1; z++)
                for (int y = -1; y <= 1; y++)
                    for (int x = -1; x <= 1; x++)
                    {
                        if (x == 0 && y == 0 && z == 0) continue;
                        var n = new ChunkCoord(c.X + x, c.Y + y, c.Z + z);
                        if (level < MaxLevel && !Splits(level + 1, Parent(n))) coarser |= LodKey.Bit(x, y, z);
                        else if (Splits(level, n)) finer |= LodKey.Bit(x, y, z);
                    }
            return new LodKey(level, c, coarser, finer);
        }
    }

    /// <summary>
    /// Thread-safe cache of undug node surface presence and coarse direction-grid patches across <see cref="LodTree.Select"/> calls.
    /// Avoids re-evaluating thousands of unchanged planet nodes every time the camera moves.
    /// </summary>
    public sealed class LodCache
    {
        public readonly struct Key : IEquatable<Key>
        {
            public readonly int Level;
            public readonly ChunkCoord Coord;
            public Key(int level, ChunkCoord coord) { Level = level; Coord = coord; }
            public bool Equals(Key o) => Level == o.Level && Coord.Equals(o.Coord);
            public override bool Equals(object obj) => obj is Key k && Equals(k);
            public override int GetHashCode() => unchecked(Coord.GetHashCode() * 31 + Level);
        }

        public readonly struct Entry
        {
            public readonly bool MayHaveSurface;
            public readonly GridPatch Patch;
            public Entry(bool may, GridPatch patch) { MayHaveSurface = may; Patch = patch; }
        }

        private readonly System.Collections.Concurrent.ConcurrentDictionary<Key, Entry> _entries =
            new System.Collections.Concurrent.ConcurrentDictionary<Key, Entry>();
        private readonly int _maxEntries;
        private readonly int _patchMinLevel;

        public LodCache(int maxEntries = 32768, int patchMinLevel = 4)
        {
            _maxEntries = maxEntries;
            _patchMinLevel = patchMinLevel;
        }

        public bool TryGet(int level, ChunkCoord c, out Entry entry) => _entries.TryGetValue(new Key(level, c), out entry);

        public void Put(int level, ChunkCoord c, bool may, GridPatch patch)
        {
            if (_entries.Count >= _maxEntries) return;
            _entries[new Key(level, c)] = new Entry(may, level >= _patchMinLevel ? patch : null);
        }

        public void Clear() => _entries.Clear();
    }
}
