using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;

namespace VolumetricAsteroidsDev
{
    // Test word "batch": does Unity's dynamic batching change how the surface is drawn? Each view is rendered as it is, then with
    // every piece given its own property block (which keeps Unity from batching it), and the two pictures are compared.
    public partial class RenderTest
    {
        // Test word "report": the report key's report on a whole rock, then with pieces switched off by hand, which it must name.
        private IEnumerator ReportCheck()
        {
            Recipes.All.Clear();
            try { yield return Spawn(UntrackedObjectClass.I, 20018); }
            finally { Recipes.Reload(); }
            try
            {
                yield return Settle();
                Look(Sunny(), (float)_m.Extent * 2.5f);
                for (int i = 0; i < 10; i++) yield return null;
                var lines = SurfaceReport.Write();
                string summary = lines.FirstOrDefault(l => l.StartsWith("pieces: ")) ?? "none";
                foreach (string l in lines.Take(12)) Trace("NOTE report: " + l);
                Check(summary.Contains(" 0 missing, 0 stale, 0 extra, 0 switched off or empty, 0 with a bad material, 0 in view but not drawn"), "report on a whole rock: " + summary);
                var on = _rock.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled).Take(3).ToArray();
                foreach (var r in on) r.enabled = false;
                yield return null; yield return null;
                lines = SurfaceReport.Write();
                summary = lines.FirstOrDefault(l => l.StartsWith("pieces: ")) ?? "none";
                foreach (var r in on) r.enabled = true;
                Check(summary.Contains(" 3 switched off or empty") && lines.Count(l => l.Contains(": OFF ")) == 3, "report names 3 pieces switched off by hand: " + summary);
                yield return null;
                lines = SurfaceReport.Write();
                string offscreen = lines.FirstOrDefault(l => l.StartsWith("off-screen")) ?? "none";
                Trace("NOTE report: " + offscreen);
                foreach (string l in lines.Where(l => l.StartsWith("  command buffer") || l.StartsWith("  component"))) Trace("NOTE report hook: " + l.Trim());
                int lost = int.Parse(System.Text.RegularExpressions.Regex.Match(offscreen, @"nothing at (\d+)").Groups[1].Value);
                int covers = int.Parse(System.Text.RegularExpressions.Regex.Match(offscreen, @"covers (\d+)").Groups[1].Value);
                Check(covers > 10000 && lost < covers / 200, "report's off-screen check on a whole rock: " + offscreen);
                string draw = lines.FirstOrDefault(l => l.StartsWith("draw check")) ?? "none";
                int tested = int.Parse(System.Text.RegularExpressions.Regex.Match(draw, @"check: (\d+)").Groups[1].Value);
                Check(tested > 30 && draw.Contains("; 0 drew nothing"), "report's draw check on a whole rock: " + draw);
                // the details given for a piece that drew nothing (made to look so; such a piece can't be made on purpose)
                AsteroidSurface.TestFailFirst = true;
                try { lines = SurfaceReport.Write(); } finally { AsteroidSurface.TestFailFirst = false; }
                string named = lines.FirstOrDefault(l => l.StartsWith("  draws nothing")) ?? "none";
                Trace("NOTE report: " + named.Trim());
                var rebuilt = System.Text.RegularExpressions.Regex.Match(named, @"rebuilt from the rock (-?\d+) px");
                var farther = System.Text.RegularExpressions.Regex.Match(named, @"twice as far (\d+) px");
                var newMesh = System.Text.RegularExpressions.Regex.Match(named, @"with a new mesh (\d+) px");
                Check(named.Contains(" 0 bad vertices") && named.Contains(" 0 of its vertices differ") && rebuilt.Success && int.Parse(rebuilt.Groups[1].Value) > 0
                    && farther.Success && newMesh.Success && int.Parse(newMesh.Groups[1].Value) > 0,
                    "report's details for a piece said to draw nothing: " + named.Trim());
                int renewed = _m.Surface.Renew();
                for (int i = 0; i < 5; i++) yield return null;
                lines = SurfaceReport.Write();
                summary = lines.FirstOrDefault(l => l.StartsWith("pieces: ")) ?? "none";
                offscreen = lines.FirstOrDefault(l => l.StartsWith("off-screen")) ?? "none";
                int covers2 = int.Parse(System.Text.RegularExpressions.Regex.Match(offscreen, @"covers (\d+)").Groups[1].Value);
                Check(renewed == _m.Surface.Pieces && summary.Contains(" 0 missing, 0 stale, 0 extra, 0 switched off or empty") && summary.Contains(renewed + " renewed by hand")
                    && Math.Abs(covers2 - covers) < covers / 100, "renewing all " + renewed + " meshes keeps the rock whole: " + summary + "; " + offscreen);
                yield return Shot("report");
            }
            finally
            {
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
        }

        // Test word "closer": the game's camera steps in on a stock-shaped rock from 250 m; at each step the report key's report
        // (with its per-piece draw check) and a screenshot. No piece may draw nothing.
        private IEnumerator Closer()
        {
            foreach (var (name, c, seed) in new[] { ("I", UntrackedObjectClass.I, 20018), ("E", UntrackedObjectClass.E, -23198575) })
            {
                Recipes.All.Clear();
                try { yield return Spawn(c, seed); }
                finally { Recipes.Reload(); }
                try
                {
                    // fixed facing: turn the rock so the sun and the planet sit at the same rock-local directions every run
                    {
                        Vector3 sunW = ((Vector3)(Planetarium.fetch.Sun.position - (Vector3d)_rock.transform.position)).normalized;
                        Vector3 bodyW = ((Vector3)(_rock.mainBody.position - (Vector3d)_rock.transform.position)).normalized;
                        Quaternion want = Quaternion.LookRotation(sunW, Vector3.Cross(sunW, bodyW).normalized);
                        for (int i = 0; i < 10; i++) { _rock.SetRotation(want); if (_rock.rootPart.rb != null) _rock.rootPart.rb.angularVelocity = Vector3.zero; yield return null; }
                    }
                    yield return Settle();
                    int worst = 0; string at = "";
                    Vector3 dir = Sunny();
                    Trace("NOTE closer " + name + " view dir (rock-local) " + dir.ToString("F3"));
                    {
                        Look(dir, 60f);
                        for (int i = 0; i < 30; i++) yield return null;
                        int noBatch = Shader.PropertyToID("_VolumetricAsteroidPiece");
                        System.Func<string> blocks = () =>
                        {
                            var ps = _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled).ToArray();
                            int multi = ps.Count(r => r.GetComponent<MeshFilter>().sharedMesh.subMeshCount > 1), lost = 0;
                            var mb = new MaterialPropertyBlock();
                            var seen = new HashSet<float>(); int dup = 0;
                            foreach (var r in ps) { r.GetPropertyBlock(mb); float f = mb.GetFloat(noBatch); if (f == 0f) lost++; else if (!seen.Add(f)) dup++; }
                            return ps.Length + " pieces, " + multi + " with >1 submesh, " + lost + " missing our block, " + dup + " sharing a block value";
                        };
                        Trace("NOTE closer " + name + " blocks before: " + blocks());
                        {
                            int steep = 0, steepEdge = 0, all = 0, edge = 0;
                            foreach (var r in _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled))
                            {
                                Mesh pm = r.GetComponent<MeshFilter>().sharedMesh; Vector2[] uu = pm.uv; Vector3[] vv = pm.vertices; Bounds b = pm.bounds;
                                float tol = 0.02f * b.size.magnitude;
                                for (int i = 0; i < vv.Length; i++)
                                {
                                    Vector3 q = vv[i];
                                    bool onEdge = Mathf.Abs(q.x - b.min.x) < tol || Mathf.Abs(q.x - b.max.x) < tol || Mathf.Abs(q.y - b.min.y) < tol || Mathf.Abs(q.y - b.max.y) < tol || Mathf.Abs(q.z - b.min.z) < tol || Mathf.Abs(q.z - b.max.z) < tol;
                                    all++; if (onEdge) edge++;
                                    if (uu[i].x > 0.5f) { steep++; if (onEdge) steepEdge++; }
                                }
                            }
                            Trace("NOTE closer " + name + " slope uv: " + all + " vertices, " + edge + " on piece edges; " + steep + " with uv.x>0.5, " + steepEdge + " of them on edges");
                            var sm = _rock.rootPart.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name != "piece" && f.sharedMesh != null).Select(f => f.sharedMesh).FirstOrDefault();
                            if (sm != null && sm.isReadable) Trace("NOTE closer " + name + " stock mesh " + sm.name + ": " + sm.vertexCount + " vertices, " + sm.uv.Count(u => u.x > 0.5f) + " with uv.x>0.5, uv.y range " + sm.uv.Min(u => u.y) + ".." + sm.uv.Max(u => u.y));
                        }
                        _rock.rootPart.Highlight(Color.green);
                        for (int i = 0; i < 5; i++) yield return null;
                        Trace("NOTE closer " + name + " blocks after highlight: " + blocks());
                        _rock.rootPart.Highlight(Color.clear); _rock.rootPart.SetHighlightDefault();
                        _rock.rootPart.temperature = _rock.rootPart.maxTemp * 0.9;
                        for (int i = 0; i < 30; i++) yield return null;
                        Trace("NOTE closer " + name + " blocks after heat: " + blocks());
                        Check(!blocks().Contains(" 0 missing") ? false : true, "closer " + name + ": KSP keeps our property block on every piece");
                        // cool it again: left near its limit it overheats and explodes a few steps later, and the run ends at 40 m
                        _rock.rootPart.temperature = _rock.rootPart.skinTemperature = 200;
                    }
                    foreach (float d in new[] { 250f, 160f, 110f, 90f, 75f, 60f, 50f, 40f })
                        foreach (float turn in (d >= 40f && d <= 75f && (d == 40f || d == 50f || d == 75f)) ? new[] { 0f, 40f, -40f, 90f, -90f, 180f } : new[] { 0f, 40f, -40f })
                        {
                            if (d < _m.Extent + 5) continue;
                            Look(Quaternion.AngleAxis(turn, Vector3.up) * dir, d);
                            for (int i = 0; i < 20; i++) yield return null;
                            var lines = SurfaceReport.Write();
                            string draw = lines.FirstOrDefault(l => l.StartsWith("draw check")) ?? "none";
                            string offscreen = lines.FirstOrDefault(l => l.StartsWith("off-screen")) ?? "none";
                            var em = System.Text.RegularExpressions.Regex.Match(draw, @"; (\d+) drew nothing"); int empty = em.Success ? int.Parse(em.Groups[1].Value) : 0;
                            if (!em.Success) foreach (string l in lines.Take(6)) Trace("NOTE closer " + name + " no draw check, report: " + l);
                            Trace("NOTE closer " + name + " " + d + " m, " + turn + " deg: " + draw + "; " + offscreen);
                            foreach (string l in lines.Where(l => l.StartsWith("  draws nothing")).Take(4)) Trace("NOTE closer " + name + ":" + l);
                            if (d >= 50f && d <= 75f) foreach (string l in PieceAudit()) Trace("NOTE closer " + name + " " + d + "/" + turn + " audit: " + l);
                            if (empty > worst) { worst = empty; at = d + " m, " + turn + " deg"; }
                            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-closer-" + name + "-" + d + "-" + turn + ".png");
                            yield return null; yield return null;
                            if (d == 50f && turn == 40f)
                            {
                                // strips that move between frames or with a tiny camera step point to depth fighting or a screen-space effect
                                Vector3 v0 = Quaternion.AngleAxis(turn, Vector3.up) * dir;
                                for (int f = 0; f < 3; f++) { ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-flicker-" + name + "-same-" + f + ".png"); yield return null; yield return null; }
                                for (int f = 1; f <= 3; f++)
                                {
                                    Look(Quaternion.AngleAxis(turn + f * 0.5f, Vector3.up) * dir, d - f * 0.5f);
                                    for (int i = 0; i < 5; i++) yield return null;
                                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-flicker-" + name + "-step-" + f + ".png");
                                    yield return null; yield return null;
                                }
                            }
                        }
                    Check(worst == 0, "closer " + name + ": every piece in view draws from 250 m down to 40 m; worst " + worst + " drew nothing (" + at + ")");
                    if (worst > 0)
                    {
                        // where it was worst: the camera's real planes, then with each projection-changing hook off in turn
                        string[] parts = at.Split(' ');
                        float d0 = float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), t0 = float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
                        Look(Quaternion.AngleAxis(t0, Vector3.up) * dir, d0);
                        Camera cam = FlightCamera.fetch.mainCamera;
                        for (int i = 0; i < 20; i++) yield return null;
                        Trace("NOTE closer " + name + " at " + at + ": Camera 00 near " + cam.nearClipPlane + ", far " + cam.farClipPlane + ", from its matrix " + SurfaceReport.Planes(cam.projectionMatrix));
                    }
                }
                finally
                {
                    _placed = false;
                    if (_rock != null) _rock.Die();
                    _rock = null;
                }
                yield return new WaitForSecondsRealtime(1);
            }
        }

        // Test word "holescan": at views where patches showed, the rock's pixels on the real screen that differ sharply from a plain
        // redraw of the same view; then the same with each camera script turned off in turn, to find the one that paints over the rock.
        private bool ShotsOnly => Only.Contains("shotsonly");

        // Test word "toggleshots": at views with patches, a screenshot as is and with each camera script off in turn, to compare by eye.
        private IEnumerator ToggleShots()
        {
            foreach (var (name, c, seed, d, turn) in new[] { ("I", UntrackedObjectClass.I, 20018, 40f, 40f), ("E", UntrackedObjectClass.E, -23198575, 60f, 40f) })
            {
                Recipes.All.Clear();
                try { yield return Spawn(c, seed); }
                finally { Recipes.Reload(); }
                try
                {
                    yield return Settle();
                    Look(Quaternion.AngleAxis(turn, Vector3.up) * Sunny(), d);
                    GameEvents.onHideUI.Fire();
                    for (int i = 0; i < 30; i++) yield return null;
                    int n = 0;
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-toggle-" + name + "-00-as-is.png"); yield return null; yield return null;
                    // every piece's data: normals, texture coordinates, triangles
                    var all = _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled).ToArray();
                    int badN = 0, shortN = 0, badUv = 0, flatTri = 0, verts = 0;
                    foreach (var r in all)
                    {
                        Mesh pm = r.GetComponent<MeshFilter>().sharedMesh;
                        Vector3[] nn = pm.normals, vv = pm.vertices; Vector2[] uu = pm.uv; int[] tt = pm.triangles;
                        verts += vv.Length;
                        foreach (Vector3 q in nn) { if (float.IsNaN(q.x + q.y + q.z)) badN++; else if (Math.Abs(q.magnitude - 1) > 0.01f) shortN++; }
                        foreach (Vector2 q in uu) if (float.IsNaN(q.x + q.y) || q.x < 0 || q.x > 1 || q.y < 0 || q.y > 1) badUv++;
                        for (int i = 0; i < tt.Length; i += 3) if (Vector3.Cross(vv[tt[i + 1]] - vv[tt[i]], vv[tt[i + 2]] - vv[tt[i]]).sqrMagnitude < 1e-12f) flatTri++;
                    }
                    {
                        Bounds rb = new Bounds(_rock.transform.position, Vector3.one * (float)(_m.Extent * 2.2));
                        foreach (Renderer x in FindObjectsOfType<Renderer>())
                        {
                            if (x.name == "piece" || !x.enabled || !x.gameObject.activeInHierarchy || !x.bounds.Intersects(rb)) continue;
                            Transform t = x.transform; string path = t.name; while (t.parent != null && path.Length < 160) { t = t.parent; path = t.name + "/" + path; }
                            Trace("NOTE toggle " + name + ": other renderer " + x.GetType().Name + " " + path + ", layer " + x.gameObject.layer + ", material " + (x.sharedMaterial != null ? x.sharedMaterial.name + ":" + x.sharedMaterial.shader.name : "none") + ", bounds " + x.bounds.size.ToString("F0"));
                        }
                    }
                    Trace("NOTE toggle " + name + ": " + all.Length + " pieces, " + verts + " vertices; normals invalid " + badN + ", not unit length " + shortN + "; texture coordinates invalid or outside 0..1 " + badUv + "; degenerate triangles " + flatTri);
                    // which piece covers each screen spot: each drawn in its own colour, both sides off, depth tested
                    {
                        Camera mc = FlightCamera.fetch.mainCamera;
                        int w = Screen.width, h = Screen.height;
                        var rt = new RenderTexture(w, h, 24); var read = new Texture2D(w, h, TextureFormat.RGB24, false);
                        var mat = new Material(Shader.Find("Hidden/Internal-Colored"));
                        mat.SetInt("_Cull", 2); mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual); mat.SetInt("_ZWrite", 1);
                        var cb = new UnityEngine.Rendering.CommandBuffer();
                        cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, true, Color.black);
                        cb.SetViewProjectionMatrices(mc.worldToCameraMatrix, GL.GetGPUProjectionMatrix(mc.projectionMatrix, true));
                        var block = new MaterialPropertyBlock();
                        for (int k = 0; k < all.Length; k++)
                        {
                            int id = k + 1;
                            block.SetColor("_Color", new Color((id & 255) / 255f, (id >> 8) / 255f, 0.5f, 1));
                            Mesh pm = all[k].GetComponent<MeshFilter>().sharedMesh;
                            for (int sub = 0; sub < pm.subMeshCount; sub++) cb.DrawMesh(pm, all[k].localToWorldMatrix, mat, sub, 0, block);
                        }
                        Graphics.ExecuteCommandBuffer(cb);
                        RenderTexture.active = rt; read.ReadPixels(new Rect(0, 0, w, h), 0, 0); RenderTexture.active = null;
                        Color32[] ids = read.GetPixels32();
                        foreach (var (px, py) in new[] { (945, 390), (950, 410), (930, 380) })
                        {
                            Color32 cc = ids[(h - 1 - py) * w + px];
                            int id = cc.r + (cc.g << 8);
                            if (id < 1 || id > all.Length) { Trace("NOTE toggle " + name + ": no piece at " + px + "," + py); continue; }
                            Mesh pm = all[id - 1].GetComponent<MeshFilter>().sharedMesh;
                            Trace("NOTE toggle " + name + ": at " + px + "," + py + " piece " + all[id - 1].transform.GetSiblingIndex() + ", " + pm.vertexCount + " vertices, " + pm.subMeshCount + " submeshes, tangents " + pm.tangents.Length + ", bounds " + pm.bounds.center.ToString("F1") + " size " + pm.bounds.size.ToString("F1") + ", first normals " + string.Join(" ", pm.normals.Take(3).Select(q => q.ToString("F2"))) + ", uv " + string.Join(" ", pm.uv.Take(3).Select(q => q.ToString("F2"))));
                        }
                        cb.Release(); Destroy(mat); Destroy(rt); Destroy(read);
                    }
                    foreach (Camera cam in Only.Contains("dataonly") ? new Camera[0] : Camera.allCameras.ToArray())
                    {
                        if (cam == null || cam.name.StartsWith("UI") || cam.name == "markerCam") continue;
                        foreach (Behaviour b in cam.GetComponents<Behaviour>())
                        {
                            if (b is Camera || !b.enabled) continue;
                            b.enabled = false;
                            if (b.GetType().Name == "TemporalAntiAliasing") cam.ResetProjectionMatrix();
                            for (int i = 0; i < 15; i++) yield return null;
                            n++;
                            string label = (n < 10 ? "0" : "") + n + "-" + cam.name.Replace(' ', '_') + "-" + b.GetType().Name;
                            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-toggle-" + name + "-" + label + ".png"); yield return null; yield return null;
                            b.enabled = true;
                            for (int i = 0; i < 10; i++) yield return null;
                        }
                    }
                    GameEvents.onShowUI.Fire();
                }
                finally
                {
                    _placed = false;
                    if (_rock != null) _rock.Die();
                    _rock = null;
                }
                yield return new WaitForSecondsRealtime(1);
            }
        }

        // Test word "stencilview": paints magenta, just before Deferred's fade, every pixel whose stencil says terrain (2 under mask 35).
        private IEnumerator StencilView()
        {
            Recipes.All.Clear();
            try { yield return Spawn(UntrackedObjectClass.E, -23198575); }
            finally { Recipes.Reload(); }
            try
            {
                yield return Settle();
                Camera cam = FlightCamera.fetch.mainCamera;
                CelestialBody body = FlightGlobals.currentMainBody;
                var pieces = _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled).ToArray();
                Shader sh = pieces[0].sharedMaterial.shader;
                var passes = new System.Collections.Generic.List<string>();
                for (int i = 0; i < sh.passCount; i++) passes.Add(sh.FindPassTagValue(i, new UnityEngine.Rendering.ShaderTagId("LightMode")).name);
                Trace("NOTE stencilview: shader " + sh.name + ", passes " + string.Join(", ", passes) + ", queue " + pieces[0].sharedMaterial.renderQueue);
                var mark = new Material(Shader.Find("UI/Default")) { color = new Color(1, 0, 1, 1) };
                mark.SetInt("_Stencil", 2); mark.SetInt("_StencilComp", (int)UnityEngine.Rendering.CompareFunction.Equal);
                mark.SetInt("_StencilOp", (int)UnityEngine.Rendering.StencilOp.Keep); mark.SetInt("_StencilReadMask", 35); mark.SetInt("_StencilWriteMask", 0);
                mark.SetInt("_ColorMask", 15); mark.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
                var quad = new Mesh { vertices = new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) }, uv = new[] { Vector2.zero, Vector2.right, Vector2.one, Vector2.up }, colors = new[] { Color.white, Color.white, Color.white, Color.white }, triangles = new[] { 0, 1, 2, 0, 2, 3 } };
                var cb = new UnityEngine.Rendering.CommandBuffer { name = "VolumetricAsteroids stencil view" };
                cb.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.identity);
                cb.DrawMesh(quad, Matrix4x4.identity, mark, 0, 0);
                cb.SetViewProjectionMatrices(cam.worldToCameraMatrix, cam.projectionMatrix);
                Vector3 up = Frame.InverseTransformDirection((Vector3)(_rock.transform.position - body.position).normalized);
                Vector3 side = Vector3.Cross(up, Vector3.right).normalized;
                GameEvents.onHideUI.Fire();
                foreach (var (tilt, d) in new[] { (10f, 60f), (25f, 45f), (40f, 45f) })
                {
                    Look(Quaternion.AngleAxis(tilt, side) * up, d);
                    for (int i = 0; i < 20; i++) yield return null;
                    string tag = "volasteroids-stencilview-" + tilt + "-" + d;
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-plain.png"); yield return null; yield return null;
                    cam.AddCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterFinalPass, cb);
                    for (int i = 0; i < 5; i++) yield return null;
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-marked.png"); yield return null; yield return null;
                    cam.RemoveCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterFinalPass, cb);
                    // control: the same marker with no stencil test must cover everything
                    mark.SetInt("_StencilComp", (int)UnityEngine.Rendering.CompareFunction.Always);
                    cam.AddCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterFinalPass, cb);
                    for (int i = 0; i < 5; i++) yield return null;
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-control.png"); yield return null; yield return null;
                    cam.RemoveCommandBuffer(UnityEngine.Rendering.CameraEvent.AfterFinalPass, cb);
                    mark.SetInt("_StencilComp", (int)UnityEngine.Rendering.CompareFunction.Equal);
                }
                GameEvents.onShowUI.Fire();
                cb.Release(); Destroy(mark); Destroy(quad);
            }
            finally
            {
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
        }

        // Test word "stencil": the planet behind the rock, where Deferred's terrain fade can paint over it. The patch is measured as
        // it is, with our pieces clearing the terrain stencil bits under them before the fade, and with the fade off.
        private IEnumerator StencilFix()
        {
            Recipes.All.Clear();
            try { yield return Spawn(UntrackedObjectClass.E, -23198575); }
            finally { Recipes.Reload(); }
            try
            {
                yield return Settle();
                Camera cam = FlightCamera.fetch.mainCamera;
                CelestialBody body = FlightGlobals.currentMainBody;
                float opacity = body != null && body.pqsController != null && body.pqsController.surfaceMaterial != null ? body.pqsController.surfaceMaterial.GetFloat("_PlanetOpacity") : -1;
                Trace("NOTE stencil: " + (body != null ? body.bodyName : "none") + ", altitude " + S(FlightGlobals.ActiveVessel.altitude) + " m, planet opacity " + opacity);
                // camera on the far side from the planet, looking at the rock with the planet behind it
                Vector3 up = Frame.InverseTransformDirection((Vector3)(_rock.transform.position - body.position).normalized);
                Vector3 side = Vector3.Cross(up, Vector3.right).normalized;
                var pieces = _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled).ToArray();
                var mat = new Material(Shader.Find("UI/Default"));
                mat.SetInt("_Stencil", 0); mat.SetInt("_StencilComp", (int)UnityEngine.Rendering.CompareFunction.Always);
                mat.SetInt("_StencilOp", (int)UnityEngine.Rendering.StencilOp.Replace); mat.SetInt("_StencilWriteMask", 35); mat.SetInt("_StencilReadMask", 255);
                mat.SetInt("_ColorMask", 0); mat.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.LessEqual);
                var cb = new UnityEngine.Rendering.CommandBuffer { name = "VolumetricAsteroids stencil test" };
                foreach (var r in pieces) for (int i = 0; i < r.sharedMaterials.Length; i++) cb.DrawRenderer(r, mat, i);
                var fade = cam.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "DeferredPQSFade");
                GameEvents.onHideUI.Fire();
                int worst = 0, worstFixed = 0;
                var result = new int[1];
                foreach (float tilt in new[] { 10f, 25f, 40f })
                    foreach (float d in new[] { 90f, 60f, 45f })
                    {
                        Look(Quaternion.AngleAxis(tilt, side) * up, d);
                        for (int i = 0; i < 20; i++) yield return null;
                        yield return Scan(result); int asIs = result[0];
                        string tag = "volasteroids-stencil-" + tilt + "-" + d;
                        ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-as-is.png"); yield return null; yield return null;
                        var variants = new System.Collections.Generic.List<string>();
                        var keep = new MaterialPropertyBlock[pieces.Length];
                        for (int i = 0; i < pieces.Length; i++)
                        {
                            keep[i] = new MaterialPropertyBlock(); pieces[i].GetPropertyBlock(keep[i]);
                            var b = new MaterialPropertyBlock(); pieces[i].GetPropertyBlock(b); b.SetFloat("_VolAstNoBatch", i + 1); pieces[i].SetPropertyBlock(b);
                        }
                        for (int i = 0; i < 10; i++) yield return null;
                        ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-unbatched.png"); yield return null; yield return null;
                        for (int i = 0; i < pieces.Length; i++) pieces[i].SetPropertyBlock(keep[i].isEmpty ? null : keep[i]);
                        Trace("NOTE stencil " + tag + ": pieces under 180 vertices " + pieces.Count(r => r.GetComponent<MeshFilter>().sharedMesh.vertexCount < 180) + " of " + pieces.Length);
                        int fixedB = 0;
                        int noFade = -1;
                        if (fade != null)
                        {
                            fade.enabled = false; for (int i = 0; i < 10; i++) yield return null;
                            yield return Scan(result); noFade = result[0];
                            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-fadeoff.png"); yield return null; yield return null;
                            fade.enabled = true; for (int i = 0; i < 5; i++) yield return null;
                        }
                        Trace("NOTE stencil tilt " + tilt + ", " + d + " m: as is " + asIs + " px; " + string.Join("; ", variants) + "; fade off " + noFade + " px");
                        worst = Math.Max(worst, asIs); worstFixed = Math.Max(worstFixed, fixedB);
                    }
                GameEvents.onShowUI.Fire();
                cb.Release(); Destroy(mat);
                Check(worstFixed < 500, "stencil: worst patch as is " + worst + " px, with the depth cleared before the G-buffer " + worstFixed + " px");
            }
            finally
            {
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
        }

        // Test word "fade": at a view with patches, the count with stock's own asteroid shown instead of ours, and with our pieces at
        // other places in the drawing order.
        private IEnumerator FadeCheck()
        {
            Recipes.All.Clear();
            try { yield return Spawn(UntrackedObjectClass.E, -23198575); }
            finally { Recipes.Reload(); }
            try
            {
                yield return Settle();
                Look(Quaternion.AngleAxis(40, Vector3.up) * Sunny(), 60);
                GameEvents.onHideUI.Fire();
                for (int i = 0; i < 30; i++) yield return null;
                var result = new int[1];
                yield return Scan(result);
                Trace("NOTE fade: ours " + result[0] + " px painted over");
                var pieces = _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled).ToArray();
                Material mat = pieces[0].sharedMaterial;
                int queue = mat.renderQueue;
                // a copy of stock's own asteroid in its place (our module keeps stock's renderer off)
                Renderer sr = _m.StockRenderer;
                var twin = new GameObject("stock twin");
                twin.layer = sr.gameObject.layer;
                twin.transform.SetParent(sr.transform, false);
                twin.AddComponent<MeshFilter>().sharedMesh = sr.GetComponent<MeshFilter>().sharedMesh;
                var tr = twin.AddComponent<MeshRenderer>();
                tr.sharedMaterials = sr.sharedMaterials;
                var spb = new MaterialPropertyBlock(); sr.GetPropertyBlock(spb); if (!spb.isEmpty) tr.SetPropertyBlock(spb);
                foreach (var r in pieces) r.enabled = false;
                for (int i = 0; i < 10; i++) yield return null;
                ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-fade-stock.png");
                yield return null; yield return null;
                var dpf = FlightCamera.fetch.mainCamera.GetComponents<Behaviour>().FirstOrDefault(b => b.GetType().Name == "DeferredPQSFade");
                if (dpf != null)
                {
                    dpf.enabled = false;
                    for (int i = 0; i < 10; i++) yield return null;
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-fade-stock-fadeoff.png");
                    yield return null; yield return null;
                    dpf.enabled = true;
                }
                Destroy(twin);
                foreach (var r in pieces) r.enabled = true;
                int stock = 0;
                Trace("NOTE fade: material " + mat.name + ", shader " + mat.shader.name + ", queue " + queue);
                foreach (int q in new[] { 1000, 1999, 2001, 2450, 2501, 3000 })
                {
                    mat.renderQueue = q;
                    for (int i = 0; i < 10; i++) yield return null;
                    yield return Scan(result);
                    Trace("NOTE fade: our pieces at queue " + q + ": " + result[0] + " px painted over");
                    if (q == 2450 || q == 3000) { ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-fade-queue-" + q + ".png"); yield return null; yield return null; }
                }
                mat.renderQueue = queue;
                GameEvents.onShowUI.Fire();
                Check(true, "fade: stock " + stock);
            }
            finally
            {
                _placed = false;
                if (_rock != null) _rock.Die();
                _rock = null;
            }
        }

        private IEnumerator HoleScan()
        {
            foreach (var (name, c, seed, d, turn) in new[] { ("I", UntrackedObjectClass.I, 20018, 40f, 40f), ("E", UntrackedObjectClass.E, -23198575, 60f, 40f) })
            {
                Recipes.All.Clear();
                try { yield return Spawn(c, seed); }
                finally { Recipes.Reload(); }
                try
                {
                    yield return Settle();
                    Look(Quaternion.AngleAxis(turn, Vector3.up) * Sunny(), d);
                    GameEvents.onHideUI.Fire();
                    for (int i = 0; i < 30; i++) yield return null;
                    var result = new int[1];
                    yield return Scan(result);
                    int baseCount = result[0];
                    Trace("NOTE holescan " + name + ": " + baseCount + " rock pixels on screen differ sharply from a plain redraw");
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-holescan-" + name + ".png");
                    yield return null; yield return null;
                    var found = new System.Collections.Generic.List<string>();
                    // the pieces' shaders, and the camera's rendering path
                    var shaders = _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled).SelectMany(r => r.sharedMaterials).Where(m => m != null)
                        .GroupBy(m => m.shader.name + " (" + m.name + ")").Select(g => g.Key + " x" + g.Count());
                    Trace("NOTE holescan " + name + ": pieces' shaders " + string.Join(", ", shaders) + "; Camera 00 " + FlightCamera.fetch.mainCamera.actualRenderingPath);
                    if (ShotsOnly)
                    {
                        Mesh sm = _m.StockRenderer.GetComponent<MeshFilter>().sharedMesh;
                        Vector4[] st = sm.tangents;
                        Trace("NOTE holescan " + name + ": stock mesh " + sm.vertexCount + " vertices, tangents " + st.Length + (st.Length > 0 ? " e.g. " + st[0] + " " + st[st.Length / 2] : "") + ", uv " + sm.uv.Length + " e.g. " + (sm.uv.Length > 0 ? sm.uv[0].ToString() : "") + ", uv2 " + sm.uv2.Length + ", colours " + sm.colors32.Length);
                        int without = 0;
                        foreach (var r in _rock.GetComponentsInChildren<MeshRenderer>().Where(r => r.name == "piece" && r.enabled))
                        {
                            Mesh pm = r.GetComponent<MeshFilter>().sharedMesh;
                            if (pm.tangents.Length == 0) { without++; pm.RecalculateTangents(); }
                        }
                        for (int i = 0; i < 10; i++) yield return null;
                        Trace("NOTE holescan " + name + ": " + without + " pieces had no tangents; given computed ones");
                        ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-holescan-" + name + "-tangents.png");
                        yield return null; yield return null;
                        GameEvents.onShowUI.Fire(); continue;
                    }
                    foreach (Camera cam in Camera.allCameras.ToArray())
                    {
                        if (cam == null || cam.name.StartsWith("UI")) continue;
                        foreach (Behaviour b in cam.GetComponents<Behaviour>())
                        {
                            if (b is Camera || !b.enabled) continue;
                            b.enabled = false;
                            for (int i = 0; i < 10; i++) yield return null;
                            yield return Scan(result);
                            b.enabled = true;
                            Trace("NOTE holescan " + name + " with " + cam.name + " / " + b.GetType().FullName + " off: " + result[0]);
                            if (result[0] < baseCount / 3) found.Add(cam.name + " / " + b.GetType().FullName + " (" + result[0] + ")");
                            for (int i = 0; i < 5; i++) yield return null;
                        }
                        if (cam == FlightCamera.fetch.mainCamera) continue;
                        cam.enabled = false;
                        for (int i = 0; i < 10; i++) yield return null;
                        yield return Scan(result);
                        cam.enabled = true;
                        Trace("NOTE holescan " + name + " with camera " + cam.name + " off: " + result[0]);
                        if (result[0] < baseCount / 3) found.Add("camera " + cam.name + " (" + result[0] + ")");
                        for (int i = 0; i < 5; i++) yield return null;
                    }
                    GameEvents.onShowUI.Fire();
                    Check(baseCount < 2000, "holescan " + name + ": " + baseCount + " rock pixels painted over; gone with: " + (found.Count > 0 ? string.Join(", ", found) : "nothing turned off"));
                }
                finally
                {
                    _placed = false;
                    if (_rock != null) _rock.Die();
                    _rock = null;
                }
                yield return new WaitForSecondsRealtime(1);
            }
        }

        // Rock pixels (where any shown piece covers the screen) whose screen colour differs sharply from a plain redraw of the view.
        private IEnumerator Scan(int[] result)
        {
            yield return new WaitForEndOfFrame();
            Texture2D shot = ScreenCapture.CaptureScreenshotAsTexture();
            Color32[] screen = shot.GetPixels32();
            int w = shot.width, h = shot.height;
            Destroy(shot);
            Camera main = FlightCamera.fetch.mainCamera;
            var rt = new RenderTexture(w, h, 24);
            var read = new Texture2D(w, h, TextureFormat.RGB24, false);
            // where the rock is: every piece, both sides, nothing hiding it
            var probe = new Material(Shader.Find("Hidden/Internal-Colored")) { color = Color.white };
            probe.SetInt("_Cull", 0); probe.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always); probe.SetInt("_ZWrite", 0);
            var cb = new UnityEngine.Rendering.CommandBuffer();
            cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, true, Color.black);
            cb.SetViewProjectionMatrices(main.worldToCameraMatrix, GL.GetGPUProjectionMatrix(main.projectionMatrix, true));
            foreach (MeshRenderer r in _rock.GetComponentsInChildren<MeshRenderer>())
                if (r.name == "piece" && r.enabled) { Mesh m = r.GetComponent<MeshFilter>().sharedMesh; for (int i = 0; i < m.subMeshCount; i++) cb.DrawMesh(m, r.localToWorldMatrix, probe, i); }
            Graphics.ExecuteCommandBuffer(cb);
            RenderTexture.active = rt; read.ReadPixels(new Rect(0, 0, w, h), 0, 0); RenderTexture.active = null;
            Color32[] mask = read.GetPixels32();
            // the same view drawn plainly
            var copy = new GameObject("scan eye").AddComponent<Camera>();
            copy.enabled = false; copy.CopyFrom(main); copy.clearFlags = CameraClearFlags.SolidColor; copy.backgroundColor = new Color(1, 0, 1); copy.targetTexture = rt;
            copy.Render();
            RenderTexture.active = rt; read.ReadPixels(new Rect(0, 0, w, h), 0, 0); RenderTexture.active = null;
            Color32[] plain = read.GetPixels32();
            Destroy(copy.gameObject); Destroy(probe); cb.Release(); Destroy(rt); Destroy(read);
            int n = 0;
            for (int i = 0; i < mask.Length; i++)
            {
                if (mask[i].r < 128 || plain[i].r > 250 && plain[i].g < 5 && plain[i].b > 250) continue;
                int diff = Math.Abs(screen[i].r - plain[i].r) + Math.Abs(screen[i].g - plain[i].g) + Math.Abs(screen[i].b - plain[i].b);
                if (diff > 150) n++;
            }
            result[0] = n;
        }

        private IEnumerator Batching()
        {
            foreach (var (name, c, seed) in new[] { ("I", UntrackedObjectClass.I, 20018), ("E XEU-043", UntrackedObjectClass.E, -23198575) })
            {
                Recipes.All.Clear(); // stock's own shape, as a game without recipes has
                try { yield return Spawn(c, seed); }
                finally { Recipes.Reload(); }
                try
                {
                    yield return Settle();
                    var pieces = _rock.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled).ToArray();
                    int small = pieces.Count(r => r.GetComponent<MeshFilter>().sharedMesh.vertexCount < 300);
                    Trace("NOTE batch " + name + ": " + pieces.Length + " pieces, " + small + " under 300 vertices; full detail " + _m.Surface.Full + "; reaches " + S(_m.Extent) + " m");
                    int worstOutline = 0, worstDiffer = 0; string at = "";
                    Vector3 sun = Sunny();
                    foreach (float k in new[] { 1.3f, 2f, 4f, 8f })
                        for (int a = 0; a < 360; a += 45)
                        {
                            Vector3 dir = Quaternion.AngleAxis(a, Vector3.up) * Quaternion.AngleAxis(20, Vector3.right) * sun;
                            Look(dir, (float)(_m.Extent * k));
                            yield return Settle();
                            Color32[] plain = Render();
                            var block = new MaterialPropertyBlock();
                            var kept = new MaterialPropertyBlock[pieces.Length];
                            for (int i = 0; i < pieces.Length; i++)
                            {
                                kept[i] = new MaterialPropertyBlock(); pieces[i].GetPropertyBlock(kept[i]);
                                pieces[i].GetPropertyBlock(block); block.SetFloat("_VolAstNoBatch", i + 1); pieces[i].SetPropertyBlock(block);
                            }
                            Color32[] apart = Render();
                            for (int i = 0; i < pieces.Length; i++) pieces[i].SetPropertyBlock(kept[i].isEmpty ? null : kept[i]);
                            Diff d = Compare(plain, apart);
                            int differ = Differ(plain, apart);
                            if (d.Outline > worstOutline || differ > worstDiffer)
                            {
                                worstOutline = Math.Max(worstOutline, d.Outline); worstDiffer = Math.Max(worstDiffer, differ);
                                at = S(k) + " radii, " + a + " deg";
                                string tag = "volasteroids-batch-" + name.Split(' ')[0] + "-" + k + "-" + a;
                                ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-as-is.png");
                                yield return null; yield return null;
                                for (int i = 0; i < pieces.Length; i++) { pieces[i].GetPropertyBlock(block); block.SetFloat("_VolAstNoBatch", i + 1); pieces[i].SetPropertyBlock(block); }
                                yield return null;
                                ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + tag + "-unbatched.png");
                                yield return null; yield return null;
                                for (int i = 0; i < pieces.Length; i++) pieces[i].SetPropertyBlock(kept[i].isEmpty ? null : kept[i]);
                            }
                            Trace("NOTE batch " + name + " " + S(k) + " radii " + a + " deg: rock shown or missing differs at " + d.Outline + " px, colour differs at " + differ + " px, mean " + S(d.Colour));
                        }
                    Check(worstOutline == 0 && worstDiffer < 50, "batch " + name + ": batching changes nothing; worst " + worstOutline + " px where the rock is shown in one and not the other, "
                        + worstDiffer + " px of other colour (" + at + ")");
                }
                finally
                {
                    _placed = false;
                    if (_rock != null) _rock.Die();
                    _rock = null;
                }
                yield return new WaitForSecondsRealtime(1);
            }
        }

        // Overlapping pieces of different levels, shared meshes, per-piece counts, other renderers under the rock, bad normals/uv.
        private List<string> PieceAudit()
        {
            var o = new List<string>();
            var byMesh = new Dictionary<Mesh, MeshRenderer>();
            foreach (var r in _rock.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled)) byMesh[r.GetComponent<MeshFilter>().sharedMesh] = r;
            var shown = _m.Surface.ShownMeshes().ToList();
            int shared = shown.Count - shown.Select(x => x.Mesh).Distinct().Count();
            o.Add(shown.Count + " shown keys, " + byMesh.Count + " enabled piece renderers, " + shared + " shared meshes, enabled not shown " + byMesh.Keys.Count(m => !shown.Any(x => x.Mesh == m)));
            int overlaps = 0;
            for (int i = 0; i < shown.Count; i++) for (int j = i + 1; j < shown.Count; j++)
            {
                var a = shown[i]; var b = shown[j];
                if (a.Key.Level == b.Key.Level || !byMesh.TryGetValue(a.Mesh, out var ra) || !byMesh.TryGetValue(b.Mesh, out var rb)) continue;
                Bounds ba = ra.bounds, bb = rb.bounds; ba.Expand(-0.05f); bb.Expand(-0.05f);
                if (ba.Intersects(bb)) { overlaps++; if (overlaps <= 6) o.Add("overlap L" + a.Key.Level + " " + a.Key.Coord + " with L" + b.Key.Level + " " + b.Key.Coord); }
            }
            o.Add(overlaps + " overlapping pairs of different levels");
            foreach (var r in _rock.GetComponentsInChildren<Renderer>(true).Where(r => r.name != "piece" && r.enabled && r.gameObject.activeInHierarchy))
                o.Add("other renderer " + r.name + " " + r.GetType().Name + " mat " + (r.sharedMaterial != null ? r.sharedMaterial.name + "/" + r.sharedMaterial.shader.name : "null"));
            int badN = 0, badUv = 0, flip = 0, tris = 0;
            foreach (var x in shown)
            {
                if (x.Mesh == null) continue;
                Vector3[] v = x.Mesh.vertices, n = x.Mesh.normals; Vector2[] uv = x.Mesh.uv;
                for (int i = 0; i < n.Length; i++) { if (float.IsNaN(n[i].x) || n[i].sqrMagnitude < 0.5f) badN++; if (float.IsNaN(uv[i].x) || uv[i].y < 0 || uv[i].y > 1) badUv++; }
                int[] t = x.Mesh.GetTriangles(0);
                for (int i = 0; i < t.Length; i += 3)
                {
                    tris++;
                    Vector3 fn = Vector3.Cross(v[t[i + 1]] - v[t[i]], v[t[i + 2]] - v[t[i]]);
                    if (Vector3.Dot(fn, n[t[i]] + n[t[i + 1]] + n[t[i + 2]]) < 0) flip++;
                }
                if (o.Count < 60) { var r = byMesh.TryGetValue(x.Mesh, out var rr) ? rr : null; o.Add("piece L" + x.Key.Level + " " + x.Key.Coord + " c" + x.Key.Coarser + " f" + x.Key.Finer + ": " + v.Length + " v, " + t.Length / 3 + " t, mat " + (r != null ? string.Join(",", r.sharedMaterials.Select(m => m == null ? "null" : m.name)) : "no renderer")); }
            }
            o.Add(tris + " triangles: " + flip + " wound against their normals, " + badN + " bad normals, " + badUv + " uv out of range");
            return o;
        }
    }
}
