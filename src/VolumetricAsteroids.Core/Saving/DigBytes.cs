using System;
using System.Collections.Generic;
using System.IO;

namespace VolumetricAsteroids.Core
{
    /// <summary>A file's content in pieces, so that no array grows with the file.</summary>
    public sealed class DigBytes
    {
        public readonly IReadOnlyList<byte[]> Parts;
        public readonly long Length;
        private ulong? _hash;

        public DigBytes(IReadOnlyList<byte[]> parts)
        {
            Parts = parts;
            foreach (byte[] p in parts) Length += p.Length;
        }

        public static implicit operator DigBytes(byte[] b) => new DigBytes(new[] { b });

        public ulong Hash
        {
            get
            {
                if (_hash.HasValue) return _hash.Value;
                ulong h = 14695981039346656037;
                foreach (byte[] p in Parts) foreach (byte x in p) h = unchecked((h ^ x) * 1099511628211);
                _hash = h;
                return h;
            }
        }

        public void WriteTo(Stream s) { foreach (byte[] p in Parts) s.Write(p, 0, p.Length); }

        public bool Equals(Stream s)
        {
            if (s.Length != Length) return false;
            var b = new byte[65536];
            foreach (byte[] p in Parts)
                for (int at = 0; at < p.Length;)
                {
                    int n = s.Read(b, 0, Math.Min(b.Length, p.Length - at));
                    if (n <= 0) return false;
                    for (int i = 0; i < n; i++) if (b[i] != p[at + i]) return false;
                    at += n;
                }
            return true;
        }

        public byte[] ToArray() { var m = new MemoryStream(); WriteTo(m); return m.ToArray(); }
    }
}
