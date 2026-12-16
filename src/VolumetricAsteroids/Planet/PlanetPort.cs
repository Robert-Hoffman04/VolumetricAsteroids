using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Reads a body's PQS mods once, on the main thread (their parameters, noise objects, maps and curves), into Core operations
    /// that compute the same terrain on any thread. A body with any mod we have no port of is not ported at all.
    /// </summary>
    public static class PlanetPort
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly Dictionary<MapSO, PqsMap> MapCache = new Dictionary<MapSO, PqsMap>();
        private static double[] _vectors;

        /// <summary>Set on a worker running <see cref="Port"/>: a Unity call that only the main thread may make is not a missing port
        /// but a reason to port on the main thread instead.</summary>
        [ThreadStatic] public static bool OnWorker;

        /// <summary>Main thread, before a port on a worker: loads every map the mods hold (Kopernicus loads its maps on first use),
        /// and the lazily read tables (noise vectors, MapSO patches), so the worker only reads managed memory.</summary>
        public static void Touch(PQS pqs)
        {
            Vectors();
            foreach (PQSMod m in PlanetStack.Mods(pqs))
                for (Type t = m.GetType(); t != null && t != typeof(PQSMod); t = t.BaseType)
                    foreach (FieldInfo f in t.GetFields(Any | BindingFlags.DeclaredOnly))
                        if (typeof(MapSO).IsAssignableFrom(f.FieldType) && f.GetValue(m) is MapSO map && map != null)
                            try { map.GetPixelFloat(0.5, 0.5); Mode(map); } catch (Exception e) { Debug.Log("[VolumetricAsteroids] map " + map.name + " of " + m.GetType().Name + ": " + e.Message); }
        }

        /// <summary>Mods that change nothing a vertex carries to us (bookkeeping, loading, ROC spawning).</summary>
        private static readonly HashSet<string> Inert = new HashSet<string> { "PQSMod_OnDemandHandler", "PQSROCControl" };

        private static T F<T>(object o, string name)
        {
            for (Type t = o.GetType(); t != null; t = t.BaseType)
            {
                FieldInfo f = t.GetField(name, Any | BindingFlags.DeclaredOnly);
                if (f != null) return (T)f.GetValue(o);
                PropertyInfo p = t.GetProperty(name, Any | BindingFlags.DeclaredOnly);
                if (p != null) return (T)p.GetValue(o, null);
            }
            throw new MissingFieldException(o.GetType().Name, name);
        }

        private static double[] Vectors()
        {
            if (_vectors != null) return _vectors;
            Type t = typeof(LibNoise.GradientNoiseBasis);
            FieldInfo f = t.GetField("RandomVectors", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
            return _vectors = (double[])f.GetValue(null);
        }

        public static PqsSimplex Simplex(Simplex s) => new PqsSimplex(F<int[]>(s, "perm"), s.octaves, s.persistence, s.frequency);

        private static PqsNoiseQuality Q(LibNoise.NoiseQuality q) => (PqsNoiseQuality)(int)q;

        public static PqsNoise Noise(object module)
        {
            switch (module)
            {
                case LibNoise.RidgedMultifractal r: return Ridged(r);
                case LibNoise.Perlin p: return new PqsPerlin(Vectors(), p.Frequency, p.Lacunarity, p.Persistence, p.OctaveCount, p.Seed, Q(p.NoiseQuality));
                case LibNoise.Billow b: return new PqsBillow(Vectors(), b.Frequency, b.Lacunarity, b.Persistence, b.OctaveCount, b.Seed, Q(b.NoiseQuality));
                default: throw new NotSupportedException("noise " + (module?.GetType().Name ?? "null"));
            }
        }

        private static PqsRidged Ridged(LibNoise.RidgedMultifractal r) =>
            new PqsRidged(Vectors(), r.Frequency, r.Lacunarity, r.OctaveCount, r.Seed, Q(r.NoiseQuality), F<double[]>(r, "SpectralWeights"));

        public static PqsCurve Curve(AnimationCurve c)
        {
            if (c == null) throw new NotSupportedException("no curve");
            Keyframe[] k = c.keys;
            foreach (Keyframe x in k) if (x.weightedMode != WeightedMode.None) throw new NotSupportedException("weighted curve keys");
            if (k.Length > 1 && (c.preWrapMode == WrapMode.Loop || c.preWrapMode == WrapMode.PingPong || c.postWrapMode == WrapMode.Loop || c.postWrapMode == WrapMode.PingPong))
                throw new NotSupportedException("looping curve");
            return new PqsCurve(k.Select(x => x.time).ToArray(), k.Select(x => x.value).ToArray(), k.Select(x => x.inTangent).ToArray(), k.Select(x => x.outTangent).ToArray());
        }

        /// <summary>A map's per-pixel values as MapSO's float sampling reads them (grey for one byte per pixel, else the average).</summary>
        public static PqsMap HeightMap(MapSO m)
        {
            if (m == null) throw new NotSupportedException("no map");
            lock (MapCache) if (MapCache.TryGetValue(m, out PqsMap c) && c.Channels == 1) return c;
            int w = m.Width, h = m.Height, bpp = F<int>(m, "_bpp");
            m.GetPixelFloat(0.5, 0.5); // Kopernicus loads its maps on first use
            var px = new float[w * h];
            for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i++) px[i] = bpp == 1 ? m.GreyFloat(x, y) : m.GetPixelFloat(x, y);
            var r = new PqsMap(w, h, 1, px, Mode(m));
            lock (MapCache) MapCache[m] = r;
            return r;
        }

        public static PqsMap ColorMap(MapSO m)
        {
            if (m == null) throw new NotSupportedException("no map");
            int w = m.Width, h = m.Height;
            m.GetPixelColor(0.5, 0.5);
            var px = new float[w * h * 4];
            for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i += 4) { Color c = m.GetPixelColor(x, y); px[i] = c.r; px[i + 1] = c.g; px[i + 2] = c.b; px[i + 3] = c.a; }
            return new PqsMap(w, h, 4, px, Mode(m));
        }

        private static List<Type> _wrapPatches;

        /// <summary>Kopernicus and KSPCommunityFixes both replace MapSO's double-precision bilinear coordinates by a Harmony prefix
        /// (same arithmetic: v clamped, weights from the float centre), each leaving stock Moho's maps as they were. A map gets
        /// the patched arithmetic unless every such prefix leaves it alone.</summary>
        private static PqsMap.CoordMode Mode(MapSO m)
        {
            lock (MapCache) if (_wrapPatches == null)
            {
                _wrapPatches = new List<Type>();
                MethodInfo target = typeof(MapSO).GetMethod("ConstructBilinearCoords", Any, null, new[] { typeof(double), typeof(double) }, null);
                HarmonyLib.Patches info = target != null ? HarmonyLib.Harmony.GetPatchInfo(target) : null;
                if (info != null)
                    foreach (var p in info.Prefixes)
                    {
                        Type d = p.PatchMethod.DeclaringType;
                        Debug.Log("[VolumetricAsteroids] MapSO.ConstructBilinearCoords(double) prefix " + p.owner + " " + d?.FullName);
                        if (d != null && (d.FullName == "Kopernicus.Patches.MapSOPatch_Double" || d.FullName == "KSPCommunityFixes.MapSOCorrectWrapping")) _wrapPatches.Add(d);
                        else throw new NotSupportedException("MapSO coordinates patched by " + d?.FullName);
                    }
            }
            foreach (Type d in _wrapPatches)
            {
                bool leaves = false;
                foreach (string f in new[] { "moho_height", "moho_biomes" })
                {
                    object o = d.GetField(f, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                    if (o == null && d.FullName.StartsWith("Kopernicus"))
                        o = d.Assembly.GetType("Kopernicus.Injector")?.GetField(f, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
                    if (ReferenceEquals(o, m)) leaves = true;
                }
                if (!leaves) return PqsMap.CoordMode.Kopernicus;
            }
            return PqsMap.CoordMode.Stock;
        }

        private static float[] Rgba(Color c) => new[] { c.r, c.g, c.b, c.a };

        private static double[] Range(PQSLandControl.LerpRange r) => new[] { r.startStart, r.startEnd, r.endStart, r.endEnd, r.startDelta, r.endDelta };

        /// <summary>Harmony patches (by declaring type) on a method of a type or the base that declares it.</summary>
        private static List<string> Patched(Type t, string method)
        {
            var r = new List<string>();
            MethodInfo mi = t.GetMethod(method, Any, null, new[] { typeof(PQS.VertexBuildData) }, null);
            if (mi == null) return r;
            HarmonyLib.Patches info = HarmonyLib.Harmony.GetPatchInfo(mi);
            if (info == null) return r;
            foreach (var p in info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers)) r.Add(p.PatchMethod.DeclaringType?.FullName ?? "?");
            return r;
        }

        /// <summary>Patches on mod vertex methods whose effect the ports include.</summary>
        private static readonly HashSet<string> KnownPatches = new HashSet<string> { "Kopernicus.Patches.PQSLandControl_OnVertexBuildHeight",
            // KSPCommunityFixes' scatter fix: the same longitude wrap as Kopernicus's
            "KSPCommunityFixes.BugFixes.ScatterDistribution" };

        /// <summary>16-bit heightmap as KEX-VertexHeightMap16 samples it: (b | (g &lt;&lt; 8)) / 65535f.</summary>
        public static PqsMap HeightMap16(MapSO m)
        {
            if (m == null) throw new NotSupportedException("no map");
            int w = m.Width, h = m.Height;
            m.GetPixelColor32(0, 0);
            var px = new float[w * h];
            for (int y = 0, i = 0; y < h; y++)
                for (int x = 0; x < w; x++, i++)
                {
                    Color32 c = m.GetPixelColor32(x, y);
                    px[i] = (c.b | (c.g << 8)) / 65535f;
                }
            return new PqsMap(w, h, 1, px, Mode(m));
        }

        /// <summary>The ported mod, or throws NotSupportedException if there is none.</summary>
        public static PqsMod Mod(PQSMod m, PqsSphere sphere) => ModCore(m, m.GetType(), sphere);

        private static PqsMod ModCore(PQSMod m, Type t, PqsSphere sphere)
        {
            string n = t.Name;
            // KEX-RegionalPQSMods dynamically subclasses any PQSMod with multiplierMap + splitChannels
            if (n.EndsWith("Regional", StringComparison.Ordinal) && t.GetField("multiplierMap", Any) != null && t.BaseType != null && typeof(PQSMod).IsAssignableFrom(t.BaseType))
            {
                MapSO mult = F<MapSO>(m, "multiplierMap");
                bool split = F<bool>(m, "splitChannels");
                PqsMod inner = ModCore(m, t.BaseType, sphere);
                return mult != null ? new PqsRegional(inner, ColorMap(mult), split) : inner;
            }
            if (Inert.Contains(n)) return new PqsNoOp(n);
            if (t.FullName == "Parallax.PQS_Mods.PQSMod_MapDecalVertexRemoveScatter")
            {
                // Parallax Continued: marks the quads inside the decal so its GPU scatter skips them (blockedScatters); its vertex
                // pass changes no height, and colour only with debugShowDecal. A scatter mask, so height/colour no-op.
                if (F<bool>(m, "debugShowDecal")) throw new NotSupportedException("debugShowDecal");
                return new PqsNoOp(n);
            }
            // Parallax Continued: records each quad vertex's u, v and allowScatter for its terrain shader and GPU scatter; changes
            // neither height nor colour.
            if (t.FullName == "Parallax.PQSMod_Parallax") return new PqsNoOp(n);
            if (!PlanetStack.Height(t) && !PlanetStack.Paint(t)) return new PqsNoOp(n);
            foreach (string method in new[] { "OnVertexBuildHeight", "OnVertexBuild" })
                foreach (string p in Patched(t, method))
                    if (!KnownPatches.Contains(p)) throw new NotSupportedException(method + " patched by " + p);
            if (t.FullName == "NiakoKerbalMods.NiakoKopernicus.PQSMod_VertexMitchellNetravaliHeightMap")
            {
                var a = (PQSMod_VertexHeightMap)m;
                return new PqsMitchellHeightMap(HeightMap(a.heightMap), a.heightMapDeformity, a.heightMapOffset, F<double>(m, "B"), F<double>(m, "C"));
            }
            if (t.Name == "PQSMod_VertexHeightMap16")
            {
                var a = (PQSMod_VertexHeightMap)m;
                return new PqsHeightMap(HeightMap16(a.heightMap), a.heightMapDeformity, a.heightMapOffset);
            }
            if (t.Name == "PQSMod_VertexHeightOblateAdvanced")
            {
                int mode = Convert.ToInt32(F<object>(m, "oblateMode"));
                if (mode == 4)
                    return new PqsOblate(mode, F<double>(m, "radius"), 0, 1, 1, 1,
                        F<double>(m, "primaryRadius"), F<double>(m, "secondaryRadius"),
                        F<double>(m, "primarySlope"), F<double>(m, "secondarySlope"),
                        F<double>(m, "primarySlopeXLimit"), F<double>(m, "secondarySlopeXLimit"));
                return new PqsOblate(mode, F<double>(m, "radius"), F<double>(m, "criticality"), F<double>(m, "aSqr"), F<double>(m, "bSqr"), F<double>(m, "cSqr"));
            }
            switch (m)
            {
                case PQSMod_VertexSimplexHeightAbsolute a when t == typeof(PQSMod_VertexSimplexHeightAbsolute):
                    return new PqsSimplexHeight(Simplex(F<Simplex>(a, "simplex")), a.deformity, true);
                case PQSMod_VertexSimplexHeight a when t == typeof(PQSMod_VertexSimplexHeight):
                    return new PqsSimplexHeight(Simplex(F<Simplex>(a, "simplex")), a.deformity, false);
                case PQSMod_VertexHeightMap a when t == typeof(PQSMod_VertexHeightMap):
                    return new PqsHeightMap(HeightMap(a.heightMap), a.heightMapDeformity, a.heightMapOffset);
                case PQSMod_VertexHeightOffset a when t == typeof(PQSMod_VertexHeightOffset):
                    return new PqsHeightOffset(a.offset);
                case PQSMod_VertexHeightOblate a when t == typeof(PQSMod_VertexHeightOblate):
                    return new PqsVertexHeightOblate(a.height, a.pow);
                case PQSMod_VertexColorMapBlend a when t == typeof(PQSMod_VertexColorMapBlend):
                    return new PqsColorMapBlend(ColorMap(a.vertexColorMap), a.blend);
                case PQSMod_FlattenOcean a when t == typeof(PQSMod_FlattenOcean):
                    return new PqsFlattenOcean(Convert.ToDouble(F<object>(a, "oceanRad")));
                case PQSMod_VertexHeightNoise a when t == typeof(PQSMod_VertexHeightNoise):
                    return new PqsHeightNoise(Noise(F<object>(a, "noiseMap")), a.deformity);
                case PQSMod_VertexHeightNoiseVertHeight a when t == typeof(PQSMod_VertexHeightNoiseVertHeight):
                    return new PqsHeightNoiseVertHeight(Noise(F<object>(a, "noiseMap")), a.deformity, a.heightStart, a.heightEnd, F<double>(a, "hDeltaR"), sphere.RadiusMin, sphere.RadiusDelta);
                case PQSMod_VertexHeightNoiseVertHeightCurve2 a when t == typeof(PQSMod_VertexHeightNoiseVertHeightCurve2):
                    return new PqsHeightCurve2(Ridged(F<LibNoise.RidgedMultifractal>(a, "ridgedAdd")), Ridged(F<LibNoise.RidgedMultifractal>(a, "ridgedSub")),
                        Simplex(F<Simplex>(a, "simplex")), Curve(a.simplexCurve), a.deformity, a.simplexHeightStart, a.simplexHeightEnd, F<double>(a, "hDeltaR"), sphere.RadiusMin);
                case PQSMod_VertexRidgedAltitudeCurve a when t == typeof(PQSMod_VertexRidgedAltitudeCurve):
                    return new PqsRidgedAltitudeCurve(Ridged(F<LibNoise.RidgedMultifractal>(a, "ridgedAdd")), Simplex(F<Simplex>(a, "simplex")), Curve(a.simplexCurve),
                        a.deformity, a.ridgedMinimum, a.simplexHeightStart, a.simplexHeightEnd, F<double>(a, "hDeltaR"), sphere.RadiusMin);
                case PQSMod_VertexSimplexHeightMap a when t == typeof(PQSMod_VertexSimplexHeightMap):
                    return new PqsSimplexHeightMap(Simplex(F<Simplex>(a, "simplex")), HeightMap(a.heightMap), a.deformity, a.heightStart, a.heightEnd, F<double>(a, "hDeltaR"));
                case PQSMod_FlattenArea a when t == typeof(PQSMod_FlattenArea):
                {
                    Vector3d p = F<Vector3d>(a, "posNorm");
                    return new PqsFlattenArea(new Double3(p.x, p.y, p.z), F<double>(a, "angleInner"), F<double>(a, "angleOuter"), F<double>(a, "angleQuadInclusion"),
                        F<double>(a, "angleDelta"), F<double>(a, "flattenToRadius"), a.smoothStart, a.smoothEnd, a.removeScatter);
                }
                case PQSMod_MapDecal a when t == typeof(PQSMod_MapDecal):
                    return Decal(a, false, a.radius, a.heightMap, a.heightMapDeformity, a.cullBlack, a.useAlphaHeightSmoothing, a.absolute, a.absoluteOffset, a.colorMap,
                        a.smoothHeight, a.smoothColor, a.removeScatter, a.DEBUG_HighlightInclusion, sphere);
                case PQSMod_MapDecalTangent a when t == typeof(PQSMod_MapDecalTangent):
                    return Decal(a, true, a.radius, a.heightMap, a.heightMapDeformity, a.cullBlack, a.useAlphaHeightSmoothing, a.absolute, a.absoluteOffset, a.colorMap,
                        a.smoothHeight, a.smoothColor, a.removeScatter, a.DEBUG_HighlightInclusion, sphere);
                case PQSMod_VertexVoronoi a when t == typeof(PQSMod_VertexVoronoi):
                {
                    var v = F<LibNoise.Voronoi>(a, "voronoi");
                    return new PqsVertexVoronoi(new PqsVoronoi(v.Frequency, v.Displacement, v.Seed, v.DistanceEnabled), a.deformation);
                }
                case PQSMod_VertexPlanet a when t == typeof(PQSMod_VertexPlanet):
                {
                    if (a.continentalSharpness.noise is not LibNoise.RidgedMultifractal sharp) throw new NotSupportedException("sharpness noise");
                    var smoothing = F<PQSMod_VertexPlanet.SimplexWrapper>(a, "continentalSmoothing");
                    var lc = a.landClasses;
                    var vp = new PqsVertexPlanet
                    {
                        Continental = Simplex(a.continental.simplex), Ruggedness = Simplex(a.continentalRuggedness.simplex), Smoothing = Simplex(smoothing.simplex),
                        SharpnessMap = Simplex(a.continentalSharpnessMap.simplex), TerrainType = Simplex(a.terrainType.simplex), Sharpness = Ridged(sharp),
                        ContinentalPersistance = a.continental.persistance, ContinentalDeformity = a.continental.deformity, RuggednessPersistance = a.continentalRuggedness.persistance,
                        RuggednessDeformity = a.continentalRuggedness.deformity, SmoothingPersistance = smoothing.persistance, SharpnessDeformity = a.continentalSharpness.deformity,
                        SharpnessMapDeformity = a.continentalSharpnessMap.deformity, TerrainTypeDeformity = a.terrainType.deformity,
                        Deformity = a.deformity, ColorDeformity = a.colorDeformity, OceanLevel = a.oceanLevel, OceanStep = a.oceanStep, OceanDepth = a.oceanDepth, OceanSnap = a.oceanSnap,
                        ShapeStart = a.terrainShapeStart, ShapeEnd = a.terrainShapeEnd, RidgesMin = a.terrainRidgesMin, RidgesMax = a.terrainRidgesMax, RidgeBalance = a.terrainRidgeBalance,
                        Radius = sphere.Radius, BuildHeightColors = a.buildHeightColors,
                        FractalStart = lc.Select(x => x.fractalStart).ToArray(), FractalEnd = lc.Select(x => x.fractalEnd).ToArray(), NoiseAmount = lc.Select(x => x.colorNoiseAmount).ToArray(),
                        LerpToNext = lc.Select(x => x.lerpToNext).ToArray(), BaseColor = lc.SelectMany(x => Rgba(x.baseColor)).ToArray(), NoiseColor = lc.SelectMany(x => Rgba(x.colorNoise)).ToArray(),
                        ColorNoise = lc.Select(x => Simplex(x.colorNoiseMap.simplex)).ToArray(),
                    };
                    vp.Setup();
                    return vp;
                }
                case PQSMod_VoronoiCraters a when t == typeof(PQSMod_VoronoiCraters):
                {
                    var v = F<LibNoise.Voronoi>(a, "voronoi");
                    Gradient g = a.craterColourRamp;
                    GradientColorKey[] ck = g != null ? g.colorKeys : new GradientColorKey[0];
                    GradientAlphaKey[] ak = g != null ? g.alphaKeys : new GradientAlphaKey[0];
                    return new PqsVoronoiCraters(new PqsVoronoi(v.Frequency, v.Displacement, v.Seed, v.DistanceEnabled), Simplex(F<Simplex>(a, "simplex")),
                        Curve(a.craterCurve), Curve(a.jitterCurve), a.deformation, a.jitter, a.jitterHeight, a.rFactor, a.rOffset, a.colorOpacity, a.DebugColorMapping,
                        ck.Select(k => k.time).ToArray(), ck.SelectMany(k => new[] { k.color.r, k.color.g, k.color.b }).ToArray(),
                        ak.Select(k => k.time).ToArray(), ak.Select(k => k.alpha).ToArray(), g != null && g.mode == GradientMode.Fixed);
                }
                case PQSLandControl a when t == typeof(PQSLandControl):
                {
                    int count = F<int>(a, "lcCount");
                    var lcs = new PqsLandClass[count];
                    for (int i = 0; i < count; i++)
                    {
                        PQSLandControl.LandClass c = a.landClasses[i];
                        lcs[i] = new PqsLandClass
                        {
                            Alt = Range(c.altitudeRange), Lat = Range(c.latitudeRange), LatDouble = c.latitudeDouble ? Range(c.latitudeDoubleRange) : null, Lon = Range(c.longitudeRange),
                            LatitudeDouble = c.latitudeDouble, CoverageBlend = c.coverageBlend, NoiseBlend = c.noiseBlend, AlterApparentHeight = c.alterApparentHeight,
                            Coverage = Simplex(c.coverageSimplex), Noise = Simplex(c.noiseSimplex), MinimumRealHeight = c.minimumRealHeight, AlterRealHeight = c.alterRealHeight,
                            Color = Rgba(c.color), NoiseColor = Rgba(c.noiseColor),
                        };
                    }
                    return new PqsLandControl(lcs, sphere, a.useHeightMap, a.useHeightMap ? HeightMap(a.heightMap) : null, a.vHeightMax, a.altitudeBlend, Simplex(a.altitudeSimplex),
                        a.latitudeBlend, Simplex(a.latitudeSimplex), a.longitudeBlend, Simplex(a.longitudeSimplex), a.createColors,
                        Patched(typeof(PQSLandControl), "OnVertexBuildHeight").Any(p => p == "Kopernicus.Patches.PQSLandControl_OnVertexBuildHeight" || p == "KSPCommunityFixes.BugFixes.ScatterDistribution"));
                }
                case PQSMod_VertexColorMap a when t == typeof(PQSMod_VertexColorMap):
                    return new PqsColorMap(ColorMap(a.vertexColorMap), 1f, false);
                case PQSMod_VertexColorMapBlend a when t == typeof(PQSMod_VertexColorMapBlend):
                    return new PqsColorMap(ColorMap(a.vertexColorMap), a.blend, true);
                case PQSMod_VertexSimplexNoiseColor a when t == typeof(PQSMod_VertexSimplexNoiseColor):
                    return new PqsSimplexNoiseColor(Simplex(F<Simplex>(a, "simplex")), a.blend, Rgba(a.colorStart), Rgba(a.colorEnd));
                case PQSMod_AltitudeAlpha a when t == typeof(PQSMod_AltitudeAlpha):
                    return new PqsAltitudeAlpha(a.atmosphereDepth, sphere.Radius, a.invert);
                case PQSMod_AltitudeUV a when t == typeof(PQSMod_AltitudeUV):
                    return new PqsAltitudeUV(a.atmosphereHeight, a.oceanDepth, sphere.Radius, a.invert);
                case PQSMod_HeightColorMap a when t == typeof(PQSMod_HeightColorMap):
                {
                    int count = a.lcCount;
                    var lc = a.landClasses.Take(count).ToArray();
                    return new PqsHeightColorMap(lc.Select(c => c.altStart).ToArray(), lc.Select(c => c.altEnd).ToArray(), lc.Select(c => c.lerpToNext).ToArray(),
                        lc.SelectMany(c => Rgba(c.color)).ToArray(), a.blend, sphere.RadiusMin, sphere.RadiusDelta);
                }
            }
            throw new NotSupportedException("no port of " + n);
        }

        private static PqsMod Decal(PQSMod a, bool tangent, double radius, MapSO height, double deformity, bool cullBlack, bool alphaSmoothing, bool absolute, double absoluteOffset,
            MapSO color, float smoothHeight, float smoothColor, bool removeScatter, bool debug, PqsSphere sphere)
        {
            if (debug) throw new NotSupportedException("debug highlighting");
            Quaternion q = F<Quaternion>(a, "rot");
            Vector3d p = F<Vector3d>(a, "posNorm");
            return new PqsMapDecal(tangent, new[] { q.x, q.y, q.z, q.w }, new Double3(p.x, p.y, p.z), F<double>(a, "inclusionAngle"), sphere.Radius, radius,
                height != null ? HeightAlphaMap(height) : null, deformity, cullBlack, alphaSmoothing, absolute, absoluteOffset, color != null ? ColorMap(color) : null,
                smoothHeight, smoothColor, removeScatter, F<float>(a, "smoothH1M"), F<float>(a, "smoothHR"), F<float>(a, "smoothC1M"), F<float>(a, "smoothCR"));
        }

        /// <summary>A map's height and alpha per pixel as GetPixelHeightAlpha reads them.</summary>
        public static PqsMap HeightAlphaMap(MapSO m)
        {
            int w = m.Width, h = m.Height;
            m.GetPixelHeightAlpha(0.5, 0.5);
            var px = new float[w * h * 2];
            for (int y = 0, i = 0; y < h; y++) for (int x = 0; x < w; x++, i += 2) { MapSO.HeightAlpha c = m.GetPixelHeightAlpha(x, y); px[i] = c.height; px[i + 1] = c.alpha; }
            return new PqsMap(w, h, 2, px, Mode(m));
        }

        /// <summary>The body's terrain as Core operations; null and why if any mod has no port.</summary>
        public static PqsStack Port(PQS pqs, out string why)
        {
            why = null;
            var sphere = new PqsSphere { Radius = pqs.radius, RadiusMin = pqs.radiusMin, RadiusMax = pqs.radiusMax, RadiusDelta = pqs.radiusDelta, MapCoords = pqs.reqVertexMapCoods };
            var mods = new List<PqsMod>();
            var missing = new List<string>();
            foreach (PQSMod m in PlanetStack.Mods(pqs))
            {
                try { mods.Add(Mod(m, sphere)); }
                catch (NotSupportedException e) { missing.Add(m.GetType().Name + " (" + e.Message + ")"); }
                catch (UnityException) when (OnWorker) { throw; }
                catch (Exception e) { missing.Add(m.GetType().Name + " (" + e.GetType().Name + ": " + e.Message + ")"); }
            }
            if (missing.Count > 0) { why = "unported: " + string.Join(", ", missing.Distinct().ToArray()); return null; }
            var stack = new PqsStack(sphere, mods);
            // a bound far wider than the body (some mods' noise is only boundable very loosely) would make every node near the
            // body look like surface: keep the game's terrain until there is a usable bound
            // the body's real extent from the ported heights themselves (a fixed multiple of the radius wrongly dropped small
            // bodies whose map deformity is several radii, e.g. MPE's LintMikey and KiKi)
            double sMin = double.MaxValue, sMax = double.MinValue;
            const int N = 4096;
            for (int i = 0; i < N; i++)
            {
                double y = 1 - 2 * (i + 0.5) / N, r = Math.Sqrt(Math.Max(0, 1 - y * y)), a = i * 2.399963229728653;
                double hgt = stack.Height(new Double3(r * Math.Cos(a), y, r * Math.Sin(a)));
                sMin = Math.Min(sMin, hgt); sMax = Math.Max(sMax, hgt);
            }
            double slack = Math.Max(sMax - sMin, sphere.Radius * 0.1);
            bool tight = stack.Min > 0 && stack.Max - stack.Min < 3 * slack && stack.Max < sMax + 2 * slack;
            if (!tight && (!(stack.Min > -sphere.Radius) || !(stack.Max < sphere.Radius * 4)))
            { why = "no usable height bound (" + stack.Min.ToString("G3") + " to " + stack.Max.ToString("G3") + " m)"; return null; }
            return stack;
        }

        /// <summary>Drops cached map copies (scene change).</summary>
        public static void Forget() { lock (MapCache) MapCache.Clear(); }
    }
}
