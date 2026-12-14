using System.Diagnostics;
using System.Threading;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// Time spent per step of building surface pieces, summed over all threads (each thread keeps its own counters, so timing
    /// adds no contention). Steps of a piece don't overlap; the inner ones (terrain heights, 3D density, cave chunks, point
    /// evaluations) run inside them and are counted again on their own.
    /// </summary>
    public static class Profile
    {
        public const int Reject = 0, Sample = 1, Coarse = 2, Cells = 3, ProjectRadial = 4, ProjectField = 5, Finish = 6, Convert = 7,
            Height = 8, Densities = 9, VolumeChunk = 10, Points = 11, SEval = 12, SPlain = 13, SLoop = 14,
            PShape = 15, PEdits = 16, OpPqs = 17, OpCut = 18, OpShell = 19, OpOther = 20, Count = 21;
        public static readonly string[] Names = { "reject", "sample", "coarse border", "cells", "project radial", "project field", "finish", "convert",
            "(in) height", "(in) 3D densities", "(in) cave chunks", "(in) point evaluations", "(sample) shape", "(sample) plain boxes", "(sample) per-sample edits",
            "(points) shape", "(points) edits and volume", "(op) pqs", "(op) tunnels and caves", "(op) shell", "(op) other" };

        /// <summary>The step an operation's time goes to.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<System.Type, int> _opSteps = new System.Collections.Concurrent.ConcurrentDictionary<System.Type, int>();
        public static int OpStep(object op) => _opSteps.GetOrAdd(op.GetType(), t => StepOf(t.Name));
        private static int StepOf(string n)
        {
            if (n == "ShellOperation") return OpShell;
            if (n.StartsWith("Pqs") || n.StartsWith("Planet")) return OpPqs;
            if (n.Contains("Capsule") || n.Contains("Tunnel") || n.Contains("Caves")) return OpCut;
            return OpOther;
        }

        private static readonly ThreadLocal<long[]> _local = new ThreadLocal<long[]>(() => new long[2 * Count], true);

        public static long Now() => Stopwatch.GetTimestamp();

        public static void Add(int step, long from, long calls = 1)
        {
            long[] a = _local.Value;
            a[step] += Stopwatch.GetTimestamp() - from;
            a[Count + step] += calls;
        }

        /// <summary>Ticks and calls per step, summed over threads.</summary>
        public static long[] Snapshot()
        {
            var s = new long[2 * Count];
            foreach (long[] a in _local.Values) for (int i = 0; i < s.Length; i++) s[i] += a[i];
            return s;
        }

        /// <summary>Milliseconds and calls per step since an earlier snapshot.</summary>
        public static string Since(long[] before)
        {
            long[] now = Snapshot();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < Count; i++)
            {
                long t = now[i] - (before == null ? 0 : before[i]), c = now[Count + i] - (before == null ? 0 : before[Count + i]);
                if (sb.Length > 0) sb.Append(", ");
                sb.Append(Names[i]).Append(' ').Append((t * 1000.0 / Stopwatch.Frequency).ToString("F0")).Append(" ms/").Append(c);
            }
            return sb.ToString();
        }
    }
}
