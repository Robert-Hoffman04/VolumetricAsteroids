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
        private readonly PqsStack _stack; // our mod stack: the vertex colours stock's quads carry
        private readonly List<PQSMod> _masks; // Parallax KSC decal: registers quads in maskedScattersPerQuad from its quad hooks, as on stock quads

        private PlanetScatter(PQS pqs, List<PQSLandControl> lcs, bool plx, int minSub, double maxRange, PqsStack stack, List<PQSMod> masks)
        {
            _pqs = pqs; _lcs = lcs; _plx = plx; _minSub = minSub; _maxRange = maxRange; _stack = stack; _masks = masks;
        }

        // Parallax (reflection, optional)
        private static Type _plxComp, _plxMod, _plxCfg, _plxStartPatch;
        private static FieldInfo _plxScatterBodies, _plxQuadData, _plxQuadUVs, _plxIgnoreVis;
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

        public static PlanetScatter For(PQS pqs, PqsStack stack = null)
        {
            if (!PQS.Global_AllowScatter || VbData == null || PQS.cacheVerts == null) return null;
            var lcs = pqs.GetComponentsInChildren<PQSLandControl>(true).Where(m => m.sphere == pqs && m.modEnabled && m.createScatter && m.scatters != null && m.scatters.Length > 0).ToList();
            object plxBody = GetParallaxScatterBody(pqs);
            bool plx = plxBody != null;
            int minSub = pqs.maxLevel;
            double maxRange = StockRange;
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

                // Find the furthest scatter range configured for this body
                var fastScatters = plxBody.GetType().GetField("fastScatters", All)?.GetValue(plxBody) as Array;
                if (fastScatters != null)
                {
                    foreach (object sc in fastScatters)
                    {
                        if (sc == null) continue;
                        object dp = sc.GetType().GetField("distributionParams", All)?.GetValue(sc);
                        if (dp != null && dp.GetType().GetField("range", All)?.GetValue(dp) is float r && r > maxRange)
                            maxRange = r;
                    }
                }
                if (maxRange > MaxParallaxRange) maxRange = MaxParallaxRange;
                Debug.Log("[VolumetricAsteroids] " + pqs.name + ": Parallax scatter fed from stand-in quads (sub " + minSub + ".." + pqs.maxLevel + ", range " + maxRange.ToString("F0") + " m)");
            }
            var masks = plx ? pqs.GetComponentsInChildren<PQSMod>(true).Where(m => m.sphere == pqs && m.modEnabled && m.GetType().FullName == "Parallax.PQS_Mods.PQSMod_MapDecalVertexRemoveScatter").ToList() : new List<PQSMod>();
            return lcs.Count == 0 && !plx ? null : new PlanetScatter(pqs, lcs, plx, minSub, maxRange, stack, masks);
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
                        PQ q = Make(n);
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
            double r = _pqs.radius;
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
        }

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
            _stack != null ? _stack.Height(new Double3(dir.x, dir.y, dir.z)) : _pqs.GetSurfaceHeight(dir);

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
            SetField(F_IsBuilt, quad, true);
            SetField(F_SubThresholdFactor, quad, 1.0);
            SetField(F_PrecisePos, quad, (Vector3d)go.transform.position);
            Matrix4x4 m = Matrix4x4.TRS(n.Plane, n.RootRot, Vector3d.one * factor);
            Vector3[] cache = PQS.cacheVerts;
            var verts = new Vector3[cache.Length];
            SetField(F_Verts, quad, verts);
            var vb = (PQS.VertexBuildData)VbData.GetValue(null);
            bool runStock = _lcs.Count > 0 && n.Sub == _pqs.maxLevel;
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
                if (runStock) foreach (PQSLandControl lc in _lcs) lc.OnVertexBuild(vb);
                foreach (PQSMod mk in _masks) mk.OnVertexBuild(vb);
                if (uvs != null) uvs[i] = new Vector3((float)vb.u, (float)vb.v, vb.allowScatter ? 1f : 0f);
            }
            vb.buildQuad = null;
            if (runStock) foreach (PQSLandControl lc in _lcs) lc.OnQuadBuilt(quad);
            foreach (PQSMod mk in _masks) mk.OnQuadBuilt(quad);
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

        private void Drop(PQ quad)
        {
            if (quad == null) return;
            if (_plx)
                try
                {
                    _plxOnDestroyed?.Invoke(null, new object[] { quad });
                    (_plxQuadUVs?.GetValue(null) as System.Collections.IDictionary)?.Remove(quad);
                    Mesh mesh = quad.mesh; if (mesh != null) UnityEngine.Object.Destroy(mesh);
                }
                catch (Exception e) { Debug.LogException(e); }
            try { Fire(quad, F_OnDestroy); } catch (Exception e) { Debug.LogException(e); }
            foreach (PQSMod mk in _masks) try { mk.OnQuadDestroy(quad); } catch (Exception e) { Debug.LogException(e); }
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
