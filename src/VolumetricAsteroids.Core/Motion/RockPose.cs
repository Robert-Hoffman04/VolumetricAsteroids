using System;

namespace VolumetricAsteroids.Core
{
    /// <summary>A unit quaternion in doubles.</summary>
    public readonly struct Turn
    {
        public readonly double X, Y, Z, W;
        public Turn(double x, double y, double z, double w)
        {
            double m = Math.Sqrt(x * x + y * y + z * z + w * w);
            if (!(m > 0)) { X = Y = Z = 0; W = 1; return; }
            X = x / m; Y = y / m; Z = z / m; W = w / m;
        }

        public static readonly Turn None = new Turn(0, 0, 0, 1);

        public static Turn About(Double3 r)
        {
            double a = r.Length, s = a > 1e-9 ? Math.Sin(a / 2) / a : 0.5;
            return new Turn(r.X * s, r.Y * s, r.Z * s, Math.Cos(a / 2));
        }

        public Turn Inverse => new Turn(-X, -Y, -Z, W);

        public static Turn operator *(Turn a, Turn b) => new Turn(
            a.W * b.X + a.X * b.W + a.Y * b.Z - a.Z * b.Y,
            a.W * b.Y - a.X * b.Z + a.Y * b.W + a.Z * b.X,
            a.W * b.Z + a.X * b.Y - a.Y * b.X + a.Z * b.W,
            a.W * b.W - a.X * b.X - a.Y * b.Y - a.Z * b.Z);

        public static Double3 operator *(Turn q, Double3 v)
        {
            var u = new Double3(q.X, q.Y, q.Z);
            Double3 t = Double3.Cross(u, v) * 2;
            return v + t * q.W + Double3.Cross(u, t);
        }

        /// <summary>Angle in radians, exact also for tiny angles.</summary>
        public double Angle { get { double s = Math.Sqrt(X * X + Y * Y + Z * Z); return 2 * Math.Atan2(s, Math.Abs(W)); } }
    }

    /// <summary>
    /// Where a rock is, in doubles. The game's own pose is in floats: far from the world's origin slow motion is lost in their
    /// rounding. Here every step's velocity is added up, moves of the float pose that its rounding can't explain are taken
    /// over, and the rest is ignored. The owner writes the float pose back when it has fallen behind.
    /// </summary>
    public sealed class RockPose
    {
        public Double3 Centre { get; private set; }
        public Turn Rotation { get; private set; }
        public bool Tracked { get; private set; }
        /// <summary>Moves taken over: anything but the rock's own velocity.</summary>
        public int Moves { get; private set; }
        public double LargestMove { get; private set; }
        private Double3 _seen;
        private Turn _seenTurn;
        private const double TurnTolerance = 1.5e-6;

        public static double Tolerance(Double3 a, Double3 b) => 1e-6 + 2.4e-7 * Math.Max(a.Length, b.Length);

        public void Reset(Double3 centre, Turn rotation)
        {
            Centre = _seen = centre; Rotation = _seenTurn = rotation; Tracked = true;
        }

        public void Forget() { Tracked = false; }

        /// <summary>The world's origin moved: positions lose the offset.</summary>
        public void Shift(Double3 offset) { Centre -= offset; _seen -= offset; }

        /// <summary>The centre of mass moved within the rock, which stays where it is.</summary>
        public void MoveCentre(Double3 by) { Centre += Rotation * by; _seen += _seenTurn * by; }

        /// <summary>The float pose outside a physics step.</summary>
        public void See(Double3 centre, Turn rotation) { Take(centre, rotation, _seen, _seenTurn); }

        /// <summary>The float pose after a physics step that moved it with these velocities.</summary>
        public void Step(Double3 centre, Turn rotation, Double3 velocity, Double3 spin, double dt)
        {
            Double3 move = velocity * dt;
            Turn turn = Turn.About(spin * dt);
            Centre += move; Rotation = turn * Rotation;
            Take(centre, rotation, _seen + move, turn * _seenTurn);
        }

        private void Take(Double3 centre, Turn rotation, Double3 expected, Turn expectedTurn)
        {
            Double3 d = centre - expected;
            bool moved = false;
            if (d.Length > Tolerance(centre, expected)) { Centre += d; moved = true; LargestMove = Math.Max(LargestMove, d.Length); }
            Turn r = rotation * expectedTurn.Inverse;
            if (r.Angle > TurnTolerance) { Rotation = r * Rotation; moved = true; }
            if (moved) Moves++;
            _seen = centre; _seenTurn = rotation;
        }

        /// <summary>Whether the float pose has drifted so far that it should be written again.</summary>
        public bool Behind => (Centre - _seen).Length > Tolerance(Centre, _seen) || (Rotation * _seenTurn.Inverse).Angle > TurnTolerance;

        /// <summary>The float pose was set to this, as rounded.</summary>
        public void Wrote(Double3 centre, Turn rotation) { _seen = centre; _seenTurn = rotation; }

        public Double3 World(Double3 fromCentre) => Centre + Rotation * fromCentre;
    }
}
