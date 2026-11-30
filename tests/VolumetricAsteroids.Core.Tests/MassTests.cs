using System;
using VolumetricAsteroids.Core;
using Xunit;
using Xunit.Abstractions;

public class MassTests
{
    private readonly ITestOutputHelper _out;
    public MassTests(ITestOutputHelper o) { _out = o; }

    private static DensityField Ball(double r = 20, double voxel = 0.5) => new DensityField(Make.Shape(r, 1, "sphere"), voxel);
    private static DensityField Rough() => new DensityField(Make.Shape(20, 5, "sphere", "noise kind=simplex amplitude=0.15 wavelength=0.6 octaves=3"), 0.5);

    // Every sample of a box, counted as rock or not on a finer grid by interpolation of the stored samples.
    private static RockMoments Dense(DensityField f, double reach)
    {
        double h = f.VoxelSize, fine = h / 2, v = fine * fine * fine;
        int n = (int)Math.Ceiling(reach / h) + 2, m = 2 * n + 1;
        var s = new sbyte[m * m * m];
        f.Sample(-n, -n, -n, m, new SampleBlock(), s);
        var sum = new RockMoments();
        for (int z = 0; z < m - 1; z++) for (int y = 0; y < m - 1; y++) for (int x = 0; x < m - 1; x++)
        {
            var c = new double[8]; bool all = true, any = false;
            for (int i = 0; i < 8; i++) { c[i] = s[((z + (i >> 2)) * m + y + (i >> 1 & 1)) * m + x + (i & 1)]; all &= c[i] > 0; any |= c[i] > 0; }
            if (!any) continue;
            if (all) { sum += RockMoments.Cube(new Double3((x - n + 0.5) * h, (y - n + 0.5) * h, (z - n + 0.5) * h), h); continue; }
            for (int k = 0; k < 64; k++)
            {
                double u = ((k & 3) + 0.5) / 4, t = ((k >> 2 & 3) + 0.5) / 4, w = ((k >> 4) + 0.5) / 4, d = 0;
                for (int i = 0; i < 8; i++) d += c[i] * ((i & 1) == 0 ? 1 - u : u) * ((i & 2) == 0 ? 1 - t : t) * ((i & 4) == 0 ? 1 - w : w);
                if (d > 0) sum += RockMoments.Cube(new Double3((x - n + u) * h, (y - n + t) * h, (z - n + w) * h), h / 4);
            }
        }
        return sum;
    }

    private static void Near(double a, double b, double rel, string what) => Assert.True(Math.Abs(a - b) <= rel * Math.Abs(b), what + ": " + a + " is not " + b);

    [Fact]
    public void Volume_of_a_ball()
    {
        double exact = 4.0 / 3 * Math.PI * 8000;
        var d = new DugVolume(Ball(), 21);
        _out.WriteLine("ball " + d.Original.V / exact);
        Near(d.Original.V, exact, 1e-3, "ball");
        Near(d.Original.XX / d.Original.V, 80, 2e-3, "second moment");
        Assert.True(d.Original.Centre.Length < 0.01);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Many_digs_match_a_dense_count(bool rough)
    {
        DensityField f = rough ? Rough() : Ball();
        double extent = rough ? ShapeExtent.Outer(f.Shape, 20) : 21;
        var d = new DugVolume(f, extent);
        RockMoments before = Dense(f, extent);
        Near(d.Original.V, before.V, 5e-3, "original");
        var r = new Random(3);
        double mass = 1234, limit = 400, share = 1;
        for (int i = 0; i < 200; i++)
        {
            var p = new Double3(r.NextDouble() * 24 - 2, r.NextDouble() * 24 - 8, r.NextDouble() * 30 - 15);
            f.Dig(new DigCapsule(p, p + new Double3(2, 1, 0), 1 + r.NextDouble() * 3));
            double now = d.Remaining(f.Edits), k = RockMass.Factor(share, now);
            mass *= k; limit *= k; share = now;
        }
        RockMoments after = Dense(f, extent), rest = d.Rest(f.Edits);
        _out.WriteLine("removed " + d.Removed(f.Edits).V + " dense " + (before.V - after.V) + " of " + before.V + ", centre off " + (rest.Centre - after.Centre).Length);
        Near(d.Removed(f.Edits).V, before.V - after.V, 0.01, "removed");
        Near(rest.V, after.V, 0.01, "rest");
        Assert.True((rest.Centre - after.Centre).Length < 0.1);
        MassShape a = MassShape.Of(rest), b = MassShape.Of(after);
        Near(a.Moments.X, b.Moments.X, 0.01, "ix"); Near(a.Moments.Y, b.Moments.Y, 0.01, "iy"); Near(a.Moments.Z, b.Moments.Z, 0.01, "iz");
        // the same terrain in one step, and read from scratch
        var fresh = new DugVolume(f, extent);
        var packed = new DigPacker(f.Shape, f.VoxelSize);
        EditTree again = packed.Unpack(DigFile.Read(new System.IO.MemoryStream(ToArray(packed.Pack(f.Edits)))), out bool same);
        Assert.True(same);
        Near(1234 * fresh.Remaining(again), mass, 1e-9, "one step");
        Near(400 * fresh.Remaining(again), limit, 1e-9, "limit");
    }

    private static byte[] ToArray(DigBytes b) { var m = new System.IO.MemoryStream(); b.WriteTo(m); return m.ToArray(); }

    [Fact]
    public void Voids_are_counted_and_cost_little()
    {
        var f = new DensityField(Make.Shape(400, 1, "sphere"), 0.5);
        var d = new DugVolume(f, 402);
        f.Dig(new DigCapsule(new Double3(300, 0, 0), new Double3(300, 0, 0), 60));
        Near(d.Removed(f.Edits).V, 4.0 / 3 * Math.PI * 216000, 2e-3, "ball inside");
        long n = d.Sampled;
        f.Dig(new DigCapsule(new Double3(300, 70, 0), new Double3(300, 70, 0), 3));
        d.Removed(f.Edits);
        Assert.True(d.Sampled - n < 30, "sampled " + (d.Sampled - n));
        // and where the void holds some of the outside
        f.Dig(new DigCapsule(new Double3(400, 0, 0), new Double3(400, 0, 0), 100));
        double all = d.Removed(f.Edits).V, again = new DugVolume(f, 402).Removed(f.Edits).V;
        Near(all, again, 1e-12, "cached");
    }

    [Fact]
    public void Undone_digs_give_the_mass_back()
    {
        DensityField f = Ball();
        var d = new DugVolume(f, 21);
        EditTree none = f.Edits;
        f.Dig(new DigCapsule(new Double3(15, 0, 0), new Double3(15, 0, 0), 6));
        double share = d.Remaining(f.Edits), m = 100 * RockMass.Factor(1, share);
        Assert.True(share < 0.99);
        f.Edits = none;
        m *= RockMass.Factor(share, d.Remaining(f.Edits));
        Near(m, 100, 1e-12, "mass"); Assert.Equal(1, d.Remaining(f.Edits));
    }

    [Fact]
    public void A_rock_dug_away_keeps_a_little_mass()
    {
        DensityField f = Ball();
        var d = new DugVolume(f, 21);
        f.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(0, 0, 0), 30));
        double s = d.Remaining(f.Edits);
        Assert.True(s >= RockMass.Least && s < 0.003, "share " + s);
        // partly mined: ore and the rest fall alike
        double mass = 80 * s, limit = 40 * s;
        Near((mass - limit) / mass, 0.5, 1e-12, "ore share"); Assert.True(limit > 0);
        Assert.True(MassShape.Of(d.Rest(f.Edits)).Moments.X > 0);
    }

    [Fact]
    public void Centre_moves_slowly_and_arrives()
    {
        var c = new Double3(0, 0, 0); var goal = new Double3(3, 4, 0);
        int n = 0;
        while (!(c - goal).Length.Equals(0) && n++ < 5000)
        {
            Double3 next = RockMass.StepCentre(c, goal, 0.02);
            Assert.True((next - c).Length <= 0.0100001);
            c = next;
            if ((c - goal).Length < 1e-12) break;
        }
        Assert.True(n < 5000);
    }

    [Fact]
    public void A_moved_centre_does_not_move_the_rock()
    {
        var p = new RockPose();
        Turn q = Turn.About(new Double3(0.3, -1, 0.2));
        p.Reset(new Double3(10, 20, 30), q);
        var by = new Double3(1, -2, 3); var rockPoint = new Double3(5, 5, 5);
        Double3 at = p.World(rockPoint);
        p.MoveCentre(by);
        Assert.True((p.World(rockPoint - by) - at).Length < 1e-12);
        Double3 now = new Double3(10, 20, 30) + q * by;
        p.See(now, q);
        Assert.Equal(0, p.Moves);
    }
}
