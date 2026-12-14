using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Mathematics;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroids.Burst
{
    public unsafe struct NoiseData
    {
        public int Kind, Quality, OctaveCount, Seed;
        public double Octaves, Persistence, Frequency, Lacunarity, Displacement;
        public int Distance;
        public int* Perm;
        public double* Vectors, Weights;
    }

    public unsafe struct OpData
    {
        public int Kind, Absolute, MapWidth, MapHeight, MapChannels, MapKopernicus;
        public double Deformity, Offset;
        public float* Map;
        public float* Curve;
        public float* Curve2;
        public NoiseData Noise, Noise2, Noise3;
        public fixed double Num[16];
        public int Flags;
        public NoiseData* Noises;
        public double* Table;
    }

    public unsafe struct StackData
    {
        public double Radius;
        public int MapCoords, Count;
        public OpData* Ops;
    }

    /// <summary>
    /// PqsStack.Height for the mods with a plan (PqsStackPlan): the same arithmetic in the same order as the managed mods and
    /// noises. Burst's own asin may differ from Mono's in the last bit.
    /// </summary>
    [BurstCompile]
    public static unsafe class PqsBurst
    {
        public delegate double HeightFn(StackData* s, double x, double y, double z);

        private const double PI = 3.14159265358979323846;

        [BurstCompile]
        public static double Height(StackData* s, double x, double y, double z)
        {
            // PqsStack.Start: Vector3d.normalized, each component over the length
            double l = math.sqrt(x * x + y * y + z * z);
            double dx = x, dy = y, dz = z;
            if (l > 0.0) { dx = x / l; dy = y / l; dz = z / l; }
            double h = s->Radius, u = 0, v = 0;
            if (s->MapCoords != 0)
            {
                // PqsStack.MapCoords
                double lat = math.asin(dy);
                if (math.isnan(lat)) lat = PI / 2.0;
                double m = math.sqrt(dx * dx + dz * dz), nx = 0, ny = 0, nz = 0;
                if (m > 0.0) { nx = dx / m; ny = 0.0 / m; nz = dz / m; }
                double nm = math.sqrt(nx * nx + ny * ny + nz * nz), lon;
                if (nm > 0.0) lon = !(nz < 0.0) ? math.asin(nx / nm) : PI - math.asin(nx / nm);
                else lon = 0.0;
                v = lat / PI + 0.5;
                u = lon / PI * 0.5;
            }
            for (int i = 0; i < s->Count; i++)
            {
                OpData* op = s->Ops + i;
                switch (op->Kind)
                {
                    case 1: h += op->Offset + op->Deformity * (double)MapSample(op, u, v); break;
                    case 2:
                        {
                            double n = Simplex(&op->Noise, dx, dy, dz);
                            if (op->Absolute != 0) h += (n + 1.0) * 0.5 * op->Deformity; else h += n * op->Deformity;
                            break;
                        }
                    case 3: h += Noise(&op->Noise, dx, dy, dz) * op->Deformity; break;
                    case 4: h += Voronoi(&op->Noise, dx, dy, dz) * op->Deformity; break;
                    case 5: h += op->Offset; break;
                    case 6: if (h < op->Offset) h = op->Offset; break;
                    case 7:
                        {
                            // PqsHeightNoiseVertHeight
                            double r = (h - op->Num[3]) / op->Num[4];
                            if (!(r >= op->Num[0]) || !(r <= op->Num[1])) break;
                            r = (r - op->Num[0]) * op->Num[2];
                            double n = Noise(&op->Noise, dx, dy, dz);
                            if (n < -1.0) n = -1.0;
                            if (n > 1.0) n = 1.0;
                            h += (n + 1.0) * 0.5 * op->Deformity * r;
                            break;
                        }
                    case 8:
                        {
                            // PqsHeightCurve2
                            float t = CurveTime(h - op->Num[3], op->Num[0], op->Num[1], op->Num[2]);
                            double sv = (Simplex(&op->Noise3, dx, dy, dz) + 1.0) * 0.5 * (double)Curve(op->Curve, t);
                            if (sv == 0.0) break;
                            double r = Noise(&op->Noise, dx, dy, dz) - Noise(&op->Noise2, dx, dy, dz);
                            if (r < -1.0) r = -1.0;
                            if (r > 1.0) r = 1.0;
                            h += (r + 1.0) * 0.5 * op->Deformity * sv;
                            break;
                        }
                    case 9:
                        {
                            // PqsRidgedAltitudeCurve
                            float t = CurveTime(h - op->Num[3], op->Num[0], op->Num[1], op->Num[2]);
                            double sv = (Simplex(&op->Noise3, dx, dy, dz) + 1.0) * 0.5;
                            if (sv == 0.0) break;
                            double r = math.max(op->Num[4], Noise(&op->Noise, dx, dy, dz)) * math.max(sv, 0.0);
                            if (r < -1.0) r = -1.0;
                            if (r > 1.0) r = 1.0;
                            h += r * op->Deformity * (double)Curve(op->Curve, t);
                            break;
                        }
                    case 10:
                        {
                            // PqsSimplexHeightMap
                            double m = MapSample(op, u, v);
                            if (!(m >= op->Num[0]) || !(m <= op->Num[1])) break;
                            m = (m - op->Num[0]) * op->Num[2];
                            h += (Simplex(&op->Noise, dx, dy, dz) + 1.0) * 0.5 * op->Deformity * m;
                            break;
                        }
                    case 11:
                        {
                            // PqsFlattenArea
                            double a = math.acos(dx * op->Num[0] + dy * op->Num[1] + dz * op->Num[2]);
                            if (!(a < op->Num[5])) break;
                            if (!(a < op->Num[4])) break;
                            if (a < op->Num[3]) { h = op->Num[7]; break; }
                            double t = (a - op->Num[3]) / op->Num[6];
                            double t2 = t * t, t3 = t2 * t;
                            h = op->Num[7] * (2.0 * t3 - 3.0 * t2 + 1.0) + op->Num[8] * (t3 - 2.0 * t2 + t) + h * (-2.0 * t3 + 3.0 * t2) + op->Num[9] * (t3 - t2);
                            break;
                        }
                    case 12:
                        {
                            // PqsVoronoiCraters
                            float vorH = (float)Voronoi(&op->Noise, dx, dy, dz);
                            float spxH = (float)Simplex(&op->Noise3, dx, dy, dz);
                            float jtt = spxH * (float)op->Num[0] * Curve(op->Curve2, vorH);
                            float r = vorH + jtt;
                            float hc = Curve(op->Curve, r);
                            h += ((double)hc + (double)((float)op->Num[1] * jtt * hc)) * op->Deformity;
                            break;
                        }
                    case 13: h = MapDecal(op, h, dx, dy, dz); break;
                    case 14: h += VertexPlanet(op, dx, dy, dz); break;
                    case 15: h = LandControl(op, h, u, v, dx, dy, dz); break;
                }
            }
            return h;
        }

        // the curve mods' time: h <= start 0, h >= end 1, else (h - start) * hDeltaR in single precision
        private static float CurveTime(double h, double start, double end, double hDeltaR)
        {
            if (h <= start) return 0f;
            if (h >= end) return 1f;
            return (float)((h - start) * hDeltaR);
        }

        // ---- PqsCurve.Evaluate: c[0] keys, then times, values, in tangents, out tangents ----

        private static float Curve(float* c, float t)
        {
            int n = (int)c[0];
            float* T = c + 1, V = c + 1 + n, In = c + 1 + 2 * n, Out = c + 1 + 3 * n;
            if (n == 0) return 0f;
            if (n == 1 || t <= T[0]) return V[0];
            if (t >= T[n - 1]) return V[n - 1];
            int i = 0;
            while (i < n - 2 && t >= T[i + 1]) i++;
            float t0 = T[i], t1 = T[i + 1];
            float m0 = Out[i], m1 = In[i + 1];
            if (math.isinf(m0) || math.isinf(m1)) return V[i];
            float ddx = t1 - t0;
            if (ddx < 0.0001f) ddx = 0.0001f;
            float dy = V[i + 1] - V[i];
            float length = 1f / (ddx * ddx);
            float d1 = m0 * ddx, d2 = m1 * ddx;
            float c0 = (d1 + d2 - dy - dy) * length / ddx;
            float c1 = (dy + dy + dy - d1 - d1 - d2) * length;
            float c2 = m0, c3 = V[i];
            float x = t - t0;
            return x * (x * (x * c0 + c1) + c2) + c3;
        }

        // ---- PqsVoronoi ----

        private static int IntValue(int x, int y, int z, int seed)
        {
            int n = (1619 * x + 31337 * y + 6971 * z + 1013 * seed) & 0x7FFFFFFF;
            n = (n >> 13) ^ n;
            return (n * (n * n * 60493 + 19990303) + 1376312589) & 0x7FFFFFFF;
        }
        private static double ValueNoise(int x, int y, int z, int seed) => 1.0 - (double)IntValue(x, y, z, seed) / 1073741824.0;
        private static double Gap(int k, double x) { double g = math.max(0.0, math.max(k - 1 - x, x - (k + 1))); return g * g; }

        private static double Voronoi(NoiseData* nd, double x, double y, double z)
        {
            const double Sqrt3 = 1.7320508075688772;
            int seed = nd->Seed;
            x *= nd->Frequency; y *= nd->Frequency; z *= nd->Frequency;
            int xi = !(x > 0.0) ? (int)x - 1 : (int)x, yi = !(y > 0.0) ? (int)y - 1 : (int)y, zi = !(z > 0.0) ? (int)z - 1 : (int)z;
            double best = 2147483647.0, cx = 0, cy = 0, cz = 0;
            double probe;
            {
                double ex = (double)xi + ValueNoise(xi, yi, zi, seed) - x, ey = (double)yi + ValueNoise(xi, yi, zi, seed + 1) - y, ez = (double)zi + ValueNoise(xi, yi, zi, seed + 2) - z;
                probe = (ex * ex + ey * ey + ez * ez) * (1 + 1e-9) + 1e-12;
            }
            for (int i = zi - 2; i <= zi + 2; i++)
            {
                double lz = Gap(i, z); if (lz > probe) continue;
                for (int j = yi - 2; j <= yi + 2; j++)
                {
                    double ly = lz + Gap(j, y); if (ly > probe) continue;
                    for (int k = xi - 2; k <= xi + 2; k++)
                    {
                        if (ly + Gap(k, x) > probe) continue;
                        double px = (double)k + ValueNoise(k, j, i, seed);
                        double py = (double)j + ValueNoise(k, j, i, seed + 1);
                        double pz = (double)i + ValueNoise(k, j, i, seed + 2);
                        double ex = px - x, ey = py - y, ez = pz - z;
                        double d = ex * ex + ey * ey + ez * ez;
                        if (!(d < best)) continue;
                        best = d; cx = px; cy = py; cz = pz;
                    }
                }
            }
            double v;
            if (nd->Distance != 0)
            {
                double ex = cx - x, ey = cy - y, ez = cz - z;
                v = math.sqrt(ex * ex + ey * ey + ez * ez) * Sqrt3 - 1.0;
            }
            else v = 0.0;
            int x2 = !(cx > 0.0) ? (int)cx - 1 : (int)cx, y2 = !(cy > 0.0) ? (int)cy - 1 : (int)cy, z2 = !(cz > 0.0) ? (int)cz - 1 : (int)cz;
            return v + nd->Displacement * ValueNoise(x2, y2, z2, 0);
        }

        // ---- PqsMapDecal (and Tangent) ----

        private static float DecalSmooth(float u, float v, float edge, float oneMinus, float reciprocal)
        {
            float su = u < edge ? u * reciprocal : u > oneMinus ? (1f - u) * reciprocal : 1f;
            float sv = v < edge ? v * reciprocal : v > oneMinus ? (1f - v) * reciprocal : 1f;
            return math.min(su, sv);
        }

        private static double MapDecal(OpData* op, double h, double dx, double dy, double dz)
        {
            double cosA = dx * op->Num[4] + dy * op->Num[5] + dz * op->Num[6];
            if (math.acos(cosA) > op->Num[7]) return h;
            float qx = (float)op->Num[0], qy = (float)op->Num[1], qz = (float)op->Num[2], qw = (float)op->Num[3];
            float px = (float)dx, py = (float)dy, pz = (float)dz;
            float n1 = qx * 2f, n2 = qy * 2f, n3 = qz * 2f;
            float n4 = qx * n1, n5 = qy * n2, n6 = qz * n3, n7 = qx * n2, n8 = qx * n3, n9 = qy * n3, n10 = qw * n1, n11 = qw * n2, n12 = qw * n3;
            float rx = (1f - (n5 + n6)) * px + (n7 - n12) * py + (n8 + n11) * pz;
            float rz = (n8 - n11) * px + (n9 + n10) * py + (1f - (n4 + n5)) * pz;
            double sphereR = op->Num[8], radius = op->Num[9];
            float u = (float)(((double)rx * sphereR / radius + 1.0) * 0.5);
            float v = (float)(((double)rz * sphereR / radius + 1.0) * 0.5);
            if (u < 0f || u > 1f || v < 0f || v > 1f) return h;
            float ha = MapSampleF(op, u, v, 0), alpha = MapSampleF(op, u, v, 1);
            float sf = DecalSmooth(u, v, (float)op->Num[11], (float)op->Num[12], (float)op->Num[13]);
            int flags = op->Flags;
            bool tangent = (flags & 1) != 0, cullBlack = (flags & 2) != 0, absolute = (flags & 8) != 0;
            if ((flags & 4) != 0) sf *= alpha;
            double num = 0;
            if (tangent)
            {
                num = op->Deformity * (double)ha / cosA;
                if (absolute) num += sphereR + op->Num[10];
            }
            if (!(sf > 0f)) return h;
            if (cullBlack && !(ha > 0f)) return h;
            double target = tangent ? num : absolute ? sphereR + op->Num[10] + op->Deformity * (double)ha : h + op->Deformity * (double)ha;
            return target * (double)sf + h * (1.0 - (double)sf);
        }

        // ---- PqsVertexPlanet ----

        private static double SimplexP(NoiseData* n, double x, double y, double z, double persistence)
        {
            double total = 0.0, amplitude = 1.0, f = n->Frequency, maxAmplitude = 0.0;
            for (double itr = 0.0; itr < n->Octaves; itr += 1.0)
            {
                total += SimplexSingle(n->Perm, x * f, y * f, z * f) * amplitude;
                f *= 2.0;
                maxAmplitude += amplitude;
                amplitude *= persistence;
            }
            return total / maxAmplitude;
        }

        private static double L(double v2, double v1, double dt) => v1 * dt + v2 * (1.0 - dt);

        private static double VertexPlanet(OpData* op, double dx, double dy, double dz)
        {
            double* n = op->Num;
            NoiseData* continental = op->Noises, ruggedness = op->Noises + 1, smoothing = op->Noises + 2, sharpnessMap = op->Noises + 3;
            double cDef = 1.0;
            double c2h = (Simplex(smoothing, dx, dy, dz) + 1.0) * 0.5;
            double pers = n[0] - n[1] * c2h;
            double ch = (SimplexP(continental, dx, dy, dz, pers) + 1.0) * 0.5;
            double sv = (Noise(&op->Noise, dx, dy, dz) + 1.0) * 0.5;
            sv *= L(n[2], n[2] * n[3], (c2h + sv) * 0.5);
            double smv = (Simplex(sharpnessMap, dx, dy, dz) + 1.0) * 0.5;
            smv = smv < n[4] ? n[4] : smv > n[5] ? n[5] : smv;
            smv = (smv - n[4]) / (n[5] - n[4]) * n[6];
            sv += L(0.0, sv, smv);
            ch += sv;
            cDef += n[2] * n[6];
            ch /= cDef;
            double oceanLevel = n[7];
            double delta = (ch - oceanLevel) / (1.0 - oceanLevel);
            double vh;
            if (ch < oceanLevel) vh = (op->Flags & 1) != 0 ? 0.0 - n[8] : delta * n[9] - n[8];
            else
            {
                double rp = n[10] * delta;
                double rh = (SimplexP(ruggedness, dx, dy, dz, rp) + 1.0) * 0.5 * delta * delta;
                ch = delta * n[11] + rh * n[12];
                ch /= n[11] + n[12];
                double t2 = ch * ch, t3 = t2 * ch;
                ch = 0.0 * (2.0 * t3 - 3.0 * t2 + 1.0) + n[13] * (t3 - 2.0 * t2 + ch) + 1.0 * (-2.0 * t3 + 3.0 * t2) + n[14] * (t3 - t2);
                vh = ch;
            }
            return Round5(vh) * op->Deformity;
        }

        // Math.Round(value, 5): scaled, rounded half to even, scaled back
        private static double Round5(double value)
        {
            if (!(math.abs(value) < 1e16)) return value;
            double x = value * 100000.0;
            double r = math.floor(x), f = x - r;
            if (f > 0.5 || (f == 0.5 && math.fmod(r, 2.0) != 0.0)) r += 1.0;
            return r / 100000.0;
        }

        // ---- PqsLandControl ----

        private static double LerpRange(double* r, double p)
        {
            if (!(p <= r[0]))
            {
                if (!(p >= r[3]))
                {
                    if (p < r[1]) return (p - r[0]) * r[4];
                    if (p <= r[2]) return 1.0;
                    if (p < r[3]) return 1.0 - (p - r[2]) * r[5];
                    return 0.0;
                }
            }
            return 0.0;
        }

        private const int Stride = 28;

        private static double LandControl(OpData* op, double h, double u, double v, double dx, double dy, double dz)
        {
            double* n = op->Num;
            double sphereR = n[0];
            int count = (int)n[5];
            bool wrap = (op->Flags & 2) != 0;
            double vHeight = (op->Flags & 1) != 0 ? (double)MapSample(op, u, v) : (h - sphereR) / n[1];
            vHeight += n[2] * Simplex(&op->Noise, dx, dy, dz);
            if (vHeight > 1.0) vHeight = 1.0;
            double vLat = v + n[3] * Simplex(&op->Noise2, dx, dy, dz);
            if (vLat > 1.0) vLat = 1.0; else if (vLat < 0.0) vLat = 0.0;
            double sx = wrap && u < 0.0 ? u + 1.0 : u;
            double vLon = sx + n[4] * Simplex(&op->Noise3, dx, dy, dz);
            if (vLon > 1.0) vLon = 1.0; else if (vLon < 0.0) vLon = 0.0;
            // HeightOnly: nothing to do unless a class that changes the real height is there
            bool any = false;
            for (int i = 0; i < count && !any; i++)
            {
                double* c = op->Table + i * Stride;
                if (c[26] == 0.0 && c[27] == 0.0) continue;
                double alt = LerpRange(c, vHeight);
                if (alt == 0.0) continue;
                double lat = LerpRange(c + 6, vLat);
                if (c[24] != 0.0) lat = math.max(LerpRange(c + 12, vLat), lat);
                double delta = alt * lat * LerpRange(c + 18, vLon);
                if (delta == 0.0) continue;
                double dt = c[25];
                if (delta * ((Simplex(op->Noises + i, dx, dy, dz) + 1.0) * 0.5) * dt + delta * (1.0 - dt) == 0.0) continue;
                any = true;
            }
            if (!any) return h;
            double* w = stackalloc double[64];
            double total = 0.0;
            for (int i = 0; i < count; i++)
            {
                double* c = op->Table + i * Stride;
                double alt = LerpRange(c, vHeight);
                double lat = LerpRange(c + 6, vLat);
                if (c[24] != 0.0) lat = math.max(LerpRange(c + 12, vLat), lat);
                double lon = LerpRange(c + 18, vLon);
                double delta = alt * lat * lon;
                double dt = c[25];
                delta = delta * ((Simplex(op->Noises + i, dx, dy, dz) + 1.0) * 0.5) * dt + delta * (1.0 - dt);
                w[i] = delta;
                if (delta != 0.0) total += delta;
            }
            for (int i = 0; i < count; i++)
            {
                if (w[i] == 0.0) continue;
                double* c = op->Table + i * Stride;
                double delta = w[i] / total;
                if (delta > 0.0)
                {
                    if (c[26] != 0.0 && h - sphereR < c[26]) h = sphereR + delta * c[26];
                    h += delta * c[27];
                }
            }
            return h;
        }

        // ---- PqsMap.SampleF: MapSO's single-precision coordinates, any channel ----

        private static float PxC(OpData* op, int x, int y, int c)
        {
            int w = op->MapWidth, i = x + y * w;
            if (i < 0) i = 0; else if (i >= w * op->MapHeight) i = w * op->MapHeight - 1;
            return op->Map[i * op->MapChannels + c];
        }

        private static float MapSampleF(OpData* op, float x, float y, int c)
        {
            int w = op->MapWidth, hgt = op->MapHeight, minX, maxX, minY, maxY;
            float midX, midY;
            x = math.abs(x - (float)math.floor((double)x));
            float cx = x * (float)w;
            minX = (int)math.floor((double)cx); maxX = (int)math.ceil((double)cx); midX = cx - (float)minX;
            if (maxX == w) maxX = 0;
            if (op->MapKopernicus != 0)
            {
                y = y < 0f ? 0f : y > 0.99999f ? 0.99999f : y;
                float cy = y * (float)hgt;
                minY = (int)math.floor((double)cy); maxY = (int)math.ceil((double)cy); midY = cy - (float)minY;
                if (maxY >= hgt) maxY = hgt - 1;
            }
            else
            {
                y = math.abs(y - (float)math.floor((double)y));
                float cy = y * (float)hgt;
                minY = (int)math.floor((double)cy); maxY = (int)math.ceil((double)cy); midY = cy - (float)minY;
                if (maxY == hgt) maxY = 0;
            }
            return LerpF(LerpF(PxC(op, minX, minY, c), PxC(op, maxX, minY, c), midX), LerpF(PxC(op, minX, maxY, c), PxC(op, maxX, maxY, c), midX), midY);
        }

        // ---- PqsMap.Sample, channel 0 ----

        private static float Clamp01(float t) => t < 0f ? 0f : t > 1f ? 1f : t;
        private static float LerpF(float a, float b, float t) => a + (b - a) * Clamp01(t);

        private static float Px(OpData* op, int x, int y)
        {
            int w = op->MapWidth, i = x + y * w;
            if (i < 0) i = 0; else if (i >= w * op->MapHeight) i = w * op->MapHeight - 1;
            return op->Map[i * op->MapChannels];
        }

        private static float MapSample(OpData* op, double x, double y)
        {
            int w = op->MapWidth, hgt = op->MapHeight, minX, maxX, minY, maxY;
            float midX, midY;
            if (op->MapKopernicus != 0)
            {
                x = math.abs(x - math.floor(x));
                double kx = x * w;
                minX = (int)math.floor(kx); maxX = (int)math.ceil(kx); midX = (float)kx - minX;
                if (maxX == w) maxX = 0;
                y = math.min(math.max(y, 0.0), 0.99999);
                double ky = y * hgt;
                minY = (int)math.floor(ky); maxY = (int)math.ceil(ky); midY = (float)ky - minY;
                if (maxY >= hgt) maxY = hgt - 1;
            }
            else
            {
                x = math.abs(x - math.floor(x));
                y = math.abs(y - math.floor(y));
                double cx = x * (double)w;
                minX = (int)math.floor(cx); maxX = (int)math.ceil(cx); midX = (float)(cx - (double)minX);
                if (maxX == w) maxX = 0;
                double cy = y * (double)hgt;
                minY = (int)math.floor(cy); maxY = (int)math.ceil(cy); midY = (float)(cy - (double)minY);
                if (maxY == hgt) maxY = 0;
            }
            return LerpF(LerpF(Px(op, minX, minY), Px(op, maxX, minY), midX), LerpF(Px(op, minX, maxY), Px(op, maxX, maxY), midX), midY);
        }

        // ---- PqsSimplex ----

        private static int FastFloor(double x) => !(x > 0.0) ? (int)x - 1 : (int)x;

        private static double GradDot(int g, double x, double y, double z)
        {
            double a, b, c;
            switch (g)
            {
                case 0: a = 1; b = 1; c = 0; break;
                case 1: a = -1; b = 1; c = 0; break;
                case 2: a = 1; b = -1; c = 0; break;
                case 3: a = -1; b = -1; c = 0; break;
                case 4: a = 1; b = 0; c = 1; break;
                case 5: a = -1; b = 0; c = 1; break;
                case 6: a = 1; b = 0; c = -1; break;
                case 7: a = -1; b = 0; c = -1; break;
                case 8: a = 0; b = 1; c = 1; break;
                case 9: a = 0; b = -1; c = 1; break;
                case 10: a = 0; b = 1; c = -1; break;
                default: a = 0; b = -1; c = -1; break;
            }
            return a * x + b * y + c * z;
        }

        private static double SimplexSingle(int* p, double xin, double yin, double zin)
        {
            const double F3 = 1.0 / 3.0, G3 = 1.0 / 6.0;
            double s = (xin + yin + zin) * F3;
            int i = FastFloor(xin + s), j = FastFloor(yin + s), k = FastFloor(zin + s);
            double t = (double)(i + j + k) * G3;
            double x0 = xin - ((double)i - t), y0 = yin - ((double)j - t), z0 = zin - ((double)k - t);
            int i1, j1, k1, i2, j2, k2;
            if (x0 >= y0)
            {
                if (y0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
                else if (x0 >= z0) { i1 = 1; j1 = 0; k1 = 0; i2 = 1; j2 = 0; k2 = 1; }
                else { i1 = 0; j1 = 0; k1 = 1; i2 = 1; j2 = 0; k2 = 1; }
            }
            else if (y0 < z0) { i1 = 0; j1 = 0; k1 = 1; i2 = 0; j2 = 1; k2 = 1; }
            else if (x0 < z0) { i1 = 0; j1 = 1; k1 = 0; i2 = 0; j2 = 1; k2 = 1; }
            else { i1 = 0; j1 = 1; k1 = 0; i2 = 1; j2 = 1; k2 = 0; }
            double x1 = x0 - (double)i1 + G3, y1 = y0 - (double)j1 + G3, z1 = z0 - (double)k1 + G3;
            double x2 = x0 - (double)i2 + 2.0 * G3, y2 = y0 - (double)j2 + 2.0 * G3, z2 = z0 - (double)k2 + 2.0 * G3;
            double x3 = x0 - 1.0 + 3.0 * G3, y3 = y0 - 1.0 + 3.0 * G3, z3 = z0 - 1.0 + 3.0 * G3;
            int ii = i & 0xFF, jj = j & 0xFF, kk = k & 0xFF;
            int gi0 = p[ii + p[jj + p[kk]]] % 12;
            int gi1 = p[ii + i1 + p[jj + j1 + p[kk + k1]]] % 12;
            int gi2 = p[ii + i2 + p[jj + j2 + p[kk + k2]]] % 12;
            int gi3 = p[ii + 1 + p[jj + 1 + p[kk + 1]]] % 12;
            double n0, n1, n2, n3;
            double t0 = 0.6 - x0 * x0 - y0 * y0 - z0 * z0;
            if (t0 < 0.0) n0 = 0.0; else { t0 *= t0; n0 = t0 * t0 * GradDot(gi0, x0, y0, z0); }
            double t1 = 0.6 - x1 * x1 - y1 * y1 - z1 * z1;
            if (t1 < 0.0) n1 = 0.0; else { t1 *= t1; n1 = t1 * t1 * GradDot(gi1, x1, y1, z1); }
            double t2 = 0.6 - x2 * x2 - y2 * y2 - z2 * z2;
            if (t2 < 0.0) n2 = 0.0; else { t2 *= t2; n2 = t2 * t2 * GradDot(gi2, x2, y2, z2); }
            double t3 = 0.6 - x3 * x3 - y3 * y3 - z3 * z3;
            if (t3 < 0.0) n3 = 0.0; else { t3 *= t3; n3 = t3 * t3 * GradDot(gi3, x3, y3, z3); }
            return 32.0 * (n0 + n1 + n2 + n3);
        }

        private static double Simplex(NoiseData* n, double x, double y, double z)
        {
            double total = 0.0, amplitude = 1.0, f = n->Frequency, maxAmplitude = 0.0;
            for (double itr = 0.0; itr < n->Octaves; itr += 1.0)
            {
                total += SimplexSingle(n->Perm, x * f, y * f, z * f) * amplitude;
                f *= 2.0;
                maxAmplitude += amplitude;
                amplitude *= n->Persistence;
            }
            return total / maxAmplitude;
        }

        // ---- PqsGradientNoise and its generators ----

        private static double Lerp(double n0, double n1, double a) => (1.0 - a) * n0 + a * n1;
        private static double S3(double a) => a * a * (3.0 - 2.0 * a);
        private static double S5(double a) { double a3 = a * a * a, a4 = a3 * a, a5 = a4 * a; return 6.0 * a5 - 15.0 * a4 + 10.0 * a3; }

        private static double G(double* vec, double fx, double fy, double fz, int ix, int iy, int iz, long seed)
        {
            long n = ((long)(1619 * ix + 31337 * iy + 6971 * iz) + 1013 * seed) & 0xFFFFFFFFL;
            n ^= n >> 8;
            n &= 0xFF;
            double vx = vec[n << 2], vy = vec[(n << 2) + 1], vz = vec[(n << 2) + 2];
            return (vx * (fx - (double)ix) + vy * (fy - (double)iy) + vz * (fz - (double)iz)) * 2.12;
        }

        private static double Coherent(NoiseData* nd, double x, double y, double z, int seed)
        {
            int x0 = !(x > 0.0) ? (int)x - 1 : (int)x, x1 = x0 + 1;
            int y0 = !(y > 0.0) ? (int)y - 1 : (int)y, y1 = y0 + 1;
            int z0 = !(z > 0.0) ? (int)z - 1 : (int)z, z1 = z0 + 1;
            double xs, ys, zs;
            switch (nd->Quality)
            {
                case 0: xs = x - (double)x0; ys = y - (double)y0; zs = z - (double)z0; break;
                case 1: xs = S3(x - (double)x0); ys = S3(y - (double)y0); zs = S3(z - (double)z0); break;
                default: xs = S5(x - (double)x0); ys = S5(y - (double)y0); zs = S5(z - (double)z0); break;
            }
            double* vec = nd->Vectors;
            double n0 = G(vec, x, y, z, x0, y0, z0, seed), n1 = G(vec, x, y, z, x1, y0, z0, seed);
            double ix0 = Lerp(n0, n1, xs);
            n0 = G(vec, x, y, z, x0, y1, z0, seed); n1 = G(vec, x, y, z, x1, y1, z0, seed);
            double ix1 = Lerp(n0, n1, xs);
            double iy0 = Lerp(ix0, ix1, ys);
            n0 = G(vec, x, y, z, x0, y0, z1, seed); n1 = G(vec, x, y, z, x1, y0, z1, seed);
            ix0 = Lerp(n0, n1, xs);
            n0 = G(vec, x, y, z, x0, y1, z1, seed); n1 = G(vec, x, y, z, x1, y1, z1, seed);
            ix1 = Lerp(n0, n1, xs);
            double iy1 = Lerp(ix0, ix1, ys);
            return Lerp(iy0, iy1, zs);
        }

        private static double Noise(NoiseData* nd, double x, double y, double z)
        {
            switch (nd->Kind)
            {
                case 1: return Simplex(nd, x, y, z);
                case 5: return Voronoi(nd, x, y, z);
                case 2:
                    {
                        double v = 0.0, amp = 1.0;
                        x *= nd->Frequency; y *= nd->Frequency; z *= nd->Frequency;
                        for (int i = 0; i < nd->OctaveCount; i++)
                        {
                            long s = (nd->Seed + i) & 0xFFFFFFFFL;
                            v += Coherent(nd, x, y, z, (int)s) * amp;
                            x *= nd->Lacunarity; y *= nd->Lacunarity; z *= nd->Lacunarity;
                            amp *= nd->Persistence;
                        }
                        return v;
                    }
                case 3:
                    {
                        double v = 0.0, amp = 1.0;
                        x *= nd->Frequency; y *= nd->Frequency; z *= nd->Frequency;
                        for (int i = 0; i < nd->OctaveCount; i++)
                        {
                            long s = (nd->Seed + i) & 0xFFFFFFFFL;
                            double n = Coherent(nd, x, y, z, (int)s);
                            n = 2.0 * math.abs(n) - 1.0;
                            v += n * amp;
                            x *= nd->Lacunarity; y *= nd->Lacunarity; z *= nd->Lacunarity;
                            amp *= nd->Persistence;
                        }
                        return v + 0.5;
                    }
                default:
                    {
                        x *= nd->Frequency; y *= nd->Frequency; z *= nd->Frequency;
                        double v = 0.0, weight = 1.0;
                        for (int i = 0; i < nd->OctaveCount; i++)
                        {
                            long s = (nd->Seed + i) & 0x7FFFFFFF;
                            double signal = Coherent(nd, x, y, z, (int)s);
                            signal = math.abs(signal);
                            signal = 1.0 - signal;
                            signal *= signal;
                            signal *= weight;
                            weight = signal * 2.0;
                            if (weight > 1.0) weight = 1.0;
                            if (weight < 0.0) weight = 0.0;
                            v += signal * nd->Weights[i];
                            x *= nd->Lacunarity; y *= nd->Lacunarity; z *= nd->Lacunarity;
                        }
                        return v * 1.25 - 1.0;
                    }
            }
        }
    }

    /// <summary>Copies a plan to unmanaged memory once; the kernel is one function-pointer call per height.</summary>
    public sealed unsafe class BurstPqsCompiler : IPqsKernelCompiler
    {
        // FunctionPointer.Invoke makes a new delegate on every read: kept once
        private readonly PqsBurst.HeightFn _fn;
        public BurstPqsCompiler(FunctionPointer<PqsBurst.HeightFn> fn) { _fn = fn.Invoke; }

        public IPqsHeightKernel Compile(PqsStackPlan plan) => new Kernel(_fn, plan);

        private sealed class Kernel : IPqsHeightKernel
        {
            private readonly PqsBurst.HeightFn _fn;
            private readonly List<IntPtr> _blocks = new List<IntPtr>();
            private readonly StackData* _stack;

            public Kernel(PqsBurst.HeightFn fn, PqsStackPlan plan)
            {
                _fn = fn;
                _stack = (StackData*)Alloc(sizeof(StackData));
                _stack->Radius = plan.Radius; _stack->MapCoords = plan.MapCoords ? 1 : 0; _stack->Count = plan.Ops.Length;
                _stack->Ops = (OpData*)Alloc(sizeof(OpData) * Math.Max(1, plan.Ops.Length));
                for (int i = 0; i < plan.Ops.Length; i++)
                {
                    PqsOpPlan p = plan.Ops[i];
                    OpData* o = _stack->Ops + i;
                    *o = default;
                    o->Kind = (int)p.Kind; o->Absolute = p.Absolute ? 1 : 0; o->Deformity = p.Deformity; o->Offset = p.Offset;
                    if (p.Map != null)
                    {
                        o->Map = (float*)Copy(p.Map); o->MapWidth = p.MapWidth; o->MapHeight = p.MapHeight; o->MapChannels = p.MapChannels;
                        o->MapKopernicus = p.MapKopernicus ? 1 : 0;
                    }
                    Fill(&o->Noise, p.Noise); Fill(&o->Noise2, p.Noise2); Fill(&o->Noise3, p.Noise3);
                    for (int k = 0; k < 16 && k < p.Num.Length; k++) o->Num[k] = p.Num[k];
                    o->Flags = p.Flags;
                    if (p.Table != null) o->Table = (double*)Copy(p.Table);
                    if (p.Noises != null)
                    {
                        o->Noises = (NoiseData*)Alloc(sizeof(NoiseData) * Math.Max(1, p.Noises.Length));
                        for (int k = 0; k < p.Noises.Length; k++) { o->Noises[k] = default; Fill(o->Noises + k, p.Noises[k]); }
                    }
                    if (p.Curve != null) o->Curve = (float*)Copy(p.Curve);
                    if (p.Curve2 != null) o->Curve2 = (float*)Copy(p.Curve2);
                }
            }

            private void Fill(NoiseData* d, PqsNoisePlan n)
            {
                if (n == null) return;
                d->Kind = (int)n.Kind; d->Quality = n.Quality; d->OctaveCount = n.OctaveCount; d->Seed = n.Seed;
                d->Octaves = n.Octaves; d->Persistence = n.Persistence; d->Frequency = n.Frequency; d->Lacunarity = n.Lacunarity;
                d->Displacement = n.Displacement; d->Distance = n.Distance ? 1 : 0;
                if (n.Perm != null) d->Perm = (int*)Copy(n.Perm);
                if (n.Vectors != null) d->Vectors = (double*)Copy(n.Vectors);
                if (n.Weights != null) d->Weights = (double*)Copy(n.Weights);
            }

            private IntPtr Alloc(int bytes) { IntPtr p = Marshal.AllocHGlobal(bytes); _blocks.Add(p); return p; }
            private IntPtr Copy(float[] a) { IntPtr p = Alloc(a.Length * sizeof(float)); Marshal.Copy(a, 0, p, a.Length); return p; }
            private IntPtr Copy(int[] a) { IntPtr p = Alloc(a.Length * sizeof(int)); Marshal.Copy(a, 0, p, a.Length); return p; }
            private IntPtr Copy(double[] a) { IntPtr p = Alloc(a.Length * sizeof(double)); Marshal.Copy(a, 0, p, a.Length); return p; }

            public double Height(Double3 d) => _fn(_stack, d.X, d.Y, d.Z);

            ~Kernel() { foreach (IntPtr p in _blocks) Marshal.FreeHGlobal(p); }
        }
    }
}
