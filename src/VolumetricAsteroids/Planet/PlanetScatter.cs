using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Stock PQSLandControl scatter on a replaced body. With the sphere off no PQ quads are built, so nothing calls the land control's
    /// quad hooks. Here the max-level quads stock would build near the vessel are made the way PQS makes them (same names, plane
    /// positions, rotations, areas and vertices, from PQS.SetupQuad / PQ.Subdivide / PQ.SetupQuad), kept inactive (no PQ logic runs),
    /// and fed through stock's own hooks: OnQuadPreBuild, OnVertexBuild per vertex after the stock height pass, OnQuadBuilt. Stock then
    /// places its scatter (seed + quad name hash, density, Random positions, colliders) exactly as it would; quads leaving the range
    /// fire onDestroy so stock returns the scatter to its cache.
    /// </summary>
    public sealed class PlanetScatter
    {
        private const double Range = 3000; // m from the vessel to a quad's edge
        private static readonly BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly FieldInfo VbData = typeof(PQS).GetField("vbData", BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public);

        private readonly PQS _pqs;
        private readonly List<PQSLandControl> _lcs;
        private readonly Dictionary<string, PQ> _quads = new Dictionary<string, PQ>();
        private float _next;

        private PlanetScatter(PQS pqs, List<PQSLandControl> lcs) { _pqs = pqs; _lcs = lcs; }

        public static PlanetScatter For(PQS pqs)
        {
            if (!PQS.Global_AllowScatter || VbData == null || PQS.cacheVerts == null) return null;
            var lcs = pqs.GetComponentsInChildren<PQSLandControl>(true).Where(m => m.sphere == pqs && m.modEnabled && m.createScatter && m.scatters != null && m.scatters.Length > 0).ToList();
            return lcs.Count == 0 ? null : new PlanetScatter(pqs, lcs);
        }

        private struct Node { public string Name; public Vector3d Plane; public Quaternion RootRot; public double Scale; public int Sub; }

        public void Update(Vector3 vesselWorld)
        {
            if (Time.time < _next) return;
            _next = Time.time + 0.5f;
            Vector3 l = _pqs.transform.InverseTransformPoint(vesselWorld);
            Vector3d at = new Vector3d(l.x, l.y, l.z).normalized;
            double r = _pqs.radius;
            int max = _pqs.maxLevel;
            var want = new List<Node>();
            var roots = new[] { (" Xp", Vector3d.right), (" Xn", Vector3d.left), (" Yp", Vector3d.up), (" Yn", Vector3d.down), (" Zp", Vector3d.forward), (" Zn", Vector3d.back) };
            var stack = new Stack<Node>();
            foreach (var (n, p) in roots)
                stack.Push(new Node { Name = _pqs.gameObject.name + n, Plane = p.normalized, RootRot = Quaternion.FromToRotation(Vector3.up, p.normalized), Scale = 1.0, Sub = 0 });
            while (stack.Count > 0)
            {
                Node q = stack.Pop();
                double ang = Math.Acos(Math.Max(-1, Math.Min(1, Vector3d.Dot(q.Plane.normalized, at))));
                if (ang * r > q.Scale * r * 1.5 + Range) continue;
                if (q.Sub == max) { want.Add(q); continue; }
                for (int i = 0; i < 4; i++)
                {
                    Vector3d off = QuaternionD(q.RootRot) * new Vector3d((i % 2 - 0.5) * q.Scale, 0.0, (i / 2 - 0.5) * q.Scale);
                    stack.Push(new Node { Name = q.Name + i, Plane = q.Plane + off, RootRot = q.RootRot, Scale = q.Scale * 0.5, Sub = q.Sub + 1 });
                }
            }
            var keep = new HashSet<string>(want.Select(w => w.Name));
            foreach (string k in _quads.Keys.Where(k => !keep.Contains(k)).ToList()) { Drop(_quads[k]); _quads.Remove(k); }
            foreach (Node n in want)
                if (!_quads.ContainsKey(n.Name))
                    try { _quads[n.Name] = Make(n); } catch (Exception e) { Debug.LogException(e); }
        }

        private static QuaternionD QuaternionD(Quaternion q) => new QuaternionD(q.x, q.y, q.z, q.w);

        private static void Set(object o, string f, object v)
        {
            FieldInfo fi = o.GetType().GetField(f, All);
            if (v is Vector3d d && fi.FieldType == typeof(Vector3)) v = (Vector3)d;
            else if (v is QuaternionD qd && fi.FieldType == typeof(Quaternion)) v = (Quaternion)qd;
            fi.SetValue(o, v);
        }
        private static T Get<T>(object o, string f) => (T)o.GetType().GetField(f, All).GetValue(o);

        private PQ Make(Node n)
        {
            var go = new GameObject(n.Name);
            go.SetActive(false); // the PQ component never wakes or updates; stock only reads its fields
            go.transform.parent = _pqs.transform;
            PQ quad = go.AddComponent<PQ>();
            Vector3d rel = n.Plane.normalized;
            Vector3d planet = rel * _pqs.GetSurfaceHeight(rel);
            go.transform.localPosition = planet;
            double factor = 1.0 / Math.Pow(2.0, n.Sub - 1);
            Set(quad, "sphereRoot", _pqs);
            Set(quad, "subdivision", n.Sub);
            Set(quad, "positionPlanePosition", n.Plane);
            Set(quad, "positionPlanetRelative", rel);
            Set(quad, "positionPlanet", planet);
            Set(quad, "scalePlaneRelative", n.Scale);
            Set(quad, "quadRotation", (QuaternionD)Quaternion.FromToRotation(Vector3.up, rel));
            Set(quad, "quadArea", Math.Pow(_pqs.radius * 2.0, 2.0) * factor);
            Matrix4x4 m = Matrix4x4.TRS(n.Plane, n.RootRot, Vector3d.one * factor);
            Vector3[] cache = PQS.cacheVerts;
            var verts = new Vector3[cache.Length];
            Set(quad, "verts", verts);
            var vb = (PQS.VertexBuildData)VbData.GetValue(null);
            foreach (PQSLandControl lc in _lcs) lc.OnQuadPreBuild(quad);
            for (int i = 0; i < cache.Length; i++)
            {
                Vector3d dir = ((Vector3d)m.MultiplyPoint3x4(cache[i])).normalized;
                vb.allowScatter = true;
                double h = _pqs.GetSurfaceHeight(dir);
                verts[i] = dir * h - planet;
                vb.buildQuad = quad;
                foreach (PQSLandControl lc in _lcs) lc.OnVertexBuild(vb);
            }
            vb.buildQuad = null;
            foreach (PQSLandControl lc in _lcs) lc.OnQuadBuilt(quad);
            Fire(quad, "onVisible");
            bool allow = _pqs.quadAllowBuild; double speed = _pqs.targetSpeed;
            _pqs.quadAllowBuild = true; _pqs.targetSpeed = 0;
            try { Fire(quad, "onUpdate"); } finally { _pqs.quadAllowBuild = allow; _pqs.targetSpeed = speed; }
            return quad;
        }

        private static void Fire(PQ quad, string f) { var d = Get<PQ.QuadDelegate>(quad, f); d?.Invoke(quad); }

        private static void Drop(PQ quad)
        {
            if (quad == null) return;
            try { Fire(quad, "onDestroy"); } catch (Exception e) { Debug.LogException(e); }
            UnityEngine.Object.Destroy(quad.gameObject);
        }

        public void Clear()
        {
            foreach (PQ q in _quads.Values) Drop(q);
            _quads.Clear();
        }

        public int Count => _quads.Count;
    }
}
