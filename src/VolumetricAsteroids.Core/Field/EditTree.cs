using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// What digging did to one chunk, or to a cube of chunks: null is nothing, Void is that everything in it is gone, else it has
    /// eight children or, for a chunk, the samples that were lowered. Never changes once made.
    /// </summary>
    public sealed class EditNode
    {
        /// <summary>A lowered sample is less than this.</summary>
        public const sbyte None = 127;
        /// <summary>A whole cube with no rock left: every sample is saturated. Costs nothing.</summary>
        public static readonly EditNode Void = new EditNode();

        internal readonly EditNode[] Kids;
        // blocks of 4 x 4 x 4 samples: 0 none lowered, 1 all saturated, else 2 + which 64 values
        private readonly byte[] _index;
        private readonly sbyte[] _data;
        /// <summary>Of the original rock's samples; 0 if not known yet.</summary>
        internal ulong Check;
        /// <summary>What digging took here; set and read by DugVolume alone.</summary>
        internal RockMoments? Removed;
        public readonly int Leaves, Nodes;
        public readonly double Voids;

        private EditNode() { }

        private EditNode(EditNode[] kids, int level)
        {
            Kids = kids;
            foreach (EditNode k in kids)
            {
                if (k == null) continue;
                Nodes++;
                if (k == Void) Voids += Math.Pow(8, level - 1);
                else { Leaves += k.Leaves; Nodes += k.Nodes; Voids += k.Voids; }
            }
        }

        private EditNode(byte[] index, sbyte[] data, ulong check) { _index = index; _data = data; Check = check; Leaves = 1; }

        /// <summary>Eight equal children without detail become one.</summary>
        internal static EditNode Join(EditNode[] kids, int level)
        {
            bool none = true, all = true;
            foreach (EditNode k in kids) { none &= k == null; all &= k == Void; }
            return none ? null : all ? Void : new EditNode(kids, level);
        }

        /// <summary>A chunk from its 4096 samples, or null if nothing is lowered.</summary>
        internal static EditNode Leaf(sbyte[] s, ulong check)
        {
            var index = new byte[64];
            int n = 0;
            for (int b = 0; b < 64; b++)
            {
                int at = Corner(b), none = 0, gone = 0;
                for (int i = 0; i < 64; i++) { sbyte v = s[at + Inner(i)]; if (v == None) none++; else if (v == -127) gone++; }
                index[b] = none == 64 ? (byte)0 : gone == 64 ? (byte)1 : (byte)(2 + n++);
            }
            if (n == 0 && Array.TrueForAll(index, x => x == 0)) return null;
            var data = new sbyte[n * 64];
            for (int b = 0; b < 64; b++)
                if (index[b] > 1)
                    for (int i = 0, at = Corner(b), to = (index[b] - 2) * 64; i < 64; i++) data[to + i] = s[at + Inner(i)];
            return new EditNode(index, data, check);
        }

        internal static int Corner(int b) => (b & 3) * 4 + (b >> 2 & 3) * 64 + (b >> 4) * 1024;
        internal static int Inner(int i) => (i & 3) + (i >> 2 & 3) * 16 + (i >> 4) * 256;

        public bool IsLeaf => _index != null;

        /// <summary>A chunk's lowered value or None; x, y, z from 0 to 15.</summary>
        public sbyte At(int x, int y, int z)
        {
            if (this == Void) return -127;
            byte k = _index[x >> 2 | y >> 2 << 2 | z >> 2 << 4];
            return k == 0 ? None : k == 1 ? (sbyte)-127 : _data[(k - 2) * 64 + (x & 3) + (y & 3) * 4 + (z & 3) * 16];
        }

        public void Expand(sbyte[] s)
        {
            for (int b = 0; b < 64; b++)
            {
                byte k = this == Void ? (byte)1 : _index[b];
                for (int i = 0, at = Corner(b); i < 64; i++) s[at + Inner(i)] = k == 0 ? None : k == 1 ? (sbyte)-127 : _data[(k - 2) * 64 + i];
            }
        }

        /// <summary>About how many bytes a chunk's node takes.</summary>
        public int Bytes => _index == null ? 0 : 96 + 88 + 24 + _data.Length;
    }

    /// <summary>All edits of an asteroid, as eight octrees that meet in the centre. Never changes once made, so it is its own snapshot.</summary>
    public sealed class EditTree
    {
        /// <summary>Chunks are from -2^MaxLevel to 2^MaxLevel - 1.</summary>
        public const int MaxLevel = 22;
        public static readonly EditTree Empty = new EditTree(0, new EditNode[8]);
        internal static readonly EditNode Some = EditNode.Join(new EditNode[8] { EditNode.Void, null, null, null, null, null, null, null }, 1);

        internal readonly int Level;
        internal readonly EditNode[] Roots;
        public readonly int Leaves, Nodes;
        /// <summary>Chunks that are entirely gone.</summary>
        public readonly double Voids;

        internal EditTree(int level, EditNode[] roots)
        {
            Level = level; Roots = roots;
            foreach (EditNode r in roots)
            {
                if (r == null) continue;
                Nodes += 1 + r.Nodes; Leaves += r.Leaves;
                Voids += r == EditNode.Void ? Math.Pow(8, level) : r.Voids;
            }
        }

        public bool IsEmpty => Nodes == 0;

        /// <summary>No higher than needed, so that equal edits are equal trees.</summary>
        internal static EditTree Of(int level, EditNode[] roots)
        {
            bool any = false;
            foreach (EditNode r in roots) any |= r != null;
            if (!any) return Empty;
            while (level > 0)
            {
                for (int o = 0; o < 8; o++)
                {
                    if (roots[o] == null) continue;
                    if (roots[o].Kids == null) return new EditTree(level, roots);
                    for (int k = 0; k < 8; k++) if (k != o && roots[o].Kids[k] != null) return new EditTree(level, roots);
                }
                var r = new EditNode[8];
                for (int o = 0; o < 8; o++) r[o] = roots[o]?.Kids[o];
                roots = r; level--;
            }
            return new EditTree(level, roots);
        }

        /// <summary>The roots if the tree were this high.</summary>
        internal EditNode[] RootsAt(int level)
        {
            var r = (EditNode[])Roots.Clone();
            for (int l = Level + 1; l <= level; l++)
                for (int o = 0; o < 8; o++)
                {
                    var kids = new EditNode[8];
                    kids[o] = r[o];
                    r[o] = EditNode.Join(kids, l);
                }
            return r;
        }

        internal static ChunkCoord Root(int o) => new ChunkCoord(-(o & 1), -(o >> 1 & 1), -(o >> 2));

        /// <summary>The node of a cube of 2^level chunks, Void also if it lies in a larger one. Null if nothing is dug there.</summary>
        public EditNode Find(int level, ChunkCoord c)
        {
            if (Nodes == 0) return null;
            int up = level - Level;
            if (up > 0)
            {
                if (((c.X >> 31) ^ c.X) != 0 || ((c.Y >> 31) ^ c.Y) != 0 || ((c.Z >> 31) ^ c.Z) != 0) return null;
                return Roots[(c.X & 1) | (c.Y & 1) << 1 | (c.Z & 1) << 2] == null ? null : Some;
            }
            int d = -up;
            int sx = c.X >> 31, sy = c.Y >> 31, sz = c.Z >> 31;
            if (c.X >> d != sx || c.Y >> d != sy || c.Z >> d != sz) return null;
            EditNode n = Roots[(sx & 1) | (sy & 1) << 1 | (sz & 1) << 2];
            while (n != null && d > 0)
            {
                if (n.Kids == null) return n;
                d--;
                n = n.Kids[(c.X >> d & 1) | (c.Y >> d & 1) << 1 | (c.Z >> d & 1) << 2];
            }
            return n;
        }

        /// <summary>Every chunk with samples, and every largest cube that is gone, with its level.</summary>
        public IEnumerable<(int Level, ChunkCoord Coord, EditNode Node)> All()
        {
            var stack = new Stack<(int, ChunkCoord, EditNode)>();
            for (int o = 7; o >= 0; o--) if (Roots[o] != null) stack.Push((Level, Root(o), Roots[o]));
            while (stack.Count > 0)
            {
                (int l, ChunkCoord c, EditNode n) = stack.Pop();
                if (n.Kids == null) { yield return (l, c, n); continue; }
                for (int k = 7; k >= 0; k--) if (n.Kids[k] != null) stack.Push((l - 1, Kid(c, k), n.Kids[k]));
            }
        }

        internal static ChunkCoord Kid(ChunkCoord c, int k) => new ChunkCoord(c.X * 2 + (k & 1), c.Y * 2 + (k >> 1 & 1), c.Z * 2 + (k >> 2));

        public long Bytes
        {
            get { long b = Nodes * 130L; foreach (var n in All()) b += n.Node.Bytes - (n.Node.IsLeaf ? 96 : 0); return b; }
        }
    }

    /// <summary>Where digs changed the surface: single chunks, and cubes that were emptied in one go with what touches them.</summary>
    public sealed class ChangedChunks
    {
        public readonly HashSet<ChunkCoord> Chunks = new HashSet<ChunkCoord>();
        public readonly HashSet<(int Level, ChunkCoord Coord)> Cubes = new HashSet<(int, ChunkCoord)>();
        private HashSet<(int, ChunkCoord)> _up;
        private int _of;

        public bool IsEmpty => Chunks.Count == 0 && Cubes.Count == 0;
        public int Count => Chunks.Count + Cubes.Count;

        /// <summary>Whether a chunk's surface may have changed.</summary>
        public bool Contains(ChunkCoord c)
        {
            if (Chunks.Contains(c)) return true;
            if (Cubes.Count > 0)
                for (int i = 0; i < 27; i++) if (InCube(0, Near(c, i))) return true;
            return false;
        }

        /// <summary>Whether a node of a detail level, or one touching it, has changes. Not while digs are added.</summary>
        public bool Touches(int level, ChunkCoord c)
        {
            if (_up == null || _of != Count)
            {
                _up = new HashSet<(int, ChunkCoord)>(); _of = Count;
                foreach (ChunkCoord k in Chunks) Up(0, k);
                foreach (var k in Cubes) Up(k.Level, k.Coord);
            }
            // a chunk that touches a cube counts as changed itself
            for (int i = 0; i < 27; i++) { ChunkCoord n = Near(c, i); if (_up.Contains((level, n)) || InCube(level, n)) return true; }
            if (Cubes.Count > 0 && level == 0)
                for (int x = -2; x <= 2; x++) for (int y = -2; y <= 2; y++) for (int z = -2; z <= 2; z++)
                    if (InCube(0, new ChunkCoord(c.X + x, c.Y + y, c.Z + z))) return true;
            return false;
        }

        private void Up(int l, ChunkCoord c)
        {
            for (; l <= 24 && _up.Add((l, c)); l++) c = new ChunkCoord(c.X >> 1, c.Y >> 1, c.Z >> 1);
        }

        private bool InCube(int l, ChunkCoord c)
        {
            if (Cubes.Count == 0) return false;
            for (; l <= EditTree.MaxLevel; l++)
            {
                if (Cubes.Contains((l, c))) return true;
                c = new ChunkCoord(c.X >> 1, c.Y >> 1, c.Z >> 1);
            }
            return false;
        }

        private static ChunkCoord Near(ChunkCoord c, int i) => new ChunkCoord(c.X + i % 3 - 1, c.Y + i / 3 % 3 - 1, c.Z + i / 9 - 1);
    }
}
