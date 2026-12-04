using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // "render stress": one class R and one class V giant beside the probe, with numbers for build time and memory, ranges and
    // loading, the far view, the camera's far plane, orbit, mass and contact, and float precision near the probe.
    // It finds limits; it fixes nothing.
    public partial class RenderTest
    {
        private IEnumerator Stress()
        {
            foreach (string c in new[] { "R", "V" })
            {
                yield return Guarded(StressClass(c), "stress " + c);
                if (_rock != null) { Drop(_rock); _rock = null; _m = null; }
                for (int i = 0; i < 30; i++) yield return null;
                GC.Collect();
                Trace("NOTE after class " + c + " dropped: process memory " + S(Mem() >> 20) + " MB");
            }
            yield return Guarded(StockLook(), "stress stock-size rock");
        }

        // A stock-size rock in the same light, seen close up and whole as the giants are, to tell texture from lighting.
        private IEnumerator StockLook()
        {
            yield return Spawn(UntrackedObjectClass.C, 20012, 1, 60);
            Vector3 outward = Sunny().normalized;
            double hi = _m.Extent + 10;
            while (hi > 0 && _m.Field.Evaluate(AsteroidCollision.D(outward * (float)hi)) <= 0) hi -= 0.05;
            float s = (float)hi;
            var px = new List<Color32[]>();
            Place(outward * (s + 3) + Vector3.Cross(outward, Vector3.up).normalized * 2.5f, outward * s);
            yield return Settle();
            yield return Marked(Shot("stress-stock-contact"));
            yield return Marked(Grab(px));
            Lum(px[0], 0, 0, W0, H0, 0, out double close, out _);
            Look(Sunny(), (float)_m.Extent * 2.6f);
            yield return Settle();
            yield return Marked(Shot("stress-stock-whole"));
            yield return Marked(Grab(px));
            Lum(px[1], W0 / 3, H0 / 3, 2 * W0 / 3, 2 * H0 / 3, 40, out double whole, out int n);
            double darkest = _close.Count > 0 ? _close.Values.Min() : 0;
            Check(darkest > 0.8 * close, "giants up close as bright as a stock-size rock up close: darkest giant " + S(Math.Round(darkest, 1)) + " vs " + S(Math.Round(close, 1)));
            Trace("NOTE stock-size rock extent " + S(Math.Round(_m.Extent, 1)) + " m: up close mean brightness " + S(Math.Round(close, 1)) + " vs " + S(Math.Round(whole, 1)) + " seen whole (" + n
                + " px); giants up close " + string.Join(", ", _close.Select(kv => kv.Key + " " + S(Math.Round(kv.Value, 1)))));
            Drop(_rock); _rock = null; _m = null;
        }

        // Frame times by phase. Frames where the test itself works (screenshots, reading pixels, walking collider meshes) are marked
        // and kept apart, so what is left is the game and the mod; for every frame over 33 ms the mod's own steps are listed.
        private string _phase; private bool _rec;
        private struct FT { public int Frame; public float Ms; public bool Gc; }
        private readonly Dictionary<string, List<FT>> _ft = new Dictionary<string, List<FT>>();
        private readonly HashSet<int> _testFrames = new HashSet<int>();
        private void MarkTest() => _testFrames.Add(Time.frameCount);
        private IEnumerator Marked(IEnumerator inner)
        {
            int a = Time.frameCount;
            yield return inner;
            for (int f = a; f <= Time.frameCount; f++) _testFrames.Add(f);
        }
        private IEnumerator RecordFrames()
        {
            int gc = GC.CollectionCount(0);
            while (_rec)
            {
                yield return null;
                int now = GC.CollectionCount(0); bool g = now != gc; gc = now;
                if (_phase == null) continue;
                if (!_ft.TryGetValue(_phase, out var l)) _ft[_phase] = l = new List<FT>();
                l.Add(new FT { Frame = Time.frameCount - 1, Ms = Time.unscaledDeltaTime * 1000, Gc = g });
            }
        }

        private void FrameReport(string c)
        {
            var slow = MainClock.Log.GroupBy(x => x.Frame).ToDictionary(x => x.Key, x => x.First());
            foreach (var kv in _ft)
            {
                List<FT> all = kv.Value, own = all.Where(x => !_testFrames.Contains(x.Frame)).ToList();
                Trace("NOTE class " + c + " frames " + kv.Key + ": " + all.Count + " frames, avg " + S(Math.Round(all.Average(x => x.Ms), 2)) + " ms, worst " + S(Math.Round(all.Max(x => x.Ms), 1))
                    + " ms, over 33 ms " + all.Count(x => x.Ms > 33) + "; without the test's own frames (" + (all.Count - own.Count) + " marked): avg "
                    + S(own.Count > 0 ? Math.Round(own.Average(x => x.Ms), 2) : 0) + " ms, worst " + S(own.Count > 0 ? Math.Round(own.Max(x => x.Ms), 1) : 0) + " ms, over 33 ms " + own.Count(x => x.Ms > 33));
                foreach (FT x in all.Where(x => x.Ms > 33))
                    Trace("NOTE class " + c + " slow frame " + kv.Key + " #" + x.Frame + " " + S(Math.Round(x.Ms, 1)) + " ms" + (_testFrames.Contains(x.Frame) ? " [test screenshot/pixels]" : "")
                        + (x.Gc ? " [GC]" : "") + "; mod " + (slow.TryGetValue(x.Frame, out var m) ? S(Math.Round(m.Ms, 1)) + " ms: " + m.Steps : "under " + S(MainClock.Keep) + " ms"));
            }
            // the far view's first build, step by step: every mod frame of 8 ms or more that built it
            foreach (MainClock.Slow x in MainClock.Log.Where(x => x.Steps.Contains("far make")))
                Trace("NOTE class " + c + " far build frame #" + x.Frame + " mod " + S(Math.Round(x.Ms, 1)) + " ms: " + x.Steps);
            MainClock.Log.Clear(); _testFrames.Clear();
        }

        private readonly Dictionary<string, double> _close = new Dictionary<string, double>();

        private static long Mem() { var p = Process.GetCurrentProcess(); return Math.Max(p.PrivateMemorySize64, p.WorkingSet64); }

        private IEnumerator StressClass(string c)
        {
            Vessel probe = FlightGlobals.ActiveVessel;
            double R = GiantClasses.Radius(c);
            var ranges = PhysicsGlobals.Instance.VesselRangesDefault.orbit;
            long mem0 = Mem(), peak = mem0;
            var clock = Stopwatch.StartNew();
            // spawned beyond its load range, so that the far view shows first; then brought in to load on its own ranges
            double farAt = ranges.load + R * 1.25 + R * 0.5;
            _rock = DresGiantSpawner.Spawn(c, Ahead(farAt), 7000 + c[0], true);
            yield return null; yield return null;
            var vr = _rock.vesselRanges.orbit;
            float spawnDist = Vector3.Distance(_rock.transform.position, probe.transform.position);
            FarGiants.Far f = null; bool farShown = false;
            var farWait = Stopwatch.StartNew();
            _ft.Clear(); MainClock.Log.Clear(); _testFrames.Clear(); _phase = "far"; _rec = true; StartCoroutine(RecordFrames());
            while (farWait.ElapsedMilliseconds < 120000 && !farShown && !_rock.loaded)
            {
                f = FarGiants.Instance?.All.FirstOrDefault(x => x.Vessel == _rock);
                if (f != null && (f.Shown || f.Failed)) farShown = f.Shown;
                if (f != null && f.Failed) break;
                if ((Time.frameCount & 31) == 0) peak = Math.Max(peak, Mem());
                yield return null;
            }
            Check(!_rock.loaded && farShown && f.Extent > 0.5 * R && spawnDist > vr.load,
                "class " + c + " far view before load: spawned " + S(Math.Round(spawnDist)) + " m away (load range " + S(vr.load) + "), loaded " + _rock.loaded + ", shown " + farShown + " after "
                + S(farWait.ElapsedMilliseconds) + " ms, failed " + f?.Failed + ", " + f?.Surface?.Triangles + " triangles, built in " + S(Math.Round(f?.BuildMs ?? -1)) + " ms, extent "
                + S(Math.Round(f?.Extent ?? -1)) + " m, error " + f?.Error?.Message);
            if (farShown)
            {
                // the camera looks at the far rock; what it adds to the picture is measured against the same view with it hidden
                Hold(); _placed = false;
                for (int i = 0; i < 60; i++) { Aim(probe, f); yield return null; }
                yield return Marked(FarPixels(probe, f, "stress-" + c + "-far", 0.3));
            }
            _phase = "load/build";
            Orbit near = Ahead(R * 1.2);
            _rock.orbit.SetOrbit(near.inclination, near.eccentricity, near.semiMajorAxis, near.LAN, near.argumentOfPeriapsis, near.meanAnomalyAtEpoch, near.epoch, near.referenceBody);
            Trace("NOTE class " + c + " radius " + S(Math.Round(R)) + " m, centre " + S(Math.Round(R * 1.2)) + " m ahead; ranges load " + S(vr.load) + ", unload " + S(vr.unload)
                + ", pack " + S(vr.pack) + ", unpack " + S(vr.unpack) + " (stock " + S(ranges.load) + "/" + S(ranges.unload) + "/" + S(ranges.pack) + "/" + S(ranges.unpack) + ")");
            CelestialBody dres = _rock.orbit.referenceBody;
            Orbit o = _rock.orbit;
            Check(dres.bodyName == "Dres" && o.PeR - R > dres.Radius && o.ApR + R < dres.sphereOfInfluence,
                "class " + c + " orbit: around " + dres.bodyName + ", pe " + S(Math.Round(o.PeA / 1000)) + " km alt, ap " + S(Math.Round(o.ApA / 1000)) + " km, Dres radius " + S(Math.Round(dres.Radius / 1000))
                + " km, SOI " + S(Math.Round(dres.sphereOfInfluence / 1000)) + " km; rock's lowest point " + S(Math.Round((o.PeR - R - dres.Radius) / 1000)) + " km above Dres");

            // whether it loads on its own ranges
            float loadDist = -1;
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 90000 && !(_rock.loaded && _rock.rootPart != null))
            {
                if ((Time.frameCount & 31) == 0) peak = Math.Max(peak, Mem());
                yield return null;
            }
            if (_rock.loaded) loadDist = Vector3.Distance(_rock.transform.position, probe.transform.position);
            Check(_rock.loaded, "class " + c + " loads on its own ranges: loaded " + _rock.loaded + " at " + S(Math.Round(loadDist)) + " m after " + S(wait.ElapsedMilliseconds) + " ms (load range " + S(vr.load) + ")");
            if (!_rock.loaded)
            {
                _rock.vesselRanges.orbit.load = (float)(R * 3); _rock.vesselRanges.orbit.unload = (float)(R * 3.2);
                _rock.vesselRanges.orbit.unpack = (float)(R * 3); _rock.vesselRanges.orbit.pack = (float)(R * 3.2);
                yield return Until(() => _rock.loaded && _rock.rootPart != null, 60, "forced load");
            }
            yield return Until(() => _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() != null, 30, "the module");
            _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            var build = Stopwatch.StartNew();
            while (!(_m.Shown || _m.HasFailed) && build.ElapsedMilliseconds < 600000)
            {
                if ((Time.frameCount & 15) == 0) peak = Math.Max(peak, Mem());
                yield return null;
            }
            peak = Math.Max(peak, Mem());
            Check(_m.Shown, "class " + c + " built: shown " + _m.Shown + " after " + S(clock.ElapsedMilliseconds) + " ms (background " + S(Math.Round(_m.BuildMs)) + " ms), extent "
                + S(Math.Round(_m.Extent)) + " m, voxel " + S(_m.Field?.VoxelSize) + " m, " + _m.Surface?.Pieces + " pieces, " + _m.Surface?.Triangles + " triangles; memory +"
                + S((Mem() - mem0) >> 20) + " MB, peak +" + S((peak - mem0) >> 20) + " MB (process " + S(peak >> 20) + " MB); " + _m.Error);
            if (!_m.Shown) throw new InvalidOperationException("no giant");
            var am = _rock.rootPart.FindModuleImplementing<ModuleAsteroid>();
            double rMin = R * am.minRadiusMultiplier, rMax = R * am.maxRadiusMultiplier;
            Check(_m.RecipeName.StartsWith("dresGiant") && _m.Extent >= rMin * 0.6 && _m.Extent <= rMax * 1.5,
                "class " + c + " size follows the class: recipe " + _m.RecipeName + ", extent " + S(Math.Round(_m.Extent)) + " m, class radius " + S(Math.Round(rMin)) + "-" + S(Math.Round(rMax))
                + " m (allowed " + S(Math.Round(rMin * 0.6)) + "-" + S(Math.Round(rMax * 1.5)) + " m for the shape's reach)");

            float massWait = Time.realtimeSinceStartup;
            while (_rock.GetTotalMass() < 1e6 && Time.realtimeSinceStartup - massWait < 10) yield return new WaitForFixedUpdate();
            double vol = _m.Volume.Original.V, want = vol * 0.03;
            Check(Math.Abs(_rock.GetTotalMass() / want - 1) < 0.05,
                "class " + c + " mass " + S(_rock.GetTotalMass().ToString("E4")) + " t vs volume " + S(vol.ToString("E4")) + " m3 x 0.03 = " + S(want.ToString("E4")) + " t");
            Trace("NOTE class " + c + " mass " + S(_rock.GetTotalMass().ToString("E3")) + " t, probe " + S(probe.GetTotalMass()) + " t, ratio " + S((_rock.GetTotalMass() / probe.GetTotalMass()).ToString("E3"))
                + "; rock rb mass " + S(_rock.rootPart.rb != null ? _rock.rootPart.rb.mass.ToString("E3") : "none") + ", packed " + _rock.packed);

            _phase = null;
            // surface on the sunny side, outside the rock: coarse steps in, then halve
            Vector3 outward = Sunny().normalized;
            double hi = _m.Extent + 10, step = Math.Max(1, _m.Extent / 2000);
            while (hi > 0 && _m.Field.Evaluate(AsteroidCollision.D(outward * (float)hi)) <= 0) hi -= step;
            double lo = hi, top = hi + step;
            for (int i = 0; i < 40; i++) { double mid = (lo + top) / 2; if (_m.Field.Evaluate(AsteroidCollision.D(outward * (float)mid)) > 0) lo = mid; else top = mid; }
            float s = (float)top;
            Trace("NOTE class " + c + " surface " + S(s) + " m from the centre on the probe's side; float spacing there " + S(ULP(s)) + " m");
            Vector3 toward = -Frame.TransformDirection(outward);
            _phase = "approach"; // the rock moved beside the probe: it unpacks and its colliders stream in
            _rock.SetPosition(_rock.transform.position + probe.transform.position - Frame.TransformPoint(outward * (s + 25)));
            if (_rock.rootPart.rb != null) _rock.rootPart.rb.position = _rock.transform.position;
            Physics.SyncTransforms();
            yield return Until(() => !_rock.packed && _m.Collision != null && _m.Collision.Active, 120, "the rock to unpack");
            for (int i = 0; i < 10; i++) yield return new WaitForFixedUpdate();

            // far plane: the farthest surface point from the camera
            Camera main = FlightCamera.fetch.mainCamera;
            double farthest = Vector3.Distance(main.transform.position, _rock.transform.position) + _m.Extent;
            Trace("NOTE class " + c + " near camera far plane " + S(main.farClipPlane) + " m, near " + S(main.nearClipPlane) + " m; farthest point of the rock " + S(Math.Round(farthest)) + " m"
                + "; cameras " + string.Join(", ", FlightCamera.fetch.cameras.Select(x => x.name + " " + S(x.nearClipPlane) + "-" + S(x.farClipPlane))));

            // precision near the probe: the collider vertex nearest it, as the engine places it (float) and as doubles would
            MarkTest();
            MeshCollider nearC = null; Vector3 nearV = Vector3.zero; float best = float.MaxValue;
            foreach (MeshCollider mc in _rock.GetComponentsInChildren<MeshCollider>())
            {
                if (!mc.enabled || mc.sharedMesh == null || !mc.sharedMesh.isReadable) continue;
                foreach (Vector3 v in mc.sharedMesh.vertices)
                {
                    float d = (mc.transform.TransformPoint(v) - probe.transform.position).sqrMagnitude;
                    if (d < best) { best = d; nearC = mc; nearV = v; }
                }
            }
            if (nearC != null)
            {
                Transform t = nearC.transform;
                Vector3d sc = new Vector3d(t.lossyScale.x * nearV.x, t.lossyScale.y * nearV.y, t.lossyScale.z * nearV.z);
                Vector3d exact = (Vector3d)t.position + (QuaternionD)t.rotation * sc;
                Vector3d engine = t.TransformPoint(nearV);
                double fieldAt = _m.Field.Evaluate(AsteroidCollision.D(Frame.InverseTransformPoint(t.TransformPoint(nearV))));
                Trace("NOTE class " + c + " nearest collider vertex " + S(Math.Round(Math.Sqrt(best), 2)) + " m from the probe, local coords " + S(Math.Round(nearV.magnitude)) + " m: float vs double placement "
                    + S(Math.Round((engine - exact).magnitude * 1000, 3)) + " mm, field there " + S(Math.Round(fieldAt, 4)) + ", collider transform " + S(Math.Round(((Vector3d)t.position - (Vector3d)probe.transform.position).magnitude)) + " m from the probe");
            }
            else Trace("NOTE class " + c + " no readable collider mesh found");

            _phase = "contact";
            // fly the probe in at 2 m/s; jitter = frame-to-frame second difference of its distance to that vertex
            Vector3 rockV = _rock.rootPart.rb.velocity;
            foreach (Part p in probe.parts) if (p.rb != null) { p.rb.velocity = rockV + toward * 2; p.rb.angularVelocity = Vector3.zero; }
            var dist = new List<double>(); var gap = new List<float>();
            float minD = 1e9f, maxF = -99, endD = 0;
            Vector3 rock0 = _rock.rootPart.rb.velocity;
            for (int i = 0; i < 50 * 20 && probe != null && probe.rootPart != null; i++)
            {
                yield return new WaitForFixedUpdate();
                Vector3 local = Frame.InverseTransformPoint(probe.rootPart.transform.position);
                endD = Vector3.Dot(local, outward) - s;
                minD = Math.Min(minD, endD);
                maxF = Math.Max(maxF, (float)_m.Field.Evaluate(AsteroidCollision.D(local)));
                if (nearC != null) gap.Add(endD);
                if (nearC != null) dist.Add((nearC.transform.TransformPoint(nearV) - probe.rootPart.transform.position).magnitude);
                if ((i & 63) == 0) peak = Math.Max(peak, Mem());
            }
            // free flight (all three frames over 1.5 m from the surface) is precision; the rest includes the contact impulse
            double jitter = 0, touch = 0;
            for (int i = 2; i < dist.Count; i++)
            {
                double j = Math.Abs(dist[i] - 2 * dist[i - 1] + dist[i - 2]);
                if (gap[i] > 1.5f && gap[i - 1] > 1.5f && gap[i - 2] > 1.5f) jitter = Math.Max(jitter, j); else touch = Math.Max(touch, j);
            }
            Trace("NOTE class " + c + " vertex distance 2nd diff while touching (contact impulse included) " + S(Math.Round(touch * 1000, 3)) + " mm");
            double rel = probe != null ? Vector3.Dot(probe.rootPart.rb.velocity - _rock.rootPart.rb.velocity, Frame.TransformDirection(outward)) : double.NaN;
            Check(probe != null && probe.parts.Count == 1 && minD < 1.5f && maxF < 0 && endD > minD - 0.2f,
                "class " + c + " contact at 2 m/s: nearest " + S(minD) + " m from the surface point, at the end " + S(endD) + " m, field at the probe at most " + S(maxF)
                + ", outward speed at the end " + S(Math.Round(rel, 4)) + " m/s, rock speed change " + S(Math.Round((_rock.rootPart.rb.velocity - rock0).magnitude, 6)) + " m/s, vertex distance jitter (2nd diff) "
                + S(Math.Round(jitter * 1000, 3)) + " mm");
            Place(outward * (s + 30) + Vector3.Cross(outward, Vector3.up).normalized * 25, outward * s);
            yield return Settle();
            yield return Marked(Shot("stress-" + c + "-contact"));
            var px = new List<Color32[]>();
            yield return Marked(Grab(px));
            MarkTest();
            Lum(px[0], 0, 0, W0, H0, 0, out double contactMean, out _);
            double stripes = Stripes(px[0]);
            _close[c] = contactMean;
            // which of the stock shader's near/far layers is on the close-up: draw it with only one, then put the material back
            foreach (Material gm in _rock.GetComponentsInChildren<Renderer>().Select(r => r.sharedMaterial).Where(x => x != null && x.HasProperty("_groundTexStart")).Distinct().ToList())
            {
                float g0 = gm.GetFloat("_groundTexStart"), g1 = gm.GetFloat("_groundTexEnd");
                Trace("NOTE class " + c + " contact material " + gm.name + " groundTex " + S(g0) + "-" + S(g1) + ", camera " + S(Math.Round((FlightCamera.fetch.transform.position - Frame.TransformPoint(outward * s)).magnitude, 1)) + " m from the surface point");
                foreach (var v in new[] { ("nearonly", 1e9f, 2e9f), ("faronly", 0f, 0.01f) })
                {
                    gm.SetFloat("_groundTexStart", v.Item2); gm.SetFloat("_groundTexEnd", v.Item3);
                    yield return Settle();
                    yield return Marked(Shot("stress-" + c + "-contact-" + v.Item1));
                    var vp = new List<Color32[]>();
                    yield return Marked(Grab(vp));
                    Lum(vp[0], 0, 0, W0, H0, 0, out double vm, out _);
                    Trace("NOTE class " + c + " contact " + v.Item1 + ": brightness " + S(Math.Round(vm, 1)) + ", stripes " + S(Math.Round(Stripes(vp[0]), 2)));
                }
                gm.SetFloat("_groundTexStart", g0); gm.SetFloat("_groundTexEnd", g1);
                break;
            }
            _phase = "whole";
            Look(Sunny(), (float)_m.Extent * 2.6f);
            yield return Settle();
            yield return Marked(Shot("stress-" + c + "-whole"));
            for (int i = 0; i < 120; i++) yield return null;
            _rec = false;
            FrameReport(c);
            px.Clear();
            yield return Marked(Grab(px));
            // the lit rock in the whole view: the middle third, brighter than the sky
            Lum(px[0], W0 / 3, H0 / 3, 2 * W0 / 3, 2 * H0 / 3, 40, out double wholeMean, out int wholeN);
            // up close the rock shows stock's dark crater texture at its stock size; a stock-size rock is as dark up close (see StockLook)
            Check(contactMean > 0.3 * wholeMean && stripes < 1.6,
                "class " + c + " up close: mean brightness " + S(Math.Round(contactMean, 1)) + " vs " + S(Math.Round(wholeMean, 1)) + " of the lit rock seen whole (" + wholeN
                + " px), stripes (bottom-left neighbour difference across / along the radial direction) " + S(Math.Round(stripes, 2)));
            Trace("NOTE class " + c + " peak process memory " + S(peak >> 20) + " MB (+" + S((peak - mem0) >> 20) + " MB)");
        }

        private int W0 => Screen.width;
        private int H0 => Screen.height;

        private static IEnumerator Grab(List<Color32[]> into)
        {
            yield return new WaitForEndOfFrame();
            Texture2D t = ScreenCapture.CaptureScreenshotAsTexture();
            into.Add(t.GetPixels32());
            UnityEngine.Object.Destroy(t);
        }

        private static double L(Color32 p) => 0.299 * p.r + 0.587 * p.g + 0.114 * p.b;

        private void Lum(Color32[] a, int x0, int y0, int x1, int y1, double above, out double mean, out int n)
        {
            double sum = 0; n = 0;
            for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) { double l = L(a[y * W0 + x]); if (l > above) { sum += l; n++; } }
            mean = n > 0 ? sum / n : 0;
        }

        // Stripes that fan out from the middle: in the bottom-left quarter, how much neighbours differ across the direction to
        // the middle, over how much they differ along it. Plain rock texture is about 1.
        private double Stripes(Color32[] a)
        {
            double across = 0, along = 0; int w = W0, h = H0;
            for (int y = 2; y < h / 2; y += 2) for (int x = 2; x < w / 2; x += 2)
            {
                double dx = w / 2 - x, dy = h / 2 - y, len = Math.Sqrt(dx * dx + dy * dy); dx /= len; dy /= len;
                int ax = x + (int)Math.Round(dx * 2), ay = y + (int)Math.Round(dy * 2), cx = x + (int)Math.Round(-dy * 2), cy = y + (int)Math.Round(dx * 2);
                if (ax < 0 || ay < 0 || cx < 0 || cy < 0 || ax >= w || ay >= h || cx >= w || cy >= h) continue;
                double l = L(a[y * w + x]);
                along += Math.Abs(l - L(a[ay * w + ax])); across += Math.Abs(l - L(a[cy * w + cx]));
            }
            return across / Math.Max(1e-6, along);
        }

        // The far view against the same view with its renderers off: the pixels it covers, against the disc its extent should cover,
        // and how bright they are.
        private IEnumerator FarPixels(Vessel probe, FarGiants.Far f, string shot, double share)
        {
            yield return Marked(Shot(shot));
            var px = new List<Color32[]>();
            Aim(probe, f); yield return Marked(Grab(px));
            Renderer[] rs = f.Holder != null ? f.Holder.GetComponentsInChildren<Renderer>() : new Renderer[0];
            foreach (Renderer r in rs) r.enabled = false;
            for (int i = 0; i < 3; i++) { Aim(probe, f); yield return null; }
            yield return Marked(Grab(px));
            foreach (Renderer r in rs) r.enabled = true;
            int n = 0; double sum = 0;
            for (int i = 0; i < px[0].Length; i++) if (Math.Abs(L(px[0][i]) - L(px[1][i])) > 6) { n++; sum += L(px[0][i]); }
            Camera cam = f.Scaled ? Camera.allCameras.FirstOrDefault(x => x.name == "Camera ScaledSpace") ?? FlightCamera.fetch.mainCamera : FlightCamera.fetch.mainCamera;
            double d = Math.Max(f.Distance, 1), ang = Math.Asin(Math.Min(1, f.Extent * 0.6 / d));
            double rPx = H0 / 2.0 * Math.Tan(ang) / Math.Tan(cam.fieldOfView * Math.PI / 360);
            double want = Math.Min(Math.PI * rPx * rPx, (double)W0 * H0);
            Check(n > share * want && sum / Math.Max(1, n) > 35,
                shot + ": the far rock covers " + n + " px (a disc of 0.6 x extent " + S(Math.Round(f.Extent)) + " m at " + S(Math.Round(d)) + " m would cover " + S(Math.Round(want))
                + "), mean brightness " + S(Math.Round(sum / Math.Max(1, n), 1)) + ", scaled " + f.Scaled + ", camera " + cam.name + " fov " + S(cam.fieldOfView));
            FarLastMean = sum / Math.Max(1, n);
            FarLastCount = n;
        }

        private double FarLastMean; private int FarLastCount;

        private static void Lights()
        {
            foreach (Light l in UnityEngine.Object.FindObjectsOfType<Light>())
                Trace("NOTE light " + l.name + ": " + l.type + ", enabled " + l.enabled + ", intensity " + S(l.intensity) + ", colour " + l.color + ", layers 0/10 "
                    + ((l.cullingMask & 1) != 0) + "/" + ((l.cullingMask & (1 << 10)) != 0) + ", render mode " + l.renderMode);
            Trace("NOTE ambient " + RenderSettings.ambientLight + " mode " + RenderSettings.ambientMode);
        }

        private static double ULP(float x) { float a = Math.Abs(x); int bits = BitConverter.ToInt32(BitConverter.GetBytes(a), 0); return BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0) - a; }
    }
}
