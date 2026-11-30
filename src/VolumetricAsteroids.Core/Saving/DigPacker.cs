using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Makes a file's bytes of edits. Keeps the bytes of every section, so only those that were dug since are coded again, and
    /// work that is stopped halfway goes on where it was.
    /// </summary>
    public sealed class DigPacker
    {
        internal static readonly int Threads = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1));
        private static readonly int Behind = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 4));
        private const int Checked = 512;

        private readonly Dictionary<ChunkCoord, DigFile.Section> _known = new Dictionary<ChunkCoord, DigFile.Section>();
        private readonly DensityField _rock;
        private readonly SampleBlock _block = new SampleBlock();
        private int _urgent;

        public DigPacker(Shape shape, double voxel) { _rock = new DensityField(shape, voxel); }

        /// <summary>
        /// The bytes of these edits, or null if there are none. Any thread, one at a time: work in the background is stopped by an
        /// urgent one, with an OperationCanceledException; what it has coded isn't lost.
        /// </summary>
        public DigBytes Pack(EditTree edits, bool urgent = true)
        {
            if (urgent) Interlocked.Increment(ref _urgent);
            try
            {
                lock (_block)
                {
                    if (edits.IsEmpty) return null;
                    byte[] head = DigFile.Head(edits, _rock.VoxelSize, Check(edits, urgent), out List<DigFile.Section> sections);
                    var parts = new byte[sections.Count + 1][];
                    parts[0] = head;
                    var missing = new List<int>();
                    for (int i = 0; i < sections.Count; i++)
                        if (_known.TryGetValue(sections[i].Coord, out DigFile.Section k) && k.SameAs(sections[i])) parts[i + 1] = k.Bytes;
                        else missing.Add(i);
                    bool stopped = false;
                    Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = urgent ? Threads : Behind }, (i, stop) =>
                    {
                        if (!urgent && Volatile.Read(ref _urgent) > 0) { stopped = true; stop.Stop(); return; }
                        parts[i + 1] = sections[i].Bytes = DigFile.Encode(sections[i]);
                    });
                    foreach (int i in missing) if (parts[i + 1] != null) _known[sections[i].Coord] = sections[i];
                    if (stopped) throw new OperationCanceledException();
                    // forget those that were dug since
                    if (_known.Count > sections.Count)
                    {
                        var now = new HashSet<ChunkCoord>();
                        foreach (DigFile.Section s in sections) now.Add(s.Coord);
                        foreach (ChunkCoord c in new List<ChunkCoord>(_known.Keys)) if (!now.Contains(c)) _known.Remove(c);
                    }
                    var bytes = new DigBytes(parts);
                    ulong hash = bytes.Hash; // here rather than on the main thread
                    return bytes;
                }
            }
            finally { if (urgent) Interlocked.Decrement(ref _urgent); }
        }

        // At most 512 chunks, chosen by their place, so that it costs little on any asteroid and doesn't depend on the order of digs.
        private ulong Check(EditTree edits, bool urgent)
        {
            uint mask = 0;
            while (edits.Leaves / (mask + 1) > Checked) mask = mask * 2 + 1;
            ulong sum = 0;
            foreach (var n in edits.All())
            {
                if (!n.Node.IsLeaf || (Spread(n.Coord) & mask) != 0) continue;
                if (n.Node.Check == 0)
                {
                    if (!urgent && Volatile.Read(ref _urgent) > 0) throw new OperationCanceledException();
                    n.Node.Check = _rock.Check(n.Coord, _block);
                }
                sum = unchecked(sum + n.Node.Check);
            }
            return sum;
        }

        private static uint Spread(ChunkCoord c)
        {
            uint h = unchecked((uint)c.X * 73856093u ^ (uint)c.Y * 19349663u ^ (uint)c.Z * 83492791u);
            h = unchecked((h ^ h >> 15) * 2246822519u);
            return unchecked((h ^ h >> 13) * 3266489917u) >> 8;
        }

        /// <summary>The edits of a file. Same is false if the rock isn't the one that was dug.</summary>
        public EditTree Unpack(DigFile f, out bool same)
        {
            if (f.VoxelSize != _rock.VoxelSize) throw new SaveException("made for voxels of " + f.VoxelSize + " m");
            lock (_block)
            {
                same = Check(f.Edits, true) == f.Check;
                foreach (DigFile.Section s in f.Sections) _known[s.Coord] = s;
                return f.Edits;
            }
        }
    }
}
