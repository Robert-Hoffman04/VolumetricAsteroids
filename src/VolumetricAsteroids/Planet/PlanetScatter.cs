using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using UnityEngine;
using VolumetricAsteroids.Core;
using VolumetricAsteroids.Core.Pqs;
using Debug = UnityEngine.Debug;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Stock PQSLandControl and Parallax Continued scatter on a replaced body. With the sphere off no PQ quads are built, so nothing
    /// calls the land control's or Parallax's quad hooks. Here the quads stock would build around the vessel are made the way PQS
    /// makes them (same names, plane positions, rotations, areas, vertices and subdivision levels), kept inactive (no PQ logic runs),
    /// and fed through stock's and Parallax's hooks. Quads are built incrementally within a small per-frame time budget to avoid hitches.
    /// </summary>
    public sealed class PlanetScatter
    {
        private const double StockRange = 3000; // m from the vessel to a quad's edge for stock PQSLandControl scatter
        private const double MaxParallaxRange = 25000; // cap on scatter range to bound stand-in quad count
        private static readonly BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly BindingFlags StaticAll = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        // Cached PQ fields to avoid per-quad reflection lookups
        private static readonly FieldInfo VbData = typeof(PQS).GetField("vbData", StaticAll);
        private static readonly FieldInfo F_SphereRoot = typeof(PQ).GetField("sphereRoot", All);
        private static readonly FieldInfo F_Subdivision = typeof(PQ).GetField("subdivision", All);
        private static readonly FieldInfo F_PosPlane = typeof(PQ).GetField("positionPlanePosition", All);
        private static readonly FieldInfo F_PosRel = typeof(PQ).GetField("positionPlanetRelative", All);
        private static readonly FieldInfo F_PosPlanet = typeof(PQ).GetField("positionPlanet", All);
        private static readonly FieldInfo F_ScalePlane = typeof(PQ).GetField("scalePlaneRelative", All);
        private static readonly FieldInfo F_QuadRot = typeof(PQ).GetField("quadRotation", All);
        private static readonly FieldInfo F_QuadArea = typeof(PQ).GetField("quadArea", All);
        private static readonly FieldInfo F_Verts = typeof(PQ).GetField("verts", All);
        private static readonly FieldInfo F_Mesh = typeof(PQ).GetField("mesh", All);
        private static readonly FieldInfo F_MeshRenderer = typeof(PQ).GetField("meshRenderer", All);
        private static readonly FieldInfo F_VertMin = typeof(PQ).GetField("meshVertMin", All);
        private static readonly FieldInfo F_VertMax = typeof(PQ).GetField("meshVertMax", All);
        private static readonly FieldInfo F_ScaleFactor = typeof(PQ).GetField("quadScaleFactor", All);
        private static readonly FieldInfo F_PlaneRot = typeof(PQ).GetField("planeRotation", All);
        private static readonly FieldInfo F_Plane = typeof(PQ).GetField("plane", All);
        private static readonly FieldInfo F_IsVisible = typeof(PQ).GetField("isVisible", All);
        private static readonly FieldInfo F_IsBuilt = typeof(PQ).GetField("isBuilt", All);
        private static readonly FieldInfo F_SubThresholdFactor = typeof(PQ).GetField("subdivideThresholdFactor", All);
        private static readonly FieldInfo F_PrecisePos = typeof(PQ).GetField("PrecisePosition", All);
        private static readonly FieldInfo F_OnVisible = typeof(PQ).GetField("onVisible", All);
        private static readonly FieldInfo F_OnUpdate = typeof(PQ).GetField("onUpdate", All);
        private static readonly FieldInfo F_OnDestroy = typeof(PQ).GetField("onDestroy", All);

        private readonly PQS _pqs;
        private readonly List<PQSLandControl> _lcs;
        private readonly Dictionary<string, PQ> _quads = new Dictionary<string, PQ>();
        private readonly List<PQ> _maxLevelQuads = new List<PQ>();
        private readonly List<Node> _pending = new List<Node>();
        private int _pendingIndex;
        private float _nextPlan;
        private Vector3 _lastPlanPos;
        private bool _planned;

        private readonly bool _plx; // Parallax scatter body: quads are handed to Parallax's ScatterComponent
        private readonly int _minSub; // lowest subdivision level Parallax scatters on for this body
        private readonly double _maxRange; // furthest scatter range on this body
        private readonly PlanetHeight _heights;
        private readonly PqsStack _stack; // our mod stack: the vertex colours stock's quads carry
        private readonly DensityField _field; // the planet's diggable field: digs suppress scatter via Parallax blockMap & allowScatter
        private readonly List<PQSMod> _masks; // Parallax KSC decal: registers quads in maskedScattersPerQuad from its quad hooks, as on stock quads
        private readonly List<string> _allScatters; // all Parallax scatter names on this body (for dig blockMaps)
        private readonly Dictionary<PQ, Texture2D> _digMasks = new Dictionary<PQ, Texture2D>();
        private EditTree _lastEdits = EditTree.Empty;
        private readonly List<(Double3 Center, double Half)> _dugChunks = new List<(Double3, double)>();
        private bool _digDirty;
        private float _nextDigRefresh;

        private PlanetScatter(PQS pqs, List<PQSLandControl> lcs, bool plx, int minSub, double maxRange, PqsStack stack, DensityField field, List<PQSMod> masks, List<string> allScatters, PlanetHeight heights = null)
        {
            _pqs = pqs; _lcs = lcs; _plx = plx; _minSub = minSub; _maxRange = maxRange; _stack = stack; _heights = heights ?? (stack != null ? PlanetShape.Build(stack, null).Height : null); _field = field; _masks = masks; _allScatters = allScatters;
        }

        // Parallax (reflection, optional)
        private static Type _plxComp, _plxMod, _plxCfg, _plxStartPatch, _plxDecal;
        private static FieldInfo _plxScatterBodies, _plxQuadData, _plxQuadUVs, _plxIgnoreVis;
        private static FieldInfo _plxMaskedQuads, _plxDecalBlocked, _plxDecalRadius, _plxDecalNormPos, _plxDecalRot, _plxDecalTex;
        private static MethodInfo _plxOnVisibleBuilt, _plxOnDestroyed, _plxStartPrefix;
        private static bool _plxLooked;

        private static void LookParallax()
        {
            if (_plxLooked) return;
            _plxLooked = true;
            foreach (var a in AssemblyLoader.loadedAssemblies)
            {
                _plxComp = _plxComp ?? a.assembly.GetType("Parallax.ScatterComponent");
                _plxMod = _plxMod ?? a.assembly.GetType("Parallax.PQSMod_Parallax");
                _plxCfg = _plxCfg ?? a.assembly.GetType("Parallax.ConfigLoader");
                _plxStartPatch = _plxStartPatch ?? a.assembly.GetType("Parallax.Harmony_Patches.PQSStartPatch");
                _plxDecal = _plxDecal ?? a.assembly.GetType("Parallax.PQS_Mods.PQSMod_MapDecalVertexRemoveScatter");
            }
            if (_plxCfg != null) _plxScatterBodies = _plxCfg.GetField("parallaxScatterBodies", BindingFlags.Public | BindingFlags.Static);
            if (_plxComp != null)
            {
                _plxQuadData = _plxComp.GetField("scatterQuadData", BindingFlags.Public | BindingFlags.Static);
                _plxOnVisibleBuilt = _plxComp.GetMethod("OnQuadVisibleBuilt", BindingFlags.Public | BindingFlags.Static);
                _plxOnDestroyed = _plxComp.GetMethod("OnQuadDestroyed", BindingFlags.Public | BindingFlags.Static);
            }
            if (_plxMod != null) _plxQuadUVs = _plxMod.GetField("quadPlanetUVs", BindingFlags.Public | BindingFlags.Static);
            if (_plxStartPatch != null) _plxStartPrefix = _plxStartPatch.GetMethod("Prefix", StaticAll);
            Type qd = _plxComp?.Assembly.GetType("Parallax.ScatterSystemQuadData");
            if (qd != null) _plxIgnoreVis = qd.GetField("ignoreRendererVisibility", All);
            if (_plxDecal != null)
            {
                _plxMaskedQuads = _plxDecal.GetField("maskedScattersPerQuad", BindingFlags.Public | BindingFlags.Static);
                _plxDecalBlocked = _plxDecal.GetField("blockedScatters", All);
                _plxDecalRadius = _plxDecal.GetField("radius", All);
                _plxDecalNormPos = _plxDecal.GetField("normalisedPosition", All);
                _plxDecalRot = _plxDecal.GetField("rot", All);
                _plxDecalTex = _plxDecal.GetField("colorMapT2D", All);
            }
        }

        private static object GetParallaxScatterBody(PQS pqs)
        {
            LookParallax();
            if (_plxComp == null || _plxMod == null || _plxScatterBodies == null) return null;
            var d = _plxScatterBodies.GetValue(null) as System.Collections.IDictionary;
            return d != null && d.Contains(pqs.name) ? d[pqs.name] : null;
        }

        public static int ParallaxQuads
        {
            get { LookParallax(); return (_plxQuadData?.GetValue(null) as System.Collections.IDictionary)?.Count ?? -1; }
        }

        public static PlanetScatter For(PQS pqs, PqsStack stack = null, DensityField field = null, PlanetHeight heights = null)
        {
            if (!PQS.Global_AllowScatter || VbData == null || PQS.cacheVerts == null) return null;
            var lcs = pqs.GetComponentsInChildren<PQSLandControl>(true).Where(m => m.sphere == pqs && m.modEnabled && m.createScatter && m.scatters != null && m.scatters.Length > 0).ToList();
            object plxBody = GetParallaxScatterBody(pqs);
            bool plx = plxBody != null;
            int minSub = pqs.maxLevel;
            double maxRange = StockRange;
            var allScatters = new List<string>();
            if (plx)
            {
                // Because we shut PQS on replaced bodies, PQS.UpdateQuadsInit never fires; invoke Parallax's PQSStartPatch.Prefix
                // so ScatterManager, CollisionManager, and ParallaxGUI initialize shaders, biome maps, and renderers for this body.
                if (_plxStartPrefix != null)
                    try { _plxStartPrefix.Invoke(null, new object[] { pqs }); } catch (Exception e) { Debug.LogException(e); }

                var minSubField = plxBody.GetType().GetField("minimumSubdivisionLevel", All);
                int bodyMinSub = minSubField != null ? (int)minSubField.GetValue(plxBody) : pqs.maxLevel;
                if (bodyMinSub > pqs.maxLevel && pqs.subdivisionThresholds != null && pqs.subdivisionThresholds.Length > 0)
                {
                    // Ensure subdivision requirements were computed if PQSMod_Parallax.OnSetup ran before thresholds were ready
                    var setReq = plxBody.GetType().GetMethod("SetSubdivisionRequirements", All);
                    if (setReq != null)
                        try { setReq.Invoke(plxBody, new object[] { pqs.subdivisionThresholds, 1.0, pqs.maxLevel }); bodyMinSub = (int)minSubField.GetValue(plxBody); } catch { }
                }
                minSub = Math.Max(0, Math.Min(pqs.maxLevel, bodyMinSub));

                // Find the furthest scatter range and collect all scatter names for dig-site blockMaps
                var fastScatters = plxBody.GetType().GetField("fastScatters", All)?.GetValue(plxBody) as Array;
                if (fastScatters != null)
                {
                    foreach (object sc in fastScatters)
                    {
                        if (sc == null) continue;
                        if (sc.GetType().GetField("scatterName", All)?.GetValue(sc) is string sn && !string.IsNullOrEmpty(sn))
                            allScatters.Add(sn);
                        object dp = sc.GetType().GetField("distributionParams", All)?.GetValue(sc);
                        if (dp != null && dp.GetType().GetField("range", All)?.GetValue(dp) is float r && r > maxRange)
                            maxRange = r;
                    }
                }
                if (maxRange > MaxParallaxRange) maxRange = MaxParallaxRange;
                Debug.Log("[VolumetricAsteroids] " + pqs.name + ": Parallax scatter fed from stand-in quads (sub " + minSub + ".." + pqs.maxLevel + ", range " + maxRange.ToString("F0") + " m)");
            }
            var masks = plx ? pqs.GetComponentsInChildren<PQSMod>(true).Where(m => m.sphere == pqs && m.modEnabled && m.GetType().FullName == "Parallax.PQS_Mods.PQSMod_MapDecalVertexRemoveScatter").ToList() : new List<PQSMod>();
            return lcs.Count == 0 && !plx ? null : new PlanetScatter(pqs, lcs, plx, minSub, maxRange, stack, field, masks, allScatters, heights);
        }

        private struct Node { public string Name; public Vector3d Plane; public Quaternion RootRot; public double Scale; public int Sub; public int Plane0; public double Dist; }

        private static readonly (string Suffix, Vector3d Dir, Quaternion Rot, int Plane0)[] Roots =
        {
            (" Xp", Vector3d.right, Quaternion.FromToRotation(Vector3.up, Vector3.right), 0),
            (" Xn", Vector3d.left, Quaternion.FromToRotation(Vector3.up, Vector3.left), 1),
            (" Yp", Vector3d.up, Quaternion.FromToRotation(Vector3.up, Vector3.up), 2),
            (" Yn", Vector3d.down, Quaternion.FromToRotation(Vector3.up, Vector3.down), 3),
            (" Zp", Vector3d.forward, Quaternion.FromToRotation(Vector3.up, Vector3.forward), 4),
            (" Zn", Vector3d.back, Quaternion.FromToRotation(Vector3.up, Vector3.back), 5),
        };

        /// <summary>Called when the planet's field was dug: marks overlapping stand-in quads to refresh their dig masks.</summary>
        public void OnDug()
        {
            _digDirty = true;
        }

        private void SyncDugChunks()
        {
            if (_field == null) return;
            EditTree edits = _field.Edits;
            if (edits == _lastEdits) return;
            _lastEdits = edits;
            _dugChunks.Clear();
            if (edits == null || edits.IsEmpty) return;
            double cs = _field.ChunkSize;
            foreach (var (level, coord, _) in edits.All())
            {
                double size = cs * (1 << level);
                double half = size * 0.5;
                _dugChunks.Add((new Double3(coord.X * size + half, coord.Y * size + half, coord.Z * size + half), half * 1.7320508 + 4.0));
            }
        }

        private void RefreshDugQuads(Vector3 vesselWorld)
        {
            SyncDugChunks();
            if (_dugChunks.Count == 0 || _quads.Count == 0) return;
            double r = _pqs.radius;
            List<string> dirty = null;
            foreach (var kv in _quads)
            {
                PQ q = kv.Value;
                if (q == null) continue;
                Vector3d planet = q.positionPlanet;
                double reach = q.scalePlaneRelative * r * 1.6;
                var qc = new Double3(planet.x, planet.y, planet.z);
                for (int i = 0; i < _dugChunks.Count; i++)
                {
                    var d = _dugChunks[i];
                    if ((qc - d.Center).Length <= reach + d.Half)
                    {
                        (dirty ?? (dirty = new List<string>())).Add(kv.Key);
                        break;
                    }
                }
            }
            if (dirty == null) return;
            for (int i = 0; i < dirty.Count; i++)
            {
                string k = dirty[i];
                Drop(_quads[k]);
                _quads.Remove(k);
            }
            _maxLevelQuads.RemoveAll(q => q == null);
            Replan(vesselWorld);
        }

        public void Update(Vector3 vesselWorld)
        {
            // Keep PrecisePosition up to date for max-level quads (ScatterSystemQuadData & CollisionManager read it in world space)
            if (_plx && F_PrecisePos != null && _maxLevelQuads.Count > 0)
            {
                for (int i = 0; i < _maxLevelQuads.Count; i++)
                {
                    PQ q = _maxLevelQuads[i];
                    if (q != null) F_PrecisePos.SetValue(q, (Vector3d)q.transform.position);
                }
            }

            if (_digDirty && Time.time >= _nextDigRefresh)
            {
                _digDirty = false;
                _nextDigRefresh = Time.time + 1.0f;
                RefreshDugQuads(vesselWorld);
            }

            if (!_planned || Time.time >= _nextPlan || (vesselWorld - _lastPlanPos).sqrMagnitude > 2500f)
            {
                _planned = true;
                _nextPlan = Time.time + 0.5f;
                _lastPlanPos = vesselWorld;
                Replan(vesselWorld);
            }

            // Build pending quads within a small per-frame budget so scatter never hitches the main thread
            if (_pendingIndex < _pending.Count)
            {
                var sw = Stopwatch.StartNew();
                double budgetMs = PlanetTerrain.Instance != null && PlanetTerrain.Instance.Surface != null && !PlanetTerrain.Instance.Surface.Ready ? 6.0 : 1.5;
                int built = 0;
                while (_pendingIndex < _pending.Count && (built == 0 || sw.Elapsed.TotalMilliseconds < budgetMs))
                {
                    Node n = _pending[_pendingIndex++];
                    if (_quads.ContainsKey(n.Name)) continue;
                    try
                    {
                        long tq = VolumetricAsteroids.Core.Profile.Now();
                        PQ q = Make(n);
                        VolumetricAsteroids.Core.Profile.Add(VolumetricAsteroids.Core.Profile.ScatterQuads, tq);
                        _quads[n.Name] = q;
                        if (n.Sub == _pqs.maxLevel) _maxLevelQuads.Add(q);
                        built++;
                    }
                    catch (Exception e) { Debug.LogException(e); }
                }
                if (_pendingIndex >= _pending.Count) { _pending.Clear(); _pendingIndex = 0; }
            }
        }

        private void Replan(Vector3 vesselWorld)
        {
            Vector3 l = _pqs.transform.InverseTransformPoint(vesselWorld);
            Vector3d target = new Vector3d(l.x, l.y, l.z);
            // Measure on the sphere through the vessel, not the datum: Mun's highlands sit kilometres above pqs.radius and
            // a datum-radius center put every quad beyond reach + range there (no scatter at all).
            double r = Math.Max(_pqs.radius, target.magnitude);
            int max = _pqs.maxLevel;
            double[] thresholds = _pqs.subdivisionThresholds;
            bool hasThresholds = thresholds != null && thresholds.Length > max;
            var want = new List<Node>();
            var stack = new Stack<Node>(64);
            string prefix = _pqs.gameObject.name;
            for (int i = 0; i < Roots.Length; i++)
            {
                var rt = Roots[i];
                stack.Push(new Node { Name = prefix + rt.Suffix, Plane = rt.Dir, RootRot = rt.Rot, Scale = 1.0, Sub = 0, Plane0 = rt.Plane0 });
            }
            while (stack.Count > 0)
            {
                Node q = stack.Pop();
                Vector3d center = q.Plane.normalized * r;
                double dist = (center - target).magnitude;
                double quadReach = q.Scale * r * 1.5;
                if (dist > quadReach + _maxRange) continue;
                bool subdivide = false;
                if (q.Sub < max)
                {
                    if (!_plx)
                    {
                        // Stock-only scatter: only max-level quads within StockRange
                        if (dist <= quadReach + StockRange) subdivide = true;
                        else continue;
                    }
                    else if (q.Sub < _minSub)
                    {
                        subdivide = true;
                    }
                    else if (hasThresholds && dist < thresholds[q.Sub])
                    {
                        subdivide = true;
                    }
                    else if (!hasThresholds && dist <= quadReach + StockRange)
                    {
                        subdivide = true;
                    }
                }
                if (subdivide)
                {
                    QuaternionD qd = QuaternionD(q.RootRot);
                    double half = q.Scale * 0.5;
                    for (int i = 0; i < 4; i++)
                    {
                        Vector3d off = qd * new Vector3d((i % 2 - 0.5) * q.Scale, 0.0, (i / 2 - 0.5) * q.Scale);
                        stack.Push(new Node { Name = q.Name + i, Plane = q.Plane + off, RootRot = q.RootRot, Scale = half, Sub = q.Sub + 1, Plane0 = q.Plane0 });
                    }
                }
                else
                {
                    if (_plx && q.Sub >= _minSub || q.Sub == max && dist <= quadReach + StockRange)
                    {
                        q.Dist = dist;
                        want.Add(q);
                    }
                }
            }
            var keep = new HashSet<string>();
            for (int i = 0; i < want.Count; i++) keep.Add(want[i].Name);
            List<string> remove = null;
            foreach (string k in _quads.Keys)
                if (!keep.Contains(k)) (remove ?? (remove = new List<string>())).Add(k);
            if (remove != null)
            {
                for (int i = 0; i < remove.Count; i++)
                {
                    string k = remove[i];
                    PQ old = _quads[k];
                    Drop(old);
                    _quads.Remove(k);
                }
                _maxLevelQuads.RemoveAll(q => q == null);
            }
            _pending.Clear();
            _pendingIndex = 0;
            for (int i = 0; i < want.Count; i++)
                if (!_quads.ContainsKey(want[i].Name)) _pending.Add(want[i]);
            if (_pending.Count > 1) _pending.Sort((a, b) => a.Dist.CompareTo(b.Dist));
            if (Time.realtimeSinceStartup - _replanLog > 10f)
            {
                _replanLog = Time.realtimeSinceStartup;
                Debug.Log("[VolumetricAsteroids] scatter replan " + _pqs.name + ": vessel " + target.magnitude.ToString("F0") + " m from centre (radius " + _pqs.radius.ToString("F0")
                    + "), wanted " + want.Count + ", built " + _quads.Count + ", pending " + _pending.Count);
            }
        }
        private float _replanLog = -100f;

        private static QuaternionD QuaternionD(Quaternion q) => new QuaternionD(q.x, q.y, q.z, q.w);

        private static void SetField(FieldInfo fi, object o, object v)
        {
            if (fi == null) return;
            if (v is Vector3d d && fi.FieldType == typeof(Vector3)) v = (Vector3)d;
            else if (v is QuaternionD qd && fi.FieldType == typeof(Quaternion)) v = (Quaternion)qd;
            else if (v is Quaternion uq && fi.FieldType == typeof(QuaternionD)) v = (QuaternionD)uq;
            else if (v is IConvertible && fi.FieldType.IsPrimitive && v.GetType() != fi.FieldType) v = Convert.ChangeType(v, fi.FieldType);
            fi.SetValue(o, v);
        }

        private double SurfaceHeight(Vector3d dir) =>
            _heights != null ? _heights.Height(new Double3(dir.x, dir.y, dir.z)) : _pqs.GetSurfaceHeight(dir);

        private PQ Make(Node n)
        {
            var go = new GameObject(n.Name);
            go.SetActive(false); // the PQ component never wakes or updates; stock & Parallax only read its fields
            go.transform.SetParent(_pqs.transform, false); // stock quads sit in the sphere's frame (world rotation = the body's)
            PQ quad = go.AddComponent<PQ>();
            Vector3d rel = n.Plane.normalized;
            Vector3d planet = rel * SurfaceHeight(rel);
            go.transform.localPosition = planet;
            double factor = 2.0 * n.Scale;
            SetField(F_SphereRoot, quad, _pqs);
            SetField(F_Subdivision, quad, n.Sub);
            SetField(F_PosPlane, quad, n.Plane);
            SetField(F_PosRel, quad, rel);
            SetField(F_PosPlanet, quad, planet);
            SetField(F_ScalePlane, quad, n.Scale);
            SetField(F_QuadRot, quad, (QuaternionD)Quaternion.FromToRotation(Vector3.up, rel));
            SetField(F_QuadArea, quad, Math.Pow(_pqs.radius * 2.0, 2.0) * factor);
            SetField(F_IsVisible, quad, true);
            SetField(F_SubThresholdFactor, quad, 1.0);
            SetField(F_PrecisePos, quad, (Vector3d)go.transform.position);
            Matrix4x4 m = Matrix4x4.TRS(n.Plane, n.RootRot, Vector3d.one * factor);
            Vector3[] cache = PQS.cacheVerts;
            var verts = new Vector3[cache.Length];
            SetField(F_Verts, quad, verts);
            var vb = (PQS.VertexBuildData)VbData.GetValue(null);
            bool runStock = _lcs.Count > 0 && n.Sub == _pqs.maxLevel;
            SyncDugChunks();
            // a recipe's caves open the ground like digs: their open spots join the dug chunks for this quad (no scatter over them)
            int dugBefore = _dugChunks.Count;
            if (_plx && n.Sub >= _minSub) AddCaveOpenings(planet, n.Scale * _pqs.radius * 1.5);
            bool hasDug = _dugChunks.Count > 0 && QuadOverlapsDig(planet, n.Scale * _pqs.radius * 1.6);
            if (runStock) foreach (PQSLandControl lc in _lcs) lc.OnQuadPreBuild(quad);
            foreach (PQSMod mk in _masks) mk.OnQuadPreBuild(quad);
            var uvs = _plx ? new Vector3[cache.Length] : null;
            for (int i = 0; i < cache.Length; i++)
            {
                Vector3d dir = ((Vector3d)m.MultiplyPoint3x4(cache[i])).normalized;
                vb.allowScatter = true;
                double h = SurfaceHeight(dir);
                verts[i] = dir * h - planet;
                vb.buildQuad = quad;
                vb.vertIndex = i;
                vb.directionFromCenter = dir;
                MapCoords(vb);
                bool stockAllow = vb.allowScatter;
                if (hasDug && IsDugAt(new Double3(dir.x, dir.y, dir.z), h)) vb.allowScatter = false;
                if (runStock) foreach (PQSLandControl lc in _lcs) lc.OnVertexBuild(vb);
                vb.allowScatter = stockAllow;
                foreach (PQSMod mk in _masks) mk.OnVertexBuild(vb);
                if (uvs != null) uvs[i] = new Vector3((float)vb.u, (float)vb.v, vb.allowScatter ? 1f : 0f);
            }
            vb.buildQuad = null;
            if (runStock) foreach (PQSLandControl lc in _lcs) lc.OnQuadBuilt(quad);
            foreach (PQSMod mk in _masks) mk.OnQuadBuilt(quad);
            if (_plx && hasDug) ApplyDigBlockMap(quad, planet, n.Scale * _pqs.radius * 1.6);
            if (_dugChunks.Count > dugBefore) _dugChunks.RemoveRange(dugBefore, _dugChunks.Count - dugBefore);
            if (_plx) FeedParallax(quad, n, verts, uvs, planet);
            if (runStock)
            {
                Fire(quad, F_OnVisible);
                bool allow = _pqs.quadAllowBuild; double speed = _pqs.targetSpeed;
                _pqs.quadAllowBuild = true; _pqs.targetSpeed = 0;
                try { Fire(quad, F_OnUpdate); } finally { _pqs.quadAllowBuild = allow; _pqs.targetSpeed = speed; }
            }
            return quad;
        }

        private static void Fire(PQ quad, FieldInfo fi) { var d = fi?.GetValue(quad) as PQ.QuadDelegate; d?.Invoke(quad); }

        // PQS.BuildVertexMapCoords exactly: longitude from asin(x) (z >= 0) or pi - asin(x), u = lon / 2pi, v = lat / pi + 0.5
        private static void MapCoords(PQS.VertexBuildData vb)
        {
            Vector3d d = vb.directionFromCenter;
            double lat = Math.Asin(d.y); if (double.IsNaN(lat)) lat = Math.PI / 2.0;
            Vector3d xz = new Vector3d(d.x, 0.0, d.z).normalized;
            double lon = xz.magnitude > 0.0 ? (xz.z < 0.0 ? Math.PI - Math.Asin(xz.x / xz.magnitude) : Math.Asin(xz.x / xz.magnitude)) : 0.0;
            vb.latitude = lat; vb.longitude = lon;
            vb.u = lon / Math.PI * 0.5; vb.v = lat / Math.PI + 0.5;
        }

        private void FeedParallax(PQ quad, Node n, Vector3[] verts, Vector3[] uvs, Vector3d planet)
        {
            GameObject go = quad.gameObject;
            var mesh = new Mesh { name = n.Name };
            mesh.vertices = verts;
            mesh.triangles = PQS.cacheIndices[0];
            var cols = new Color[verts.Length];
            double vmin = double.MaxValue, vmax = double.MinValue;
            for (int i = 0; i < verts.Length; i++)
            {
                Vector3d d = ((Vector3d)verts[i] + planet);
                double h = d.magnitude - _pqs.radius;
                vmin = Math.Min(vmin, h); vmax = Math.Max(vmax, h);
                cols[i] = Colour(d);
            }
            mesh.colors = cols;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.enabled = false; // ours draws the ground; the renderer only gives Parallax its local-to-world matrix
            SetField(F_Mesh, quad, mesh);
            SetField(F_MeshRenderer, quad, mr);
            SetField(F_VertMin, quad, vmin);
            SetField(F_VertMax, quad, vmax);
            SetField(F_ScaleFactor, quad, 2.0 * n.Scale);
            SetField(F_PlaneRot, quad, (QuaternionD)n.RootRot);
            if (F_Plane != null) F_Plane.SetValue(quad, Enum.ToObject(F_Plane.FieldType, n.Plane0));
            var dict = _plxQuadUVs?.GetValue(null) as System.Collections.IDictionary;
            if (dict != null) dict[quad] = uvs;
            _plxOnVisibleBuilt?.Invoke(null, new object[] { quad });
            // Because our stand-in MeshRenderer is disabled (mr.isVisible == false), tell Parallax not to skip evaluation
            if (_plxIgnoreVis != null && _plxQuadData?.GetValue(null) is System.Collections.IDictionary qd && qd.Contains(quad))
                _plxIgnoreVis.SetValue(qd[quad], true);
        }

        private float[] _ch;
        private Color Colour(Vector3d p)
        {
            if (_stack == null) return Color.white;
            float[] c = _ch ?? (_ch = new float[PqsStack.Channels]);
            _stack.Sample(new Double3(p.x, p.y, p.z), c);
            return new Color(c[0], c[1], c[2], c[3]);
        }

        private bool QuadOverlapsDig(Vector3d planet, double reach)
        {
            var qc = new Double3(planet.x, planet.y, planet.z);
            for (int i = 0; i < _dugChunks.Count; i++)
                if ((qc - _dugChunks[i].Center).Length <= reach + _dugChunks[i].Half) return true;
            return false;
        }

        /// <summary>Where the volume stage (a recipe's caves) reaches the ground within <paramref name="reach"/> of the quad,
        /// the open spots on a 2 m grid, added to the dug chunks as small balls.</summary>
        private void AddCaveOpenings(Vector3d planet, double reach)
        {
            if (_field == null || _field.Volume == null) return;
            Double3 c = new Double3(planet.x, planet.y, planet.z).Normalized;
            if (!_field.Volume(c * SurfaceHeight(new Vector3d(c.X, c.Y, c.Z)), reach + 50)) return;
            Double3 ax = Double3.Cross(c, Math.Abs(c.Y) < 0.9 ? new Double3(0, 1, 0) : new Double3(1, 0, 0)).Normalized, ay = Double3.Cross(c, ax);
            double r = _pqs.radius;
            const double Cell = 48, Step = 2;
            int cells = (int)Math.Ceiling(reach / Cell);
            for (int cy = -cells; cy < cells; cy++) for (int cx = -cells; cx < cells; cx++)
            {
                Double3 cd = (c * r + ax * ((cx + 0.5) * Cell) + ay * ((cy + 0.5) * Cell)).Normalized;
                double ch = SurfaceHeight(new Vector3d(cd.X, cd.Y, cd.Z));
                if (!_field.Volume(cd * ch, Cell)) continue;
                int k = (int)(Cell / Step);
                for (int j = 0; j < k; j++) for (int i = 0; i < k; i++)
                {
                    Double3 d = (c * r + ax * (cx * Cell + (i + 0.5) * Step) + ay * (cy * Cell + (j + 0.5) * Step)).Normalized;
                    double h = SurfaceHeight(new Vector3d(d.X, d.Y, d.Z));
                    if (IsDugAt(d, h)) _dugChunks.Add((d * h, Step));
                }
            }
        }

        private bool IsDugAt(Double3 dir, double h)
        {
            if (_field == null || _field.Edits.IsEmpty && _field.Volume == null) return false;
            return _field.Evaluate(dir * (h - 0.15)) <= 0 || _field.Evaluate(dir * (h - 1.0)) <= 0 || _field.Evaluate(dir * (h - 2.5)) <= 0;
        }

        /// <summary>
        /// Builds a per-quad Parallax blockMap (PQSMod_MapDecalVertexRemoveScatter) masking out every dug area overlapping this
        /// quad to ~0.5-2 m resolution, compositing with any existing KSC decal mask on the same quad.
        /// </summary>
        private void ApplyDigBlockMap(PQ quad, Vector3d planet, double reach)
        {
            if (_plxDecal == null || _plxMaskedQuads == null || _allScatters == null || _allScatters.Count == 0 || _field == null) return;
            var qc = new Double3(planet.x, planet.y, planet.z);
            var sum = new Double3(0, 0, 0);
            int count = 0;
            for (int i = 0; i < _dugChunks.Count; i++)
                if ((qc - _dugChunks[i].Center).Length <= reach + _dugChunks[i].Half) { sum = sum + _dugChunks[i].Center; count++; }
            if (count == 0) return;
            Double3 centerDir = (sum * (1.0 / count)).Normalized;
            double maxDist = 12.0;
            Double3 centerPt = centerDir * _pqs.radius;
            for (int i = 0; i < _dugChunks.Count; i++)
                if ((qc - _dugChunks[i].Center).Length <= reach + _dugChunks[i].Half)
                {
                    double d = (_dugChunks[i].Center.Normalized * _pqs.radius - centerPt).Length + _dugChunks[i].Half;
                    if (d > maxDist) maxDist = d;
                }
            double maskRadius = Math.Min(Math.Max(16.0, maxDist + 8.0), reach * 1.5);
            double r = _pqs.radius;

            // Coarse 16x16 pass to centre the blockMap on the actual dug surface rather than the 16 m chunk centres
            Quaternion rot0 = Quaternion.FromToRotation(new Vector3((float)centerDir.X, (float)centerDir.Y, (float)centerDir.Z), Vector3.up);
            Quaternion invRot0 = Quaternion.Inverse(rot0);
            var dugSum = new Double3(0, 0, 0);
            int dugHits = 0;
            for (int py = 0; py < 16; py++)
            {
                double tz = (((py + 0.5) / 16.0) * 2.0 - 1.0) * maskRadius / r;
                for (int px = 0; px < 16; px++)
                {
                    double tx = (((px + 0.5) / 16.0) * 2.0 - 1.0) * maskRadius / r;
                    double ty = Math.Sqrt(Math.Max(0.0, 1.0 - tx * tx - tz * tz));
                    Vector3 d3 = (invRot0 * new Vector3((float)tx, (float)ty, (float)tz)).normalized;
                    var dir = new Double3(d3.x, d3.y, d3.z);
                    double h = _heights != null ? _heights.Height(dir) : _pqs.GetSurfaceHeight(new Vector3d(dir.X, dir.Y, dir.Z));
                    if (IsDugAt(dir, h)) { dugSum = dugSum + dir; dugHits++; }
                }
            }
            if (dugHits > 0) centerDir = dugSum.Normalized;

            Quaternion rot = Quaternion.FromToRotation(new Vector3((float)centerDir.X, (float)centerDir.Y, (float)centerDir.Z), Vector3.up);
            Quaternion invRot = Quaternion.Inverse(rot);

            // Check if this quad already had a KSC mask so we can preserve it inside our mask
            var dict = _plxMaskedQuads.GetValue(null) as System.Collections.IDictionary;
            if (dict == null) return;
            object existing = dict.Contains(quad) ? dict[quad] : null;
            Texture2D existingTex = existing != null ? _plxDecalTex?.GetValue(existing) as Texture2D : null;
            Quaternion existingRot = existing != null && _plxDecalRot?.GetValue(existing) is Quaternion er ? er : Quaternion.identity;
            double existingRad = existing != null && _plxDecalRadius?.GetValue(existing) is double erd ? erd : 0;

            const int Res = 64;
            var dugGrid = new bool[Res * Res];
            var existingBlocked = new bool[Res * Res];
            bool anyDug = false;
            bool canReadExisting = existingTex != null && existingTex.isReadable && existingRad > 0;
            for (int py = 0; py < Res; py++)
            {
                double v = (py + 0.5) / Res;
                double tz = (v * 2.0 - 1.0) * maskRadius / r;
                for (int px = 0; px < Res; px++)
                {
                    double u = (px + 0.5) / Res;
                    double tx = (u * 2.0 - 1.0) * maskRadius / r;
                    double ty = Math.Sqrt(Math.Max(0.0, 1.0 - tx * tx - tz * tz));
                    Vector3 d3 = (invRot * new Vector3((float)tx, (float)ty, (float)tz)).normalized;
                    var dir = new Double3(d3.x, d3.y, d3.z);
                    double h = _heights != null ? _heights.Height(dir) : _pqs.GetSurfaceHeight(new Vector3d(dir.X, dir.Y, dir.Z));
                    int idx = py * Res + px;
                    if (IsDugAt(dir, h)) { dugGrid[idx] = true; anyDug = true; }
                    if (canReadExisting)
                    {
                        Vector3 vr = existingRot * d3;
                        float ku = (float)((vr.x * r / existingRad + 1.0) * 0.5);
                        float kv = (float)((vr.z * r / existingRad + 1.0) * 0.5);
                        if (ku >= 0f && ku <= 1f && kv >= 0f && kv <= 1f)
                            existingBlocked[idx] = existingTex.GetPixelBilinear(ku, kv).g <= 0.01f;
                    }
                }
            }
            if (!anyDug) return;

            // Dilate dug pixels by ~4.5 m so large boulders/slabs whose pivots sit outside the hole rim don't overhang into it
            double pixelSize = 2.0 * maskRadius / Res;
            int dilate = Math.Max(1, Math.Min(8, (int)Math.Ceiling(4.5 / Math.Max(0.1, pixelSize))));
            int d2 = dilate * dilate;
            var pixels = new Color32[Res * Res];
            int blockedCount = 0;
            for (int py = 0; py < Res; py++)
            {
                for (int px = 0; px < Res; px++)
                {
                    int idx = py * Res + px;
                    bool blocked = existingBlocked[idx] || dugGrid[idx];
                    if (!blocked)
                    {
                        int y0 = Math.Max(0, py - dilate), y1 = Math.Min(Res - 1, py + dilate);
                        int x0 = Math.Max(0, px - dilate), x1 = Math.Min(Res - 1, px + dilate);
                        for (int ny = y0; ny <= y1 && !blocked; ny++)
                        {
                            int dy = ny - py;
                            for (int nx = x0; nx <= x1; nx++)
                            {
                                int dx = nx - px;
                                if (dx * dx + dy * dy <= d2 && dugGrid[ny * Res + nx]) { blocked = true; break; }
                            }
                        }
                    }
                    if (blocked) blockedCount++;
                    // Parallax blockMap: black (0) = blocked, white (255) = allowed (matches PQSMod_MapDecalVertexRemoveScatter.OnVertexBuild)
                    byte val = blocked ? (byte)0 : (byte)255;
                    pixels[idx] = new Color32(val, val, val, 255);
                }
            }

            var tex = new Texture2D(Res, Res, TextureFormat.RGBA32, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            Component decal = quad.gameObject.AddComponent(_plxDecal);
            _plxDecalNormPos?.SetValue(decal, new Vector3d(centerDir.X, centerDir.Y, centerDir.Z));
            _plxDecalRot?.SetValue(decal, rot);
            _plxDecalRadius?.SetValue(decal, maskRadius);
            _plxDecalTex?.SetValue(decal, tex);
            _plxDecalBlocked?.SetValue(decal, _allScatters);
            dict[quad] = decal;
            _digMasks[quad] = tex;
            Debug.Log("[VolumetricAsteroids] dig scatter mask on " + quad.name + ": radius " + maskRadius.ToString("F1") + " m, blocked " + blockedCount + "/" + (Res * Res) + " px");
        }

        private void Drop(PQ quad)
        {
            if (quad == null) return;
            if (_plx)
                try
                {
                    _plxOnDestroyed?.Invoke(null, new object[] { quad });
                    (_plxQuadUVs?.GetValue(null) as System.Collections.IDictionary)?.Remove(quad);
                    if (_digMasks.TryGetValue(quad, out Texture2D tex))
                    {
                        (_plxMaskedQuads?.GetValue(null) as System.Collections.IDictionary)?.Remove(quad);
                        if (tex != null) UnityEngine.Object.Destroy(tex);
                        _digMasks.Remove(quad);
                    }
                    Mesh mesh = quad.mesh; if (mesh != null) UnityEngine.Object.Destroy(mesh);
                }
                catch (Exception e) { Debug.LogException(e); }
            try { Fire(quad, F_OnDestroy); } catch (Exception e) { Debug.LogException(e); }
            foreach (PQSMod mk in _masks) try { mk.OnQuadDestroy(quad); } catch (Exception e) { Debug.LogException(e); }
            // Parallax's CollisionManager parents pooled collider GameObjects to the quad's transform and returns them to its pool
            // on the next frame; disable and detach them before destroying our stand-in GameObject so we neither destroy Parallax's
            // pool objects nor leave active colliders orphaned for a frame.
            if (_plx)
            {
                for (int i = quad.transform.childCount - 1; i >= 0; i--)
                {
                    Transform ch = quad.transform.GetChild(i);
                    ch.gameObject.SetActive(false);
                    ch.SetParent(null, true);
                }
            }
            UnityEngine.Object.Destroy(quad.gameObject);
        }

        public void Clear()
        {
            _pending.Clear();
            _pendingIndex = 0;
            foreach (PQ q in _quads.Values) Drop(q);
            _quads.Clear();
            _maxLevelQuads.Clear();
            _planned = false;
        }

        public int Count => _quads.Count;
    }
}
