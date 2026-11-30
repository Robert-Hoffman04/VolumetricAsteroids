using System;
using System.Collections.Generic;
using System.Linq;

namespace VolumetricAsteroids.Core
{
    /// <summary>Saved data that can't be read. Newer means a later version of the mod wrote it.</summary>
    public sealed class SaveException : Exception
    {
        public readonly bool Newer;
        public SaveException(string message, bool newer = false, Exception inner = null) : base(message, inner) { Newer = newer; }
    }

    /// <summary>
    /// The samples that digging lowered, and their bytes in a file. The same data gives the same bytes in either game.
    /// Nothing of the original rock is needed to read it. See docs/SAVING.md.
    /// </summary>
    public sealed class DigFile
    {
        public const byte Version = 1;
        /// <summary>Marks a sample that isn't lowered; a lowered one is less.</summary>
        public const sbyte None = 127;
        private const int N = ChunkCoord.Size, Samples = N * N * N, Header = 28;

        public double VoxelSize;
        /// <summary>Of the original rock's samples in these chunks.</summary>
        public ulong Check;
        public IDictionary<ChunkCoord, sbyte[]> Chunks = new Dictionary<ChunkCoord, sbyte[]>();

        public byte[] ToBytes()
        {
            var c = new RangeCoder();
            Transcode(c);
            byte[] body = c.Finish(), all = new byte[Header + body.Length];
            all[0] = (byte)'V'; all[1] = (byte)'A'; all[2] = (byte)'D'; all[3] = Version;
            Put(all, 8, (ulong)BitConverter.DoubleToInt64Bits(VoxelSize), 8);
            Put(all, 16, Check, 8);
            Put(all, 24, (ulong)Chunks.Count, 4);
            Buffer.BlockCopy(body, 0, all, Header, body.Length);
            Put(all, 4, Crc(all, 8), 4);
            return all;
        }

        /// <summary>Throws SaveException and nothing else.</summary>
        public static DigFile FromBytes(byte[] b)
        {
            try
            {
                if (b == null || b.Length < 4 || b[0] != 'V' || b[1] != 'A' || b[2] != 'D') throw new SaveException("damaged: not a dig file");
                if (b[3] > Version) throw new SaveException("made by a newer version of this mod (format " + b[3] + ")", true);
                if (b[3] != Version) throw new SaveException("unknown format " + b[3]);
                if (b.Length < Header + 5) throw new SaveException("damaged: cut off");
                if (Crc(b, 8) != (uint)Get(b, 4, 4)) throw new SaveException("damaged: wrong checksum");
                var f = new DigFile { VoxelSize = BitConverter.Int64BitsToDouble((long)Get(b, 8, 8)), Check = Get(b, 16, 8) };
                if (!(f.VoxelSize > 0.001 && f.VoxelSize < 1000)) throw new SaveException("damaged: voxel size");
                var c = new RangeCoder(b, Header);
                f.Transcode(c, (uint)Get(b, 24, 4));
                if (!c.AtEnd) throw new SaveException("damaged: left-over data");
                return f;
            }
            catch (SaveException) { throw; }
            catch (Exception e) { throw new SaveException("damaged: " + e.Message, false, e); }
        }

        public static ulong Hash(byte[] b)
        {
            ulong h = 14695981039346656037;
            foreach (byte x in b) h = unchecked((h ^ x) * 1099511628211);
            return h;
        }

        private static void Put(byte[] b, int at, ulong v, int n) { for (int i = 0; i < n; i++) b[at + i] = (byte)(v >> 8 * i); }
        private static ulong Get(byte[] b, int at, int n) { ulong v = 0; for (int i = 0; i < n; i++) v |= (ulong)b[at + i] << 8 * i; return v; }

        // ---- samples, in the order of chunks by z, y, x. A margin of earlier chunks' samples surrounds the one being coded. ----

        private const int W = N + 3, Ox = 1, Oy = W, Oz = W * W;
        private const int Features = 14, Sets = 27;
        private const int Caps = 14;

        private sealed class Model
        {
            public readonly Bit[] Place = Bit.Array(3 * 66), Kind = Bit.Array(2 * 27 * 16 * 3), Sign = Bit.Array(8 * 4), Size = Bit.Array(8 * (Caps + 1)), Rest = Bit.Array(66);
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
        }

        private void Transcode(RangeCoder c, uint count = 0)
        {
            var m = new Model();
            Bit[] px = Bit.Array(66), py = Bit.Array(66), pz = Bit.Array(66);
            ChunkCoord last = default;
            if (!c.Decoding)
                foreach (ChunkCoord k in Chunks.Keys.OrderBy(k => k.Z).ThenBy(k => k.Y).ThenBy(k => k.X))
                {
                    c.Number(k.Z - last.Z, pz); c.Number(k.Y - last.Y, py); c.Number(k.X - last.X, px);
                    last = k;
                    Chunk(c, m, k, Chunks[k]);
                }
            else
                for (; count > 0; count--)
                {
                    int z = checked(last.Z + c.Number(0, pz)), y = checked(last.Y + c.Number(0, py)), x = checked(last.X + c.Number(0, px));
                    var k = new ChunkCoord(x, y, z);
                    const int far = 1 << 22;
                    if (x < -far || x > far || y < -far || y > far || z < -far || z > far) throw new SaveException("damaged: chunk place");
                    if (Chunks.Count > 0 && !(z > last.Z || z == last.Z && (y > last.Y || y == last.Y && x > last.X))) throw new SaveException("damaged: chunk order");
                    last = k;
                    var s = new sbyte[Samples];
                    Chunk(c, m, k, s);
                    Chunks[k] = s;
                }
        }

        // Earlier chunks in the margin; what isn't coded yet counts as untouched. Both directions see the same.
        private void Fill(Model m, ChunkCoord k)
        {
            int[] v = m.V;
            for (int i = 0; i < v.Length; i++) { v[i] = None; m.Err[i] = 0; }
            for (int dz = -1; dz <= 0; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dz == 0 && (dy > 0 || dy == 0 && dx >= 0)) continue;
                        if (!Chunks.TryGetValue(new ChunkCoord(k.X + dx, k.Y + dy, k.Z + dz), out sbyte[] s)) continue;
                        int x0 = dx < 0 ? -2 : dx > 0 ? N : 0, x1 = dx < 0 ? 0 : dx > 0 ? N + 1 : N;
                        int y0 = dy < 0 ? -2 : dy > 0 ? N : 0, y1 = dy < 0 ? 0 : dy > 0 ? N + 1 : N;
                        int z0 = dz < 0 ? -2 : 0, z1 = dz < 0 ? 0 : N;
                        for (int z = z0; z < z1; z++)
                            for (int y = y0; y < y1; y++)
                                for (int x = x0; x < x1; x++)
                                    v[((z + 2) * W + y + 2) * W + x + 2] = s[((z & 15) * N + (y & 15)) * N + (x & 15)];
                    }
        }

        private static int State(int v) => v == None ? 0 : v <= -127 ? 2 : 1;

        private void Chunk(RangeCoder c, Model m, ChunkCoord k, sbyte[] s)
        {
            Fill(m, k);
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

        private static readonly uint[] CrcTable = MakeTable();
        private static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
            return t;
        }
        public static uint Crc(byte[] b, int from)
        {
            uint c = 0xFFFFFFFF;
            for (int i = from; i < b.Length; i++) c = CrcTable[(c ^ b[i]) & 255] ^ (c >> 8);
            return ~c ^ b[3]; // the version too
        }
    }
}
