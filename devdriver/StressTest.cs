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
        }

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
            if (farShown) { for (int i = 0; i < 60; i++) yield return null; yield return Shot("stress-" + c + "-far"); }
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

            // surface on the sunny side, outside the rock: coarse steps in, then halve
            Vector3 outward = Sunny().normalized;
            double hi = _m.Extent + 10, step = Math.Max(1, _m.Extent / 2000);
            while (hi > 0 && _m.Field.Evaluate(AsteroidCollision.D(outward * (float)hi)) <= 0) hi -= step;
            double lo = hi, top = hi + step;
            for (int i = 0; i < 40; i++) { double mid = (lo + top) / 2; if (_m.Field.Evaluate(AsteroidCollision.D(outward * (float)mid)) > 0) lo = mid; else top = mid; }
            float s = (float)top;
            Trace("NOTE class " + c + " surface " + S(s) + " m from the centre on the probe's side; float spacing there " + S(ULP(s)) + " m");
            Vector3 toward = -Frame.TransformDirection(outward);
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

            // fly the probe in at 2 m/s; jitter = frame-to-frame second difference of its distance to that vertex
            Vector3 rockV = _rock.rootPart.rb.velocity;
            foreach (Part p in probe.parts) if (p.rb != null) { p.rb.velocity = rockV + toward * 2; p.rb.angularVelocity = Vector3.zero; }
            var dist = new List<double>();
            float minD = 1e9f, maxF = -99, endD = 0;
            Vector3 rock0 = _rock.rootPart.rb.velocity;
            for (int i = 0; i < 50 * 20 && probe != null && probe.rootPart != null; i++)
            {
                yield return new WaitForFixedUpdate();
                Vector3 local = Frame.InverseTransformPoint(probe.rootPart.transform.position);
                endD = Vector3.Dot(local, outward) - s;
                minD = Math.Min(minD, endD);
                maxF = Math.Max(maxF, (float)_m.Field.Evaluate(AsteroidCollision.D(local)));
                if (nearC != null) dist.Add((nearC.transform.TransformPoint(nearV) - probe.rootPart.transform.position).magnitude);
                if ((i & 63) == 0) peak = Math.Max(peak, Mem());
            }
            double jitter = 0;
            for (int i = 2; i < dist.Count; i++) jitter = Math.Max(jitter, Math.Abs(dist[i] - 2 * dist[i - 1] + dist[i - 2]));
            double rel = probe != null ? Vector3.Dot(probe.rootPart.rb.velocity - _rock.rootPart.rb.velocity, Frame.TransformDirection(outward)) : double.NaN;
            Check(probe != null && probe.parts.Count == 1 && minD < 1.5f && maxF < 0 && endD > minD - 0.2f,
                "class " + c + " contact at 2 m/s: nearest " + S(minD) + " m from the surface point, at the end " + S(endD) + " m, field at the probe at most " + S(maxF)
                + ", outward speed at the end " + S(Math.Round(rel, 4)) + " m/s, rock speed change " + S(Math.Round((_rock.rootPart.rb.velocity - rock0).magnitude, 6)) + " m/s, vertex distance jitter (2nd diff) "
                + S(Math.Round(jitter * 1000, 3)) + " mm");
            Place(outward * (s + 30) + Vector3.Cross(outward, Vector3.up).normalized * 25, outward * s);
            yield return Settle();
            yield return Shot("stress-" + c + "-contact");
            Look(Sunny(), (float)_m.Extent * 2.6f);
            yield return Settle();
            yield return Shot("stress-" + c + "-whole");
            Trace("NOTE class " + c + " peak process memory " + S(peak >> 20) + " MB (+" + S((peak - mem0) >> 20) + " MB)");
        }

        private static double ULP(float x) { float a = Math.Abs(x); int bits = BitConverter.ToInt32(BitConverter.GetBytes(a), 0); return BitConverter.ToSingle(BitConverter.GetBytes(bits + 1), 0) - a; }
    }
}
