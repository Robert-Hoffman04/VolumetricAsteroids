using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Gaps where pieces of different detail meet, on real rocks, while the camera comes in: test word "seams".
    public partial class RenderTest
    {
        private IEnumerator Seams()
        {
            yield return SeamsOf("C", () => Spawn(UntrackedObjectClass.C, 20012));
            yield return SeamsOf("E", () => Spawn(UntrackedObjectClass.E, 20014));
            ConfigNode n = GameDatabase.Instance.GetConfigNodes(ShapeRecipe.NodeName).First(c => c.GetValue("name") == "devKilometre").CreateCopy();
            n.name = ShapeRecipe.NodeName;
            n.SetValue("classes", "F");
            Recipes.All.Clear();
            Recipes.All.Add(ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n)));
            try { yield return SeamsOf("1 km", () => Spawn(UntrackedObjectClass.F, 31337, 1, 1100)); }
            finally { Recipes.Reload(); }
        }

        private IEnumerator SeamsOf(string t, Func<IEnumerator> spawn)
        {
            yield return spawn();
            try
            {
                int worst = 0, sets = 0, withGaps = 0;
                var pairs = new Dictionary<string, int>();
                Vector3 dir = Sunny();
                foreach (Vector3 d in new[] { dir, Quaternion.AngleAxis(70, Vector3.up) * dir, Quaternion.AngleAxis(140, Vector3.right) * dir })
                {
                    double ground = SurfaceAlong(d);
                    for (double h = Math.Max(400, 3 * _m.Extent); h > 3; h *= 0.8)
                    {
                        Look(d, (float)(ground + h));
                        yield return Wait(300, "seams");
                        sets++;
                        var gaps = Open(out int edges, out string where);
                        int open = gaps.Values.Sum();
                        foreach (var g in gaps) pairs[g.Key] = (pairs.TryGetValue(g.Key, out int c) ? c : 0) + g.Value;
                        if (open > 0) withGaps++;
                        if (open > worst) { worst = open; Trace("NOTE seams " + t + " at " + S(h) + " m: " + open + " open edges of " + edges + ", " + _m.Surface.Pieces + " pieces; " + where); }
                    }
                }
                Check(worst == 0, "seams " + t + ": " + withGaps + " of " + sets + " sets have gaps, worst " + worst + " open edges; by levels meeting: "
                    + string.Join(", ", pairs.OrderByDescending(x => x.Value).Select(x => x.Key + " " + x.Value)));
            }
            finally
            {
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
            yield return new WaitForSecondsRealtime(2);
        }

        // Edges of the shown set without exactly one opposite partner, by the levels of the pieces that hold them.
        private Dictionary<string, int> Open(out int edges, out string where)
        {
            var count = new Dictionary<(long, long, long, long, long, long), int>();
            var owner = new Dictionary<(long, long, long, long, long, long), int>();
            foreach (var (key, mesh, origin) in _m.Surface.ShownMeshes())
            {
                Vector3[] v = mesh.vertices; int[] tri = mesh.triangles;
                var q = new (long, long, long)[v.Length];
                for (int i = 0; i < v.Length; i++)
                    q[i] = ((long)Math.Round(((double)v[i].x + origin.x) * 4096), (long)Math.Round(((double)v[i].y + origin.y) * 4096), (long)Math.Round(((double)v[i].z + origin.z) * 4096));
                for (int i = 0; i < tri.Length; i += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        var a = q[tri[i + k]]; var b = q[tri[i + (k + 1) % 3]];
                        var ab = (a.Item1, a.Item2, a.Item3, b.Item1, b.Item2, b.Item3); var ba = (b.Item1, b.Item2, b.Item3, a.Item1, a.Item2, a.Item3);
                        count.TryGetValue(ab, out int n); count[ab] = n + 1;
                        count.TryGetValue(ba, out n); count[ba] = n - 1;
                        owner[ab] = key.Level;
                    }
            }
            edges = count.Count / 2;
            var by = new Dictionary<string, int>();
            var sample = new List<string>();
            foreach (var kv in count)
            {
                if (kv.Value <= 0) continue; // each gap edge once, from the side that has it
                int lvl = owner.TryGetValue(kv.Key, out int l) ? l : -1;
                var p = new Vector3(kv.Key.Item1 / 4096f, kv.Key.Item2 / 4096f, kv.Key.Item3 / 4096f);
                // the levels of all shown nodes within a cell of the edge
                var near = _m.Surface.ShownMeshes().Where(x => Inside(x.Key, p)).Select(x => x.Key.Level).Distinct().OrderBy(x => x).ToList();
                string k = "level " + lvl + " edge, nodes there " + string.Join("/", near);
                by[k] = (by.TryGetValue(k, out int c) ? c : 0) + 1;
                if (sample.Count < 4) sample.Add("(" + p.x.ToString("F2") + ", " + p.y.ToString("F2") + ", " + p.z.ToString("F2") + ") " + k);
            }
            where = string.Join("; ", sample);
            return by;
        }

        private bool Inside(LodKey k, Vector3 p)
        {
            double size = _m.Field.ChunkSize * (1 << k.Level), pad = _m.Field.VoxelSize * (1 << k.Level);
            return p.x >= k.Coord.X * size - pad && p.x <= (k.Coord.X + 1) * size + pad && p.y >= k.Coord.Y * size - pad && p.y <= (k.Coord.Y + 1) * size + pad
                && p.z >= k.Coord.Z * size - pad && p.z <= (k.Coord.Z + 1) * size + pad;
        }
    }
}
