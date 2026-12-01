using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Holes while the camera moves around a rock as a player's does: every set that is swapped in is checked, not only settled ones.
    // Test word "holes".
    public partial class RenderTest
    {
        private IEnumerator Holes()
        {
            yield return PlayerCamera("XEU-043 player camera", UntrackedObjectClass.E, -23198575, 1);
            double was = Settings.FullDetailTriangles;
            Settings.FullDetailTriangles = 0;
            try { yield return PlayerCamera("XEU-043 player camera, detail levels", UntrackedObjectClass.E, -23198575, 1); }
            finally { Settings.FullDetailTriangles = was; }
            yield return PlayerCamera("E glowing player camera", UntrackedObjectClass.E, 20014, 2);
            yield return HolesOf("E glowing", () => Spawn(UntrackedObjectClass.E, 20014, 2));
            yield return HolesOf("XEU-043", () => Spawn(UntrackedObjectClass.E, -23198575));
            ConfigNode n = GameDatabase.Instance.GetConfigNodes(ShapeRecipe.NodeName).First(c => c.GetValue("name") == "devKilometre").CreateCopy();
            n.name = ShapeRecipe.NodeName;
            n.SetValue("classes", "F");
            Recipes.All.Clear();
            Recipes.All.Add(ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n)));
            try { yield return HolesOf("1 km", () => Spawn(UntrackedObjectClass.F, 31337, 1, 1100)); }
            finally { Recipes.Reload(); }
        }

        private IEnumerator HolesOf(string t, Func<IEnumerator> spawn)
        {
            yield return spawn();
            try
            {
                Trace("NOTE holes " + t + ": reaches " + S(_m.Extent) + " m, voxel " + S(_m.Field.VoxelSize) + " m, detail distance " + S(Settings.DetailDistance));
                AsteroidSurface s = _m.Surface;
                int sets = 0, withHoles = 0, worst = 0, undrawn = 0, seen = s.Swaps;
                var pairs = new Dictionary<string, int>();
                float start = Time.realtimeSinceStartup;
                Vector3 up = Sunny(), side = Vector3.Cross(up, Vector3.right).normalized;
                if (side.sqrMagnitude < 0.5f) side = Vector3.Cross(up, Vector3.forward).normalized;
                // circles at several heights, tilted, at about 30 degrees a second
                foreach (float h in new[] { 60f, 20f, 6f })
                    for (float a = 0, shot = 0; a < 360; a += 30 * Time.unscaledDeltaTime)
                    {
                        Vector3 dir = Quaternion.AngleAxis(a, Quaternion.AngleAxis(25, side) * up) * side;
                        Look(dir, (float)(SurfaceAlong(dir) + h));
                        yield return null;
                        if (a >= shot) { shot += 90; ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-holes-" + t.Replace(' ', '-') + "-" + h + "m-" + (int)a + ".png"); }
                        if (s.Swaps == seen) continue;
                        seen = s.Swaps; sets++;
                        string off = Undrawn();
                        if (off != null) { undrawn++; if (undrawn <= 3) Trace("NOTE holes " + t + ": pieces not drawn: " + off); }
                        var gaps = Open(out int edges, out string where);
                        int open = gaps.Values.Sum();
                        foreach (var g in gaps) pairs[g.Key] = (pairs.TryGetValue(g.Key, out int c) ? c : 0) + g.Value;
                        if (open > 0) withHoles++;
                        if (open > worst) { worst = open; Trace("NOTE holes " + t + " at " + S(h) + " m, " + S(a) + " deg: " + open + " open edges of " + edges + ", " + s.Pieces + " pieces; " + where); }
                        if (Time.realtimeSinceStartup - start > 240) break;
                    }
                Trace("NOTE holes " + t + ": " + sets + " sets in " + S(Time.realtimeSinceStartup - start) + " s");
                Check(undrawn == 0, "holes " + t + ": " + undrawn + " of " + sets + " sets have shown pieces that aren't drawn");
                Check(worst == 0, "holes " + t + ": " + withHoles + " of " + sets + " sets have holes, worst " + worst + " open edges; by levels meeting: "
                    + string.Join(", ", pairs.OrderByDescending(x => x.Value).Take(8).Select(x => x.Key + " " + x.Value)));
            }
            finally
            {
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
            yield return new WaitForSecondsRealtime(2);
        }
    
        // Shown pieces whose renderer is off, inactive, without our material, or set apart from the rest; null if none.
        private string Undrawn()
        {
            var shown = new HashSet<Mesh>(_m.Surface.ShownMeshes().Select(x => x.Mesh));
            var bad = new List<string>();
            Material first = null;
            foreach (MeshFilter f in _rock.GetComponentsInChildren<MeshFilter>(true))
            {
                if (f.sharedMesh == null || !shown.Contains(f.sharedMesh)) continue;
                shown.Remove(f.sharedMesh);
                var r = f.GetComponent<MeshRenderer>();
                Material m = r != null ? r.sharedMaterial : null;
                if (first == null) first = m;
                string why = r == null ? "no renderer" : !r.enabled ? "renderer off" : !r.gameObject.activeInHierarchy ? "inactive" : r.forceRenderingOff ? "rendering forced off"
                    : m == null ? "no material" : m.shader != first.shader ? "material " + m.name + "/" + m.shader.name + " not " + first.name + "/" + first.shader.name
                    : r.gameObject.layer != _m.StockRenderer.gameObject.layer ? "layer " + r.gameObject.layer : null;
                if (why != null) bad.Add(f.name + " " + why);
            }
            if (shown.Count > 0) bad.Add(shown.Count + " shown meshes have no object");
            int copies = _rock.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled).Select(r => r.sharedMaterial).Distinct().Count();
            if (copies > 1) bad.Add(copies + " different materials where all pieces share one");
            return bad.Count == 0 ? null : bad.Count + ": " + string.Join(", ", bad.Take(4));
        }

        // The game's own camera, steered as a player does around a rock next to the craft: what the surface takes as the eye,
        // and holes, with nothing of the test holding the camera.
        private IEnumerator PlayerCamera(string t, UntrackedObjectClass c, int seed, int state)
        {
            _rock = SpawnAsteroid("rock " + t, c, seed, 120, state);
            _rock.vesselRanges.orbit.load = 20000; _rock.vesselRanges.orbit.unload = 22000;
            yield return Until(() => _rock.loaded && _rock.rootPart != null && _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() != null, 60, "the rock");
            _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => _m.Shown || _m.HasFailed, 120, "the surface");
            if (!Check(_m.Shown, t + ": surface shown " + _m.Error)) yield break;
            try
            {
                FlightCamera cam = FlightCamera.fetch;
                FlightCamera.SetTarget(_rock);
                AsteroidSurface s = _m.Surface;
                int sets = 0, worst = 0, undrawn = 0, seen = s.Swaps; double worstEye = 0;
                float start = Time.realtimeSinceStartup;
                foreach (float k in new[] { 4f, 2f, 1.3f })
                {
                    cam.SetDistance((float)(_m.Extent * k));
                    for (float a = 0, shot = 0; a < 360; a += 30 * Time.unscaledDeltaTime)
                    {
                        FlightCamera.CamHdg = a * Mathf.Deg2Rad;
                        FlightCamera.CamPitch = Mathf.Sin(a * Mathf.Deg2Rad * 2) * 0.6f;
                        yield return null;
                        if (a >= shot) { shot += 120; ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-holes-" + t.Replace(' ', '-') + "-" + k + "-" + (int)a + ".png"); }
                        if (s.Swaps == seen) continue;
                        seen = s.Swaps; sets++;
                        string off = Undrawn();
                        if (off != null) { undrawn++; if (undrawn <= 3) Trace("NOTE holes " + t + ": pieces not drawn: " + off); }
                        int open = Open(out int edges, out string where).Values.Sum();
                        if (open > worst) { worst = open; Trace("NOTE holes " + t + " at " + k + " radii, " + S(a) + " deg: " + open + " open edges of " + edges + "; " + where); }
                        if (Time.realtimeSinceStartup - start > 200) break;
                    }
                    // held still: the surface's eye against where the camera that draws is
                    for (float until = Time.realtimeSinceStartup + 20; Time.realtimeSinceStartup < until && s.Busy;) yield return null;
                    for (int i = 0; i < 5; i++) yield return null;
                    while (s.Busy) yield return null;
                    Vector3 rock = s.transform.InverseTransformPoint(cam.mainCamera.transform.position);
                    Double3[] e = s.LastEyes;
                    double miss = e == null || e.Length == 0 ? double.MaxValue : (new Double3(rock.x, rock.y, rock.z) - e[0]).Length;
                    Trace("NOTE holes " + t + " at " + k + " radii: camera " + S(rock.magnitude) + " m from the centre, eye " + (e != null && e.Length > 0 ? S(e[0].Length) : "none") + " m, "
                        + (e?.Length ?? 0) + " eyes, off by " + S(miss) + " m; Camera.main " + (Camera.main != null ? Camera.main.name : "none") + ", FlightCamera.mainCamera " + cam.mainCamera.name
                        + ", craft " + S((FlightGlobals.ActiveVessel.transform.position - s.transform.position).magnitude) + " m from the centre, " + s.Pieces + " pieces");
                    worstEye = Math.Max(worstEye, miss);
                }
                if (s.Full) Check(s.Pieces > 0 && sets <= 1, t + ": full detail everywhere, " + s.Pieces + " pieces, " + s.Triangles + " triangles; sets made while the camera moved: " + sets);
                else Check(worstEye < Math.Max(_m.Field.ChunkSize * 0.25, 0.02 * 4 * _m.Extent) + 0.1, t + ": the surface's eye is the camera's place, off by " + S(worstEye) + " m at worst");
                Check(undrawn == 0, t + ": " + undrawn + " of " + sets + " sets have shown pieces that aren't drawn");
                Check(worst == 0, t + ": worst " + worst + " open edges in " + sets + " sets");
            }
            finally
            {
                FlightCamera.SetTarget(FlightGlobals.ActiveVessel);
                if (_rock != null) _rock.Die();
                _rock = null;
            }
            yield return new WaitForSecondsRealtime(2);
        }
    }
}
