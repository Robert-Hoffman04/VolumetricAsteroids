using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// "savecheck folder file": loads a player's save where holes showed in the rock, and looks at the nearest volumetric rock
    /// with the game's camera: a report (with screenshot) from several sides and distances, then at two views a screenshot with
    /// one thing changed at a time (each camera script off, other cameras off, forward rendering, our materials, stock's rock).
    /// </summary>
    public sealed class SaveCheck : DevTest
    {
        public string Folder = "glitch", File = "glitch";
        public string[] Words = new string[0];
        private bool Only(string w) => System.Array.IndexOf(Words, w) >= 0;
        private bool _done;
        protected override bool Complete => _done;

        private static IEnumerator Frames(int n) { for (int i = 0; i < n; i++) yield return null; }

        private static IEnumerator Shot(string name)
        {
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-save-" + name + ".png");
            yield return null; yield return null;
        }

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.LoadGame(File, Folder, true, false);
            Check(g != null && g.flightState != null, "save " + Folder + "/" + File + " loads");
            if (g == null) yield break;
            HighLogic.CurrentGame = g;
            HighLogic.SaveFolder = Folder;
            int start = g.flightState.activeVesselIdx;
            Trace("NOTE active vessel " + g.flightState.protoVessels[start].vesselName + ", " + g.flightState.protoVessels[start].protoPartSnapshots.Count + " parts");
            FlightDriver.StartAndFocusVessel(g, start);
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null, 240, "flight");
            Vessel craft = FlightGlobals.ActiveVessel;
            int parts = craft.parts.Count;
            Vessel rock = null; ModuleVolumetricAsteroid m = null;
            yield return Until(() =>
            {
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                {
                    var x = v != null ? v.FindPartModuleImplementing<ModuleVolumetricAsteroid>() : null;
                    if (x != null && (x.Shown || x.HasFailed)) { rock = v; m = x; return true; }
                }
                return false;
            }, 240, "a volumetric rock shown");
            Trace("NOTE rock " + rock.vesselName + ": shown " + m.Shown + ", reaches " + S(m.Extent) + " m, " + S((rock.transform.position - craft.transform.position).magnitude) + " m from the craft, craft packed " + craft.packed);
            yield return Until(() => !craft.packed || craft.state == Vessel.State.DEAD, 120, "the craft to unpack");
            yield return new WaitForSecondsRealtime(5);
            Check(craft != null && craft.state != Vessel.State.DEAD && craft.parts.Count == parts, "the craft survives the load: " + (craft == null ? 0 : craft.parts.Count) + " of " + parts + " parts");
            // material facts, ours and stock's
            var pieces = m.Surface.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled).ToArray();
            foreach (Material x in pieces.SelectMany(r => r.sharedMaterials).Distinct())
                Trace("NOTE our material " + x.name + ": shader " + x.shader.name + ", queue " + x.renderQueue + ", keywords " + string.Join(" ", x.shaderKeywords));
            Renderer sr = m.StockRenderer;
            if (sr != null) foreach (Material x in sr.sharedMaterials) Trace("NOTE stock material " + x.name + ": shader " + x.shader.name + ", queue " + x.renderQueue + ", keywords " + string.Join(" ", x.shaderKeywords) + "; stock layer " + sr.gameObject.layer + ", ours " + (pieces.Length > 0 ? pieces[0].gameObject.layer.ToString() : "none"));

            GameEvents.onHideUI.Fire();
            Trace("NOTE report at the loaded view");
            yield return Frames(30);
            yield return Shot("loaded");
            SurfaceReport.Write();
            yield return Frames(5);
            FlightCamera cam = FlightCamera.fetch;
            foreach (Camera c in Camera.allCameras) Trace("NOTE camera " + c.name + ": near " + S(c.nearClipPlane) + ", far " + S(c.farClipPlane) + ", depth " + S(c.depth) + ", mask " + c.cullingMask);
            if (Only("hover"))
            {
                // what moving the mouse over the rock does: the game highlights its part, then un-highlights it
                Trace("NOTE before hover: " + Shared(m));
                Part rp = m.part;
                rp.SetHighlight(true, false);
                yield return Frames(30);
                rp.SetHighlight(false, false);
                yield return Frames(30);
                Trace("NOTE after hover: " + Shared(m) + ", restamps " + (m.Surface.GetType().GetProperty("Restamps")?.GetValue(m.Surface, null) ?? "n/a (old build)"));
                yield return Shot("hovered");
            }
            if (craft != rock && Only("userview"))
            {
                yield return UserView(craft, m, "user");
                if (Only("warp"))
                {
                    // what the user did before the quicksave: rails warp (both vessels packed for ~24 s), then back
                    TimeWarp.fetch.Mode = TimeWarp.Modes.HIGH;
                    TimeWarp.SetRate(3, true);
                    yield return new WaitForSecondsRealtime(25);
                    Trace("NOTE warped: rate " + S(TimeWarp.CurrentRate) + ", craft packed " + craft.packed + ", rock packed " + rock.packed);
                    TimeWarp.SetRate(0, true);
                    float w0 = Time.realtimeSinceStartup;
                    while ((craft.packed || rock.packed) && Time.realtimeSinceStartup - w0 < 60) yield return null;
                    Trace("NOTE after warp: rate " + S(TimeWarp.CurrentRate) + ", index " + TimeWarp.CurrentRateIndex + ", craft packed " + craft.packed + ", rock packed " + rock.packed + ", craft situation " + craft.situation + ", rock loaded " + rock.loaded);
                    yield return new WaitForSecondsRealtime(3);
                    yield return UserView(craft, m, "warp");
                }
            }
            if (craft != rock && Only("craftviews"))
            {
                // the user's own view: around the active craft at close range
                if (!Only("noprobe")) yield return Probe(m, "loaded");
                foreach (float d in new[] { 25f, 80f })
                    foreach (float pitch in new[] { 0.25f, -0.4f, 0.9f })
                        for (int a = 0; a < 360; a += 60)
                        {
                            cam.SetDistance(d);
                            FlightCamera.CamHdg = a * Mathf.Deg2Rad;
                            FlightCamera.CamPitch = pitch;
                            yield return Frames(40);
                            string tag = "craft-" + a + "-" + Mathf.RoundToInt(pitch * 100) + "-" + Mathf.RoundToInt(d);
                            yield return Shot(tag);
                            if (!Only("noprobe")) yield return Probe(m, tag);
                        }
            }
            if (Only("digviews"))
            {
                // aim the game's camera straight at the dug areas (and from inside the dug space), from the rock's saved edits
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                {
                    var x = v != null ? v.FindPartModuleImplementing<ModuleVolumetricAsteroid>() : null;
                    if (x == null || !x.Shown || x.Edits == null || x.Edits.IsEmpty) continue;
                    Transform st = x.Surface.transform;
                    double cs = x.Field.ChunkSize;
                    var spots = new List<(Vector3 P, bool Void)>();
                    foreach (var e in x.Edits.All())
                    {
                        double size = cs * (1 << e.Level), h = size * 0.5;
                        spots.Add((st.TransformPoint(new Vector3((float)(e.Coord.X * size + h), (float)(e.Coord.Y * size + h), (float)(e.Coord.Z * size + h))), e.Node == VolumetricAsteroids.Core.EditNode.Void));
                    }
                    Vector3 c = st.position, dmid = spots.Aggregate(Vector3.zero, (s, p) => s + p.P) / spots.Count;
                    Trace("NOTE digs on " + v.vesselName + ": " + spots.Count + " nodes, " + spots.Count(p => p.Void) + " all gone, centroid " + S((dmid - c).magnitude) + " m from the centre, rock-local " + st.InverseTransformPoint(dmid).ToString("F0"));
                    // a few spots: the centroid, then the two farthest-apart dug nodes
                    var aims = new List<Vector3> { dmid };
                    Vector3 far1 = spots.OrderByDescending(p => (p.P - dmid).sqrMagnitude).First().P;
                    Vector3 far2 = spots.OrderByDescending(p => (p.P - far1).sqrMagnitude).First().P;
                    aims.Add(far1); aims.Add(far2);
                    FlightCamera fc = cam;
                    fc.enabled = false;
                    try
                    {
                        for (int k = 0; k < aims.Count; k++)
                        {
                            Vector3 out1 = (aims[k] - c).normalized;
                            foreach (float d in new[] { 40f, 120f })
                                foreach (float tilt in new[] { 0f, 35f })
                                {
                                    // from outside, along the line from the centre, tilted round the up axis
                                    Vector3 side = Vector3.Cross(out1, Vector3.up).normalized;
                                    Vector3 dir = Quaternion.AngleAxis(tilt, side == Vector3.zero ? Vector3.forward : side) * out1;
                                    fc.transform.position = aims[k] + dir * d;
                                    fc.transform.rotation = Quaternion.LookRotation(aims[k] - fc.transform.position, (c - aims[k]).normalized == Vector3.up ? Vector3.forward : Vector3.up);
                                    yield return Frames(40);
                                    yield return Shot("dig-" + v.vesselName.Substring(0, Math.Min(6, v.vesselName.Length)).Replace(' ', '_') + "-" + k + "-" + d + "-" + tilt);
                                }
                        }
                        // inside: from all-gone nodes (or the centroid), looking each of six ways
                        var inside = spots.Where(p => p.Void).Select(p => p.P).OrderBy(p => (p - dmid).sqrMagnitude).Take(2).ToList();
                        if (inside.Count == 0) inside.Add(dmid);
                        for (int k = 0; k < inside.Count; k++)
                        {
                            Vector3 inw = (c - inside[k]).normalized;
                            Vector3 t1 = Vector3.Cross(inw, Vector3.up).normalized, t2 = Vector3.Cross(inw, t1);
                            var looks = new[] { inw, -inw, t1, -t1, t2, -t2 };
                            for (int j = 0; j < looks.Length; j++)
                            {
                                fc.transform.position = inside[k];
                                fc.transform.rotation = Quaternion.LookRotation(looks[j], Mathf.Abs(Vector3.Dot(looks[j], inw)) > 0.9f ? t1 : inw);
                                yield return Frames(40);
                                yield return Shot("tunnel-" + v.vesselName.Substring(0, Math.Min(6, v.vesselName.Length)).Replace(' ', '_') + "-" + k + "-" + j);
                            }
                        }
                    }
                    finally { fc.enabled = true; }
                }
            }
            FlightCamera.SetTarget(rock);
            // distances from the rock's centre: just outside a big rock's surface (Extent + 50..150 m), else the old 60-140 m
            float ext = (float)m.Extent;
            float[] ds = ext > 40 ? new[] { ext + 50, ext + 100, ext + 150 } : new[] { 60f, 90f, 140f };
            float mid = ds[1];
            Trace("NOTE view distances " + string.Join(",", ds.Select(x => S(x))) + " (extent " + S(ext) + ")");
            try
            {
                // the side where the hole showed in the first run, then the others
                foreach (int a in new[] { 90, 0, 180, 270 })
                    foreach (float d in ds)
                    {
                        cam.SetDistance(d);
                        FlightCamera.CamHdg = a * Mathf.Deg2Rad;
                        FlightCamera.CamPitch = 0.25f;
                        yield return Frames(40);
                        yield return Shot("view-" + a + "-" + Mathf.RoundToInt(d));
                        if (!Only("noprobe")) yield return Probe(m, a + "-" + d);
                    }
                // the hole's side again, held for a while: does it move while the drill cuts?
                cam.SetDistance(mid);
                FlightCamera.CamHdg = 90 * Mathf.Deg2Rad;
                FlightCamera.CamPitch = 0.25f;
                if (!Only("noprobe")) { for (int i = 0; i < 4; i++) { yield return new WaitForSecondsRealtime(4); yield return Probe(m, "held-" + i); } yield return Fixes(m); }
                foreach (float d in new[] { ds[2], mid })
                {
                    cam.SetDistance(d);
                    yield return Frames(40);
                    yield return Measure(rock, m, "m" + d);
                }
                if (!Only("notoggles")) { yield return Frames(20); yield return Toggles(rock, m, "h90"); }
            }
            finally
            {
                FlightCamera.SetTarget(FlightGlobals.ActiveVessel);
                GameEvents.onShowUI.Fire();
            }
            _done = true;
        }

        // The user's screenshot8: above the craft, looking down onto the sunlit rock, 20-150 m. Camera placed by hand along
        // the craft's axis (both ways) and the rock's outward direction, plain and tilted toward the sun.
        private IEnumerator UserView(Vessel craft, ModuleVolumetricAsteroid m, string name)
        {
            FlightCamera fc = FlightCamera.fetch;
            Camera eye = fc.mainCamera;
            Transform st = m.Surface.transform;
            Vector3 c = st.position, at = craft.CoM;
            Vector3 sun = Planetarium.fetch != null && Planetarium.fetch.Sun != null ? (Planetarium.fetch.Sun.position - at).normalized : Vector3.up;
            var axes = new List<(string N, Vector3 D)> { ("down", -craft.transform.up), ("sun", sun) };
            foreach (var x in axes) Trace("NOTE userview axis " + x.N + ": sun dot " + S(Vector3.Dot(x.D, sun).ToString("F2")) + ", out dot " + S(Vector3.Dot(x.D, (at - c).normalized).ToString("F2")));
            Trace("NOTE userview craft " + S((at - c).magnitude.ToString("F0")) + " m from the surface's centre; field there " + S(m.Field.Evaluate(Local(st, at)).ToString("F2")));
            fc.enabled = false;
            try
            {
                foreach (var x in axes)
                    foreach (float d in new[] { 20f, 40f, 70f, 150f })
                        foreach (float tilt in new[] { 0f, 30f })
                        {
                            Vector3 side = Vector3.Cross(x.D, sun); if (side.sqrMagnitude < 1e-4f) side = Vector3.Cross(x.D, Vector3.forward);
                            Vector3 dir = Quaternion.AngleAxis(tilt, side.normalized) * x.D;
                            fc.transform.position = at + dir * d;
                            fc.transform.rotation = Quaternion.LookRotation(at - fc.transform.position, Mathf.Abs(Vector3.Dot(dir, sun)) > 0.95f ? Vector3.Cross(dir, side).normalized : sun);
                            yield return Frames(40);
                            float t0 = Time.realtimeSinceStartup;
                            while (m.Surface.Busy && Time.realtimeSinceStartup - t0 < 15) yield return null;
                            yield return Frames(5);
                            string tag = name + "-" + x.N + "-" + d + "-" + tilt;
                            yield return Shot(tag);
                            var lines = m.Surface.Report(eye);
                            Trace("NOTE " + tag + ": eye " + S((eye.transform.position - c).magnitude.ToString("F0")) + " m from centre, busy " + m.Surface.Busy + ", pending " + m.Surface.SwapPending + "; " + lines[0] + " | " + lines[1]);
                            foreach (string l in lines.Skip(2).Take(30)) Trace("NOTE   " + l);
                            if (!Only("noprobe")) yield return Probe(m, tag);
                        }
            }
            finally { fc.enabled = true; }
        }

        private static VolumetricAsteroids.Core.Double3 Local(Transform st, Vector3 w) { Vector3 p = st.InverseTransformPoint(w); return new VolumetricAsteroids.Core.Double3(p.x, p.y, p.z); }

        // shown pieces that share their _VolumetricAsteroidPiece value with another (so Unity may batch them)
        private static string Shared(ModuleVolumetricAsteroid m)
        {
            var mpb = new MaterialPropertyBlock();
            var seen = new Dictionary<float, int>();
            int shown = 0;
            foreach (MeshRenderer r in m.Surface.GetComponentsInChildren<MeshRenderer>(false))
            {
                if (r.name != "piece" || !r.enabled) continue;
                shown++;
                r.GetPropertyBlock(mpb);
                float v = mpb.GetFloat("_VolumetricAsteroidPiece");
                seen[v] = seen.TryGetValue(v, out int n) ? n + 1 : 1;
            }
            return shown + " pieces shown, " + seen.Values.Where(n => n > 1).Sum() + " share a piece value";
        }

        // Finds hole pixels at this view and says what is there. Two off-screen drawings of every shown piece with its own colour:
        // A as the game draws (back faces culled), B both sides. Rock pixels in B but not A see only back faces: the near surface
        // is missing or faces the wrong way. For some of them a ray from the camera is followed through the rock's data and
        // through every shown triangle. Writes a picture: the real screen, hole pixels red.
        private IEnumerator Probe(ModuleVolumetricAsteroid m, string tag)
        {
            Camera eye = FlightCamera.fetch.mainCamera;
            Transform st = m.Surface.transform;
            // every piece notes the last frame the game's camera was about to draw it (after the camera's culling)
            var byMesh = new Dictionary<Mesh, MeshRenderer>();
            foreach (MeshFilter f in st.GetComponentsInChildren<MeshFilter>(true))
            {
                if (f.name != "piece") continue;
                byMesh[f.sharedMesh] = f.GetComponent<MeshRenderer>();
                var seenBy = f.GetComponent<Seen>() ?? f.gameObject.AddComponent<Seen>();
                seenBy.Eye = eye;
            }
            yield return null; yield return null;
            yield return new WaitForEndOfFrame();
            int frame = Time.frameCount;
            Texture2D screen = ScreenCapture.CaptureScreenshotAsTexture();
            var shown = m.Surface.ShownMeshes().ToList();
            int w = Screen.width, h = Screen.height;
            var rt = new RenderTexture(w, h, 24);
            var read = new Texture2D(w, h, TextureFormat.RGB24, false);
            var mat = new Material(Shader.Find("Hidden/Internal-Colored"));
            mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual); mat.SetInt("_ZWrite", 1);
            Color32[] Ids(UnityEngine.Rendering.CullMode cull)
            {
                mat.SetInt("_Cull", (int)cull);
                var cb = new UnityEngine.Rendering.CommandBuffer();
                cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, true, Color.black);
                cb.SetViewProjectionMatrices(eye.worldToCameraMatrix, GL.GetGPUProjectionMatrix(eye.projectionMatrix, true));
                var block = new MaterialPropertyBlock();
                for (int k = 0; k < shown.Count; k++)
                {
                    int id = k + 1;
                    block.SetColor("_Color", new Color((id & 255) / 255f, (id >> 8) / 255f, 1, 1));
                    Matrix4x4 model = st.localToWorldMatrix * Matrix4x4.Translate(shown[k].Origin);
                    // without vertex colours: the probe shader multiplies by them
                    for (int sub = 0; sub < shown[k].Mesh.subMeshCount; sub++) cb.DrawMesh(Plain(shown[k].Mesh), model, mat, sub, 0, block);
                }
                Graphics.ExecuteCommandBuffer(cb);
                cb.Release();
                RenderTexture.active = rt; read.ReadPixels(new Rect(0, 0, w, h), 0, 0); RenderTexture.active = null;
                return read.GetPixels32();
            }
            Color32[] a = Ids(UnityEngine.Rendering.CullMode.Back), b = Ids(UnityEngine.Rendering.CullMode.Off);
            foreach (Mesh x in _plain.Values) Destroy(x);
            _plain.Clear();
            Destroy(mat); Destroy(rt); Destroy(read);
            Color32[] real = screen.GetPixels32();
            int rock = 0, holes = 0, culledPx = 0;
            var samples = new List<int>();
            var culled = new Dictionary<int, int>();
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i].b != 0)
                {
                    int k = a[i].r + (a[i].g << 8) - 1;
                    if (k >= 0 && k < shown.Count && byMesh.TryGetValue(shown[k].Mesh, out MeshRenderer pr) && pr.GetComponent<Seen>().Frame != frame)
                    {
                        culledPx++;
                        culled[k] = culled.TryGetValue(k, out int c0) ? c0 + 1 : 1;
                        real[i] = new Color32(0, 255, 0, 255);
                    }
                }
                if (b[i].b == 0) continue;
                rock++;
                if (a[i].b != 0) continue;
                holes++;
                if (holes % 97 == 1 && samples.Count < 40) samples.Add(i);
                real[i] = new Color32(255, 0, 0, 255);
            }
            WritePpm("volasteroids-save-probe-" + tag + ".ppm", real, w, h);
            Destroy(screen);
            Trace("NOTE probe " + tag + ": rock covers " + rock + " px, of which " + holes + " show only back faces (near surface missing or reversed); camera " + S(eye.transform.InverseTransformPoint(st.position).magnitude) + " m from the rock");
            int notSeen = shown.Count(x => byMesh.TryGetValue(x.Mesh, out MeshRenderer pr) && pr.GetComponent<Seen>().Frame != frame);
            Trace("NOTE probe " + tag + ": the game's camera skipped " + notSeen + " of " + shown.Count + " shown pieces this frame; " + culled.Count + " of the skipped ones would be in front at " + culledPx + " px (green in the picture)"
                + "; camera cull distances " + string.Join(",", eye.layerCullDistances.Select(x => S(x)).Distinct()) + " spherical " + eye.layerCullSpherical + ", occlusion culling " + eye.useOcclusionCulling);
            foreach (var kv in culled.OrderByDescending(x => x.Value).Take(6))
            {
                var x = shown[kv.Key]; MeshRenderer pr = byMesh[x.Mesh];
                Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
                foreach (Vector3 q in x.Mesh.vertices) { Vector3 wq = pr.transform.TransformPoint(q); lo = Vector3.Min(lo, wq); hi = Vector3.Max(hi, wq); }
                Trace("NOTE probe " + tag + " skipped " + Name(x.Key) + " at " + kv.Value + " px: renderer on " + pr.enabled + ", active " + pr.gameObject.activeInHierarchy + ", layer " + pr.gameObject.layer
                    + ", forced off " + pr.forceRenderingOff + ", visible " + pr.isVisible + ", renderer bounds " + pr.bounds.min.ToString("F1") + " to " + pr.bounds.max.ToString("F1") + ", vertices span " + lo.ToString("F1") + " to " + hi.ToString("F1")
                    + ", mesh bounds " + x.Mesh.bounds.center.ToString("F1") + " size " + x.Mesh.bounds.size.ToString("F1") + ", piece at " + pr.transform.localPosition.ToString("F1") + " under " + pr.transform.parent.name + ", materials " + string.Join("+", pr.sharedMaterials.Select(q => q == null ? "null" : q.name)) + ", " + x.Mesh.vertexCount + " vertices");
            }
            // the rays: where the data says rock starts, and what triangles each ray meets
            var tris = new List<(Vector3 A, Vector3 B, Vector3 C, int Piece, int Sub)>();
            for (int k = 0; k < shown.Count; k++)
            {
                Vector3[] v = shown[k].Mesh.vertices;
                for (int sub = 0; sub < shown[k].Mesh.subMeshCount; sub++)
                {
                    int[] t = shown[k].Mesh.GetTriangles(sub);
                    for (int i = 0; i + 2 < t.Length; i += 3) tris.Add((v[t[i]] + shown[k].Origin, v[t[i + 1]] + shown[k].Origin, v[t[i + 2]] + shown[k].Origin, k, sub));
                }
            }
            int dataRock = 0, dataOpen = 0, reversed = 0, missing = 0, logged = 0;
            foreach (int i in samples)
            {
                Ray r = eye.ScreenPointToRay(new Vector3(i % w + 0.5f, i / w + 0.5f, 0));
                Vector3 o = st.InverseTransformPoint(r.origin), dir = st.InverseTransformDirection(r.direction).normalized;
                // first rock along the ray in the data
                float enter = -1;
                for (float t = 0; t < 400; t += 0.05f)
                    if (m.Field.Evaluate(new VolumetricAsteroids.Core.Double3(o.x + dir.x * t, o.y + dir.y * t, o.z + dir.z * t)) > 0) { enter = t; break; }
                if (enter < 0) dataOpen++; else dataRock++;
                // every triangle the ray meets, nearest first
                var hits = new List<(float T, bool Front, int Piece, int Sub)>();
                foreach (var q in tris)
                {
                    Vector3 e1 = q.B - q.A, e2 = q.C - q.A, pv = Vector3.Cross(dir, e2);
                    float det = Vector3.Dot(e1, pv);
                    if (Mathf.Abs(det) < 1e-9f) continue;
                    float inv = 1 / det; Vector3 tv = o - q.A;
                    float u = Vector3.Dot(tv, pv) * inv; if (u < 0 || u > 1) continue;
                    Vector3 qv = Vector3.Cross(tv, e1);
                    float vv = Vector3.Dot(dir, qv) * inv; if (vv < 0 || u + vv > 1) continue;
                    float tt = Vector3.Dot(e2, qv) * inv; if (tt <= 0) continue;
                    hits.Add((tt, Vector3.Dot(Vector3.Cross(e1, e2), dir) < 0, q.Piece, q.Sub));
                }
                hits.Sort((x, y) => x.T.CompareTo(y.T));
                bool firstIsBack = hits.Count > 0 && !hits[0].Front && enter >= 0 && Mathf.Abs(hits[0].T - enter) < 1;
                if (firstIsBack) reversed++;
                else if (enter >= 0 && (hits.Count == 0 || hits[0].T > enter + 1)) missing++;
                if (logged++ < 8)
                {
                    Vector3 at = o + dir * (enter >= 0 ? enter : 0);
                    var near = shown.Select((x, k) => (x, k)).Where(z => z.x.Mesh.bounds.Contains(at - z.x.Origin)).Select(z => Name(z.x.Key) + " (" + z.x.Mesh.subMeshCount + " submeshes, " + z.x.Mesh.vertexCount + " vertices)").ToList();
                    string fresh = "";
                    foreach (var z in shown.Where(x => x.Mesh.bounds.Contains(at - x.Origin)))
                    {
                        var lm = new VolumetricAsteroids.Core.LodMesher().Build(new VolumetricAsteroids.Core.LodSurface { Field = m.Field }, z.Key);
                        long have = 0; for (int s2 = 0; s2 < z.Mesh.subMeshCount; s2++) have += z.Mesh.GetIndexCount(s2) / 3;
                        fresh += " " + Name(z.Key) + ": shown " + have + " triangles, fresh build " + (lm == null || lm.Triangles == null ? 0 : lm.Triangles.Length / 3) + ";";
                    }
                    Trace("NOTE probe " + tag + " pixel " + (i % w) + "," + (h - 1 - i / w) + ": data rock from " + (enter >= 0 ? S(Mathf.Round(enter * 10) / 10) + " m" : "nowhere")
                        + (enter >= 0 ? " at " + at.ToString("F1") : "") + "; triangles met " + hits.Count + ": "
                        + string.Join(", ", hits.Take(4).Select(x => S(Mathf.Round(x.T * 10) / 10) + " m " + (x.Front ? "front" : "BACK") + " " + Name(shown[x.Piece].Key) + "/" + x.Sub))
                        + "; pieces whose box holds that point: " + string.Join(", ", near) + ";" + fresh);
                }
            }
            if (samples.Count > 0) Trace("NOTE probe " + tag + ": of " + samples.Count + " sampled hole pixels, the data has rock on " + dataRock + " (open on " + dataOpen + "); the first triangle there faces away on " + reversed + "; no triangle where the rock starts on " + missing);
        }

        // Hole pixels counted on the real screen: rock front faces cover the pixel (drawn off-screen), yet the screen there
        // matches the background taken with the rock hidden. Several frames, as holes come and go.
        private Color32[] _cover, _background;
        private IEnumerator Count(int[] result)
        {
            int worst = 0; long sum = 0;
            for (int f = 0; f < 6; f++)
            {
                for (int i = 0; i < 4; i++) yield return null;
                yield return new WaitForEndOfFrame();
                Texture2D t = ScreenCapture.CaptureScreenshotAsTexture();
                Color32[] real = t.GetPixels32();
                Destroy(t);
                int n = 0;
                for (int i = 0; i < real.Length; i += 2)
                {
                    if (_cover[i].b == 0) continue;
                    Color32 a = real[i], b = _background[i];
                    if (Math.Abs(a.r - b.r) < 5 && Math.Abs(a.g - b.g) < 5 && Math.Abs(a.b - b.b) < 5) n++;
                }
                worst = Math.Max(worst, n); sum += n;
            }
            result[0] = worst; result[1] = (int)(sum / 6);
        }

        private IEnumerator Measure(Vessel rock, ModuleVolumetricAsteroid m, string tag)
        {
            Camera eye = FlightCamera.fetch.mainCamera;
            var pieces = m.Surface.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled).ToArray();
            // the rock's cover, as in the probe
            {
                int w = Screen.width, h = Screen.height;
                var rt = new RenderTexture(w, h, 24); var read = new Texture2D(w, h, TextureFormat.RGB24, false);
                var mat = new Material(Shader.Find("Hidden/Internal-Colored"));
                mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual); mat.SetInt("_ZWrite", 1); mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Back);
                var cb = new UnityEngine.Rendering.CommandBuffer();
                cb.SetRenderTarget(rt); cb.ClearRenderTarget(true, true, Color.black);
                cb.SetViewProjectionMatrices(eye.worldToCameraMatrix, GL.GetGPUProjectionMatrix(eye.projectionMatrix, true));
                var block = new MaterialPropertyBlock();
                for (int k = 0; k < pieces.Length; k++)
                {
                    int id = k + 1;
                    block.SetColor("_Color", new Color((id & 255) / 255f, (id >> 8) / 255f, 1, 1));
                    Mesh pm = Plain(pieces[k].GetComponent<MeshFilter>().sharedMesh);
                    for (int sub = 0; sub < pm.subMeshCount; sub++) cb.DrawMesh(pm, pieces[k].localToWorldMatrix, mat, sub, 0, block);
                }
                Graphics.ExecuteCommandBuffer(cb); cb.Release();
                RenderTexture.active = rt; read.ReadPixels(new Rect(0, 0, w, h), 0, 0); RenderTexture.active = null;
                _cover = read.GetPixels32();
                foreach (Mesh x in _plain.Values) Destroy(x);
                _plain.Clear();
                Destroy(mat); Destroy(rt); Destroy(read);
            }
            foreach (var r in pieces) r.enabled = false;
            for (int i = 0; i < 4; i++) yield return null;
            yield return new WaitForEndOfFrame();
            { Texture2D t = ScreenCapture.CaptureScreenshotAsTexture(); _background = t.GetPixels32(); Destroy(t); }
            foreach (var r in pieces) r.enabled = true;
            int coverPx = 0; for (int i = 0; i < _cover.Length; i += 2) if (_cover[i].b != 0) coverPx++;
            var res = new int[2];
            yield return Count(res);
            Trace("NOTE measure " + tag + ": rock covers " + coverPx + " px (every 2nd); hole px as is: worst " + res[0] + ", mean " + res[1] + " over 6 frames");
            yield return Tally(pieces);
            yield return Shot("measure-" + tag);
            if (Only("uvtests")) { yield return UvTests(m, pieces, tag); yield break; }
            if (Only("piecetests")) { yield return PieceTests(pieces, tag); yield break; }
            if (Only("occluders")) { yield return Occluders(m, pieces, tag); yield break; }
            if (Only("tallyonly")) yield break;
            IEnumerator Try(string what, Action on, Action off)
            {
                on();
                yield return Frames(10);
                var x = new int[2];
                yield return Count(x);
                off();
                yield return Frames(6);
                Trace("NOTE measure " + tag + ": " + what + ": worst " + x[0] + ", mean " + x[1]);
            }
            yield return Try("as is again", () => { }, () => { });
            foreach (Behaviour b in eye.GetComponents<Behaviour>())
            {
                if (b is Camera || !b.enabled) continue;
                Behaviour bb = b;
                yield return Try("main camera " + b.GetType().Name + " off", () => bb.enabled = false, () => bb.enabled = true);
            }
            foreach (Camera c in Camera.allCameras.Where(c => c != eye && !c.name.StartsWith("UI")).ToArray())
            {
                Camera cc = c;
                yield return Try("camera " + c.name + " off", () => cc.enabled = false, () => cc.enabled = true);
            }
            RenderingPath path = eye.renderingPath;
            yield return Try("main camera forward", () => eye.renderingPath = RenderingPath.Forward, () => eye.renderingPath = path);
            // other renderers whose bounds reach the rock or the screen in front of it, grouped by shader
            Bounds near = new Bounds(rock.transform.position, Vector3.one * (float)(m.Extent * 3));
            var others = FindObjectsOfType<Renderer>().Where(r => r.enabled && r.gameObject.activeInHierarchy && r.name != "piece" && r.isVisible
                && (r.bounds.Intersects(near) || r.bounds.size.magnitude > 1000)).ToArray();
            foreach (var g in others.GroupBy(r => (r.sharedMaterial != null && r.sharedMaterial.shader != null ? r.sharedMaterial.shader.name : "none") + " layer " + r.gameObject.layer))
            {
                var list = g.ToArray();
                yield return Try(list.Length + " renderers with " + g.Key + " off (first " + list[0].name + ")", () => { foreach (var r in list) if (r != null) r.enabled = false; }, () => { foreach (var r in list) if (r != null) r.enabled = true; });
            }
            var mats = pieces.Where(r => r != null).SelectMany(r => r.sharedMaterials).Distinct().ToArray();
            var queues = mats.Select(x => x.renderQueue).ToArray();
            yield return Try("our materials at queue 2450", () => { foreach (var x in mats) x.renderQueue = 2450; }, () => { for (int i = 0; i < mats.Length; i++) mats[i].renderQueue = queues[i]; });
            yield return Try("our pieces cast no shadows", () => { foreach (var r in pieces) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; }, () => { foreach (var r in pieces) if (r != null) r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On; });
            yield return Try("our pieces receive no shadows", () => { foreach (var r in pieces) if (r != null) r.receiveShadows = false; }, () => { foreach (var r in pieces) if (r != null) r.receiveShadows = true; });
            yield return Try("as is at the end", () => { }, () => { });
        }

        // which pieces the hole pixels belong to, and how those pieces differ from the ones that draw
        private IEnumerator Tally(MeshRenderer[] pieces)
        {
            yield return new WaitForEndOfFrame();
            Texture2D t = ScreenCapture.CaptureScreenshotAsTexture();
            Color32[] real = t.GetPixels32();
            Destroy(t);
            var hole = new int[pieces.Length]; var cover = new int[pieces.Length];
            _hole = hole; _coverOf = cover;
            for (int i = 0; i < real.Length; i++)
            {
                if (_cover[i].b == 0) continue;
                int k = _cover[i].r + (_cover[i].g << 8) - 1;
                if (k < 0 || k >= pieces.Length) continue;
                cover[k]++;
                Color32 a = real[i], b = _background[i];
                if (Math.Abs(a.r - b.r) < 5 && Math.Abs(a.g - b.g) < 5 && Math.Abs(a.b - b.b) < 5) hole[k]++;
            }
            string Describe(int k)
            {
                MeshRenderer r = pieces[k];
                Mesh mm = r.GetComponent<MeshFilter>().sharedMesh;
                var blk = new MaterialPropertyBlock(); r.GetPropertyBlock(blk);
                Color32[] cs = mm.colors32; Vector2[] uv = mm.uv; Vector3[] nn = mm.normals;
                string Range(IEnumerable<float> xs) { var l = xs.ToList(); return l.Count == 0 ? "none" : l.Min().ToString("F2") + ".." + l.Max().ToString("F2"); }
                string props = string.Join(" ", new[] { "_VolumetricAsteroidPiece", "_Opacity", "_RimFalloff", "_Fade", "_Dissolve", "_TemperatureColor", "_BurnColor", "_RimColor", "_Color" }
                    .Select(n => n + "=" + (n.EndsWith("Color") ? blk.GetColor(n).ToString("F2") : S(blk.GetFloat(n)))));
                return "piece " + r.transform.GetSiblingIndex() + " " + hole[k] + "/" + cover[k] + " px: " + mm.vertexCount + " vertices, " + mm.subMeshCount + " submeshes, channels"
                    + (nn.Length > 0 ? " normals" : "") + (uv.Length > 0 ? " uv" : "") + (mm.uv2.Length > 0 ? " uv2" : "") + (cs.Length > 0 ? " colours" : "") + (mm.tangents.Length > 0 ? " tangents" : "")
                    + ", colour alpha " + Range(cs.Select(c => (float)c.a)) + ", colour red " + Range(cs.Select(c => (float)c.r)) + ", uv x " + Range(uv.Select(q => q.x)) + ", uv y " + Range(uv.Select(q => q.y))
                    + ", normal length " + Range(nn.Select(q => q.magnitude)) + ", materials " + string.Join("+", r.sharedMaterials.Select(q => q == null ? "null" : q.name + "#" + q.GetInstanceID()))
                    + ", block " + (blk.isEmpty ? "EMPTY" : props) + ", layer " + r.gameObject.layer + ", scale " + r.transform.localScale.ToString("F2") + ", static batch " + r.isPartOfStaticBatch
                    + ", mesh name " + mm.name + " #" + mm.GetInstanceID() + ", readable " + mm.isReadable + ", index format " + mm.indexFormat;
            }
            var order = Enumerable.Range(0, pieces.Length).Where(k => cover[k] > 50).OrderByDescending(k => (double)hole[k] / cover[k]).ToList();
            int mostly = order.Count(k => hole[k] > cover[k] * 0.8), clean = order.Count(k => hole[k] < cover[k] * 0.05);
            Trace("NOTE tally: of " + order.Count + " pieces covering over 50 px, " + mostly + " are over 80% hole, " + clean + " under 5%");
            foreach (int k in order.Take(8)) if (pieces[k] != null) Trace("NOTE tally hole " + Describe(k));
            foreach (int k in order.Skip(order.Count - 4)) if (pieces[k] != null) Trace("NOTE tally clean " + Describe(k));
        }

        private static string Props(Material x)
        {
            if (x == null) return "null";
            var parts = new List<string>();
            Shader sh = x.shader;
            for (int i = 0; i < sh.GetPropertyCount(); i++)
            {
                string n = sh.GetPropertyName(i);
                switch (sh.GetPropertyType(i))
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Float: case UnityEngine.Rendering.ShaderPropertyType.Range: parts.Add(n + "=" + S(x.GetFloat(n))); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color: parts.Add(n + "=" + x.GetColor(n).ToString("F2")); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: parts.Add(n + "=" + x.GetVector(n).ToString("F2")); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Texture: parts.Add(n + "=" + (x.GetTexture(n) != null ? x.GetTexture(n).name : "none")); break;
                }
            }
            return x.name + "#" + x.GetInstanceID() + " shader " + sh.name + " queue " + x.renderQueue + ": " + string.Join(" ", parts);
        }

        // at a view with holes: the hole count with the pieces' texture coordinates or colours changed, or a fresh material
        private IEnumerator UvTests(ModuleVolumetricAsteroid m, MeshRenderer[] pieces, string tag)
        {
            Material ours = pieces[0].sharedMaterial;
            Trace("NOTE uv " + tag + " our material: " + Props(ours));
            Renderer sr = m.StockRenderer;
            Trace("NOTE uv " + tag + " stock renderer material: " + Props(sr.sharedMaterial) + "; same object as ours " + (sr.sharedMaterial == ours));
            Mesh sm = sr.GetComponent<MeshFilter>().sharedMesh;
            Color32[] sc = sm.colors32; Vector2[] su = sm.uv;
            Trace("NOTE uv " + tag + " stock mesh: " + sm.vertexCount + " vertices, uv x " + su.Min(q => q.x).ToString("F2") + ".." + su.Max(q => q.x).ToString("F2") + ", uv y " + su.Min(q => q.y).ToString("F2") + ".." + su.Max(q => q.y).ToString("F2")
                + ", colours " + sc.Length + (sc.Length > 0 ? " red " + sc.Min(c => c.r) + ".." + sc.Max(c => c.r) + " alpha " + sc.Min(c => c.a) + ".." + sc.Max(c => c.a) : "") + ", uv2 " + sm.uv2.Length + ", tangents " + sm.tangents.Length);
            var prefab = PartLoader.getPartInfoByName("PotatoRoid")?.partPrefab;
            Renderer pr = prefab != null ? prefab.GetComponentsInChildren<Renderer>(true).FirstOrDefault() : null;
            if (pr != null) Trace("NOTE uv " + tag + " prefab material: " + Props(pr.sharedMaterial));
            var meshes = pieces.Select(r => r.GetComponent<MeshFilter>().sharedMesh).ToArray();
            var keepUv = meshes.Select(x => x.uv).ToArray();
            var keepCol = meshes.Select(x => x.colors32).ToArray();
            IEnumerator Try(string what, Action on, Action off)
            {
                on();
                yield return Frames(10);
                var x = new int[2];
                yield return Count(x);
                yield return Shot("uv-" + tag + "-" + what.Replace(' ', '-'));
                off();
                yield return Frames(6);
                Trace("NOTE uv " + tag + ": " + what + ": worst " + x[0] + ", mean " + x[1]);
            }
            void Uv(Func<Vector2, Vector2> f) { for (int i = 0; i < meshes.Length; i++) { meshes[i].uv = keepUv[i].Select(f).ToArray(); meshes[i].UploadMeshData(false); } }
            void UvBack() { for (int i = 0; i < meshes.Length; i++) { meshes[i].uv = keepUv[i]; meshes[i].UploadMeshData(false); } }
            yield return Try("as is", () => { }, () => { });
            yield return Try("uv y halved", () => Uv(q => new Vector2(q.x, q.y * 0.5f)), UvBack);
            yield return Try("uv y 0.3", () => Uv(q => new Vector2(q.x, 0.3f)), UvBack);
            yield return Try("uv y 0.8", () => Uv(q => new Vector2(q.x, 0.8f)), UvBack);
            yield return Try("uv x 0.5", () => Uv(q => new Vector2(0.5f, q.y)), UvBack);
            yield return Try("colours black", () => { foreach (var x in meshes) { x.colors32 = new Color32[x.vertexCount]; x.UploadMeshData(false); } },
                () => { for (int i = 0; i < meshes.Length; i++) { meshes[i].colors32 = keepCol[i]; meshes[i].UploadMeshData(false); } });
            if (pr != null)
            {
                var fresh = new Material(pr.sharedMaterial);
                var mats = pieces.Select(r => r.sharedMaterials).ToArray();
                yield return Try("prefab material copy", () => { foreach (var r in pieces) r.sharedMaterials = new[] { fresh }; }, () => { for (int i = 0; i < pieces.Length; i++) pieces[i].sharedMaterials = mats[i]; });
            }
            yield return Try("as is at the end", () => { }, () => { });
            Trace("NOTE uv " + tag + " our material at the end: " + Props(ours));
        }

        private int[] _hole, _coverOf;

        // the worst hole pieces: what is on them, then a fresh mesh for some, a brand-new object for others, and the count each time
        private IEnumerator PieceTests(MeshRenderer[] pieces, string tag)
        {
            var bad = Enumerable.Range(0, pieces.Length).Where(k => _coverOf[k] > 50 && _hole[k] > _coverOf[k] * 0.8).OrderByDescending(k => _hole[k]).ToList();
            var good = Enumerable.Range(0, pieces.Length).Where(k => _coverOf[k] > 50 && _hole[k] < _coverOf[k] * 0.05).Take(3).ToList();
            Trace("NOTE piece " + tag + ": " + bad.Count + " pieces mostly hole");
            foreach (int k in bad.Take(6).Concat(good))
            {
                MeshRenderer r = pieces[k];
                Mesh mm = r.GetComponent<MeshFilter>().sharedMesh;
                Trace("NOTE piece " + tag + (bad.Contains(k) ? " HOLE " : " good ") + r.transform.GetSiblingIndex() + ": components " + string.Join(",", r.GetComponents<Component>().Select(c => c.GetType().Name))
                    + ", children " + r.transform.childCount + ", extra vertex streams " + (r.additionalVertexStreams != null ? r.additionalVertexStreams.name + " " + r.additionalVertexStreams.vertexCount : "none")
                    + ", light probes " + r.lightProbeUsage + ", reflection probes " + r.reflectionProbeUsage + ", motion vectors " + r.motionVectorGenerationMode + ", rendering layer mask " + r.renderingLayerMask
                    + ", sorting " + r.sortingLayerID + "/" + r.sortingOrder + ", priority " + r.rendererPriority + ", lightmap " + r.lightmapIndex + ", occlusion when dynamic " + r.allowOcclusionWhenDynamic
                    + ", world " + r.transform.position.ToString("F1") + " rotation " + r.transform.rotation.eulerAngles.ToString("F1") + " lossy scale " + r.transform.lossyScale.ToString("F3")
                    + ", mesh " + mm.vertexCount + " vertices, " + string.Join("/", Enumerable.Range(0, mm.subMeshCount).Select(i => mm.GetIndexCount(i) + " indices start " + mm.GetIndexStart(i) + " base " + mm.GetBaseVertex(i) + " " + mm.GetTopology(i)))
                    + ", vertex buffers " + mm.vertexBufferCount + ", attributes " + string.Join(" ", mm.GetVertexAttributes().Select(a => a.attribute + ":" + a.format + "x" + a.dimension + "@" + a.stream)));
            }
            if (bad.Count == 0) yield break;
            var half = bad.Where((k, i) => i % 2 == 0).ToList(); var other = bad.Where((k, i) => i % 2 == 1).ToList();
            var keepMesh = half.Select(k => pieces[k].GetComponent<MeshFilter>().sharedMesh).ToArray();
            var copies = new List<GameObject>();
            IEnumerator CountHoles(string what)
            {
                yield return Frames(10);
                yield return new WaitForEndOfFrame();
                Texture2D t = ScreenCapture.CaptureScreenshotAsTexture();
                Color32[] real = t.GetPixels32(); Destroy(t);
                int a = 0, b = 0, aCover = 0, bCover = 0;
                for (int i = 0; i < real.Length; i++)
                {
                    if (_cover[i].b == 0) continue;
                    int k = _cover[i].r + (_cover[i].g << 8) - 1;
                    bool inA = half.Contains(k), inB = other.Contains(k);
                    if (!inA && !inB) continue;
                    Color32 x = real[i], y = _background[i];
                    bool hole = Math.Abs(x.r - y.r) < 5 && Math.Abs(x.g - y.g) < 5 && Math.Abs(x.b - y.b) < 5;
                    if (inA) { aCover++; if (hole) a++; } else { bCover++; if (hole) b++; }
                }
                Trace("NOTE piece " + tag + " " + what + ": first half of the hole pieces " + a + "/" + aCover + " px hole, second half " + b + "/" + bCover);
                yield return Shot("piece-" + tag + "-" + what.Replace(' ', '-'));
            }
            yield return CountHoles("as is");
            // first half: a brand-new mesh with the same data
            for (int i = 0; i < half.Count; i++)
            {
                Mesh o = keepMesh[i];
                var n = new Mesh { name = "fresh copy" };
                n.vertices = o.vertices; n.normals = o.normals; n.uv = o.uv; n.colors32 = o.colors32;
                if (o.tangents.Length > 0) n.tangents = o.tangents;
                n.subMeshCount = o.subMeshCount;
                for (int sub = 0; sub < o.subMeshCount; sub++) n.SetTriangles(o.GetTriangles(sub), sub);
                n.RecalculateBounds();
                pieces[half[i]].GetComponent<MeshFilter>().sharedMesh = n;
            }
            yield return CountHoles("first half fresh meshes");
            // second half: a brand-new object drawing the same mesh with the same materials and block, the old renderer off
            foreach (int k in other)
            {
                MeshRenderer r = pieces[k];
                var go = new GameObject("piece copy") { layer = r.gameObject.layer };
                go.transform.SetParent(r.transform.parent, false);
                go.transform.localPosition = r.transform.localPosition; go.transform.localRotation = r.transform.localRotation; go.transform.localScale = r.transform.localScale;
                go.AddComponent<MeshFilter>().sharedMesh = r.GetComponent<MeshFilter>().sharedMesh;
                var nr = go.AddComponent<MeshRenderer>();
                nr.sharedMaterials = r.sharedMaterials;
                var blk = new MaterialPropertyBlock(); r.GetPropertyBlock(blk); nr.SetPropertyBlock(blk);
                r.enabled = false;
                copies.Add(go);
            }
            yield return CountHoles("second half new objects");
            // and the second half drawn by hand each frame, bypassing any renderer
            foreach (var go in copies) go.GetComponent<MeshRenderer>().enabled = false;
            for (int f = 0; f < 12; f++)
            {
                foreach (int k in other) { MeshRenderer r = pieces[k]; Mesh mm = r.GetComponent<MeshFilter>().sharedMesh; for (int sub = 0; sub < mm.subMeshCount; sub++) Graphics.DrawMesh(mm, r.localToWorldMatrix, r.sharedMaterials[Math.Min(sub, r.sharedMaterials.Length - 1)], r.gameObject.layer, null, sub); }
                yield return null;
            }
            yield return CountHolesWhileDrawing(pieces, other, tag);
            foreach (var go in copies) Destroy(go);
            foreach (int k in other) pieces[k].enabled = true;
            for (int i = 0; i < half.Count; i++) { Mesh n = pieces[half[i]].GetComponent<MeshFilter>().sharedMesh; pieces[half[i]].GetComponent<MeshFilter>().sharedMesh = keepMesh[i]; Destroy(n); }
            yield return CountHoles("all put back");
        }

        private IEnumerator CountHolesWhileDrawing(MeshRenderer[] pieces, List<int> other, string tag)
        {
            for (int f = 0; f < 3; f++)
            {
                foreach (int k in other) { MeshRenderer r = pieces[k]; Mesh mm = r.GetComponent<MeshFilter>().sharedMesh; for (int sub = 0; sub < mm.subMeshCount; sub++) Graphics.DrawMesh(mm, r.localToWorldMatrix, r.sharedMaterials[Math.Min(sub, r.sharedMaterials.Length - 1)], r.gameObject.layer, null, sub); }
                if (f < 2) yield return null;
            }
            yield return new WaitForEndOfFrame();
            Texture2D t = ScreenCapture.CaptureScreenshotAsTexture();
            Color32[] real = t.GetPixels32(); Destroy(t);
            int b = 0, bCover = 0;
            for (int i = 0; i < real.Length; i++)
            {
                if (_cover[i].b == 0) continue;
                int k = _cover[i].r + (_cover[i].g << 8) - 1;
                if (!other.Contains(k)) continue;
                bCover++;
                Color32 x = real[i], y = _background[i];
                if (Math.Abs(x.r - y.r) < 5 && Math.Abs(x.g - y.g) < 5 && Math.Abs(x.b - y.b) < 5) b++;
            }
            Trace("NOTE piece " + tag + " second half drawn by hand (Graphics.DrawMesh), renderers off: " + b + "/" + bCover + " px hole");
        }

        // everything else the camera could draw between it and the rock, each switched off alone, with the hole count
        private IEnumerator Occluders(ModuleVolumetricAsteroid m, MeshRenderer[] pieces, string tag)
        {
            Camera eye = FlightCamera.fetch.mainCamera;
            bool InView(Bounds b)
            {
                if (b.Contains(eye.transform.position)) return true;
                Vector3 lo = b.min, hi = b.max;
                for (int c = 0; c < 9; c++)
                {
                    Vector3 q = c == 8 ? b.center : new Vector3((c & 1) == 0 ? lo.x : hi.x, (c & 2) == 0 ? lo.y : hi.y, (c & 4) == 0 ? lo.z : hi.z);
                    Vector3 v = eye.WorldToViewportPoint(q);
                    if (v.z > 0 && v.x >= -0.2f && v.x <= 1.2f && v.y >= -0.2f && v.y <= 1.2f) return true;
                }
                return false;
            }
            float far = Vector3.Distance(eye.transform.position, m.Surface.transform.position) + (float)m.Extent;
            var set = new HashSet<MeshRenderer>(pieces);
            var all = FindObjectsOfType<Renderer>().Where(r => !(r is MeshRenderer mr && set.Contains(mr)) && r.gameObject.activeInHierarchy
                && (eye.cullingMask >> r.gameObject.layer & 1) == 1 && InView(r.bounds)
                && (Mathf.Sqrt(r.bounds.SqrDistance(eye.transform.position)) < far || r.GetComponentInParent<Part>() != null)).ToList();
            string Path(Transform t) { string p = t.name; while (t.parent != null && p.Length < 120) { t = t.parent; p = t.name + "/" + p; } return p; }
            Trace("NOTE occ " + tag + ": " + all.Count + " other renderers in view nearer than the rock's far side");
            foreach (var r in all.Take(400))
                Trace("NOTE occ " + tag + ":   " + r.GetType().Name + " " + Path(r.transform) + ", enabled " + r.enabled + ", layer " + r.gameObject.layer + ", shadows " + (r is MeshRenderer ? r.shadowCastingMode.ToString() : "-")
                    + ", materials " + string.Join("+", r.sharedMaterials.Select(x => x == null ? "null" : x.name + ":" + x.shader.name + ":" + x.renderQueue)) + ", bounds " + r.bounds.center.ToString("F1") + " size " + r.bounds.size.ToString("F1"));
            Renderer sr = m.StockRenderer;
            if (sr != null) Trace("NOTE occ " + tag + ": stock renderer enabled " + sr.enabled + ", shadows " + sr.shadowCastingMode + ", active " + sr.gameObject.activeInHierarchy + ", forced off " + sr.forceRenderingOff + ", visible " + sr.isVisible);
            // whole groups first: every renderer of each shader at once, then one by one within groups that matter
            foreach (var g in all.Where(x => x.enabled).GroupBy(x => x.sharedMaterial != null ? x.sharedMaterial.shader.name : "none"))
            {
                var list = g.ToList();
                var z = new int[2];
                foreach (var r in list) r.enabled = false;
                yield return Frames(8);
                yield return Count(z);
                foreach (var r in list) if (r != null) r.enabled = true;
                yield return Frames(4);
                Trace("NOTE occ " + tag + ": all " + list.Count + " with shader " + g.Key + " off: worst " + z[0] + ", mean " + z[1]);
            }
            foreach (var r in all.Where(x => x.enabled && x.sharedMaterial != null && !x.sharedMaterial.shader.name.StartsWith("KSP/") && !x.sharedMaterial.shader.name.StartsWith("Waterfall")).Take(40))
            {
                var x = new int[2];
                r.enabled = false;
                yield return Frames(8);
                yield return Count(x);
                r.enabled = true;
                yield return Frames(4);
                Trace("NOTE occ " + tag + ": " + Path(r.transform) + " off: worst " + x[0] + ", mean " + x[1]);
            }
            if (sr != null)
            {
                var mf = sr.GetComponent<MeshFilter>(); Mesh keep = mf.sharedMesh;
                var x = new int[2];
                mf.sharedMesh = null;
                yield return Frames(8);
                yield return Count(x);
                mf.sharedMesh = keep;
                Trace("NOTE occ " + tag + ": stock renderer's mesh taken away: worst " + x[0] + ", mean " + x[1]);
            }
            var y = new int[2];
            yield return Count(y);
            Trace("NOTE occ " + tag + ": as is at the end: worst " + y[0] + ", mean " + y[1]);
        }

        private sealed class Seen : MonoBehaviour
        {
            public Camera Eye; public int Frame = -1;
            private void OnWillRenderObject() { if (Camera.current == Eye) Frame = Time.frameCount; }
        }

        // at the held view: shots as is, with every piece's bounds made huge, and with the camera's cull distances off
        private IEnumerator Fixes(ModuleVolumetricAsteroid m)
        {
            Camera eye = FlightCamera.fetch.mainCamera;
            var filters = m.Surface.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == "piece").ToArray();
            for (int i = 0; i < 3; i++) { yield return Frames(20); yield return Shot("fix-as-is-" + i); }
            var keep = filters.Select(f => f.sharedMesh.bounds).ToArray();
            foreach (var f in filters) f.sharedMesh.bounds = new Bounds(f.sharedMesh.bounds.center, Vector3.one * 200);
            for (int i = 0; i < 3; i++) { yield return Frames(20); yield return Shot("fix-big-bounds-" + i); }
            for (int i = 0; i < filters.Length; i++) if (filters[i] != null) filters[i].sharedMesh.bounds = keep[i];
            float[] cull = eye.layerCullDistances;
            eye.layerCullDistances = new float[32];
            for (int i = 0; i < 3; i++) { yield return Frames(20); yield return Shot("fix-no-cull-distances-" + i); }
            eye.layerCullDistances = cull;
            for (int i = 0; i < 3; i++) { yield return Frames(20); yield return Shot("fix-as-is-again-" + i); }
        }

        private readonly Dictionary<Mesh, Mesh> _plain = new Dictionary<Mesh, Mesh>();
        private Mesh Plain(Mesh m)
        {
            if (_plain.TryGetValue(m, out Mesh p)) return p;
            p = new Mesh { vertices = m.vertices, subMeshCount = m.subMeshCount };
            for (int i = 0; i < m.subMeshCount; i++) p.SetTriangles(m.GetTriangles(i), i, false);
            p.bounds = m.bounds;
            _plain[m] = p;
            return p;
        }

        private static string Name(VolumetricAsteroids.Core.LodKey k) => "L" + k.Level + " " + k.Coord.X + "," + k.Coord.Y + "," + k.Coord.Z;

        private static void WritePpm(string name, Color32[] px, int w, int h)
        {
            var bytes = new List<byte>(System.Text.Encoding.ASCII.GetBytes("P6\n" + w + " " + h + "\n255\n"));
            var body = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    Color32 c = px[(h - 1 - y) * w + x];
                    int o = (y * w + x) * 3; body[o] = c.r; body[o + 1] = c.g; body[o + 2] = c.b;
                }
            bytes.AddRange(body);
            System.IO.File.WriteAllBytes(KSPUtil.ApplicationRootPath + name, bytes.ToArray());
        }

        // one change at a time, a screenshot each, everything put back after
        private IEnumerator Toggles(Vessel rock, ModuleVolumetricAsteroid m, string view)
        {
            int n = 0;
            string Label(string what) { n++; return view + "-" + (n < 10 ? "0" : "") + n + "-" + what; }
            yield return Shot(Label("as-is"));
            var pieces = m.Surface.GetComponentsInChildren<MeshRenderer>(true).Where(r => r.name == "piece" && r.enabled).ToArray();

            Camera main = FlightCamera.fetch.mainCamera;
            // other cameras off: if the holes turn black, they show what those cameras drew behind the rock
            foreach (Camera c in Camera.allCameras.Where(c => c != main && !c.name.StartsWith("UI") && c.name != "markerCam").ToArray())
            {
                c.enabled = false;
                yield return Frames(10);
                yield return Shot(Label("camera-off-" + c.name.Replace(' ', '_')));
                c.enabled = true;
                yield return Frames(5);
            }
            // forward rendering for the main camera
            RenderingPath path = main.renderingPath;
            main.renderingPath = RenderingPath.Forward;
            yield return Frames(10);
            yield return Shot(Label("forward"));
            main.renderingPath = path;
            yield return Frames(10);
            // each script on the main camera off
            foreach (Behaviour b in main.GetComponents<Behaviour>())
            {
                if (b is Camera || !b.enabled) continue;
                b.enabled = false;
                if (b.GetType().Name == "TemporalAntiAliasing") main.ResetProjectionMatrix();
                yield return Frames(12);
                yield return Shot(Label("off-" + b.GetType().Name));
                b.enabled = true;
                yield return Frames(8);
            }
            // our pieces: only the rock material (no dug-rock submesh material), no property block, a far render queue
            var keep = pieces.Select(r => r.sharedMaterials).ToArray();
            foreach (var r in pieces) r.sharedMaterials = new[] { keep[0][0] };
            yield return Frames(10);
            yield return Shot(Label("rock-material-only"));
            for (int i = 0; i < pieces.Length; i++) pieces[i].sharedMaterials = keep[i];
            var blocks = pieces.Select(r => { var b = new MaterialPropertyBlock(); r.GetPropertyBlock(b); return b; }).ToArray();
            foreach (var r in pieces) r.SetPropertyBlock(null);
            yield return Frames(10);
            yield return Shot(Label("no-property-block"));
            for (int i = 0; i < pieces.Length; i++) pieces[i].SetPropertyBlock(blocks[i]);
            // stock's own rock in our place
            Renderer sr = m.StockRenderer;
            if (sr != null)
            {
                var twin = new GameObject("stock twin");
                twin.layer = sr.gameObject.layer;
                twin.transform.SetParent(sr.transform, false);
                twin.AddComponent<MeshFilter>().sharedMesh = sr.GetComponent<MeshFilter>().sharedMesh;
                var tr = twin.AddComponent<MeshRenderer>();
                tr.sharedMaterials = sr.sharedMaterials;
                var spb = new MaterialPropertyBlock(); sr.GetPropertyBlock(spb); if (!spb.isEmpty) tr.SetPropertyBlock(spb);
                foreach (var r in pieces) r.enabled = false;
                yield return Frames(10);
                yield return Shot(Label("stock-rock"));
                Destroy(twin);
                foreach (var r in pieces) r.enabled = true;
                yield return Frames(5);
            }
            // our pieces drawn by a plain stock part shader
            Shader plain = Shader.Find("KSP/Diffuse");
            if (plain != null)
            {
                var pm = new Material(plain);
                if (keep[0][0].HasProperty("_MainTex")) pm.mainTexture = keep[0][0].mainTexture;
                foreach (var r in pieces) r.sharedMaterials = new[] { pm };
                yield return Frames(10);
                yield return Shot(Label("ksp-diffuse"));
                for (int i = 0; i < pieces.Length; i++) pieces[i].sharedMaterials = keep[i];
                Destroy(pm);
            }
            yield return Frames(10);
            yield return Shot(Label("as-is-again"));
        }
    }
}
