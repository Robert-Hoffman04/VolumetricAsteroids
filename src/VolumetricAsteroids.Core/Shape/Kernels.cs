namespace VolumetricAsteroids.Core
{
    /// <summary>The shell's per-sample evaluation over many samples, done outside managed code.</summary>
    public interface IShellKernel
    {
        /// <summary>
        /// The shell's own value (as <see cref="ShellOperation"/> evaluates it, before combining) at x/y/z[0..count) into result:
        /// to the operation's local space by <paramref name="place"/>, then the distance to the ceiling and floor of the map.
        /// </summary>
        void Evaluate(DirectionMap map, Placement place, double centre, double[] x, double[] y, double[] z, int count, double[] result);
    }

    /// <summary>Faster implementations of hot evaluations, installed at startup when available (KSPBurst); null means managed.</summary>
    public static class Kernels
    {
        public static IShellKernel Shell;
        public static Pqs.IPqsKernelCompiler Pqs;
        /// <summary>Fewest samples worth a call (pinning and the call cost more than one managed sample).</summary>
        public const int MinBlock = 16;
    }
}
