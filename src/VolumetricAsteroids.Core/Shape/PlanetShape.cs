using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroids.Core
{
    /// <summary>Builds a planet's shape and checks that the field can hold it.</summary>
    public static class PlanetShape
    {
        public static Shape Of(PqsStack stack) => new Shape(new DensityOperation[] { new PlanetOperation(stack) }, new ShapeNode("PLANET"));

        /// <summary>A body's shape from its recipe; null means stock terrain alone (the same density and heights as <see cref="Of"/>).</summary>
        public static PlanetBuild Build(PqsStack stack, string body, PlanetRecipe recipe = null, System.Func<string, HeightMap> heightMaps = null) =>
            (recipe ?? PlanetRecipe.Default).Build(stack, body, heightMaps);

        /// <summary>Whether a body this high fits in the edit range at this voxel size, with room to spare; why not if not.</summary>
        public static string Fits(double highest, double voxel)
        {
            double range = (double)(1 << EditTree.MaxLevel) * ChunkCoord.Size * voxel;
            if (!(highest > 0)) return "no surface";
            if (highest * 1.01 >= range) return "radius " + highest.ToString("F0") + " m is beyond the edit range " + range.ToString("F0") + " m";
            if (highest / voxel >= int.MaxValue / 4) return "too many voxels across";
            return null;
        }
    }
}
