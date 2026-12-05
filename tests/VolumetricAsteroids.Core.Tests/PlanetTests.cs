using System;
using VolumetricAsteroids.Core;
using Xunit;

public class PlanetTests
{
    private const double R = 200000;
    // smooth hills of a few km plus fine ripples
    private static double Height(Double3 d) => R + 3000 * Math.Sin(d.X * 7) * Math.Cos(d.Y * 5) + 40 * Math.Sin(d.Z * 900) + 5 * Math.Sin(d.X * 20000);

    private static readonly Double3 Here = new Double3(0.3, 0.8, -0.5).Normalized;
    private static readonly PlanetHeights Heights = PlanetHeights.Bake(Height, R, Here, 1, 64, 10, 64);

    [Fact]
    public void MatchesTheSourceNearTheBakedPlace()
    {
        var rng = new Random(1);
        double worst = 0;
        for (int i = 0; i < 2000; i++)
        {
            // within 20 m of the place
            Double3 d = (Here * R + new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5) * 40).Normalized;
            worst = Math.Max(worst, Math.Abs(Heights.Sample(d) - Height(d)));
        }
        Assert.True(worst < 0.5, "worst " + worst);
    }

    [Fact]
    public void ContinuousAcrossPatchBorders()
    {
        // walk away from the place in 0.5 m steps: no jumps bigger than the slope allows
        Double3 side = Double3.Cross(Here, new Double3(1, 0, 0)).Normalized;
        double last = Heights.Sample(Here), worst = 0;
        for (int i = 1; i < 400000; i++)
        {
            double h = Heights.Sample((Here + side * (i * 0.5 / R)).Normalized);
            worst = Math.Max(worst, Math.Abs(h - last));
            last = h;
        }
        Assert.True(worst < 3, "largest step " + worst);
    }

    [Fact]
    public void BoundsHoldTheField()
    {
        Shape shape = PlanetShape.Of(Heights);
        var rng = new Random(2);
        for (int i = 0; i < 3000; i++)
        {
            double scale = Math.Pow(10, rng.NextDouble() * 5); // 1 m to 100 km spheres
            Double3 dir = (Here + new Double3(rng.NextDouble() - 0.5, rng.NextDouble() - 0.5, rng.NextDouble() - 0.5) * (scale / R * 4)).Normalized;
            Double3 c = dir * (R + (rng.NextDouble() - 0.5) * 6000);
            Interval b = shape.Bound(c, scale);
            for (int k = 0; k < 20; k++)
            {
                var o = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1);
                if (o.Length > 1) continue;
                double v = shape.Evaluate(c + o * scale);
                Assert.True(v >= b.Lo - 1e-6 && v <= b.Hi + 1e-6, "value " + v + " outside " + b.Lo + ".." + b.Hi);
            }
        }
    }

    [Fact]
    public void BoundsAreLocal()
    {
        Shape shape = PlanetShape.Of(Heights);
        // a 16 m node on the surface where the ripples are 5 m: far tighter than the 6 km the whole planet spans
        Interval b = shape.Bound(Here * Heights.Sample(Here), 16);
        Assert.True(b.Hi - b.Lo < 200, "width " + (b.Hi - b.Lo));
    }

    [Fact]
    public void BigBodiesAreRefused()
    {
        Assert.Null(PlanetShape.Fits(600000, 1));
        Assert.NotNull(PlanetShape.Fits(7e7, 1));
    }
}
