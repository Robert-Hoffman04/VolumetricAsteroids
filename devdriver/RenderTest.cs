using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>Throws while armed, as a faulty operation from another mod would.</summary>
    public sealed class ThrowingOperation : DensityOperation
    {
        public static volatile bool Armed;
        public override void Apply(SampleBlock b) { if (Armed) throw new InvalidOperationException("devThrow"); }
        public override Interval Bound(Interval d, Double3 c, double r) => d;
    }

    /// <summary>M2: the drawn surface against stock's, detail levels, fallback, material, save and load.</summary>
    public partial class RenderTest : DevTest
    {
        public string[] Only = new string[0];
        private bool _done;
        protected override bool Complete => _done;

        private Vessel _rock;
        private ModuleVolumetricAsteroid _m;
        private Camera _eye;
        private RenderTexture _rt;
        private Texture2D _read;
        private const int W = 1024, H = 640;


        protected override IEnumerator Run()
        {
            ShapeOperations.Register("devThrow", a => new ThrowingOperation());
            if (Only.Contains("dres") || Only.Contains("giantclass") || Only.Contains("fargiant") || Only.Contains("stress")) FlightBody = "Dres";
            yield return EnterFlight("render", () => new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
            FlightGlobals.ActiveVessel.vesselRanges.orbit.load = 20000; // and the rocks', below
            GameEvents.onHideUI.Fire();
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1;
            Camera.onPreCull += OnPreCullAll;
            _rt = new RenderTexture(W, H, 24);
            _read = new Texture2D(W, H, TextureFormat.RGB24, false);
            foreach (string t in new[] { "A", "C", "E", "secondary", "lumpy", "huge", "patches", "pop", "fallback", "save" })
                if (Only.Contains(t) || Only.Length == 0 && !t.StartsWith("material")) yield return Guarded(Test(t), t);
            if (Only.Contains("dres")) yield return Guarded(Dres(), "dres");
            if (Only.Contains("giantclass")) yield return Guarded(GiantClass(), "giantclass");
            if (Only.Contains("fargiant")) yield return Guarded(FarGiant(), "fargiant");
            if (Only.Contains("stress")) yield return Guarded(Stress(), "stress");
            if (Only.Contains("cost")) yield return Guarded(Cost(), "cost");
            if (Only.Contains("seams")) yield return Guarded(Seams(), "seams");
            if (Only.Contains("holes")) yield return Guarded(Holes(), "holes");
            if (Only.Contains("batch")) yield return Guarded(Batching(), "batch");
            if (Only.Contains("report")) yield return Guarded(ReportCheck(), "report");
            if (Only.Contains("closer")) yield return Guarded(Closer(), "closer");
            if (Only.Contains("holescan")) yield return Guarded(HoleScan(), "holescan");
            if (Only.Contains("fade")) yield return Guarded(FadeCheck(), "fade");
            if (Only.Contains("stencil")) yield return Guarded(StencilFix(), "stencil");
            if (Only.Contains("stencilview")) yield return Guarded(StencilView(), "stencilview");
            if (Only.Contains("toggleshots")) yield return Guarded(ToggleShots(), "toggleshots");
            _done = true;
        }

        private IEnumerator Test(string t)
        {
            switch (t)
            {
                case "A": yield return Spawn(UntrackedObjectClass.A, 20010); yield return Stock(t); yield return Approach(t, 2500); yield return Cavity(t); break;
                case "C": yield return Spawn(UntrackedObjectClass.C, 20012); yield return Stock(t); break;
                case "E": yield return Spawn(UntrackedObjectClass.E, 20014); yield return Stock(t); yield return Approach(t, 2500); yield return Cavity(t); yield return Toggle(t); break;
                case "secondary":
                    yield return Spawn(UntrackedObjectClass.C, 20012, 2); yield return Stock(t); yield return Cavity(t); break;
                case "lumpy":
                    yield return Spawn(UntrackedObjectClass.G, 20016);
                    Check(_m.RecipeName == "devLumpy", "recipe from config in use: " + _m.RecipeName);
                    Look(Sunny(), (float)_m.Extent * 2.2f); yield return Settle(); yield return Shot(t); break;
                case "huge":
                    yield return Spawn(UntrackedObjectClass.H, 20017, 1, 1000);
                    Check(_m.RecipeName == "devHuge" && _m.Extent > 2000, "recipe " + _m.RecipeName + ", reaches " + S(_m.Extent) + " m, voxel " + S(_m.Field.VoxelSize));
                    yield return Approach(t, 2500); yield return Toggle(t); break;
                case "patches":
                    yield return Spawn(UntrackedObjectClass.F, 20015); yield return Patches(t, true); yield return Walls(t); break;
                case "pop":
                    yield return Spawn(UntrackedObjectClass.H, 20017, 1, 1000); yield return Pop(t); break;
                case "fallback": yield return Fallback(); break;
                case "save": yield return SaveLoad(); break;
            }
            _placed = false;
            if (_rock != null) _rock.Die();
            _rock = null;
            yield return new WaitForSecondsRealtime(1);
        }

        private IEnumerator Spawn(UntrackedObjectClass c, int seed, int state = 1, double ahead = 150)
        {
            _rock = SpawnAsteroid("rock " + c, c, seed, ahead, state);
            _rock.vesselRanges.orbit.load = 20000; _rock.vesselRanges.orbit.unload = 22000;
            yield return Until(() => _rock.loaded && _rock.rootPart != null && _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() != null, 60, "the rock");
            _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            Hold();
            yield return Until(() => _m.Shown || _m.HasFailed, 120, "the surface");
            if (!Check(_m.Shown && !_m.StockRenderer.enabled, "class " + c + ": surface shown, stock renderer off; " + _m.Error)) throw new InvalidOperationException("no surface");
            Check(_rock.GetComponentsInChildren<Collider>().Count(x => x.enabled) > 0, "stock colliders on: " + _rock.GetComponentsInChildren<Collider>().Count(x => x.enabled));
            Trace("NOTE class " + c + " built in " + S(_m.BuildMs) + " ms in the background; first set " + S(_m.Surface.LastBuildMs) + " ms, " + _m.Surface.Pieces + " pieces, " + _m.Surface.Triangles + " triangles");
        }

        // --- camera ---

        private static void Hold()
        {
            FlightCamera.fetch.DeactivateUpdate();
            FlightCamera.fetch.transform.parent = null;
        }

        private Transform Frame => _m.StockRenderer.transform;

        private Vector3 Sunny()
        {
            Vector3 sun = (Planetarium.fetch.Sun.position - (Vector3d)Frame.position).normalized;
            Vector3 side = Vector3.Cross(sun, Vector3.up).normalized;
            return Frame.InverseTransformDirection((sun + side * 0.8f).normalized);
        }

        // Camera on a ray from the centre, looking at it.
        private void Look(Vector3 dir, float distance) { Place(dir.normalized * distance, Vector3.zero); }

        // The frame of the world can move under a camera that nothing holds, so the pose is applied again every frame.
        private Vector3 _eyeAt, _eyeTarget; private bool _placed;
        private void Update() { if (_placed && _m != null && _m.StockRenderer != null) Apply(_eyeAt, _eyeTarget); }
        private void OnPreCullAll(Camera c) { if (FlightCamera.fetch != null && c == FlightCamera.fetch.mainCamera) Update(); }

        private void Place(Vector3 local, Vector3 target)
        {
            _eyeAt = local; _eyeTarget = target; _placed = true;
            Apply(local, target);
        }

        private void Apply(Vector3 local, Vector3 target)
        {
            Transform c = FlightCamera.fetch.transform;
            c.position = Frame.TransformPoint(local);
            c.rotation = Quaternion.LookRotation(Frame.TransformPoint(target) - c.position, Frame.up);
            Transform m = FlightCamera.fetch.mainCamera.transform;
            m.position = c.position; m.rotation = c.rotation;
        }

        private IEnumerator Settle()
        {
            // a set can finish for an older viewpoint: wait until nothing starts for some frames
            for (int calm = 0; calm < 4;)
            {
                yield return Until(() => !_m.Surface.Busy, 120, "detail to settle");
                yield return null;
                calm = _m.Surface.Busy ? 0 : calm + 1;
            }
        }

        private IEnumerator Shot(string name)
        {
            yield return null;
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".png");
            yield return null; yield return null;
        }

        private Color32[] Render()
        {
            Update();
            Camera main = FlightCamera.fetch.mainCamera;
            if (_eye == null) { _eye = new GameObject("eye").AddComponent<Camera>(); _eye.enabled = false; DontDestroyOnLoad(_eye.gameObject); }
            _eye.CopyFrom(main);
            _eye.transform.position = main.transform.position; _eye.transform.rotation = main.transform.rotation;
            _eye.cullingMask = 1; _eye.clearFlags = CameraClearFlags.SolidColor; _eye.backgroundColor = new Color(1, 0, 1);
            _eye.targetTexture = _rt; _eye.allowHDR = false; _eye.allowMSAA = false;
            _eye.Render();
            RenderTexture.active = _rt;
            _read.ReadPixels(new Rect(0, 0, W, H), 0, 0);
            RenderTexture.active = null;
            return _read.GetPixels32();
        }

        private static bool Bg(Color32 c) => c.r > 250 && c.g < 5 && c.b > 250;

        private struct Diff { public int Outline, Border, Both; public double Colour; public int Deepest; }

        private static Diff Compare(Color32[] a, Color32[] b)
        {
            var d = new Diff();
            double sum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                bool x = Bg(a[i]), y = Bg(b[i]);
                if (x != y)
                {
                    d.Outline++;
                    // how far it is to a pixel that was the same, in pixels along the axes
                    int far = 1;
                    while (far < 40 && Off(i - far) && Off(i + far) && Off(i - far * W) && Off(i + far * W)) far++;
                    d.Deepest = Math.Max(d.Deepest, far);
                }
                if (!x && i % W > 0 && Bg(a[i - 1]) || x && i % W > 0 && !Bg(a[i - 1])) d.Border++;
                if (!x && !y) { d.Both++; sum += (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b)) / 3.0; }
            }
            d.Colour = d.Both > 0 ? sum / d.Both : 0;
            return d;
            bool Off(int i) => i >= 0 && i < a.Length && Bg(a[i]) != Bg(b[i]);
        }

        // --- tests ---

        private IEnumerator Stock(string t)
        {
            yield return new WaitForSecondsRealtime(1);
            float r = (float)_m.Extent;
            Vector3 dir = Sunny();
            Look(dir, r * 2.2f);
            yield return Settle();
            yield return Shot(t + "-ours");
            Distances(t);
            foreach (float k in new[] { 1.3f, 2.2f, 8f, 30f })
            {
                Look(dir, r * k);
                yield return Settle();
                Color32[] ours = Render(), again = Render();
                _m.Surface.gameObject.SetActive(false); _m.StockRenderer.enabled = true;
                Color32[] stock = Render();
                _m.StockRenderer.enabled = false;
                Color32[] none = Render();
                _m.Surface.gameObject.SetActive(true);
                Diff d = Compare(stock, ours), same = Compare(ours, again), ctl = Compare(stock, none);
                Trace("NOTE " + t + " at " + S(k) + " radii: outline differs " + d.Outline + " px (deepest " + d.Deepest + ", border rows " + d.Border + "), colour " + S(Math.Round(d.Colour, 2))
                    + "/255 over " + d.Both + "; same picture twice " + same.Outline + "/" + S(same.Colour) + "; nothing drawn " + ctl.Outline);
                if (k == 1.3f) continue; // fills the view
                Check(ctl.Outline > 10 && same.Outline == 0 && d.Both > 10 && d.Deepest <= (k > 5 ? 2 : 6), t + " outline like stock's at " + S(k) + " radii, deepest " + d.Deepest + " px");
            }
            _m.Surface.gameObject.SetActive(false); _m.enabled = false; _m.StockRenderer.enabled = true;
            Look(dir, r * 2.2f);
            yield return null; yield return null;
            yield return Shot(t + "-stock");
            _m.StockRenderer.enabled = false; _m.enabled = true; _m.Surface.gameObject.SetActive(true);
            yield return Highlight("ours"); int ours2 = _green;
            _m.Surface.gameObject.SetActive(false); _m.enabled = false; _m.StockRenderer.enabled = true;
            yield return Highlight("stock's mesh"); int stock2 = _green;
            _m.StockRenderer.enabled = false; _m.enabled = true; _m.Surface.gameObject.SetActive(true);
            if (stock2 > 200) Check(Math.Abs(ours2 - stock2) < stock2 * 0.15, t + " highlight like stock's: " + ours2 + " and " + stock2 + " green pixels");
            else Trace("NOTE " + t + " highlight not measurable: stock's own mesh shows none here (" + stock2 + "), ours " + ours2);
        }

        private Vector3 _cavityDir; private float _cavityGround, _cavityDeep;

        private IEnumerator Highlight(string t)
        {
            Look(Sunny(), (float)_m.Extent * 2.2f);
            if (t == "ours") yield return Settle();
            yield return new WaitForSecondsRealtime(1);
            yield return Grab(); int before = Green(_grab);
            _rock.rootPart.RefreshHighlighter();
            _rock.rootPart.highlightType = Part.HighlightType.AlwaysOn; _rock.rootPart.SetHighlightColor(Color.green); _rock.rootPart.SetHighlight(true, false);
            yield return new WaitForSecondsRealtime(1);
            yield return Grab(); int on = Green(_grab);
            yield return Shot("highlight-" + t.Replace("'", "").Replace(' ', '-'));
            _rock.rootPart.SetHighlight(false, false); _rock.rootPart.SetHighlightDefault();
            yield return new WaitForSecondsRealtime(1);
            Trace("NOTE highlight, " + t + ": green pixels " + before + " -> " + on + "; edge highlighting setting " + GameSettings.INFLIGHT_HIGHLIGHT + " " + GameSettings.PART_HIGHLIGHTER_BRIGHTNESSFACTOR);
            _green = on - before;
        }
        private int _green;

        private static int Green(Color32[] p) => p.Count(c => c.g > 60 && c.g > c.r * 1.6f && c.g > c.b * 1.6f);

        private Color32[] _grab;
        private IEnumerator Grab()
        {
            yield return new WaitForEndOfFrame();
            Texture2D x = ScreenCapture.CaptureScreenshotAsTexture();
            _grab = x.GetPixels32();
            Destroy(x);
        }

        private static int Differ(Color32[] a, Color32[] b)
        {
            int n = 0;
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b) > 24) n++;
            return n;
        }

        // Distance from drawn vertices to stock's triangles, and from stock's points to the field's surface.
        private void Distances(string t)
        {
            Mesh sm = _m.StockRenderer.GetComponent<MeshFilter>().sharedMesh;
            Vector3[] sv = sm.vertices; int[] st = sm.triangles;
            var mine = new List<Vector3>();
            foreach (MeshFilter f in _m.Surface.GetComponentsInChildren<MeshFilter>())
                if (f.GetComponent<MeshRenderer>().enabled) foreach (Vector3 p in f.sharedMesh.vertices) mine.Add(p + f.transform.localPosition);
            double worst = 0, sum = 0; int n = 0;
            for (int i = 0; i < mine.Count; i += Math.Max(1, mine.Count / 1500), n++)
            {
                float best = float.MaxValue;
                for (int k = 0; k < st.Length; k += 3) best = Mathf.Min(best, PointTriangle(mine[i], sv[st[k]], sv[st[k + 1]], sv[st[k + 2]]));
                worst = Math.Max(worst, best); sum += best;
            }
            double back = 0;
            for (int k = 0; k < st.Length; k += 3)
            {
                Vector3 c = (sv[st[k]] + sv[st[k + 1]] + sv[st[k + 2]]) / 3;
                foreach (Vector3 p in new[] { c, sv[st[k]] }) back = Math.Max(back, Math.Abs(_m.Field.Evaluate(new Double3(p.x, p.y, p.z))));
            }
            double limit = _m.Field.VoxelSize * 0.6;
            Check(n > 200 && worst < limit && back < limit * 1.6, t + " surfaces apart: ours to stock worst " + worst.ToString("F3") + " mean " + (sum / n).ToString("F3")
                + " m (" + n + " points of " + mine.Count + "), stock to ours by the field " + back.ToString("F3") + " m");
        }

        private static float PointTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 n = Vector3.Cross(b - a, c - a);
            float l = n.magnitude;
            if (l > 1e-9f)
            {
                n /= l;
                if (Vector3.Dot(Vector3.Cross(b - a, p - a), n) >= 0 && Vector3.Dot(Vector3.Cross(c - b, p - b), n) >= 0 && Vector3.Dot(Vector3.Cross(a - c, p - c), n) >= 0)
                    return Math.Abs(Vector3.Dot(p - a, n));
            }
            return Mathf.Min(Seg(p, a, b), Mathf.Min(Seg(p, b, c), Seg(p, c, a)));
        }

        private static float Seg(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 d = b - a;
            return (p - a - d * Mathf.Clamp01(Vector3.Dot(p - a, d) / Mathf.Max(1e-12f, d.sqrMagnitude))).magnitude;
        }

        private double SurfaceAlong(Vector3 dir)
        {
            var d = new Double3(dir.x, dir.y, dir.z).Normalized;
            double lo = 0, hi = _m.Extent;
            for (double r = hi; r > 0; r -= _m.Extent / 2000) if (_m.Field.Shape.Evaluate(d * r) > 0) { lo = r; hi = r + _m.Extent / 2000; break; }
            for (int i = 0; i < 30; i++) { double mid = (lo + hi) / 2; if (_m.Field.Shape.Evaluate(d * mid) > 0) lo = mid; else hi = mid; }
            return lo;
        }

        private IEnumerator Approach(string t, float from)
        {
            AsteroidSurface s = _m.Surface;
            Vector3 dir = Sunny();
            double ground = SurfaceAlong(dir);
            // 1: what each swap changes on the screen, at the place where it happens
            int swaps = 0, worstOut = 0, worstDeep = 0; double worstColour = 0; string where = "";
            Look(dir, (float)(ground + from)); yield return Settle();
            for (double h = from; h > 1.5; h *= 0.985)
            {
                s.HoldSwap = true;
                Look(dir, (float)(ground + h));
                yield return null; yield return null;
                while (s.Busy)
                {
                    yield return Until(() => s.SwapPending || !s.Busy, 120, "the next set");
                    if (!s.SwapPending) break;
                    Color32[] before = Render();
                    s.HoldSwap = false;
                    yield return Until(() => !s.SwapPending, 20, "the swap");
                    s.HoldSwap = true;
                    Diff d = Compare(before, Render());
                    swaps++;
                    if (d.Deepest > worstDeep || d.Deepest == worstDeep && d.Outline > worstOut) { worstDeep = d.Deepest; worstOut = d.Outline; where = S(Math.Round(h)) + " m"; }
                    if (d.Colour > worstColour) worstColour = d.Colour;
                    yield return null;
                }
            }
            s.HoldSwap = false;
            Check(swaps >= 2 && worstDeep <= 2 && worstColour <= 4, t + " approach " + S(from) + " m to 1.5 m: " + swaps + " swaps, worst outline change " + worstDeep + " px deep (" + worstOut + " px, at " + where
                + "), worst mean colour change " + S(Math.Round(worstColour, 2)) + "/255; now " + s.Pieces + " pieces, " + s.Triangles + " triangles");
            yield return Settle();
            Look(dir, (float)(ground + 3)); Place(dir.normalized * (float)(ground + 3), dir.normalized * (float)ground + Vector3.Cross(dir, Vector3.up).normalized * 6);
            yield return Settle();
            yield return Shot(t + "-near");
            // 2: frame times on a steady approach, and the same flight with nothing drawn
            Look(dir, (float)(ground + from)); yield return Settle();
            s.HoldSwap = true; worstDeep = worstOut = swaps = 0; worstColour = 0; where = "";
            float held = 0, started = Time.realtimeSinceStartup;
            for (double u2 = 0; u2 < 1;)
            {
                u2 = (Time.realtimeSinceStartup - started - held) / 40;
                double hh = from * Math.Pow(1.5 / from, u2);
                Look(dir, (float)(ground + hh));
                yield return null;
                if (!s.SwapPending) continue;
                float freeze = Time.realtimeSinceStartup;
                Color32[] before = Render();
                s.HoldSwap = false; yield return Until(() => !s.SwapPending, 20, "a swap"); s.HoldSwap = true;
                Diff d = Compare(before, Render()); swaps++;
                if (d.Deepest > worstDeep || d.Deepest == worstDeep && d.Outline > worstOut) { worstDeep = d.Deepest; worstOut = d.Outline; where = S(Math.Round(hh)) + " m"; }
                worstColour = Math.Max(worstColour, d.Colour);
                held += Time.realtimeSinceStartup - freeze;
            }
            s.HoldSwap = false;
            Check(swaps >= 2 && worstDeep <= 2 && worstColour <= 4, t + " approach in motion, 40 s: " + swaps + " swaps, worst outline change " + worstDeep + " px deep (" + worstOut + " px, at " + where + "), worst mean colour change " + S(Math.Round(worstColour, 2)) + "/255");
            for (int pass = 0; pass < 2; pass++)
            {
                Look(dir, (float)(ground + from)); yield return Settle();
                s.gameObject.SetActive(pass == 0);
                yield return new WaitForSecondsRealtime(1);
                s.WorstUploadMs = 0;
                var times = new List<float>();
                double swapMs = 0, build = 0; int seen = s.Swaps, start = s.Swaps, most = 0;
                for (float t0 = Time.realtimeSinceStartup, u = 0; u < 1;)
                {
                    u = (Time.realtimeSinceStartup - t0) / 20;
                    Look(dir, (float)(ground + from * Math.Pow(1.5 / from, u)));
                    yield return null;
                    times.Add(Time.unscaledDeltaTime * 1000);
                    if (s.Swaps != seen) { seen = s.Swaps; swapMs = Math.Max(swapMs, s.LastSwapMs); build = Math.Max(build, s.LastBuildMs); }
                    most = Math.Max(most, s.Triangles);
                }
                times.Sort();
                Trace("NOTE " + t + (pass == 0 ? " drawn" : " control, not drawn") + ": " + times.Count + " frames, median " + S(times[times.Count / 2]) + " ms, 99% " + S(times[times.Count * 99 / 100]) + ", worst "
                    + S(times[times.Count - 1]) + (pass == 0 ? "; " + (seen - start) + " swaps, longest swap " + S(swapMs) + " ms, worst upload frame " + S(s.WorstUploadMs) + " ms, longest set " + S(build) + " ms, most triangles " + most : ""));
                if (pass == 0) Check((seen - start > 2 || _m.Extent < 9) && s.WorstUploadMs < Settings.UploadBudget * 1.5, t + " uploads kept to the budget: worst " + S(s.WorstUploadMs) + " ms of " + S(Settings.UploadBudget));
                s.gameObject.SetActive(true);
            }
        }

        private IEnumerator Cavity(string t)
        {
            Vector3 dir = Sunny(), side = Vector3.Cross(dir, Vector3.up).normalized;
            float ground = (float)SurfaceAlong(dir), deep = Mathf.Min(16, ground * 0.75f), w = Mathf.Min(3.5f, ground * 0.2f);
            Double3 D(Vector3 v) => new Double3(v.x, v.y, v.z);
            Vector3 mouth = dir * (ground + 2), end = dir * (ground - deep);
            _cavityDir = dir; _cavityGround = ground; _cavityDeep = deep;
            _m.Surface.Dig(new DigCapsule(D(mouth), D(end), w));
            _m.Surface.Dig(new DigCapsule(D(end), D(end + side * deep * 0.3f), w * 1.2f));
            Place(dir * (ground + w * 4) + side * w * 2, dir * (ground - 1));
            yield return Settle();
            Check(_m.Field.EditedChunkCount > 0 && Depth(end) > 0.3f, t + " cavity drawn: " + _m.Field.EditedChunkCount + " chunks edited, inner surface seen in meshes");
            yield return Shot(t + "-mouth");
            Place(dir * (ground - deep * 0.35f), end + side * 0.5f * w);
            yield return Settle();
            yield return Shot(t + "-inside-dark");
            var lamp = new GameObject("lamp").AddComponent<Light>();
            lamp.transform.SetParent(Frame, false); lamp.range = 30; lamp.intensity = 1; lamp.transform.position = Frame.TransformPoint(dir * (ground - deep * 0.35f));
            Light[] suns = Suns(); foreach (Light l in suns) l.enabled = false; // its light through the mouth isn't what is judged
            Color32[] lit = Render();
            lamp.intensity = 0; Color32[] dark = Render(); lamp.intensity = 1; foreach (Light l in suns) l.enabled = true;
            double Mean(Color32[] x) => x.Average(c => (c.r + c.g + c.b) / 3.0);
            double step = 0; for (int i = 1; i < lit.Length; i++) step += Math.Abs(lit[i].g - lit[i - 1].g);
            double sharp = step / lit.Length / Math.Max(0.01, Mean(lit));
            Check(lit.Count(Bg) == 0 && Mean(lit) > 15 && Mean(lit) < 150 && Mean(dark) > 2 && Mean(dark) < 20 && Mean(lit) > Mean(dark) * 1.3 && sharp > 0.005, t + " inside: mean with lamp " + S(Math.Round(Mean(lit), 2)) + ", without " + S(Math.Round(Mean(dark), 2)) + ", step between pixels " + S(Math.Round(sharp, 4)) + " of the mean");
            yield return Shot(t + "-inside-lamp");
            Destroy(lamp.gameObject);
        }

        // Share of vertices near a point: whether the chamber's wall is really in the drawn meshes.
        private float Depth(Vector3 p)
        {
            int n = 0;
            foreach (MeshFilter f in _m.Surface.GetComponentsInChildren<MeshFilter>())
                if (f.GetComponent<MeshRenderer>().enabled) foreach (Vector3 v in f.sharedMesh.vertices) if ((v + f.transform.localPosition - p).magnitude < 5) n++;
            return n > 20 ? 1 : 0;
        }

        private IEnumerator Toggle(string t)
        {
            AsteroidSurface s = _m.Surface;
            Vector3 dir = Sunny();
            double ground = SurfaceAlong(dir);
            // the craft beside the surface, the camera far off
            Vessel craft = FlightGlobals.ActiveVessel;
            craft.SetPosition(Frame.TransformPoint(Vector3.Cross(dir, Vector3.up).normalized * (float)(SurfaceAlong(Vector3.Cross(dir, Vector3.up)) + 5)));
            Look(dir, (float)(ground + Math.Max(1500, _m.Extent)));
            yield return Settle();
            int off = s.Triangles, offPieces = s.Pieces;
            yield return Frames(); float a = _median;
            Settings.DetailAroundAllCraft = true;
            yield return Settle();
            int on = s.Triangles;
            yield return Frames();
            Check(on > off && !Settings.DetailAroundAllCraft == false, t + " full detail around craft: " + off + " -> " + on + " triangles, " + offPieces + " -> " + s.Pieces + " pieces, set made in " + S(s.LastBuildMs) + " ms, median frame " + S(a) + " -> " + S(_median) + " ms");
            Settings.DetailAroundAllCraft = false;
            yield return Settle();
            Check(s.Triangles == off, t + " back to " + s.Triangles + " triangles with the toggle off");
            craft.SetPosition(Frame.TransformPoint(dir * (float)(ground + 100)));
        }

        private float _median;
        private IEnumerator Frames()
        {
            var l = new List<float>();
            for (int i = 0; i < 200; i++) { yield return null; l.Add(Time.unscaledDeltaTime * 1000); }
            l.Sort(); _median = l[100]; _p95 = l[190];
        }

        private IEnumerator Fallback()
        {
            // a recipe with an unknown operation
            _rock = SpawnAsteroid("rock I", UntrackedObjectClass.I, 20018, 150);
            yield return Until(() => _rock.loaded && _rock.rootPart != null, 60, "the rock");
            _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => _m.HasFailed || _m.Shown, 60, "the failure");
            yield return new WaitForSecondsRealtime(1);
            Check(_m.HasFailed && _m.StockRenderer.enabled && _m.Surface == null && _rock.GetComponentsInChildren<MeshRenderer>().Count(x => x.enabled && x.name == "piece") == 0,
                "faulty recipe: stock stays visible (" + _m.Error + ")");
            _rock.Die(); yield return new WaitForSecondsRealtime(1);
            // fails in the background before anything is shown, then one that fails after
            for (int late = 0; late < 2; late++)
            {
                ThrowingOperation.Armed = late == 0;
                _rock = SpawnAsteroid("rock D", UntrackedObjectClass.D, 20013, 150);
                yield return Until(() => _rock.loaded && _rock.rootPart != null, 60, "the rock");
                _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
                yield return Until(() => _m.HasFailed || _m.Shown, 60, "the surface");
                if (late == 1)
                {
                    Check(_m.Shown && !_m.StockRenderer.enabled, "surface shown before the late failure");
                    ThrowingOperation.Armed = true;
                    _m.Surface.Dig(new DigCapsule(new Double3(0, 0, 0), new Double3(0, 0, 0), 2));
                    yield return Until(() => _m.HasFailed, 60, "the late failure");
                }
                yield return new WaitForSecondsRealtime(1);
                Check(_m.HasFailed && _m.StockRenderer.enabled && _rock.GetComponentsInChildren<MeshRenderer>().Count(x => x.enabled && x.name == "piece") == 0,
                    (late == 0 ? "early" : "late") + " background failure: stock visible again (" + _m.Error + ")");
                Hold(); Look(Sunny(), 40); yield return null;
                Color32[] a = Render(); _m.StockRenderer.enabled = false; Color32[] b = Render(); _m.StockRenderer.enabled = true;
                Check(Compare(a, b).Outline > 500, "stock's asteroid is really drawn after the failure");
                ThrowingOperation.Armed = false;
                _rock.Die(); yield return new WaitForSecondsRealtime(1);
            }
        }

        private IEnumerator SaveLoad()
        {
            yield return Spawn(UntrackedObjectClass.G, 20016);
            string recipe = _m.Field.Shape.Resolved.Nodes.Count + " " + string.Join(";", _m.Field.Shape.Resolved.Nodes.SelectMany(n => n.Values).Select(v => v.Key + v.Value));
            var at = new Double3(1, 2, 3).Normalized * (_m.Extent * 0.7);
            double density = _m.Field.Shape.Evaluate(at), voxel = _m.Field.VoxelSize;
            Guid rock = _rock.id, me = FlightGlobals.ActiveVessel.id;
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Game g = GamePersistence.LoadGame("persistent", Save, true, false);
            ProtoPartModuleSnapshot snap = g.flightState.protoVessels.First(v => v.vesselID == rock).protoPartSnapshots[0].modules.FirstOrDefault(x => x.moduleName == "ModuleVolumetricAsteroid");
            Check(snap != null && snap.moduleValues.HasNode(ShapeRecipe.NodeName), "module and recipe in the save");
            var old = _m;
            FlightDriver.StartAndFocusVessel(g, g.flightState.protoVessels.FindIndex(v => v.vesselID == me));
            yield return Until(() => old == null, 120, "the old scene to end");
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 120, "flight");
            yield return Until(() => (_rock = FlightGlobals.Vessels.FirstOrDefault(v => v.id == rock)) != null && _rock.loaded && _rock.rootPart != null, 60, "the rock again");
            _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => _m.Shown || _m.HasFailed, 60, "the surface again");
            string now = _m.Field == null ? "none" : _m.Field.Shape.Resolved.Nodes.Count + " " + string.Join(";", _m.Field.Shape.Resolved.Nodes.SelectMany(n => n.Values).Select(v => v.Key + v.Value));
            Check(_m != old && _m.Shown && now == recipe && _m.Field.VoxelSize == voxel && _m.Field.Shape.Evaluate(at) == density, "same module state after load: density " + S(density) + " and " + S(_m.Field?.Shape.Evaluate(at)) + " " + _m.Error);
        }
    }
}
