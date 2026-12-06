using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>
    /// A planet's surface as a height field: the terrain stack runs once per direction of a cube-sphere grid, not once per 3D
    /// sample. A direction grid is a gnomonic grid on each face of the cube around the planet: the node (face, s, t) is the
    /// direction of the point (s, t) on the face plane at distance 1 (s, t in [-1, 1] on the face). Level L's step is 2^-k(L)
    /// with k(L) = ceil(log2(R / cell)), so level L+1's nodes are every second node of level L, and a node is a pure function of
    /// its face and coordinates: neighbouring pieces and levels evaluate the same directions.
    ///
    /// The 3D samples a piece is meshed from take the height of their direction bilinearly from the four nodes around it. That
    /// only decides which cells the surface crosses; every vertex is then put exactly at height(dir) along its own direction
    /// (see <see cref="LodMesher"/>). A sample's value depends only on its position and level, so touching pieces agree.
    /// Within a piece the nodes are evaluated once each; reuse across pieces is not attempted. Not thread-safe: one per thread.
    /// </summary>
    public sealed class RadialGrid
    {
        private readonly Dictionary<Node, double> _heights = new Dictionary<Node, double>();
        /// <summary>Statistics (approximate under threads): directions evaluated.</summary>
        public static long Evaluations;
        /// <summary>Directions evaluated since the last <see cref="Reset"/>.</summary>
        public int Count { get; private set; }

        private struct Node : IEquatable<Node>
        {
            public int Face; public double S, T;
            public bool Equals(Node o) => Face == o.Face && S == o.S && T == o.T;
            public override int GetHashCode() => unchecked((Face * 397) ^ S.GetHashCode() * 31 ^ T.GetHashCode());
        }

        public void Reset() { _heights.Clear(); Count = 0; _patch = null; }

        private GridPatch _patch;
        /// <summary>Takes the heights of a patch evaluated earlier (the same nodes give the same heights), until the next Reset.</summary>
        public void Use(GridPatch p) { _patch = p; }

        /// <summary>Heights of a rectangle of one face's nodes at one step (i, j: node index = face coordinate / step).</summary>
        public static GridPatch Capture(RadialGrid g, Func<Double3, double> height, int face, double step, long i0, long j0, int ni, int nj)
        {
            var p = new GridPatch { Face = face, Step = step, I0 = i0, J0 = j0, Ni = ni, Nj = nj, H = new double[ni * nj] };
            for (int j = 0; j < nj; j++) for (int i = 0; i < ni; i++) p.H[j * ni + i] = g.Height(height, face, (i0 + i) * step, (j0 + j) * step);
            return p;
        }

        /// <summary>Step of level's grid in face coordinates (an exact power of two). Its directions are at most
        /// <see cref="Spread"/> radians from those of the points they serve.</summary>
        public static double Step(double radius, double cell)
        {
            double step = 1;
            while (step > cell / radius && step > 1e-12) step *= 0.5;
            return step;
        }

        /// <summary>Most angle between a point's direction and that of a node it takes height from: the cell diagonal √2·step
        /// in face coordinates, which the gnomonic map (derivative of atan at most 1) does not widen.</summary>
        public static double Spread(double step) => step * 1.4142135623730951 * 1.000001;

        /// <summary>Face and face coordinates of a direction: the axis with the largest magnitude (x before y before z on ties).</summary>
        public static void Face(double x, double y, double z, out int face, out double s, out double t)
        {
            double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z);
            if (ax >= ay && ax >= az) { face = x >= 0 ? 0 : 1; s = y / ax; t = z / ax; }
            else if (ay >= az) { face = y >= 0 ? 2 : 3; s = x / ay; t = z / ay; }
            else { face = z >= 0 ? 4 : 5; s = x / az; t = y / az; }
        }

        public static Double3 Direction(int face, double s, double t)
        {
            double sign = (face & 1) == 0 ? 1 : -1;
            Double3 v = face < 2 ? new Double3(sign, s, t) : face < 4 ? new Double3(s, sign, t) : new Double3(s, t, sign);
            return v.Normalized;
        }

        /// <summary>Height of the node, evaluated once.</summary>
        public double Height(Func<Double3, double> height, int face, double s, double t)
        {
            GridPatch p = _patch;
            if (p != null && face == p.Face)
            {
                double fi = s / p.Step - p.I0, fj = t / p.Step - p.J0;
                if (fi >= 0 && fj >= 0 && fi < p.Ni && fj < p.Nj && fi == Math.Floor(fi) && fj == Math.Floor(fj)) return p.H[(int)fj * p.Ni + (int)fi];
            }
            var n = new Node { Face = face, S = s, T = t };
            if (_heights.TryGetValue(n, out double h)) return h;
            h = height(Direction(face, s, t));
            _heights[n] = h; Count++;
            System.Threading.Interlocked.Increment(ref Evaluations);
            return h;
        }

        /// <summary>Height for a point: bilinear in face coordinates between the nodes of a grid with the given step.</summary>
        public double Interpolated(Func<Double3, double> height, double step, double x, double y, double z)
        {
            Face(x, y, z, out int face, out double s, out double t);
            double fs = Math.Floor(s / step), ft = Math.Floor(t / step);
            double s0 = fs * step, t0 = ft * step, s1 = s0 + step, t1 = t0 + step;
            double u = (s - s0) / step, v = (t - t0) / step;
            double a = Height(height, face, s0, t0), b = Height(height, face, s1, t0), c = Height(height, face, s0, t1), d = Height(height, face, s1, t1);
            return (a + (b - a) * u) * (1 - v) + (c + (d - c) * u) * v;
        }

        /// <summary>The density height - distance for every point of the block, from the grid.</summary>
        public void Densities(Func<Double3, double> height, double step, SampleBlock b)
        {
            for (int i = 0; i < b.Count; i++)
            {
                double x = b.X[i], y = b.Y[i], z = b.Z[i];
                b.D[i] = Interpolated(height, step, x, y, z) - Math.Sqrt(x * x + y * y + z * z);
            }
        }
    }

    /// <summary>A rectangle of node heights of one face's grid, handed from the LOD listing to the mesher of the same piece.</summary>
    public sealed class GridPatch
    {
        public int Face, Ni, Nj;
        public double Step;
        public long I0, J0;
        public double[] H;
    }
}
