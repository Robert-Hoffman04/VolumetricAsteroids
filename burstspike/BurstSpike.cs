using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;

[assembly: KSPAssembly("VABurstSpike", 1, 0)]
[assembly: KSPAssemblyDependency("KSPBurst", 1, 7)]

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// The shell's per-sample evaluation (ShellOperation.Evaluate through DirectionMap.At, then the unblended subtraction of
    /// SourceOperation.Apply), written as a Burst function pointer. Same arithmetic in the same order as the managed code.
    /// </summary>
    /// <summary>What the kernel needs of the shell: its placement and its direction map.</summary>
    public struct ShellParams
    {
        public double Ox, Oy, Oz, InvScale, Rxx, Rxy, Rxz, Ryx, Ryy, Ryz, Rzx, Rzy, Rzz, Offset, Centre;
        public int N, DetAtan;
    }

    [BurstCompile]
    public static unsafe class ShellKernel
    {
        public delegate void Eval(double* x, double* y, double* z, double* d, int count, float* a, float* b, ShellParams* p);
        public delegate int ProbeFn();

        [BurstCompile(FloatMode = FloatMode.Default)]
        public static void EvalDefault(double* x, double* y, double* z, double* d, int count, float* a, float* b, ShellParams* p) => Body(x, y, z, d, count, a, b, p);

        [BurstCompile(FloatMode = FloatMode.Deterministic)]
        public static void EvalDeterministic(double* x, double* y, double* z, double* d, int count, float* a, float* b, ShellParams* p) => Body(x, y, z, d, count, a, b, p);

        [BurstCompile(FloatMode = FloatMode.Strict)]
        public static void EvalStrict(double* x, double* y, double* z, double* d, int count, float* a, float* b, ShellParams* p) => Body(x, y, z, d, count, a, b, p);

        // 1 under Burst, 0 when run as managed code
        [BurstCompile]
        public static int Probe() { int v = 1; Discard(ref v); return v; }
        [BurstDiscard] private static void Discard(ref int v) { v = 0; }

        private const double K = 4 / 3.141592653589793; // 4 / Math.PI, as the managed constant folds

        /// <summary>Arctangent from basic arithmetic and square roots only (DeterministicMath.Atan2(v, 1)'s steps).</summary>
        public static double DetAtan(double v)
        {
            const double pi = 3.14159265358979323846;
            double ay = math.abs(v);
            if (ay == 0) return 0;
            double t = 1 > ay ? ay / 1 : 1 / ay;
            for (int i = 0; i < 3; i++) t = t / (1 + math.sqrt(1 + t * t));
            double t2 = t * t, term = t, sum = t;
            for (int k = 1; k < 12; k++) { term *= -t2; sum += term / (2 * k + 1); }
            sum *= 8;
            if (1 <= ay) sum = pi / 2 - sum;
            return v < 0 ? -sum : sum;
        }

        public static void Body(double* x, double* y, double* z, double* d, int count, float* a, float* b, ShellParams* prm)
        {
            ShellParams P = *prm;
            int n = P.N, m = n + 1, fs = m * m;
            for (int i = 0; i < count; i++)
            {
                // Placement.ToLocal
                double qx = (x[i] - P.Ox) * P.InvScale, qy = (y[i] - P.Oy) * P.InvScale, qz = (z[i] - P.Oz) * P.InvScale;
                double px = qx * P.Rxx + qy * P.Rxy + qz * P.Rxz, py = qx * P.Ryx + qy * P.Ryy + qz * P.Ryz, pz = qx * P.Rzx + qy * P.Rzy + qz * P.Rzz;
                double r = math.sqrt(px * px + py * py + pz * pz);
                double s;
                if (!(r > 0)) s = P.Centre;
                else
                {
                    double inv = 1 / r, ux = px * inv, uy = py * inv, uz = pz * inv;
                    double ax = math.abs(ux), ay = math.abs(uy), az = math.abs(uz), mm, u, v;
                    int f;
                    if (ax >= ay && ax >= az) { f = ux >= 0 ? 0 : 1; mm = ax; u = uy; v = uz; }
                    else if (ay >= az) { f = uy >= 0 ? 2 : 3; mm = ay; u = uz; v = ux; }
                    else { f = uz >= 0 ? 4 : 5; mm = az; u = ux; v = uy; }
                    double au = P.DetAtan != 0 ? DetAtan(u / mm) : math.atan(u / mm);
                    double av = P.DetAtan != 0 ? DetAtan(v / mm) : math.atan(v / mm);
                    double fu = (au * K + 1) * 0.5 * n, fv = (av * K + 1) * 0.5 * n;
                    int ii = math.min(n - 1, math.max(0, (int)fu)), jj = math.min(n - 1, math.max(0, (int)fv));
                    double tu = math.min(1.0, math.max(0.0, fu - ii)), tv = math.min(1.0, math.max(0.0, fv - jj));
                    int q = f * fs + jj * m + ii;
                    double c = (a[q] * (1 - tu) + a[q + 1] * tu) * (1 - tv) + (a[q + m] * (1 - tu) + a[q + m + 1] * tu) * tv + P.Offset;
                    double fl = (b[q] * (1 - tu) + b[q + 1] * tu) * (1 - tv) + (b[q + m] * (1 - tu) + b[q + m + 1] * tu) * tv + P.Offset;
                    s = math.min(c - r, r - math.min(fl, c));
                }
                double neg = -s, old = d[i];
                d[i] = old < neg ? old : neg;
            }
        }
    }

    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public class BurstSpikeStart : MonoBehaviour
    {
        private void Start()
        {
            string file = KSPUtil.ApplicationRootPath + "volasteroids-test.txt";
            if (!File.Exists(file) || File.ReadAllText(file).Trim().Split(' ')[0] != "burstspike") return;
            var go = new GameObject("VolumetricAsteroids burst spike");
            DontDestroyOnLoad(go);
            go.AddComponent<BurstSpike>();
        }
    }

    /// <summary>Times the shell's evaluation managed and under Burst on the same samples, and counts results that differ in any bit.</summary>
    public sealed unsafe class BurstSpike : DevTest
    {
        private bool _done;
        protected override bool Complete => _done;
        private static int[] Perm(int seed) { var r = new System.Random(seed); var p = new int[512]; for (int i = 0; i < 256; i++) p[i] = r.Next(255); for (int i = 0; i < 512; i++) p[i] = p[i & 0xFF]; return p; }

        protected override IEnumerator Run()
        {
            yield return null;
            // the offline probe's stand-in for Vall: same recipe, same shell
            const double R = 300000;
            var stack = new PqsStack(new PqsSphere { Radius = R, RadiusMin = R - 500, RadiusMax = R + 3000, RadiusDelta = 3500, MapCoords = true },
                new System.Collections.Generic.List<PqsMod> { new PqsSimplexHeight(new PqsSimplex(Perm(1), 3e-5, 0.5, 4), 1500, true) });
            var node = new ShapeNode(PlanetRecipe.NodeName).Add("name", "x").Add("bodies", "B").Add(new ShapeNode("OP").Add("type", "pqs"))
                .Add(new ShapeNode("OP").Add("type", "tunnels").Add("count", "12").Add("radius", "60-90m"))
                .Add(new ShapeNode("OP").Add("type", "shell").Add("ceilingAltitude", "-2078m").Add("floorAltitude", "-5000m").Add("amplitude", "200m").Add("floorAmplitude", "400m").Add("wavelength", "3km").Add("octaves", "3"));
            PlanetBuild build = PlanetRecipe.Parse(node).Build(stack, "B");
            ShellOperation shell = build.Shape.Operations.OfType<ShellOperation>().First();
            var bake = Stopwatch.StartNew();
            DirectionMap map = shell.Map;
            Trace("NOTE map " + map.N + " per face side, baked in " + bake.ElapsedMilliseconds + " ms");
            int n = map.N, m = n + 1, fs = m * m;
            var fa = new float[6 * fs]; var fb = new float[6 * fs];
            for (int f = 0; f < 6; f++) { Array.Copy(map.FacesA[f], 0, fa, f * fs, fs); Array.Copy(map.FacesB[f], 0, fb, f * fs, fs); }

            // blocks of 20^3 grid samples, as sampling gives them, across the crust, ceiling, gap and floor
            const int Blocks = 200, Side = 20, Per = Side * Side * Side, All = Blocks * Per;
            var X = new double[All]; var Y = new double[All]; var Z = new double[All]; var D0 = new double[All];
            var rng = new System.Random(7);
            double[] steps = { 1, 4, 16, 64 };
            for (int k = 0; k < Blocks; k++)
            {
                var dir = new Double3(rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1, rng.NextDouble() * 2 - 1).Normalized;
                Double3 c = dir * (R - 1500 - rng.NextDouble() * 4500);
                double st = steps[k % 4];
                for (int i = 0, p = k * Per; i < Per; i++, p++)
                {
                    X[p] = c.X + (i % Side - Side / 2) * st; Y[p] = c.Y + (i / Side % Side - Side / 2) * st; Z[p] = c.Z + (i / (Side * Side) - Side / 2) * st;
                    D0[p] = R - Math.Sqrt(X[p] * X[p] + Y[p] * Y[p] + Z[p] * Z[p]);
                }
            }
            yield return null;

            // managed: the shape's own code, block by block
            var managed = new double[All];
            var block = new SampleBlock();
            double managedMs = double.MaxValue;
            for (int rep = 0; rep < 3; rep++)
            {
                var w = Stopwatch.StartNew();
                for (int k = 0; k < Blocks; k++)
                {
                    int o = k * Per;
                    block.SetPoints(Per, new Double3(X[o + Per / 2], Y[o + Per / 2], Z[o + Per / 2]), 64 * Side);
                    Array.Copy(X, o, block.X, 0, Per); Array.Copy(Y, o, block.Y, 0, Per); Array.Copy(Z, o, block.Z, 0, Per); Array.Copy(D0, o, block.D, 0, Per);
                    shell.Apply(block);
                    Array.Copy(block.D, 0, managed, o, Per);
                }
                managedMs = Math.Min(managedMs, w.Elapsed.TotalMilliseconds);
                yield return null;
            }
            Trace("NOTE managed shell: " + managedMs.ToString("F0") + " ms for " + All + " samples (" + (managedMs * 1e6 / All).ToString("F1") + " ns each)");

            Placement pl = shell.Place;
            var prm = new ShellParams { Ox = pl.Offset.X, Oy = pl.Offset.Y, Oz = pl.Offset.Z, InvScale = 1 / pl.Scale, Rxx = pl.RowX.X, Rxy = pl.RowX.Y, Rxz = pl.RowX.Z,
                Ryx = pl.RowY.X, Ryy = pl.RowY.Y, Ryz = pl.RowY.Z, Rzx = pl.RowZ.X, Rzy = pl.RowZ.Y, Rzz = pl.RowZ.Z, Offset = map.Offset, Centre = shell.CentreValue, N = n };
            Trace("NOTE placement rows x " + pl.RowX.X.ToString("R") + " y " + pl.RowY.Y.ToString("R") + " z " + pl.RowZ.Z.ToString("R"));

            // the same kernel as plain managed code: with Math.Atan it must give the shape's own bits; with the arithmetic atan it
            // is the reference Burst must match
            var port = new double[All]; Array.Copy(D0, port, All);
            prm.DetAtan = 0;
            double portMs = Time(null, X, Y, Z, port, fa, fb, Blocks, Per, prm);
            Trace("NOTE managed port, Math.Atan: " + portMs.ToString("F0") + " ms; against the shape's code " + Differ(managed, port));
            var portDet = new double[All]; Array.Copy(D0, portDet, All);
            prm.DetAtan = 1;
            double portDetMs = Time(null, X, Y, Z, portDet, fa, fb, Blocks, Per, prm);
            Trace("NOTE managed port, arithmetic atan: " + portDetMs.ToString("F0") + " ms; against the shape's code " + Differ(managed, portDet));

            int probe = -1;
            try { probe = BurstCompiler.CompileFunctionPointer<ShellKernel.ProbeFn>(ShellKernel.Probe).Invoke(); }
            catch (Exception e) { Trace("NOTE probe failed: " + e.GetType().Name + ": " + e.Message); }
            Trace("NOTE Burst enabled " + BurstCompiler.IsEnabled + ", probe " + probe + " (1 = ran as Burst code)");
            Check(probe == 1, "the kernel runs as Burst code");

            foreach (var (name, fn) in Variants())
            {
                FunctionPointer<ShellKernel.Eval> fp;
                try { fp = BurstCompiler.CompileFunctionPointer(fn); }
                catch (Exception e) { Trace("NOTE " + name + ": compile failed: " + e.GetType().Name + ": " + e.Message); continue; }
                for (int det = 0; det < 2; det++)
                {
                    prm.DetAtan = det;
                    var outD = new double[All];
                    double best = double.MaxValue;
                    for (int rep = 0; rep < 3; rep++)
                    {
                        Array.Copy(D0, outD, All);
                        best = Math.Min(best, Time(fp, X, Y, Z, outD, fa, fb, Blocks, Per, prm));
                        yield return null;
                    }
                    Trace("NOTE Burst " + name + (det != 0 ? ", arithmetic atan: " : ", math.atan: ") + best.ToString("F0") + " ms (" + (managedMs / best).ToString("F1") + "x the shape's code); against "
                        + (det != 0 ? "the managed arithmetic-atan port " + Differ(portDet, outD) : "the shape's code " + Differ(managed, outD)));
                }
            }
            // terrain heights: every body's ported stack, Burst kernel against the managed mods
            float wait = UnityEngine.Time.realtimeSinceStartup + 30;
            while (Kernels.Pqs == null && UnityEngine.Time.realtimeSinceStartup < wait) yield return null;
            IPqsKernelCompiler comp = Kernels.Pqs;
            Check(comp != null, "the terrain height kernel is installed");
            if (comp != null)
                foreach (CelestialBody body in FlightGlobals.Bodies)
                {
                    if (body.pqsController == null) continue;
                    string why;
                    PqsStack st = VolumetricAsteroids.PlanetPort.Port(body.pqsController, out why);
                    if (st == null) { Trace("NOTE " + body.bodyName + ": not ported (" + why + ")"); continue; }
                    PqsStackPlan plan = st.Plan();
                    if (plan == null) { Trace("NOTE " + body.bodyName + ": stays managed, mods " + string.Join(", ", st.HeightMods.Select(x => x.Name).ToArray())); continue; }
                    IPqsHeightKernel k = comp.Compile(plan);
                    const int Dirs = 100000;
                    var rr = new System.Random(11);
                    var dirs = new Double3[Dirs];
                    // clusters of nearby directions, as a node's samples are
                    for (int i = 0; i < Dirs; i += 100)
                    {
                        var c0 = new Double3(rr.NextDouble() * 2 - 1, rr.NextDouble() * 2 - 1, rr.NextDouble() * 2 - 1).Normalized;
                        for (int j = 0; j < 100; j++) dirs[i + j] = (c0 + new Double3(rr.NextDouble() - 0.5, rr.NextDouble() - 0.5, rr.NextDouble() - 0.5) * 1e-3).Normalized * body.Radius;
                    }
                    var hm = new double[Dirs]; var hb = new double[Dirs];
                    var w = Stopwatch.StartNew();
                    for (int i = 0; i < Dirs; i++) hm[i] = st.RawHeight(dirs[i]);
                    double ms = w.Elapsed.TotalMilliseconds;
                    w.Restart();
                    for (int i = 0; i < Dirs; i++) hb[i] = k.Height(dirs[i]);
                    double bs = w.Elapsed.TotalMilliseconds;
                    int bits = 0, far = 0, mm = 0; double most = 0;
                    for (int i = 0; i < Dirs; i++)
                    {
                        if (BitConverter.DoubleToInt64Bits(hm[i]) != BitConverter.DoubleToInt64Bits(hb[i])) bits++;
                        double dd = Math.Abs(hm[i] - hb[i]); most = Math.Max(most, dd); if (!(dd <= 1e-6)) far++; if (!(dd <= 1e-3)) mm++;
                    }
                    Trace("NOTE " + body.bodyName + ": managed " + (ms * 1000 / Dirs).ToString("F2") + " us, Burst " + (bs * 1000 / Dirs).ToString("F2") + " us per height ("
                        + (ms / bs).ToString("F1") + "x); " + bits + " of " + Dirs + " differ in any bit, " + far + " by over 1e-6 m, most " + most.ToString("G3") + " m");
                    Check(mm == 0, body.bodyName + ": Burst heights within 1 mm of managed (" + mm + " further)");
                    yield return null;
                }
            _done = true;
        }

        private static (string, ShellKernel.Eval)[] Variants() =>
            new (string, ShellKernel.Eval)[] { ("Default", ShellKernel.EvalDefault), ("Deterministic", ShellKernel.EvalDeterministic), ("Strict", ShellKernel.EvalStrict) };

        // milliseconds for every block through the function pointer, or through the managed body when null
        private static double Time(FunctionPointer<ShellKernel.Eval>? fp, double[] X, double[] Y, double[] Z, double[] D, float[] fa, float[] fb, int blocks, int per, ShellParams prm)
        {
            ShellParams* pp = &prm;
            fixed (double* px = X, py = Y, pz = Z, pd = D) fixed (float* pa = fa, pb = fb)
            {
                var w = Stopwatch.StartNew();
                if (fp.HasValue)
                {
                    var f = fp.Value;
                    for (int k = 0; k < blocks; k++) f.Invoke(px + k * per, py + k * per, pz + k * per, pd + k * per, per, pa, pb, pp);
                }
                else for (int k = 0; k < blocks; k++) ShellKernel.Body(px + k * per, py + k * per, pz + k * per, pd + k * per, per, pa, pb, pp);
                return w.Elapsed.TotalMilliseconds;
            }
        }

        private static string Differ(double[] want, double[] got)
        {
            int bits = 0; double most = 0;
            for (int i = 0; i < want.Length; i++)
                if (BitConverter.DoubleToInt64Bits(want[i]) != BitConverter.DoubleToInt64Bits(got[i])) { bits++; most = Math.Max(most, Math.Abs(want[i] - got[i])); }
            return bits + " of " + want.Length + " differ in any bit, by at most " + most.ToString("G3") + " m";
        }
    }
}
