using System;
using VolumetricAsteroids.Core;
using Xunit;

namespace VolumetricAsteroids.Core.Tests
{
    public class RockSplitterTests
    {
        private static DensityField SphereField(double r, double voxel = 0.5) =>
            new DensityField(Make.Shape(r, 1, "sphere"), voxel);

        [Fact]
        public void IntactSphereDoesNotSplit()
        {
            DensityField f = SphereField(8.0);
            Assert.Null(RockSplitter.Analyze(f, 9.0));
        }

        [Fact]
        public void SlicedSphereSplitsIntoTwoHalvesWithValidMasks()
        {
            DensityField f = SphereField(8.0);
            // Cut a 2.4 m wide vertical slot completely through X = 0
            for (double y = -9; y <= 9; y += 1.5)
                for (double z = -9; z <= 9; z += 1.5)
                    f.Dig(new DigCapsule(new Double3(0, y, z), new Double3(0, y, z), 1.4));

            RockSplitResult res = RockSplitter.Analyze(f, 9.0);
            Assert.NotNull(res);
            Assert.Equal(2, res.Components.Count);
            Assert.InRange(res.Components[0].Share, 0.40, 0.60);
            Assert.InRange(res.Components[1].Share, 0.40, 0.60);
            // Centroids on opposite sides of X = 0
            Assert.True(res.Components[0].Centroid.X * res.Components[1].Centroid.X < -4.0);

            // Applying MaskKeeping(comp0) leaves comp0 solid and empties comp1
            DensityField f0 = SphereField(8.0);
            f0.Edits = f.Edits;
            f0.Dig(res.MaskKeeping(res.Components[0].Label));
            Assert.True(f0.Evaluate(res.Components[0].Centroid) > 0);
            Assert.True(f0.Evaluate(res.Components[1].Centroid) < 0);

            // Applying MaskKeeping(comp1) leaves comp1 solid and empties comp0
            DensityField f1 = SphereField(8.0);
            f1.Edits = f.Edits;
            f1.Dig(res.MaskKeeping(res.Components[1].Label));
            Assert.True(f1.Evaluate(res.Components[1].Centroid) > 0);
            Assert.True(f1.Evaluate(res.Components[0].Centroid) < 0);
        }
    }
}
