using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>How far a shape reaches.</summary>
    public static class ShapeExtent
    {
        /// <summary>Distance from the centre that the rock certainly stays within. Cost doesn't depend on the voxel size.</summary>
        public static double Outer(Shape shape, double hint)
        {
            bool was = HeightOperation.GlobalBounds;
            HeightOperation.GlobalBounds = true;
            try { return Search(shape, hint); }
            finally { HeightOperation.GlobalBounds = was; }
        }

        private static double Search(Shape shape, double hint)
        {
            for (double r = hint; r < hint * 1e6; r *= 1.5)
            {
                double found = 0;
                // the box of half-edge 2r; everything beyond it is assumed empty if the outer half of it is
                for (int i = 0; i < 8; i++)
                    Visit(shape, new Double3((i & 1) == 0 ? -r : r, (i & 2) == 0 ? -r : r, (i & 4) == 0 ? -r : r), r, hint / 32, ref found);
                if (found == 0) throw new ShapeException("the shape is empty");
                if (found >= 2 * r) continue;
                // pieces further out, up to 64 times the size; costs little where bounds show there is nothing
                double all = found, far = r * 32;
                for (int i = 0; i < 8; i++)
                    Visit(shape, new Double3((i & 1) == 0 ? -far : far, (i & 2) == 0 ? -far : far, (i & 4) == 0 ? -far : far), far, hint / 32, ref all);
                return all;
            }
            throw new ShapeException("the shape has no outer surface");
        }

        private static void Visit(Shape shape, Double3 c, double half, double finest, ref double found)
        {
            double reach = half * 1.7320508075688772;
            if (c.Length + reach <= found || shape.Bound(c, reach).Hi < 0) return;
            if (half <= finest) { found = Math.Max(found, c.Length + reach); return; }
            for (int i = 0; i < 8; i++)
                Visit(shape, c + new Double3((i & 1) == 0 ? -half : half, (i & 2) == 0 ? -half : half, (i & 4) == 0 ? -half : half) * 0.5, half * 0.5, finest, ref found);
        }

        /// <summary>Lowest and highest surface, over directions spread evenly.</summary>
        public static void Heights(Shape shape, double outer, int directions, out double lowest, out double highest)
        {
            lowest = double.MaxValue; highest = 0;
            const int steps = 96;
            var b = new SampleBlock();
            for (int d = 0; d < directions; d++)
            {
                double z = 1 - (2 * d + 1) / (double)directions, s = Math.Sqrt(1 - z * z), a = d * 2.399963229728653;
                var dir = new Double3(Math.Cos(a) * s, Math.Sin(a) * s, z);
                b.SetPoints(steps + 1, new Double3(0, 0, 0), outer * 1.000001);
                for (int i = 0; i <= steps; i++) { double r = outer * i / steps; b.X[i] = dir.X * r; b.Y[i] = dir.Y * r; b.Z[i] = dir.Z * r; }
                shape.Evaluate(b);
                int k = steps;
                while (k > 0 && b.D[k] <= 0) k--;
                double h = k == steps ? outer : outer * (k + b.D[k] / Math.Max(1e-9, b.D[k] - b.D[k + 1])) / steps;
                if (b.D[k] <= 0) h = 0;
                lowest = Math.Min(lowest, h); highest = Math.Max(highest, h);
            }
        }
    }
}
