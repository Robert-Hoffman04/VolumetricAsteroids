using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace VolumetricAsteroids.Core
{
    /// <summary>Saved data that can't be read. Newer means a later version of the mod wrote it.</summary>
    public sealed class SaveException : Exception
    {
        public readonly bool Newer;
        public SaveException(string message, bool newer = false, Exception inner = null) : base(message, inner) { Newer = newer; }
    }

    /// <summary>
    /// The edits of an asteroid and their bytes in a file: a head with the tree of cubes, then one section for every cube of 8 x 8 x 8
    /// chunks that isn't entirely untouched or gone. A section depends on others only by their chunks on its earlier sides. The same edits give the same bytes in either
    /// game. Nothing of the original rock is needed to read it. See docs/SAVING.md.
    /// </summary>
    public sealed class DigFile
    {
        public const byte Version = 1;
        private const sbyte None = EditNode.None;
        private const int N = ChunkCoord.Size, Samples = N * N * N, Header = 28;
        internal const int SectionLevel = 3;
        private const int MaxTop = 1 << 28, MaxSection = 1 << 24; // a section of nothing but noise is 2.4 MB

        public double VoxelSize;
        /// <summary>Of the original rock's samples in some of the chunks.</summary>
        public ulong Check;
        public EditTree Edits;
        internal readonly List<Section> Sections = new List<Section>();
        public DigBytes Bytes;

        internal sealed class Section
        {
            public ChunkCoord Coord;
            public EditNode Node;
            public byte[] Bytes;
            /// <summary>The earlier chunks around it that its bytes depend on.</summary>
            public EditNode[] Around;

            public bool SameAs(Section o)
            {
                if (Node != o.Node) return false;
                for (int i = 0; i < Around.Length; i++) if (Around[i] != o.Around[i]) return false;
                return true;
            }
        }

        private const int A = (1 << SectionLevel) + 2;
        private static int Outside(int x, int y, int z) => ((z + 1) * A + y + 1) * A + x + 1;
        /// <summary>Sections depend only on those with a lower number.</summary>
        private static int Wave(ChunkCoord c) => c.X + 2 * c.Y + 4 * c.Z;

        internal static EditNode[] Around(ChunkCoord c, Func<ChunkCoord, EditNode> section)
        {
            const int e = 1 << SectionLevel;
            var r = new EditNode[A * A * (A - 1)];
            for (int i = 0; i < 27; i++)
            {
                var d = new ChunkCoord(i % 3 - 1, i / 3 % 3 - 1, i / 9 - 1);
                if (Wave(d) >= 0) continue;
                EditNode n = section(new ChunkCoord(c.X + d.X, c.Y + d.Y, c.Z + d.Z));
                if (n == null) continue;
                for (int z = d.Z < 0 ? -1 : 0; z < (d.Z < 0 ? 0 : e); z++)
                    for (int y = d.Y < 0 ? -1 : d.Y > 0 ? e : 0; y < (d.Y < 0 ? 0 : d.Y > 0 ? e + 1 : e); y++)
                        for (int x = d.X < 0 ? -1 : d.X > 0 ? e : 0; x < (d.X < 0 ? 0 : d.X > 0 ? e + 1 : e); x++)
                        {
                            EditNode k = n;
                            for (int l = SectionLevel - 1; l >= 0 && k?.Kids != null; l--) k = k.Kids[(x >> l & 1) | (y >> l & 1) << 1 | (z >> l & 1) << 2];
                            r[Outside(x, y, z)] = k;
                        }
            }
            return r;
        }

        /// <summary>The file's head; the sections follow in the order of their nodes.</summary>
        internal static byte[] Head(EditTree tree, double voxel, ulong check, out List<Section> sections)
        {
            var c = new RangeCoder();
            sections = new List<Section>();
            int level = Math.Max(tree.Level, SectionLevel);
            c.Number(level, Bit.Array(66));
            Bit[] kind = Bit.Array(2 * 32);
            EditNode[] roots = tree.RootsAt(level);
            for (int o = 0; o < 8; o++) Top(c, kind, level, EditTree.Root(o), roots[o], sections);
            var padded = new EditTree(level, roots);
            foreach (Section s in sections) s.Around = Around(s.Coord, k => padded.Find(SectionLevel, k));
            byte[] body = c.Finish(), all = new byte[Header + body.Length];
            if (body.Length > MaxTop) throw new InvalidOperationException("too many edits");
            all[0] = (byte)'V'; all[1] = (byte)'A'; all[2] = (byte)'D'; all[3] = Version;
            Put(all, 8, (ulong)BitConverter.DoubleToInt64Bits(voxel), 8);
            Put(all, 16, check, 8);
            Put(all, 24, (ulong)body.Length, 4);
            Buffer.BlockCopy(body, 0, all, Header, body.Length);
            Put(all, 4, Crc(all, 8, all.Length, Version), 4);
            return all;
        }

        private static void Top(RangeCoder c, Bit[] kind, int level, ChunkCoord at, EditNode n, List<Section> sections)
        {
            if (Kind(c, kind, level, n == null ? 0 : n == EditNode.Void ? 1 : 2) != 2) return;
            if (level == SectionLevel) sections.Add(new Section { Coord = at, Node = n });
            else for (int k = 0; k < 8; k++) Top(c, kind, level - 1, EditTree.Kid(at, k), n.Kids[k], sections);
        }

        private static int Kind(RangeCoder c, Bit[] b, int level, int kind)
        {
            if (c.Code(kind == 0 ? 0 : 1, ref b[2 * level]) == 0) return 0;
            return 1 + c.Code(kind - 1, ref b[2 * level + 1]);
        }

        private static EditNode Top(RangeCoder c, Bit[] kind, int level, ChunkCoord at, Func<ChunkCoord, EditNode> section, ref long left)
        {
            int k = Kind(c, kind, level, 0);
            if (k == 0) return null;
            if (k == 1) return EditNode.Void;
            if (level == SectionLevel) return section(at);
            if (--left < 0) throw new SaveException("damaged: too many cubes");
            var kids = new EditNode[8];
            for (int i = 0; i < 8; i++) kids[i] = Top(c, kind, level - 1, EditTree.Kid(at, i), section, ref left);
            return EditNode.Join(kids, level);
        }

        /// <summary>Throws SaveException and nothing else.</summary>
        public static DigFile FromBytes(byte[] b)
        {
            if (b == null) throw new SaveException("damaged: not a dig file");
            return Read(new MemoryStream(b, false));
        }

        /// <summary>Throws SaveException and nothing else. Sections are worked out on several threads.</summary>
        public static DigFile Read(Stream s)
        {
            try
            {
                long length = s.Length;
                byte[] h = Take(s, 4);
                if (h[0] != 'V' || h[1] != 'A' || h[2] != 'D') throw new SaveException("damaged: not a dig file");
                if (h[3] > Version) throw new SaveException("made by a newer version of this mod (format " + h[3] + ")", true);
                if (h[3] != Version) throw new SaveException("unknown format " + h[3]);
                byte[] rest = Take(s, Header - 4);
                ulong top = Get(rest, 20, 4);
                if (top > MaxTop || (long)top > length - Header) throw new SaveException("damaged: cut off");
                var head = new byte[Header + (int)top];
                Buffer.BlockCopy(h, 0, head, 0, 4);
                Buffer.BlockCopy(rest, 0, head, 4, rest.Length);
                Buffer.BlockCopy(Take(s, (int)top), 0, head, Header, (int)top);
                if (Crc(head, 8, head.Length, Version) != (uint)Get(head, 4, 4)) throw new SaveException("damaged: wrong checksum");
                var f = new DigFile { VoxelSize = BitConverter.Int64BitsToDouble((long)Get(head, 8, 8)), Check = Get(head, 16, 8) };
                if (!(f.VoxelSize > 0.001 && f.VoxelSize < 1000)) throw new SaveException("damaged: voxel size");
                var parts = new List<byte[]> { head };
                while (s.Position < length)
                {
                    byte[] p = Take(s, 8);
                    ulong n = Get(p, 0, 4);
                    if (n > MaxSection || (long)n > length - s.Position) throw new SaveException("damaged: cut off");
                    var part = new byte[8 + (int)n];
                    Buffer.BlockCopy(p, 0, part, 0, 8);
                    Buffer.BlockCopy(Take(s, (int)n), 0, part, 8, (int)n);
                    if (Crc(part, 8, part.Length, Version) != (uint)Get(part, 4, 4)) throw new SaveException("damaged: wrong checksum");
                    parts.Add(part);
                }
                // first where the sections are, then the sections, those that others depend on first
                var c = new RangeCoder(head, Header);
                int level = c.Number(0, Bit.Array(66));
                if (level < SectionLevel || level > EditTree.MaxLevel) throw new SaveException("damaged: tree");
                var places = new Dictionary<ChunkCoord, int>();
                long left = 1000 + 24L * parts.Count;
                EditNode Put(ChunkCoord k)
                {
                    if (places.Count + 1 >= parts.Count) throw new SaveException("damaged: cut off");
                    f.Sections.Add(new Section { Coord = k, Bytes = parts[places.Count + 1] });
                    places[k] = places.Count;
                    return EditTree.Some;
                }
                EditNode[] roots = Roots(c, level, Put, ref left);
                if (!c.AtEnd || places.Count + 1 != parts.Count) throw new SaveException("damaged: left-over data");
                var outline = new EditTree(level, roots);
                var waves = new SortedDictionary<int, List<Section>>();
                foreach (Section x in f.Sections)
                {
                    if (!waves.TryGetValue(Wave(x.Coord), out List<Section> w)) waves[Wave(x.Coord)] = w = new List<Section>();
                    w.Add(x);
                }
                Exception error = null;
                foreach (List<Section> w in waves.Values)
                {
                    Parallel.ForEach(w, new ParallelOptions { MaxDegreeOfParallelism = DigPacker.Threads }, (x, stop) =>
                    {
                        try
                        {
                            x.Around = Around(x.Coord, k => places.TryGetValue(k, out int i) ? f.Sections[i].Node : outline.Find(SectionLevel, k));
                            x.Node = Decode(x.Bytes, x.Around);
                        }
                        catch (Exception e) { error = e; stop.Stop(); }
                    });
                    if (error != null) throw error is SaveException ? error : new SaveException("damaged: " + error.Message, false, error);
                }
                int next = 0;
                left = long.MaxValue;
                f.Edits = EditTree.Of(level, Roots(Second(head), level, k => f.Sections[next++].Node, ref left));
                f.Bytes = new DigBytes(parts);
                return f;
            }
            catch (SaveException) { throw; }
            catch (Exception e) { throw new SaveException("damaged: " + e.Message, false, e); }
        }

        private static RangeCoder Second(byte[] head) { var c = new RangeCoder(head, Header); c.Number(0, Bit.Array(66)); return c; }

        private static EditNode[] Roots(RangeCoder c, int level, Func<ChunkCoord, EditNode> section, ref long left)
        {
            Bit[] kind = Bit.Array(2 * 32);
            var roots = new EditNode[8];
            for (int o = 0; o < 8; o++) roots[o] = Top(c, kind, level, EditTree.Root(o), section, ref left);
            return roots;
        }

        private static byte[] Take(Stream s, int n)
        {
            var b = new byte[n];
            for (int at = 0; at < n;)
            {
                int got = s.Read(b, at, n - at);
                if (got <= 0) throw new SaveException("damaged: cut off");
                at += got;
            }
            return b;
        }

        internal static byte[] Encode(Section section)
        {
            var c = new RangeCoder();
            new Coder(c, section.Around).Section(section.Node);
            byte[] body = c.Finish(), all = new byte[8 + body.Length];
            Put(all, 0, (ulong)body.Length, 4);
            Buffer.BlockCopy(body, 0, all, 8, body.Length);
            Put(all, 4, Crc(all, 8, all.Length, Version), 4);
            return all;
        }

        private static EditNode Decode(byte[] part, EditNode[] around)
        {
            var c = new RangeCoder(part, 8);
            EditNode n = new Coder(c, around).Section(null);
            if (!c.AtEnd) throw new SaveException("damaged: left-over data");
            if (n == null || n == EditNode.Void) throw new SaveException("damaged: section");
            return n;
        }

        private static void Put(byte[] b, int at, ulong v, int n) { for (int i = 0; i < n; i++) b[at + i] = (byte)(v >> 8 * i); }
        private static ulong Get(byte[] b, int at, int n) { ulong v = 0; for (int i = 0; i < n; i++) v |= (ulong)b[at + i] << 8 * i; return v; }

        // ---- one section: which chunks, then their samples in the order of z, y, x. A margin of the section's earlier chunks'
        // samples and of emptied ones surrounds the one being coded. ----

        private const int W = N + 3, Ox = 1, Oy = W, Oz = W * W;
        private const int Features = 14, Sets = 27;
        private const int Caps = 14;

        private sealed class Model
        {
            public readonly Bit[] Tree = Bit.Array(2 * 8), Kind = Bit.Array(2 * 27 * 16 * 3), Sign = Bit.Array(8 * 4), Size = Bit.Array(8 * (Caps + 1)), Rest = Bit.Array(66);
            public readonly double[][] W = new double[Sets][];
            public readonly double[] F = new double[Features];
            public readonly int[] V = new int[DigFile.W * DigFile.W * DigFile.W];
            public readonly byte[] Err = new byte[DigFile.W * DigFile.W * DigFile.W];
            public Model()
            {
                for (int s = 0; s < Sets; s++)
                {
                    W[s] = new double[Features];
                    W[s][13] = 1; // the distance condition to begin with
                }
            }

            public Model(Model m)
            {
                Kind = (Bit[])m.Kind.Clone(); Sign = (Bit[])m.Sign.Clone(); Size = (Bit[])m.Size.Clone(); Rest = (Bit[])m.Rest.Clone();
                Tree = (Bit[])m.Tree.Clone();
                for (int s = 0; s < Sets; s++) W[s] = (double[])m.W[s].Clone();
            }
        }

        // What coding some made-up walls teaches, so that a section needn't learn it anew. Part of the format.
        private static readonly Model Taught = Teach();
        private static Model Teach()
        {
            var m = new Model();
            const int edge = 4;
            uint seed = 12345;
            double Next() { seed = unchecked(seed * 1664525 + 1013904223); return (seed >> 8) / 16777216.0; }
            for (int lesson = 0; lesson < 6; lesson++)
            {
                // balls of some sizes in a rock with a sloping surface; in the last two also large walls
                var balls = new double[lesson < 2 ? 12 : lesson < 4 ? 24 : 6, 4];
                int n = balls.GetLength(0);
                for (int i = 0; i < n; i++)
                {
                    for (int k = 0; k < 3; k++) balls[i, k] = Next() * edge * N;
                    balls[i, 3] = lesson < 4 ? 4 + Next() * 6 : 8 + Next() * 12;
                }
                double ax = Next() - 0.5, ay = Next() - 0.5, up = edge * N * 0.7;
                double steep = Math.Sqrt(1 + ax * ax + ay * ay);
                var chunks = new EditNode[512];
                for (int cz = 0; cz < edge; cz++) for (int cy = 0; cy < edge; cy++) for (int cx = 0; cx < edge; cx++)
                {
                    var s = new sbyte[Samples];
                    bool all = true;
                    for (int p = 0; p < Samples; p++)
                    {
                        double x = cx * N + (p & 15), y = cy * N + (p >> 4 & 15), z = cz * N + (p >> 8), d = 4;
                        for (int i = 0; i < n; i++)
                        {
                            double dx = x - balls[i, 0], dy = y - balls[i, 1], dz = z - balls[i, 2], r = balls[i, 3] + d;
                            double square = dx * dx + dy * dy + dz * dz;
                            if (r > 0 && square < r * r) d = Math.Sqrt(square) - balls[i, 3];
                        }
                        double rock = (up + ax * (x - 32) + ay * (y - 32) - z) / steep;
                        if (rock > 2) rock = 2;
                        d = Math.Floor(d * DensityField.PerVoxel + 0.5); rock = Math.Floor(rock * DensityField.PerVoxel + 0.5);
                        s[p] = d >= rock || d >= 127 || rock <= -127 ? None : d <= -127 ? (sbyte)-127 : (sbyte)d;
                        all &= s[p] == -127;
                    }
                    chunks[Place(cx, cy, cz)] = all ? EditNode.Void : EditNode.Leaf(s, 0);
                }
                EditNode t = Tree(chunks, 0, 0, 0, SectionLevel);
                if (t != null) new Coder(new RangeCoder(), null, m).Section(t);
            }
            return m;
        }

        private const int E = 1 << SectionLevel;
        private static int Place(int x, int y, int z) => (z * E + y) * E + x;

        private static EditNode Tree(EditNode[] chunks, int x, int y, int z, int level)
        {
            if (level == 0) return chunks[Place(x, y, z)];
            var kids = new EditNode[8];
            for (int k = 0; k < 8; k++) kids[k] = Tree(chunks, x * 2 + (k & 1), y * 2 + (k >> 1 & 1), z * 2 + (k >> 2), level - 1);
            return EditNode.Join(kids, level);
        }

        private sealed class Coder
        {
        private readonly RangeCoder _c;
        private readonly Model _m;
        private readonly EditNode[] _around; // or null
        private readonly Dictionary<EditNode, sbyte[]> _out = new Dictionary<EditNode, sbyte[]>();
        private readonly int[] _kind = new int[E * E * E]; // of each chunk: 0 untouched, 1 gone, 2 with samples
        private readonly sbyte[][] _done = new sbyte[E * E * E][];
        private readonly EditNode[] _nodes = new EditNode[E * E * E];

        public Coder(RangeCoder c, EditNode[] around, Model m = null) { _c = c; _around = around; _m = m ?? new Model(Taught); }

        public EditNode Section(EditNode n)
        {
            Structure(n, SectionLevel, 0, 0, 0);
            for (int z = 0; z < E; z++)
                for (int y = 0; y < E; y++)
                    for (int x = 0; x < E; x++)
                    {
                        int at = Place(x, y, z);
                        if (_kind[at] == 1) _nodes[at] = EditNode.Void;
                        if (_kind[at] != 2) continue;
                        sbyte[] s = new sbyte[Samples];
                        if (!_c.Decoding) _nodes[at].Expand(s);
                        Chunk(_c, _m, x, y, z, s);
                        _done[at] = s;
                        if (!_c.Decoding) continue;
                        _nodes[at] = EditNode.Leaf(s, 0);
                        if (_nodes[at] == null) throw new SaveException("damaged: empty chunk");
                    }
            return _c.Decoding ? Tree(_nodes, 0, 0, 0, SectionLevel) : n;
        }

        private void Structure(EditNode n, int level, int x, int y, int z)
        {
            int kind = level == SectionLevel ? 2 : Kind(_c, _m.Tree, level, n == null ? 0 : n == EditNode.Void ? 1 : 2);
            if (level == 0) { int at = Place(x, y, z); _kind[at] = kind; _nodes[at] = n; return; }
            for (int k = 0; k < 8; k++)
                if (kind == 2) Structure(n?.Kids[k], level - 1, x * 2 + (k & 1), y * 2 + (k >> 1 & 1), z * 2 + (k >> 2));
                else if (kind == 1) Structure1(level - 1, x * 2 + (k & 1), y * 2 + (k >> 1 & 1), z * 2 + (k >> 2));
        }

        private void Structure1(int level, int x, int y, int z)
        {
            for (int k = 0; k < 1 << 3 * level; k++)
                _kind[Place((x << level) + (k & (1 << level) - 1), (y << level) + (k >> level & (1 << level) - 1), (z << level) + (k >> 2 * level))] = 1;
        }

        private void Fill(Model m, int cx, int cy, int cz)
        {
            int[] v = m.V;
            for (int i = 0; i < v.Length; i++) { v[i] = None; m.Err[i] = 0; }
            for (int dz = -1; dz <= 0; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        int px = cx + dx, py = cy + dy, pz = cz + dz;
                        sbyte[] s = null;
                        if (px < 0 || py < 0 || pz < 0 || px >= E || py >= E)
                        {
                            EditNode o = _around?[Outside(px, py, pz)];
                            if (o == null) continue;
                            if (o != EditNode.Void && !_out.TryGetValue(o, out s)) { s = new sbyte[Samples]; o.Expand(s); _out[o] = s; }
                        }
                        else
                        {
                            int at = Place(px, py, pz);
                            s = _done[at];
                            if (s == null && _kind[at] != 1) continue;
                        }
                        int x0 = dx < 0 ? -2 : dx > 0 ? N : 0, x1 = dx < 0 ? 0 : dx > 0 ? N + 1 : N;
                        int y0 = dy < 0 ? -2 : dy > 0 ? N : 0, y1 = dy < 0 ? 0 : dy > 0 ? N + 1 : N;
                        int z0 = dz < 0 ? -2 : 0, z1 = dz < 0 ? 0 : N;
                        for (int z = z0; z < z1; z++)
                            for (int y = y0; y < y1; y++)
                                for (int x = x0; x < x1; x++)
                                    v[((z + 2) * W + y + 2) * W + x + 2] = s == null ? -127 : s[((z & 15) * N + (y & 15)) * N + (x & 15)];
                    }
        }

        private static int State(int v) => v == None ? 0 : v <= -127 ? 2 : 1;

        private void Chunk(RangeCoder c, Model m, int cx, int cy, int cz, sbyte[] s)
        {
            Fill(m, cx, cy, cz);
            int[] v = m.V;
            byte[] err = m.Err;
            double[] f = m.F;
            for (int z = 0, i = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++, i++)
                    {
                        int p = ((z + 2) * W + y + 2) * W + x + 2;
                        int vx = v[p - Ox], vy = v[p - Oy], vz = v[p - Oz];
                        int set = (State(vx) * 3 + State(vy)) * 3 + State(vz);
                        double pred, mid = 0, norm = 1;
                        double[] w = m.W[set];
                        if (set == 0) pred = None;
                        else if (set == 26) pred = -127;
                        else
                        {
                            int xy = v[p - Ox - Oy], xz = v[p - Ox - Oz], yz = v[p - Oy - Oz];
                            mid = (vx + vy + vz) / 3.0;
                            f[0] = vx; f[1] = vy; f[2] = vz;
                            f[3] = v[p - 2 * Ox]; f[4] = v[p - 2 * Oy]; f[5] = v[p - 2 * Oz];
                            f[6] = xy; f[7] = xz; f[8] = yz;
                            f[9] = v[p + Ox - Oy]; f[10] = v[p + Ox - Oz]; f[11] = v[p + Oy - Oz];
                            f[12] = v[p - Ox - Oy - Oz];
                            f[13] = Steady(vx, vy, vz, vx + vy - xy + (vx + vz - xz) + (vy + vz - yz));
                            pred = mid;
                            for (int j = 0; j < Features; j++) { f[j] -= mid; pred += w[j] * f[j]; norm += f[j] * f[j]; }
                            if (!(pred > -400)) pred = -400;
                            if (!(pred < 400)) pred = 400;
                        }
                        int level = (int)((pred + 200) / 25);
                        level = level < 0 ? 0 : level > 15 ? 15 : level;
                        int value = s[i], state = State(value);
                        // what lies diagonally ahead tells an edge apart from an inside
                        int ahead = State(v[p + Ox - Oy]);
                        int kind = ((set * 16 + level) * 3 + ahead) * 2;
                        int none = c.Code(state == 0 ? 0 : 1, ref m.Kind[kind]);
                        if (none == 0) value = None;
                        else if (c.Code(state == 2 ? 1 : 0, ref m.Kind[kind + 1]) == 1) value = -127;
                        else value = Number(c, m, value, pred, err[p - Ox] + err[p - Oy] + err[p - Oz]);
                        if (c.Decoding) s[i] = (sbyte)value;
                        else if (value != s[i]) throw new InvalidOperationException("sample out of range");
                        v[p] = value;
                        if (set == 0 || set == 26) continue;
                        double e = value - pred;
                        if (State(value) != 1) { if (value == None ? pred >= None : pred <= -127) continue; }
                        err[p] = (byte)Math.Min(40, Math.Abs(e) * 2);
                        if (e > 4) e = 4; else if (e < -4) e = -4;
                        e *= 0.03 / (norm / Features + 100);
                        for (int j = 0; j < Features; j++) w[j] += e * f[j];
                    }
        }

        // The value whose steps from the three behind it are as steep as a distance is; a plane's if there is none.
        private static double Steady(double a, double b, double c, double plane3)
        {
            double sum = a + b + c, mean = sum / 3;
            double d = sum * sum - 3 * (a * a + b * b + c * c - DensityField.PerVoxel * DensityField.PerVoxel);
            if (d < 0) return mean;
            double root = Math.Sqrt(d) / 3, up = mean + root, down = mean - root, plane = plane3 / 3;
            return Math.Abs(plane - up) < Math.Abs(plane - down) ? up : down;
        }

        private static int Number(RangeCoder c, Model m, int value, double pred, int near)
        {
            if (pred > 126) pred = 126; else if (pred < -126) pred = -126;
            double down = Math.Floor(pred + 0.5);
            int at = (int)down, e = value - at;
            int ctx = near < 3 ? 0 : near < 6 ? 1 : near < 10 ? 2 : near < 15 ? 3 : near < 24 ? 4 : near < 40 ? 5 : near < 70 ? 6 : 7;
            int quarter = (int)((pred + 0.5 - down) * 4); // where in its step the guess lies
            int size = Math.Abs(e), n = 0, baseAt = ctx * (Caps + 1);
            while (n < Caps && c.Code(n < size ? 1 : 0, ref m.Size[baseAt + n]) == 1) n++;
            if (n == 0) return at;
            int sign = c.Code(e < 0 ? 1 : 0, ref m.Sign[ctx * 4 + (quarter & 3)]);
            if (n == Caps) n += c.Number(size - Caps, m.Rest);
            int r = sign == 1 ? at - n : at + n;
            if (n < 1 || r < -126 || r > 126) throw new SaveException("damaged: samples");
            return r;
        }

        }

        private static readonly uint[] CrcTable = MakeTable();
        private static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
            return t;
        }
        private static uint Crc(byte[] b, int from, int to, byte version)
        {
            uint c = 0xFFFFFFFF;
            for (int i = from; i < to; i++) c = CrcTable[(c ^ b[i]) & 255] ^ (c >> 8);
            return ~c ^ version;
        }

        /// <summary>Makes the checksums of changed bytes right again; for testing.</summary>
        public static void FixChecksums(byte[] b)
        {
            long at = Header + (long)Get(b, 24, 4);
            if (at > b.Length) return;
            Put(b, 4, Crc(b, 8, (int)at, Version), 4);
            while (at + 8 <= b.Length)
            {
                long end = at + 8 + (long)Get(b, (int)at, 4);
                if (end > b.Length) return;
                Put(b, (int)at + 4, Crc(b, (int)at + 8, (int)end, Version), 4);
                at = end;
            }
        }
    }
}
