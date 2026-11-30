using System;
using Xunit;

namespace VolumetricAsteroids.Core.Tests
{
    public class MotionTests
    {
        private static float F(double v) => (float)v;

        private sealed class FloatBody // as the physics engine keeps it
        {
            public float X, Y, Z;
            public Turn Q = Turn.None;
            public Double3 V;
            public Double3 At => new Double3(X, Y, Z);
            public void Move(double dt) { X = F(X + F(V.X * dt)); Y = F(Y + F(V.Y * dt)); Z = F(Z + F(V.Z * dt)); }
            public void Set(Double3 p) { X = F(p.X); Y = F(p.Y); Z = F(p.Z); }
        }

        [Fact]
        public void SlowMotionFarOutIsKept()
        {
            var b = new FloatBody { X = 2000, V = new Double3(0.002, 0, 0) };
            var p = new RockPose();
            p.Reset(b.At, b.Q);
            for (int i = 0; i < 3000; i++)
            {
                b.Move(0.02);
                p.Step(b.At, b.Q, b.V, new Double3(0, 0, 0), 0.02);
                if (p.Behind) { b.Set(p.Centre); p.Wrote(b.At, b.Q); }
            }
            Assert.Equal(0, p.Moves);
            Assert.Equal(2000.12, p.Centre.X, 6);
            Assert.Equal(2000.12, b.X, 2);
        }

        [Fact]
        public void ShiftIsFollowedAndTeleportTakenOver()
        {
            var b = new FloatBody { X = 1234.5f };
            var p = new RockPose();
            p.Reset(b.At, b.Q);
            var off = new Double3(300.3, -200.1, 100.7);
            p.Shift(off); b.Set(b.At - off);
            p.See(b.At, b.Q);
            Assert.Equal(0, p.Moves);
            Assert.Equal(1234.5 - 300.3, p.Centre.X, 9);
            b.Set(b.At + new Double3(0.5, 0, 0));
            p.See(b.At, b.Q);
            Assert.Equal(1, p.Moves);
            Assert.Equal(1234.5 - 299.8, p.Centre.X, 3);
        }

        [Fact]
        public void TurnsAddUp()
        {
            var p = new RockPose();
            p.Reset(new Double3(0, 0, 0), Turn.None);
            Turn q = Turn.None;
            for (int i = 0; i < 1000; i++) { q = Turn.About(new Double3(0, 0, 0.0002)) * q; p.Step(p.Centre, q, default, new Double3(0, 0, 0.01), 0.02); }
            Assert.Equal(0.2, p.Rotation.Angle, 9);
            Double3 x = p.World(new Double3(1, 0, 0));
            Assert.Equal(Math.Sin(0.2), x.Y, 9);
            Assert.Equal(0, p.Moves);
        }

        [Fact]
        public void EllipsoidHasItsMoments()
        {
            Shape s = Make.Shape(10, 1, "ellipsoid size=0.5,1.0,0.8");
            MassShape m = MassShape.Of(s, 10.5, 48);
            double a = 5, b = 10, c = 8;
            Assert.InRange(m.Moments.X / ((b * b + c * c) / 5), 0.97, 1.03);
            Assert.InRange(m.Moments.Y / ((a * a + c * c) / 5), 0.97, 1.03);
            Assert.InRange(m.Moments.Z / ((a * a + b * b) / 5), 0.97, 1.03);
        }

        [Fact]
        public void ProtectedSphereStays()
        {
            var f = new DensityField(Make.Shape(10, 1, "sphere"), 0.5);
            var grip = new Double3(10, 0, 0);
            double before = f.Evaluate(grip + new Double3(-0.5, 0, 0));
            f.Dig(new DigExcept(new DigCapsule(new Double3(6, 0, 0), new Double3(12, 0, 0), 4), new[] { grip }, 1.5));
            Assert.Equal(before, f.Evaluate(grip + new Double3(-0.5, 0, 0)), 1);
            Assert.True(f.Evaluate(new Double3(6, 0, 0)) < 0);
        }
    }
}
