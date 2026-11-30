using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;

namespace VolumetricAsteroids.Core
{
    /// <summary>Saved data that can't be read. Newer means a later version of the mod wrote it.</summary>
    public sealed class SaveException : Exception
    {
        public readonly bool Newer;
        public SaveException(string message, bool newer = false, Exception inner = null) : base(message, inner) { Newer = newer; }
    }

    /// <summary>
    /// What is saved of an asteroid, and its text form: base64url of version, checksum and packed content. The content depends only
    /// on the data, never on the order of digs. See docs/SAVING.md.
    /// </summary>
    public sealed class AsteroidSave
    {
        public const byte Version = 2;
        /// <summary>Characters above which there is a warning.</summary>
        public const int Budget = 1 << 20;
        private const int MaxContent = 1 << 28, MaxDepth = 8, Samples = ChunkCoord.Size * ChunkCoord.Size * ChunkCoord.Size;

        public double VoxelSize, Radius;
        public ShapeNode Recipe;
        /// <summary>Only for recipes that use the game's own shape.</summary>
        public HeightField Heights;
        public IDictionary<ChunkCoord, sbyte[]> Chunks = new Dictionary<ChunkCoord, sbyte[]>();

        /// <summary>Packed parts of earlier texts. Chunks are kept by their array, which must never change. Any thread.</summary>
        public sealed class PackCache
        {
            private readonly ConcurrentDictionary<ChunkCoord, KeyValuePair<sbyte[], byte[]>> _chunks = new ConcurrentDictionary<ChunkCoord, KeyValuePair<sbyte[], byte[]>>();
            private volatile Tuple<byte[], byte[]> _head;
            private int _packed;

            /// <summary>Chunks packed so far, not found ready.</summary>
            public int Packed => _packed;

            public byte[] Chunk(ChunkCoord c, sbyte[] samples)
            {
                if (_chunks.TryGetValue(c, out var have) && ReferenceEquals(have.Key, samples)) return have.Value;
                Interlocked.Increment(ref _packed);
                byte[] made = Deflate(Differences(samples));
                Keep(c, samples, made);
                return made;
            }

            internal void Keep(ChunkCoord c, sbyte[] samples, byte[] packed) => _chunks[c] = new KeyValuePair<sbyte[], byte[]>(samples, packed);

            internal byte[] Head(byte[] head)
            {
                Tuple<byte[], byte[]> have = _head;
                if (have != null && have.Item1.Length == head.Length && Same(have.Item1, head)) return have.Item2;
                _head = have = Tuple.Create(head, Deflate(head));
                return have.Item2;
            }

            private static bool Same(byte[] a, byte[] b) { for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
        }

        /// <summary>Given a cache, only what changed since the last text is packed.</summary>
        public string ToText(PackCache cache = null)
        {
            cache = cache ?? new PackCache();
            using (var m = new MemoryStream())
            {
                m.WriteByte((byte)'V'); m.WriteByte((byte)'A'); m.WriteByte(Version);
                for (int i = 0; i < 4; i++) m.WriteByte(0);
                Blob(m, cache.Head(Head()));
                UInt(m, (uint)Chunks.Count);
                ChunkCoord last = default;
                foreach (var c in Sorted())
                {
                    Place(m, c.Key, ref last);
                    Blob(m, cache.Chunk(c.Key, c.Value));
                }
                byte[] all = m.ToArray();
                uint crc = Crc(all, 7);
                for (int i = 0; i < 4; i++) all[3 + i] = (byte)(crc >> 8 * i);
                return Base64(all);
            }
        }

        private static string Base64(byte[] b)
        {
            const string digits = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
            var t = new char[b.Length / 3 * 4 + (b.Length % 3 == 0 ? 0 : b.Length % 3 + 1)];
            int bits = 0, n = 0, k = 0;
            foreach (byte x in b)
            {
                bits = bits << 8 | x; n += 8;
                while (n >= 6) { n -= 6; t[k++] = digits[bits >> n & 63]; }
                bits &= 63;
            }
            if (n > 0) t[k] = digits[bits << 6 - n & 63];
            return new string(t);
        }

        private static void Blob(Stream m, byte[] b) { UInt(m, (uint)b.Length); m.Write(b, 0, b.Length); }

        private static byte[] Deflate(byte[] b)
        {
            using (var m = new MemoryStream())
            {
                using (var d = new DeflateStream(m, CompressionMode.Compress, true)) d.Write(b, 0, b.Length);
                return m.ToArray();
            }
        }

        private static byte[] Inflate(Stream from, int most)
        {
            using (var d = new DeflateStream(from, CompressionMode.Decompress))
            using (var o = new MemoryStream())
            {
                var buffer = new byte[Math.Min(most, 65536)];
                for (int n; (n = d.Read(buffer, 0, buffer.Length)) > 0;)
                {
                    o.Write(buffer, 0, n);
                    if (o.Length > most) throw new SaveException("damaged: too large");
                }
                return o.ToArray();
            }
        }

        public static AsteroidSave FromText(string text, PackCache cache = null)
        {
            try { return Read(Unpack(text), cache); }
            catch (SaveException) { throw; }
            catch (Exception e) { throw new SaveException("damaged: " + e.Message, false, e); }
        }

        private static byte[] Unpack(string text)
        {
            if (string.IsNullOrEmpty(text)) throw new SaveException("empty");
            foreach (char ch in text)
                if (!(ch >= 'a' && ch <= 'z' || ch >= 'A' && ch <= 'Z' || ch >= '0' && ch <= '9' || ch == '-' || ch == '_')) throw new SaveException("damaged: a character that doesn't belong there");
            if (text.Length % 4 == 1) throw new SaveException("damaged: cut off");
            byte[] raw = Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/') + new string('=', (4 - text.Length % 4) % 4));
            if (raw.Length < 8 || raw[0] != 'V' || raw[1] != 'A') throw new SaveException("damaged: not asteroid data");
            if (raw[2] > Version) throw new SaveException("made by a newer version of this mod (format " + raw[2] + ")", true);
            if (raw[2] < 1) throw new SaveException("unknown format " + raw[2]);
            return raw;
        }

        private static AsteroidSave Read(byte[] raw, PackCache cache)
        {
            uint crc = 0;
            for (int i = 0; i < 4; i++) crc |= (uint)raw[3 + i] << 8 * i;
            var m = new MemoryStream(raw, 7, raw.Length - 7);
            bool old = raw[2] == 1; // all in one
            if (old)
            {
                byte[] content = Inflate(m, MaxContent);
                if (Crc(content, 0) != crc) throw new SaveException("damaged: wrong checksum");
                m = new MemoryStream(content);
            }
            else if (Crc(raw, 7) != crc) throw new SaveException("damaged: wrong checksum");
            AsteroidSave s;
            if (old) s = ReadHead(m);
            else
            {
                var h = new MemoryStream(Inflate(new MemoryStream(ReadBlob(m)), MaxContent));
                s = ReadHead(h);
                if (h.Position != h.Length) throw new SaveException("damaged: left-over data");
            }
            uint count = ReadUInt(m);
            ChunkCoord last = default;
            for (uint k = 0; k < count; k++)
            {
                int z = checked(last.Z + ReadInt(m)), y = checked(last.Y + ReadInt(m)), x = checked(last.X + ReadInt(m));
                const int far = 1 << 22;
                if (Math.Abs((long)x) > far || Math.Abs((long)y) > far || Math.Abs((long)z) > far) throw new SaveException("damaged: chunk place");
                last = new ChunkCoord(x, y, z);
                if (s.Chunks.ContainsKey(last)) throw new SaveException("damaged: a chunk twice");
                sbyte[] v;
                if (old) v = ReadSamples(m);
                else
                {
                    byte[] blob = ReadBlob(m);
                    var c = new MemoryStream(Inflate(new MemoryStream(blob), 4 * Samples));
                    v = ReadSamples(c);
                    if (c.Position != c.Length) throw new SaveException("damaged: left-over data");
                    cache?.Keep(last, v, blob);
                }
                s.Chunks[last] = v;
            }
            if (m.Position != m.Length) throw new SaveException("damaged: left-over data");
            return s;
        }

        private static byte[] ReadBlob(MemoryStream m)
        {
            uint n = ReadUInt(m);
            if (n > m.Length - m.Position) throw new SaveException("damaged: cut off");
            var b = new byte[n];
            m.Read(b, 0, b.Length);
            return b;
        }

        /// <summary>The same for the same asteroid in either game, unlike the compressed text.</summary>
        public ulong Hash()
        {
            ulong h = 14695981039346656037;
            foreach (byte b in Content()) h = unchecked((h ^ b) * 1099511628211);
            return h;
        }

        // ---- content ----

        private byte[] Content()
        {
            using (var m = new MemoryStream())
            {
                byte[] head = Head();
                m.Write(head, 0, head.Length);
                UInt(m, (uint)Chunks.Count);
                ChunkCoord last = default;
                foreach (var c in Sorted())
                {
                    Place(m, c.Key, ref last);
                    byte[] d = Differences(c.Value);
                    m.Write(d, 0, d.Length);
                }
                return m.ToArray();
            }
        }

        private IEnumerable<KeyValuePair<ChunkCoord, sbyte[]>> Sorted() => Chunks.OrderBy(c => c.Key.Z).ThenBy(c => c.Key.Y).ThenBy(c => c.Key.X);

        private static void Place(Stream m, ChunkCoord c, ref ChunkCoord last)
        {
            Int(m, c.Z - last.Z); Int(m, c.Y - last.Y); Int(m, c.X - last.X);
            last = c;
        }

        private byte[] Head()
        {
            using (var m = new MemoryStream())
            {
                Double(m, VoxelSize); Double(m, Radius);
                Node(m, Recipe);
                if (Heights == null) m.WriteByte(0);
                else { m.WriteByte(1); Heights.Write(m); }
                return m.ToArray();
            }
        }

        private static AsteroidSave ReadHead(MemoryStream m)
        {
            var s = new AsteroidSave { VoxelSize = ReadDouble(m), Radius = ReadDouble(m), Recipe = ReadNode(m, 0) };
            if (!(s.VoxelSize > 0.001 && s.VoxelSize < 1000)) throw new SaveException("damaged: voxel size");
            if (!(s.Radius > 0 && s.Radius < 1e9)) throw new SaveException("damaged: radius");
            switch (Byte(m)) { case 0: break; case 1: s.Heights = HeightField.Read(m); break; default: throw new SaveException("damaged: heights"); }
            return s;
        }

        private static byte[] Differences(sbyte[] s)
        {
            using (var m = new MemoryStream())
            {
                for (int i = 0; i < s.Length; i++)
                {
                    byte d = Difference(s, i);
                    m.WriteByte(d);
                    if (d != 0) continue;
                    int j = i;
                    while (j + 1 < s.Length && Difference(s, j + 1) == 0) j++;
                    UInt(m, (uint)(j - i));
                    i = j;
                }
                return m.ToArray();
            }
        }

        private static sbyte[] ReadSamples(Stream m)
        {
            var v = new sbyte[Samples];
            for (int i = 0; i < Samples;)
            {
                byte d = Byte(m);
                long n = d == 0 ? ReadUInt(m) + 1L : 1;
                if (n > Samples - i) throw new SaveException("damaged: samples");
                for (; n > 0; n--, i++)
                    if ((v[i] = unchecked((sbyte)(Predict(v, i) + d))) == -128) throw new SaveException("damaged: samples");
            }
            return v;
        }

        // Distances change evenly, so a sample is close to what its neighbours before it suggest; only the difference is stored.
        private static int Predict(sbyte[] s, int i)
        {
            const int n = ChunkCoord.Size;
            int x = i & 15, y = i >> 4 & 15, z = i >> 8;
            int G(int v) => v > 127 ? 127 : v < -127 ? -127 : v;
            if (x > 0 && y > 0 && z > 0)
                return G((2 * (s[i - 1] + s[i - n] + s[i - n * n]) - s[i - 1 - n] - s[i - 1 - n * n] - s[i - n - n * n] + 1) / 3);
            if (x > 0 && y > 0) return G(s[i - 1] + s[i - n] - s[i - 1 - n]);
            if (x > 0 && z > 0) return G(s[i - 1] + s[i - n * n] - s[i - 1 - n * n]);
            if (y > 0 && z > 0) return G(s[i - n] + s[i - n * n] - s[i - n - n * n]);
            return x > 0 ? s[i - 1] : y > 0 ? s[i - n] : z > 0 ? s[i - n * n] : 0;
        }

        private static byte Difference(sbyte[] s, int i) => unchecked((byte)(s[i] - Predict(s, i)));

        private static void Node(Stream m, ShapeNode n)
        {
            Text(m, n.Name);
            UInt(m, (uint)n.Values.Count);
            foreach (var v in n.Values) { Text(m, v.Key); Text(m, v.Value); }
            UInt(m, (uint)n.Nodes.Count);
            foreach (ShapeNode c in n.Nodes) Node(m, c);
        }

        private static ShapeNode ReadNode(Stream m, int depth)
        {
            if (depth > MaxDepth) throw new SaveException("damaged: recipe");
            var n = new ShapeNode(ReadText(m));
            for (uint c = ReadUInt(m); c > 0; c--) { string key = ReadText(m); n.Add(key, ReadText(m)); }
            for (uint c = ReadUInt(m); c > 0; c--) n.Add(ReadNode(m, depth + 1));
            return n;
        }

        private static void Text(Stream m, string s) { byte[] b = Encoding.UTF8.GetBytes(s ?? ""); UInt(m, (uint)b.Length); m.Write(b, 0, b.Length); }

        private static string ReadText(Stream m)
        {
            uint n = ReadUInt(m);
            if (n > m.Length - m.Position) throw new SaveException("damaged: text");
            var b = new byte[n];
            for (int i = 0; i < n; i++) b[i] = Byte(m);
            return Encoding.UTF8.GetString(b);
        }

        private static void Double(Stream m, double d) { long l = BitConverter.DoubleToInt64Bits(d); for (int i = 0; i < 8; i++) m.WriteByte((byte)(l >> 8 * i)); }
        private static double ReadDouble(Stream m) { long l = 0; for (int i = 0; i < 8; i++) l |= (long)Byte(m) << 8 * i; return BitConverter.Int64BitsToDouble(l); }

        internal static byte Byte(Stream m)
        {
            int b = m.ReadByte();
            if (b < 0) throw new SaveException("damaged: cut off");
            return (byte)b;
        }

        internal static void UInt(Stream m, uint v) { for (; v >= 128; v >>= 7) m.WriteByte((byte)(v | 128)); m.WriteByte((byte)v); }
        internal static uint ReadUInt(Stream m)
        {
            uint v = 0;
            for (int shift = 0; shift < 35; shift += 7) { byte b = Byte(m); v |= (uint)(b & 127) << shift; if (b < 128) return v; }
            throw new SaveException("damaged: number");
        }
        internal static void Int(Stream m, int v) => UInt(m, unchecked((uint)((v << 1) ^ (v >> 31))));
        internal static int ReadInt(Stream m) { uint v = ReadUInt(m); return unchecked((int)(v >> 1) ^ -(int)(v & 1)); }

        private static readonly uint[] CrcTable = MakeTable();
        private static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; t[i] = c; }
            return t;
        }
        private static uint Crc(byte[] data, int from) { uint c = ~0u; for (int i = from; i < data.Length; i++) c = CrcTable[(byte)(c ^ data[i])] ^ (c >> 8); return ~c; }
    }
}
