namespace VolumetricAsteroids.Core.Pqs
{
    /// <summary>A height stack as flat data, for a kernel outside managed code (<see cref="Kernels.Pqs"/>). Only some mods have one;
    /// a stack with any other height mod has none and stays managed.</summary>
    public sealed class PqsStackPlan
    {
        public double Radius;
        public bool MapCoords;
        public PqsOpPlan[] Ops;
    }

    public enum PqsOpKind
    {
        HeightMap = 1, SimplexHeight = 2, HeightNoise = 3, VertexVoronoi = 4, HeightOffset = 5, FlattenOcean = 6, NoiseVertHeight = 7,
        Curve2 = 8, RidgedAltitudeCurve = 9, SimplexHeightMap = 10, FlattenArea = 11, VoronoiCraters = 12, MapDecal = 13, VertexPlanet = 14,
        LandControl = 15,
    }
    public enum PqsNoiseKind { Simplex = 1, Perlin = 2, Billow = 3, Ridged = 4, Voronoi = 5 }

    /// <summary>One height mod: HeightMap adds Offset + Deformity * map(u, v); SimplexHeight adds the noise times Deformity (or,
    /// Absolute, (noise + 1) / 2 times it); HeightNoise adds the noise times Deformity.</summary>
    public sealed class PqsOpPlan
    {
        public PqsOpKind Kind;
        public double Deformity, Offset;
        public bool Absolute;
        public PqsNoisePlan Noise, Noise2, Noise3;
        /// <summary>Further constants, per kind (see each mod's Plan).</summary>
        public double[] Num = new double[16];
        /// <summary>Switches, per kind.</summary>
        public int Flags;
        /// <summary>More noises, and a table of further constants, per kind.</summary>
        public PqsNoisePlan[] Noises;
        public double[] Table;
        /// <summary>Curves as keys count, then times, values, in tangents, out tangents.</summary>
        public float[] Curve, Curve2;
        public float[] Map; // row-major, MapChannels per pixel
        public int MapWidth, MapHeight, MapChannels;
        public bool MapKopernicus;
    }

    /// <summary>A noise generator's constants: Simplex uses Perm, Octaves (as a double), Persistence, Frequency; the gradient
    /// noises use Vectors, Quality (0 low, 1 standard, 2 high), Frequency, Lacunarity, Persistence, OctaveCount, Seed and, for
    /// Ridged, Weights.</summary>
    public sealed class PqsNoisePlan
    {
        public PqsNoiseKind Kind;
        public int[] Perm;
        public double[] Vectors, Weights;
        public double Octaves, Persistence, Frequency, Lacunarity, Displacement;
        public int OctaveCount, Seed, Quality;
        public bool Distance;
    }

    /// <summary>A height stack run outside managed code.</summary>
    public interface IPqsHeightKernel
    {
        /// <summary>As <see cref="PqsStack.Height"/>.</summary>
        double Height(Double3 d);
    }

    public interface IPqsKernelCompiler
    {
        /// <summary>The kernel for a plan, or null.</summary>
        IPqsHeightKernel Compile(PqsStackPlan plan);
    }
}
