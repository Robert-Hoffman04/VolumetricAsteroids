using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Mathematics;
using UnityEngine;
using VolumetricAsteroids.Core;

[assembly: KSPAssembly("VolumetricAsteroidsBurst", 0, 5)]
[assembly: KSPAssemblyDependency("KSPBurst", 1, 7)]

namespace VolumetricAsteroids.Burst
{
    /// <summary>What the shell kernel needs of the operation: its placement and its direction map.</summary>
    public struct ShellParams
    {
        public double Ox, Oy, Oz, InvScale, Rxx, Rxy, Rxz, Ryx, Ryy, Ryz, Rzx, Rzy, Rzz, Offset, Centre;
        public int N;
    }

    /// <summary>
    /// ShellOperation.Evaluate (Placement.ToLocal, then DirectionMap.At) per sample. Burst's own atan differs from Mono's in the
    /// last bit at some samples, which nothing downstream can tell apart.
    /// </summary>
    [BurstCompile]
    public static unsafe class ShellBurst
    {
        public delegate void Eval(double* x, double* y, double* z, double* result, int count, float* a, float* b, ShellParams* p);
        public delegate int ProbeFn();

        // Layout under Burst, 0 when run as managed code. KSPBurst puts back the last built library when its compiler fails,
        // and that one's code reads the data as an older build laid it out: then this gives an older number and the
        // kernels stay managed. Raise Version whenever the kernels' data changes; the sizes catch a forgotten raise.
        public const int Version = 4;
        public static int Layout => Version * 1000000 + sizeof(OpData) * 1000 + sizeof(NoiseData) * 10 + sizeof(ShellParams) % 10;
        [BurstCompile]
        public static int Probe() { int v = Layout; Discard(ref v); return v; }
        [BurstDiscard] private static void Discard(ref int v) { v = 0; }

        private const double K = 4 / 3.141592653589793; // 4 / Math.PI

        [BurstCompile]
        public static void Evaluate(double* x, double* y, double* z, double* result, int count, float* a, float* b, ShellParams* prm)
        {
            ShellParams P = *prm;
            int n = P.N, m = n + 3, fs = m * m;
            for (int i = 0; i < count; i++)
            {
                double qx = (x[i] - P.Ox) * P.InvScale, qy = (y[i] - P.Oy) * P.InvScale, qz = (z[i] - P.Oz) * P.InvScale;
                double px = qx * P.Rxx + qy * P.Rxy + qz * P.Rxz, py = qx * P.Ryx + qy * P.Ryy + qz * P.Ryz, pz = qx * P.Rzx + qy * P.Rzy + qz * P.Rzz;
                double r = math.sqrt(px * px + py * py + pz * pz);
                if (!(r > 0)) { result[i] = P.Centre; continue; }
                double inv = 1 / r, ux = px * inv, uy = py * inv, uz = pz * inv;
                double ax = math.abs(ux), ay = math.abs(uy), az = math.abs(uz), mm, u, v;
                int f;
                if (ax >= ay && ax >= az) { f = ux >= 0 ? 0 : 1; mm = ax; u = uy; v = uz; }
                else if (ay >= az) { f = uy >= 0 ? 2 : 3; mm = ay; u = uz; v = ux; }
                else { f = uz >= 0 ? 4 : 5; mm = az; u = ux; v = uy; }
                double fu = (math.atan(u / mm) * K + 1) * 0.5 * n, fv = (math.atan(v / mm) * K + 1) * 0.5 * n;
                int ii = math.min(n - 1, math.max(0, (int)fu)), jj = math.min(n - 1, math.max(0, (int)fv));
                double tu = math.min(1.0, math.max(0.0, fu - ii)), tv = math.min(1.0, math.max(0.0, fv - jj));
                int q = f * fs + jj * m + ii;
                // uniform cubic B-spline, as DirectionMap.At
                double su = 1 - tu, sv = 1 - tv;
                double4 wu = new double4(su * su * su, 4 - 6 * tu * tu + 3 * tu * tu * tu, 4 - 6 * su * su + 3 * su * su * su, tu * tu * tu) / 6;
                double4 wv = new double4(sv * sv * sv, 4 - 6 * tv * tv + 3 * tv * tv * tv, 4 - 6 * sv * sv + 3 * sv * sv * sv, tv * tv * tv) / 6;
                double c = P.Offset, fl = P.Offset;
                for (int row = 0; row < 4; row++)
                {
                    int p = q + row * m;
                    c += wv[row] * math.dot(wu, new double4(a[p], a[p + 1], a[p + 2], a[p + 3]));
                    fl += wv[row] * math.dot(wu, new double4(b[p], b[p + 1], b[p + 2], b[p + 3]));
                }
                result[i] = math.min(c - r, r - math.min(fl, c));
            }
        }
    }

    /// <summary>The shell kernel behind <see cref="IShellKernel"/>: each map's faces copied once to unmanaged memory.</summary>
    public sealed unsafe class BurstShellKernel : IShellKernel
    {
        private readonly ShellBurst.Eval _fn; // FunctionPointer.Invoke makes a new delegate on every read: kept once
        private readonly ConditionalWeakTable<DirectionMap, Faces> _faces = new ConditionalWeakTable<DirectionMap, Faces>();

        public BurstShellKernel(FunctionPointer<ShellBurst.Eval> fn) { _fn = fn.Invoke; }

        private sealed class Faces
        {
            public readonly IntPtr A, B;
            public Faces(DirectionMap map)
            {
                int fs = (map.N + 3) * (map.N + 3);
                A = Marshal.AllocHGlobal(6 * fs * sizeof(float));
                B = Marshal.AllocHGlobal(6 * fs * sizeof(float));
                for (int f = 0; f < 6; f++)
                {
                    Marshal.Copy(map.FacesA[f], 0, A + f * fs * sizeof(float), fs);
                    Marshal.Copy(map.FacesB[f], 0, B + f * fs * sizeof(float), fs);
                }
            }
            ~Faces() { Marshal.FreeHGlobal(A); Marshal.FreeHGlobal(B); }
        }

        public void Evaluate(DirectionMap map, Placement place, double centre, double[] x, double[] y, double[] z, int count, double[] result)
        {
            Faces faces = _faces.GetValue(map, m => new Faces(m));
            var prm = new ShellParams
            {
                Ox = place.Offset.X, Oy = place.Offset.Y, Oz = place.Offset.Z, InvScale = 1 / place.Scale,
                Rxx = place.RowX.X, Rxy = place.RowX.Y, Rxz = place.RowX.Z, Ryx = place.RowY.X, Ryy = place.RowY.Y, Ryz = place.RowY.Z,
                Rzx = place.RowZ.X, Rzy = place.RowZ.Y, Rzz = place.RowZ.Z, Offset = map.Offset, Centre = centre, N = map.N,
            };
            fixed (double* px = x, py = y, pz = z, pr = result)
                _fn(px, py, pz, pr, count, (float*)faces.A, (float*)faces.B, &prm);
            GC.KeepAlive(faces);
        }
    }

    /// <summary>Installs the kernels once KSPBurst has loaded its compiled library, if they really run as Burst code.</summary>
    [KSPAddon(KSPAddon.Startup.MainMenu, true)]
    public sealed unsafe class BurstKernels : MonoBehaviour
    {
        private void Start()
        {
            try
            {
                int probe = BurstCompiler.CompileFunctionPointer<ShellBurst.ProbeFn>(ShellBurst.Probe).Invoke();
                if (probe != ShellBurst.Layout) { Debug.Log("[VolumetricAsteroids] Burst kernels not compiled (" + probe + "); using managed code"); return; }
                Kernels.Shell = new BurstShellKernel(BurstCompiler.CompileFunctionPointer<ShellBurst.Eval>(ShellBurst.Evaluate));
                Kernels.Pqs = new BurstPqsCompiler(BurstCompiler.CompileFunctionPointer<PqsBurst.HeightFn>(PqsBurst.Height));
                Debug.Log("[VolumetricAsteroids] Burst kernels on: shell, terrain heights");
            }
            catch (Exception e) { Debug.Log("[VolumetricAsteroids] Burst kernels unavailable (" + e.GetType().Name + ": " + e.Message + "); using managed code"); }
        }
    }
}
