using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Finds what digging lowered, by comparing with the original rock once per chunk. Remembers which samples, so that packing
    /// again costs no shape evaluation for chunks it has seen.
    /// </summary>
    public sealed class DigPacker
    {
        private const int N = ChunkCoord.Size, Samples = N * N * N;
        private sealed class Seen { public sbyte[] Edited; public ulong[] Lowered; public ulong Check; }
        private readonly Dictionary<ChunkCoord, Seen> _seen = new Dictionary<ChunkCoord, Seen>();
        private readonly DensityField _rock;
        private readonly SampleBlock _block = new SampleBlock();

        public DigPacker(Shape shape, double voxel) { _rock = new DensityField(shape, voxel); }

        private sbyte[] Original(ChunkCoord c, out ulong check)
        {
            var s = new sbyte[Samples];
            _rock.Sample(c.X * N, c.Y * N, c.Z * N, N, _block, s);
            ulong h = unchecked(14695981039346656037 ^ (ulong)(c.X * 73856093L) ^ (ulong)(c.Y * 19349663L) ^ (ulong)(c.Z * 83492791L));
            foreach (sbyte v in s) h = unchecked((h ^ (byte)v) * 1099511628211);
            check = h;
            return s;
        }

        /// <summary>The bytes of these edits, or null if nothing is lowered. Any thread, one at a time.</summary>
        public byte[] Pack(IEnumerable<KeyValuePair<ChunkCoord, sbyte[]>> edits)
        {
            lock (_seen)
            {
                var f = new DigFile { VoxelSize = _rock.VoxelSize };
                foreach (KeyValuePair<ChunkCoord, sbyte[]> e in edits)
                {
                    _seen.TryGetValue(e.Key, out Seen s);
                    if (s == null || s.Edited != e.Value)
                    {
                        sbyte[] was = s?.Edited;
                        var next = new Seen { Edited = e.Value, Lowered = new ulong[Samples / 64], Check = s?.Check ?? 0 };
                        if (was == null) was = Original(e.Key, out next.Check);
                        for (int i = 0; i < Samples; i++) if (e.Value[i] < was[i]) next.Lowered[i >> 6] |= 1UL << (i & 63);
                        if (s != null) for (int i = 0; i < next.Lowered.Length; i++) next.Lowered[i] |= s.Lowered[i];
                        _seen[e.Key] = s = next;
                    }
                    var d = new sbyte[Samples];
                    bool any = false;
                    for (int i = 0; i < Samples; i++)
                    {
                        bool low = (s.Lowered[i >> 6] >> (i & 63) & 1) != 0;
                        d[i] = low ? e.Value[i] : DigFile.None;
                        any |= low;
                    }
                    if (!any) continue;
                    f.Chunks[e.Key] = d;
                    f.Check = unchecked(f.Check + s.Check);
                }
                return f.Chunks.Count == 0 ? null : f.ToBytes();
            }
        }

        /// <summary>Puts what a file lowered on the original rock. Same is false if the rock isn't the one that was dug.</summary>
        public Dictionary<ChunkCoord, sbyte[]> Unpack(DigFile f, out bool same)
        {
            if (f.VoxelSize != _rock.VoxelSize) throw new SaveException("made for voxels of " + f.VoxelSize + " m");
            lock (_seen)
            {
                var r = new Dictionary<ChunkCoord, sbyte[]>();
                ulong check = 0;
                foreach (KeyValuePair<ChunkCoord, sbyte[]> c in f.Chunks)
                {
                    sbyte[] o = Original(c.Key, out ulong h);
                    check = unchecked(check + h);
                    var s = new Seen { Edited = o, Lowered = new ulong[Samples / 64], Check = h };
                    for (int i = 0; i < Samples; i++)
                        if (c.Value[i] < o[i]) { o[i] = c.Value[i]; s.Lowered[i >> 6] |= 1UL << (i & 63); }
                    _seen[c.Key] = s;
                    r[c.Key] = o;
                }
                same = check == f.Check;
                return r;
            }
        }
    }
}
