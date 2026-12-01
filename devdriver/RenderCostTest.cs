using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // The cost of drawing every piece at full detail all the time, against the detail levels: test word "cost".
    public partial class RenderTest
    {
        private IEnumerator Cost()
        {
            Trace("NOTE cost: vsync off, no frame limit, " + Screen.width + "x" + Screen.height + ", " + SystemInfo.graphicsDeviceName + ", " + SystemInfo.processorType);
            yield return CostOf("C", () => Spawn(UntrackedObjectClass.C, 20012));
            yield return CostOf("E", () => Spawn(UntrackedObjectClass.E, 20014));
            ConfigNode n = GameDatabase.Instance.GetConfigNodes(ShapeRecipe.NodeName).First(c => c.GetValue("name") == "devKilometre").CreateCopy();
            n.name = ShapeRecipe.NodeName;
            n.SetValue("classes", "F");
            Recipes.All.Clear();
            Recipes.All.Add(ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n)));
            try { yield return CostOf("1 km", () => Spawn(UntrackedObjectClass.F, 31337, 1, 1100)); }
            finally { Recipes.Reload(); }
        }

        private IEnumerator CostOf(string t, Func<IEnumerator> spawn)
        {
            double before = Settings.DetailDistance;
            yield return spawn();
            Trace("NOTE cost " + t + ": reaches " + S(_m.Extent) + " m, voxel " + S(_m.Field.VoxelSize) + " m, recipe " + _m.RecipeName);
            Vector3 dir = Sunny();
            double ground = SurfaceAlong(dir);
            var views = new[] { ("near, 20 m off", 20.0), ("one radius off", Math.Max(50, _m.Extent)), ("far, " + S(Math.Max(3000, 4 * _m.Extent)) + " m off", Math.Max(3000, 4 * _m.Extent)) };
            try
            {
                // nothing of ours drawn, for the frame time without the rock
                Look(dir, (float)(ground + 20)); yield return Wait(120, "settle");
                var shown = Pieces().ToList();
                foreach (var r in shown) r.enabled = false;
                yield return Frames(); float empty = _median, emptyP = _p95;
                foreach (var r in shown) r.enabled = true;
                Trace("NOTE cost " + t + " rock not drawn, near: median frame " + S(empty) + " ms, 95th " + S(emptyP) + " ms");
                foreach (bool full in new[] { false, true })
                {
                    Settings.DetailDistance = full ? 1e9 : before;
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    Look(dir, (float)(ground + views[0].Item2));
                    bool ok = true;
                    yield return Wait(900, "full set", b => ok = b);
                    if (!Check(ok, t + (full ? " full detail" : " detail levels") + " set made in " + S(watch.Elapsed.TotalSeconds) + " s (last set's work " + S(_m.Surface.LastBuildMs) + " ms)")) break;
                    foreach (var (name, h) in views)
                    {
                        Look(dir, (float)(ground + h));
                        yield return Wait(900, "settle");
                        GC.Collect();
                        yield return Frames();
                        Trace("NOTE cost " + t + (full ? " FULL  " : " LEVELS") + " " + name + ": " + _m.Surface.Pieces + " pieces, " + _m.Surface.Triangles + " triangles, "
                            + MeshMB() + " MB of meshes, median frame " + S(_median) + " ms, 95th " + S(_p95) + " ms, process " + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20) + " MB");
                    }
                }
            }
            finally
            {
                Settings.DetailDistance = before;
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
            yield return new WaitForSecondsRealtime(2);
        }

        private IEnumerable<MeshRenderer> Pieces() => _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.enabled && r.name == "piece");

        private string MeshMB()
        {
            long bytes = 0;
            foreach (var r in Pieces())
            {
                Mesh m = r.GetComponent<MeshFilter>()?.sharedMesh;
                if (m == null) continue;
                int stride = 0;
                foreach (VertexAttributeDescriptor d in m.GetVertexAttributes())
                    stride += d.dimension * (d.format == VertexAttributeFormat.Float32 || d.format == VertexAttributeFormat.UInt32 || d.format == VertexAttributeFormat.SInt32 ? 4
                        : d.format == VertexAttributeFormat.Float16 || d.format == VertexAttributeFormat.UNorm16 || d.format == VertexAttributeFormat.SNorm16
                          || d.format == VertexAttributeFormat.UInt16 || d.format == VertexAttributeFormat.SInt16 ? 2 : 1);
                long idx = 0;
                for (int s = 0; s < m.subMeshCount; s++) idx += (long)m.GetIndexCount(s);
                bytes += (long)m.vertexCount * stride + idx * (m.indexFormat == IndexFormat.UInt32 ? 4 : 2);
            }
            return S(bytes / 1048576.0);
        }

        // like Settle, with a longer limit: a full set of a big rock takes a while
        private IEnumerator Wait(float max, string what, Action<bool> done = null)
        {
            float end = Time.realtimeSinceStartup + max;
            for (int calm = 0; calm < 4;)
            {
                float note = Time.realtimeSinceStartup + 30;
                while (_m.Surface.Busy && Time.realtimeSinceStartup < end)
                {
                    if (Time.realtimeSinceStartup > note) { note += 30; Trace("NOTE " + what + ": still building, " + _m.Surface.Pieces + " pieces shown, process " + (System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 >> 20) + " MB"); }
                    yield return null;
                }
                if (Time.realtimeSinceStartup >= end) { Trace("NOTE " + what + " not done in " + max + " s"); done?.Invoke(false); yield break; }
                yield return null;
                calm = _m.Surface.Busy ? 0 : calm + 1;
            }
            done?.Invoke(true);
        }

        private float _p95;
    }
}
