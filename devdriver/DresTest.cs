using System;
using System.Collections;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // "render dres": class L and M rocks around Dres from the mod's spawner, their shapes, contact with a probe and a dig.
    public partial class RenderTest
    {
        private IEnumerator Dres()
        {
            Vessel probe = FlightGlobals.ActiveVessel;
            Check(probe.orbit.referenceBody.bodyName == "Dres", "probe orbits " + probe.orbit.referenceBody.bodyName);
            Check(Math.Abs(GiantClasses.Radius("L") - 893.0) < 1 && Math.Abs(GiantClasses.Radius("M") - 1488.4) < 1 && GiantClasses.Radius("E") == 0,
                "class radii L " + S(GiantClasses.Radius("L")) + ", M " + S(GiantClasses.Radius("M")));

            // as the periodic spawner makes them: unknown, somewhere around Dres
            Vessel far = DresGiantSpawner.SpawnRandom("L");
            yield return null;
            Check(far != null && far.DiscoveryInfo.Level == DiscoveryLevels.Presence && AsteroidSpawn.ClassOf(far) == "L"
                && far.orbit.referenceBody.bodyName == "Dres" && DresGiantSpawner.Count() >= 1,
                "spawner: " + far?.vesselName + ", level " + far?.DiscoveryInfo.Level + ", orbit " + S(Math.Round(far.orbit.semiMajorAxis / 1000)) + " km around " + far.orbit.referenceBody.bodyName
                + ", lifetime " + S(Math.Round(far.DiscoveryInfo.unobservedLifetime / 21600, 1)) + " d, giants " + DresGiantSpawner.Count());

            yield return Giant("L", -4500, 424242);
            Drop(_rock);
            yield return Giant("M", 6000, 515151);
            yield return Contact(probe);
        }


        private void Drop(Vessel v)
        {
            _placed = false;
            FlightCamera.fetch.ActivateUpdate();
            v.Die();
        }

        private IEnumerator Giant(string c, double ahead, int seed)
        {
            long before = Process.GetCurrentProcess().PrivateMemorySize64;
            var clock = Stopwatch.StartNew();
            _rock = DresGiantSpawner.Spawn(c, Ahead(ahead), seed, true);
            _rock.vesselRanges.orbit.load = 20000; _rock.vesselRanges.orbit.unload = 22000;
            yield return Until(() => _rock.loaded && _rock.rootPart != null && _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() != null, 60, "the rock");
            _m = _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => _m.Shown || _m.HasFailed, 400, "the surface");
            if (!Check(_m.Shown && _m.RecipeName.StartsWith("dresGiant") && AsteroidSpawn.ClassOf(_rock) == c,
                "class " + c + " " + _rock.vesselName + ": shown, recipe " + _m.RecipeName + ", reaches " + S(Math.Round(_m.Extent)) + " m, voxel " + S(_m.Field?.VoxelSize) + " m; " + _m.Error))
                throw new InvalidOperationException("no giant");
            float massWait = Time.realtimeSinceStartup; // the game takes the part's mass from its module in a later frame
            while (_rock.GetTotalMass() < 1e6 && Time.realtimeSinceStartup - massWait < 10) yield return new WaitForFixedUpdate();
            double sphere = 4.18879 * Math.Pow(GiantClasses.Radius(c), 3) * 0.03;
            Check(_rock.GetTotalMass() > sphere * 0.15 && _rock.GetTotalMass() < sphere * 3,
                "class " + c + " mass " + S(Math.Round(_rock.GetTotalMass())) + " t (sphere of the class radius: " + S(Math.Round(sphere)) + " t)");
            Hold();
            Look(Sunny(), (float)_m.Extent * 2.6f);
            yield return Settle();
            Trace("NOTE class " + c + ": shown after " + S(clock.ElapsedMilliseconds) + " ms (background build " + S(Math.Round(_m.BuildMs)) + " ms), " + _m.Surface.Pieces + " pieces, "
                + _m.Surface.Triangles + " triangles, process memory +" + S((Process.GetCurrentProcess().PrivateMemorySize64 - before) >> 20) + " MB");
            yield return Shot("dres-" + c);
            Look(Quaternion.AngleAxis(120, Vector3.up) * Sunny(), (float)_m.Extent * 2.2f);
            yield return Settle();
            yield return Shot("dres-" + c + "-side");
        }

        private IEnumerator Contact(Vessel probe)
        {
            Vector3 outward = Sunny().normalized, side = Vector3.Cross(outward, Vector3.up).normalized;
            float s = (float)_m.Extent + 5;
            while (s > 0 && _m.Field.Evaluate(AsteroidCollision.D(outward * s)) <= 0) s -= 0.25f;
            Trace("NOTE surface " + S(s) + " m from the centre on the probe's side");
            // bring the rock to the probe: its surface 25 m away
            _rock.SetPosition(_rock.transform.position + probe.transform.position - Frame.TransformPoint(outward * (s + 25)));
            if (_rock.rootPart.rb != null) _rock.rootPart.rb.position = _rock.transform.position;
            Physics.SyncTransforms();
            yield return Until(() => !_rock.packed && _m.Collision != null && _m.Collision.Active, 60, "the rock to unpack");
            for (int i = 0; i < 10; i++) yield return new WaitForFixedUpdate();
            Vector3 toward = -Frame.TransformDirection(outward);
            Vector3 rockV = _rock.rootPart.rb.velocity;
            foreach (Part p in probe.parts) if (p.rb != null) { p.rb.velocity = rockV + toward * 2; p.rb.angularVelocity = Vector3.zero; }
            float minD = 99, maxF = -99, endD = 0;
            for (int i = 0; i < 50 * 20 && probe != null && probe.rootPart != null; i++)
            {
                yield return new WaitForFixedUpdate();
                Vector3 local = Frame.InverseTransformPoint(probe.rootPart.transform.position);
                endD = Vector3.Dot(local, outward) - s;
                minD = Math.Min(minD, endD);
                maxF = Math.Max(maxF, (float)_m.Field.Evaluate(AsteroidCollision.D(local)));
            }
            Check(probe != null && probe.parts.Count == 1 && minD < 1.5f && maxF < 0 && endD > minD - 0.2f,
                "probe flown into the class M rock at 2 m/s: nearest " + S(minD) + " m from the surface point, at the end " + S(endD) + " m, field at its centre at most " + S(maxF) + " (rock > 0)");
            Place(outward * (s + 30) + side * 25, outward * s);
            yield return Settle();
            yield return Shot("dres-contact");

            Vector3 at = outward * (s - 2) + side * 8;
            int n = _m.Surface.Digs;
            bool ok = _m.DigSphere(AsteroidCollision.D(at), 5);
            yield return Until(() => _m.Surface.Digs > n, 60, "the dig");
            Check(ok && _m.Field.Evaluate(AsteroidCollision.D(at)) < 0 && !_m.HasFailed, "dig of 5 m beside the probe: done, rock gone there");
            yield return Settle();
            yield return Shot("dres-dig");
        }

        // "render giantclass": a giant's class shows as L/M, its ranges reach from its class before it first loads, it builds
        // from farther than stock's 2.25 km and stock's model never shows meanwhile.
        private IEnumerator GiantClass()
        {
            Vessel probe = FlightGlobals.ActiveVessel;
            float stockLoad = PhysicsGlobals.Instance.VesselRangesDefault.orbit.load;
            Vessel far = DresGiantSpawner.SpawnRandom("M");
            yield return null; yield return null;
            var fs = far.FindVesselModuleImplementing<AsteroidSpawn>();
            Check(!far.loaded && fs != null && Math.Abs(fs.Added - GiantClasses.Radius("M") * 1.25) < 1 && Math.Abs(far.vesselRanges.orbit.load - stockLoad - fs.Added) < 1,
                "unloaded class M: ranges before load: orbit load " + S(far.vesselRanges.orbit.load) + " (stock " + S(stockLoad) + ", +" + S(fs?.Added) + "), unload " + S(far.vesselRanges.orbit.unload));

            // the map caption of the unknown M, as stock makes it when the node is hovered or pinned
            OrbitRendererBase or = far.orbitRenderer;
            var data = new KSP.UI.Screens.Mapview.MapNode.CaptionData("x");
            typeof(OrbitRendererBase).GetMethod("objectNode_OnUpdateCaption", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(or, new object[] { null, data });
            Check(data.captionLine2 != null && data.captionLine2.Contains("M (Giant)") && !data.captionLine2.Contains("E ("), "map caption of the unknown giant: " + data.captionLine2);
            typeof(PlanetariumCamera).Assembly.GetType("MapView").GetMethod("EnterMapView").Invoke(null, null);
            GameEvents.onShowUI.Fire();
            yield return new WaitForSeconds(2);
            PlanetariumCamera.fetch.SetTarget(far.mapObject);
            yield return new WaitForSeconds(1);
            const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
            object node = typeof(OrbitRendererBase).GetField("objectNode", any)?.GetValue(or);
            var pinned = node?.GetType().GetField("pinned", any);
            pinned?.SetValue(node, true);
            Trace("NOTE map node " + (node != null) + ", pinned " + pinned?.GetValue(node));
            yield return new WaitForSeconds(4);
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-giantclass-map.png");
            yield return new WaitForSeconds(1);
            typeof(PlanetariumCamera).Assembly.GetType("MapView").GetMethod("ExitMapView").Invoke(null, null);
            GameEvents.onHideUI.Fire();
            yield return new WaitForSeconds(1);

            // a known L 3 km ahead: beyond stock's 2.25 km, within its class reach
            _rock = DresGiantSpawner.Spawn("L", Ahead(3000), 424242, true);
            yield return null; yield return null;
            var rs = _rock.FindVesselModuleImplementing<AsteroidSpawn>();
            float before = _rock.vesselRanges.orbit.load;
            Check(Math.Abs(before - stockLoad - GiantClasses.Radius("L") * 1.25) < 1, "class L before load: orbit load " + S(before) + ", loaded " + _rock.loaded);
            int stockShown = 0, frames = 0; float loadDist = -1;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 400000)
            {
                if (_rock.loaded && loadDist < 0) loadDist = Vector3.Distance(_rock.transform.position, probe.transform.position);
                _m = _rock.loaded && _rock.rootPart != null ? _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() : null;
                if (_m != null)
                {
                    if (_m.Shown || _m.HasFailed) break;
                    PAsteroid pa = _rock.rootPart.GetComponentInChildren<PAsteroid>();
                    if (pa != null) { frames++; foreach (Renderer r in pa.GetComponentsInChildren<Renderer>()) if (r.enabled && r.gameObject.activeInHierarchy && r.GetType().Name != "ParticleSystemRenderer" && r.GetComponentInParent<AsteroidSurface>() == null) { stockShown++; break; } }
                }
                yield return null;
            }
            Check(loadDist > stockLoad, "class L loaded at " + S(loadDist) + " m from the probe (stock would load at " + S(stockLoad) + " m)");
            Check(_m != null && _m.Shown && stockShown == 0, "class L shown: " + _m?.Shown + ", extent " + S(_m?.Extent) + " m; frames with stock's model visible while building " + stockShown + " of " + frames);
            Check(Math.Abs(rs.Added - Math.Max(GiantClasses.Radius("L") * 1.25, _m.Extent)) < 1 && Math.Abs(_rock.vesselRanges.orbit.load - stockLoad - rs.Added) < 1,
                "class L ranges after build: orbit load " + S(_rock.vesselRanges.orbit.load) + " = stock + " + S(rs.Added) + " (class " + S(GiantClasses.Radius("L") * 1.25) + ", extent " + S(_m?.Extent) + "), not stacked");
            Check(DiscoveryInfo.GetObjectClass(_rock.DiscoveryInfo.size.Value) == UntrackedObjectClass.E, "the game's own class is still " + _rock.DiscoveryInfo.size.Value);
            Hold();
            Look(Sunny(), (float)_m.Extent * 2.6f);
            yield return Settle();
            yield return Shot("giantclass-L");
        }

        // "render fargiant": a class L that isn't loaded is drawn from afar (500 km, 50 km), then handed to its loaded rock and back
        // without a frame where neither or both show.
        private IEnumerator FarGiant()
        {
            Vessel probe = FlightGlobals.ActiveVessel;
            Hold(); _placed = false;
            double zoomMean = 0;
            foreach (double km in new[] { 1200.0, 50.0 })
            {
                Vessel v = DresGiantSpawner.Spawn("L", Ahead(km * 1000), 424242, true);
                FarGiants.Far f = null;
                yield return Until(() => (f = FarGiants.Instance?.All.FirstOrDefault(x => x.Vessel == v)) != null && (f.Shown || f.Failed), 120, "far view at " + km + " km");
                Aim(probe, f);
                yield return Frames(60, out float[] dt);
                Check(f.Shown && !v.loaded && Math.Abs(f.Distance / 1000 - km) < km * 0.2, "far view of the unloaded L at " + S(Math.Round(f.Distance / 1000)) + " km: shown " + f.Shown
                    + ", scaled space " + f.Scaled + ", extent " + S(Math.Round(f.Extent)) + " m, " + f.Surface?.Triangles + " triangles, built in " + S(Math.Round(f.BuildMs)) + " ms; frames avg "
                    + S(Math.Round(dt.Average() * 1000, 2)) + " ms, worst " + S(Math.Round(dt.Max() * 1000, 2)) + " ms");
                for (int i = 0; i < 3; i++) { Aim(probe, f); yield return null; }
                if (f.Holder != null)
                {
                    Vector3d drawn = f.Scaled ? ScaledSpace.ScaledToLocalSpace(f.Holder.transform.position) : (Vector3d)f.Holder.transform.position;
                    Renderer fr = f.Holder.GetComponentInChildren<Renderer>();
                    Check((drawn - v.GetWorldPos3D()).magnitude < f.Extent, "far view at " + km + " km drawn " + S(Math.Round((drawn - v.GetWorldPos3D()).magnitude)) + " m from the vessel, scaled " + f.Scaled
                        + ", layer " + f.Holder.layer + ", material " + (fr != null && fr.sharedMaterial != null ? fr.sharedMaterial.name + " / " + fr.sharedMaterial.shader.name + " tex " + (fr.sharedMaterial.HasProperty("_mainTex") ? "" + fr.sharedMaterial.GetTexture("_mainTex") : "-") : "none"));
                }
                yield return Shot("fargiant-" + km + "km");
                {
                    Vector3d rockAt = v.GetWorldPos3D(), sunAt = Planetarium.fetch.Sun.position;
                    Trace("NOTE fargiant " + km + " km: phase angle (sun-rock-camera) " + S(Math.Round(Vector3d.Angle(sunAt - rockAt, (Vector3d)FlightCamera.fetch.mainCamera.transform.position - rockAt), 2))
                        + " deg, rock rotation " + v.transform.rotation.eulerAngles + ", far holder rotation " + (f.Holder != null ? "" + f.Holder.transform.rotation.eulerAngles : "-"));
                }
                if (km > 100)
                {
                    Lights();
                    // the flight and scaled-space cameras: the far rock at this range is drawn by the scaled-space camera, which has its
                    // own field of view. Not the galaxy camera: the sky zoomed that far is one magnified texel of the sky box.
                    var fovs = Camera.allCameras.Where(x => !x.orthographic && x.name != "GalaxyCamera").ToDictionary(x => x, x => x.fieldOfView);
                    for (int i = 0; i < 4; i++) { foreach (Camera x in fovs.Keys) x.fieldOfView = 0.3f; Aim(probe, f); yield return null; }
                    Trace("NOTE zoomed cameras: " + string.Join(", ", fovs.Keys.Select(x => x.name + " " + S(x.fieldOfView))));
                    yield return FarPixels(probe, f, "fargiant-" + km + "km-zoom", 0.3);
                    zoomMean = FarLastMean;
                    foreach (var kv in fovs) kv.Key.fieldOfView = kv.Value;
                }
                else
                {
                    // the same rock nearer, drawn by the flight camera, zoomed to about the same size on screen
                    var fovs = Camera.allCameras.Where(x => !x.orthographic && x.name != "GalaxyCamera").ToDictionary(x => x, x => x.fieldOfView);
                    for (int i = 0; i < 4; i++) { foreach (Camera x in fovs.Keys) x.fieldOfView = 0.3f * 1200 / (float)km; Aim(probe, f); yield return null; }
                    yield return FarPixels(probe, f, "fargiant-" + km + "km-zoom", 0.3);
                    foreach (var kv in fovs) kv.Key.fieldOfView = kv.Value;
                    Check(zoomMean > 0.75 * FarLastMean, "scaled-space rock as bright as the near one: mean " + S(Math.Round(zoomMean, 1)) + " at 1200 km vs " + S(Math.Round(FarLastMean, 1)) + " at " + km + " km");
                }
                v.Die();
                yield return null;
            }

            // handover: shown from afar, then its ranges are widened so that it loads
            _rock = DresGiantSpawner.Spawn("L", Ahead(6000), 424242, true);
            FarGiants.Far g = null;
            yield return Until(() => (g = FarGiants.Instance?.All.FirstOrDefault(x => x.Vessel == _rock)) != null && (g.Shown || g.Failed), 120, "far view at 6 km");
            Aim(probe, g); yield return null; Aim(probe, g);
            yield return Shot("fargiant-6km-far");
            int neither = 0, both = 0, frames = 0, farFrames = 0;
            float worst = 0;
            _rock.vesselRanges.orbit.load = 9000; _rock.vesselRanges.orbit.unload = 9500; _rock.vesselRanges.orbit.pack = 9500; _rock.vesselRanges.orbit.unpack = 9000;
            bool shotLoaded = false;
            Vector3d lastAt = Vector3d.zero; Quaternion lastTurn = Quaternion.identity; double lastUT = 0; bool measured = false;
            var clock = Stopwatch.StartNew();
            ModuleVolumetricAsteroid m = null;
            while (clock.ElapsedMilliseconds < 300000)
            {
                Aim(probe, g);
                yield return new WaitForEndOfFrame();
                frames++; worst = Math.Max(worst, Time.unscaledDeltaTime);
                // a truly unloaded giant: where it is drawn, against where its model is the first frame it exists after loading
                if (!_rock.loaded) { FarGiants.Unloaded(g, out Vector3d ua, out lastTurn, out Vector3 _); lastAt = ua - (Vector3d)probe.transform.position; lastUT = Planetarium.GetUniversalTime(); }
                else if (!measured && _rock.rootPart != null && _rock.rootPart.GetComponentInChildren<PAsteroid>()?.VisualRenderer is Renderer vr)
                {
                    measured = true;
                    double dt = Planetarium.GetUniversalTime() - lastUT;
                    Vector3d drift = (_rock.obt_velocity - probe.obt_velocity) * dt;
                    Vector3d err = (Vector3d)vr.transform.position - (Vector3d)probe.transform.position - lastAt - drift;
                    Check(err.magnitude < 5 && Quaternion.Angle(lastTurn, vr.transform.rotation) < 1, "unloaded placement vs model on load: " + S(Math.Round(err.magnitude, 2)) + " m, "
                        + S(Math.Round(Quaternion.Angle(lastTurn, vr.transform.rotation), 3)) + " deg (" + S(Math.Round(dt, 3)) + " s apart, drift " + S(Math.Round(drift.magnitude, 2)) + " m taken out)");
                }
                m = _rock.loaded && _rock.rootPart != null ? _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() : null;
                bool near = m != null && (m.Shown || m.HasFailed || m.StockRenderer != null && m.StockRenderer.enabled);
                bool far = g.Shown && g.Holder != null && g.Holder.activeInHierarchy;
                if (far) farFrames++;
                if (near && far) both++;
                if (!near && !far) neither++;
                if (_rock.loaded && far && !shotLoaded) { shotLoaded = true; yield return Shot("fargiant-6km-loaded-far"); }
                if (m != null && m.Shown) break;
            }
            Check(m != null && m.Shown && neither == 0 && both == 0, "load handover: " + frames + " frames (" + farFrames + " far), neither " + neither + ", both " + both + ", worst frame " + S(Math.Round(worst * 1000)) + " ms");
            FarGiants.Unloaded(g, out Vector3d at, out Quaternion turn, out Vector3 _);
            Transform real = m.StockRenderer.transform;
            Check((at - (Vector3d)real.position).magnitude < 5 && Quaternion.Angle(turn, real.rotation) < 1, "unloaded placement vs loaded model: "
                + S(Math.Round((at - (Vector3d)real.position).magnitude, 2)) + " m, " + S(Math.Round(Quaternion.Angle(turn, real.rotation), 2)) + " deg");
            for (int i = 0; i < 3; i++) { Aim(probe, g); yield return null; }
            yield return Shot("fargiant-6km-near");

            // and back
            _rock.vesselRanges.orbit.load = 3000; _rock.vesselRanges.orbit.unload = 3500; _rock.vesselRanges.orbit.pack = 3500; _rock.vesselRanges.orbit.unpack = 3000;
            neither = both = frames = 0;
            clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 30000)
            {
                Aim(probe, g);
                yield return new WaitForEndOfFrame();
                frames++;
                m = _rock.loaded && _rock.rootPart != null ? _rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() : null;
                bool near = m != null && (m.Shown || m.HasFailed || m.StockRenderer != null && m.StockRenderer.enabled);
                bool far = g.Shown && g.Holder != null && g.Holder.activeInHierarchy;
                if (near && far) both++;
                if (!near && !far) neither++;
                if (!_rock.loaded && far && frames > 5) break;
            }
            Check(!_rock.loaded && g.Shown && neither == 0 && both == 0, "unload handover: " + frames + " frames, neither " + neither + ", both " + both);
            for (int i = 0; i < 3; i++) { Aim(probe, g); yield return null; }
            yield return Shot("fargiant-6km-unloaded");
        }

        // From beside the probe, toward the far rock's place, the sun side lit.
        private static void Aim(Vessel probe, FarGiants.Far f)
        {
            Vector3 to = (Vector3)(f.Place - (Vector3d)probe.transform.position);
            Transform c = FlightCamera.fetch.transform;
            c.position = probe.transform.position + Vector3.Cross(to, Vector3.up).normalized * 30;
            c.rotation = Quaternion.LookRotation(to, Vector3.up);
            Transform mc = FlightCamera.fetch.mainCamera.transform;
            mc.position = c.position; mc.rotation = c.rotation;
        }

        private static IEnumerator Frames(int n, out float[] dt)
        {
            var list = new float[n];
            dt = list;
            return Count(list);
        }

        private static IEnumerator Count(float[] list)
        {
            for (int i = 0; i < list.Length; i++) { yield return null; list[i] = Time.unscaledDeltaTime; }
        }
    }
}
