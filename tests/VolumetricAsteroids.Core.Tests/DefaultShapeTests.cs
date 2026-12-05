using System;
using VolumetricAsteroids.Core;
using Xunit;

public class DefaultShapeTests
{
    // Taken before the full operation set was added: the default recipe's density must never change by a bit. Bounds may
    // tighten (they were hashed too until the height field's bounds became local); the density-only value below is the one
    // the code before that change gave as well.
    [Fact]
    public void DefaultRecipeIsBitIdentical()
    {
        ulong got = Hash(out double extent); Assert.Equal("12510182768087705592 13.052979139345027", got + " " + extent.ToString("R"));
    }

    private static ulong Hash(out double extent)
    {
        Shape s = ShapeRecipe.Default.Build(new ShapeContext { Radius = 10, Seed = 5, Stock = () => Make.Bumpy });
        ulong h = 17;
        void Add(double v) { h = Rng.Mix(h ^ (ulong)BitConverter.DoubleToInt64Bits(v)); }
        var b = new SampleBlock();
        for (int z = -2; z < 2; z++)
            for (int y = -2; y < 2; y++)
                for (int x = -2; x < 2; x++)
                {
                    b.SetGrid(x * 16 - 1, y * 16 - 1, z * 16 - 1, 18, 0.5);
                    s.Evaluate(b);
                    for (int i = 0; i < b.Count; i++) Add(b.D[i]);
                }
        extent = ShapeExtent.Outer(s, 10);
        return h;
    }
}
