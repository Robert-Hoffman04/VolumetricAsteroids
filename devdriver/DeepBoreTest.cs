using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Candidate Q: the RC-500 bores deep into a rock drawn at full detail, as in the player's screenshot of whole pieces missing.
    // Every few metres the cut pauses and the shown set is compared with a fresh build of every piece the rock should have.
    public sealed partial class PhysicsSpike
    {
        /// <summary>The game's camera on the craft from the side, pulled back so the drill part fills much of the frame, before it touches the rock.</summary>
        private IEnumerator PartSideShots(Vessel d, Part dp, string tag)
        {
            if (d == null || dp == null) yield break;
            Vessel was = FlightGlobals.ActiveVessel;
            FlightGlobals.ForceSetActiveVessel(d);
            yield return Steps(20);
            FlightCamera cam = FlightCamera.fetch;
            FlightCamera.SetTarget(dp);
            try
            {
                float size = 1;
                foreach (Renderer r in dp.GetComponentsInChildren<Renderer>()) size = Mathf.Max(size, r.bounds.size.magnitude);
                GameEvents.onHideUI.Fire();
                foreach (int a in new[] { 0, 120, 240 })
                {
                    cam.SetDistance(size * 1.8f);
                    FlightCamera.CamHdg = a * Mathf.Deg2Rad;
                    FlightCamera.CamPitch = 0.15f;
                    for (int i = 0; i < 30; i++) yield return null;
                    Trace("NOTE " + tag + " shot " + a + " deg, part size " + F(size, "F2") + " m");
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-" + tag + "-" + a + ".png");
                    yield return null; yield return null;
                }
            }
            finally { GameEvents.onShowUI.Fire(); FlightCamera.SetTarget(was); FlightGlobals.ForceSetActiveVessel(was); }
            yield return Steps(20);
        }

        private IEnumerator DeepBore()
        {
            yield return Adopt(false);
            AsteroidSurface s = _m.Surface;
            Trace("NOTE Q rock reaches " + F(_m.Extent, "F1") + " m, voxel " + F(_m.Field.VoxelSize, "F2") + " m, full detail " + s.Full + ", " + s.Pieces + " pieces");
            Check(Coverage("Q before digging"), "Q before digging: every piece shown");
            Vessel d = null;
            yield return Spawn("deep bore", VesselType.Probe, -60, Stack("probeCoreOcto2_v2", "batteryBank", "batteryBank", "batteryBank", "batteryBank", "VABoreHead"), v => d = v);
            yield return Steps(25);
            Part dp = d.parts.First(p => p.partInfo.name == "VABoreHead");
            var drill = dp.FindModuleImplementing<ModuleAsteroidDigger>();
            Transform head = dp.FindModelTransform("DrillHead");
            float tipBelowRoot = Vector3.Dot(d.rootPart.transform.position - head.position, d.rootPart.transform.up);
            Place(d, _mouth + _outward * (tipBelowRoot + 1.5f), _outward, Vector3.zero, 0.3);
            yield return Steps(40);
            yield return PartSideShots(d, dp, "Q-part");
            float deepest = -9, next = 5, started = Time.time;
            int bad = 0, sets = 0, seen = s.Swaps;
            drill.StartCutting();
            while (Time.time - started < 240 && deepest < 20 && d != null && !_m.HasFailed)
            {
                foreach (Part p in d.parts) if (p.rb != null) p.rb.velocity = _rock.rb.velocity + WorldDir(-_outward) * 0.25f;
                yield return Steps(1);
                deepest = Mathf.Max(deepest, Vector3.Dot(_rock.transform.InverseTransformPoint(head.position) - _mouth, -_outward));
                if (s.Swaps != seen)
                {
                    seen = s.Swaps; sets++;
                    string off = Drawn();
                    if (off != null) { bad++; if (bad <= 5) Trace("NOTE Q at " + F(deepest, "F1") + " m: " + off); }
                }
                if (deepest >= next)
                {
                    next += 5;
                    drill.StopCutting();
                    foreach (Part p in d.parts) if (p.rb != null) p.rb.velocity = _rock.rb.velocity;
                    yield return Until(() => !s.Busy, 60, "the surface to settle");
                    Check(Coverage("Q at " + F(deepest, "F1") + " m"), "Q at " + F(deepest, "F1") + " m: every piece shown and up to date");
                    yield return Shot("deep-" + (int)deepest, d);
                    drill.StartCutting();
                }
            }
            drill.StopCutting();
            foreach (Part p in d.parts) if (p.rb != null) p.rb.velocity = _rock.rb.velocity;
            Check(deepest >= 15 && !_m.HasFailed, "Q bored " + F(deepest, "F1") + " m with " + drill.Digs + " digs in " + F(Time.time - started, "F0") + " s, " + sets + " sets; status " + drill.status + " " + _m.Error);
            Check(bad == 0, "Q " + bad + " of " + sets + " sets while cutting had shown pieces not drawn");
            yield return Until(() => !s.Busy, 60, "the surface to settle");
            Check(Coverage("Q at the end"), "Q at the end: every piece shown and up to date");
            // as the player looked: the game's camera on the rock, from outside, all round
            FlightCamera cam = FlightCamera.fetch;
            FlightCamera.SetTarget(_rock);
            try
            {
                cam.SetDistance((float)(_m.Extent * 2.2));
                for (int a = 0; a < 360; a += 60)
                {
                    FlightCamera.CamHdg = a * Mathf.Deg2Rad;
                    FlightCamera.CamPitch = (a % 120 == 0 ? 0.3f : -0.3f);
                    for (int i = 0; i < 30; i++) yield return null;
                    string off = Drawn();
                    if (off != null) Trace("NOTE Q outside " + a + ": " + off);
                    ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-Q-outside-" + a + ".png");
                    yield return null; yield return null;
                }
            }
            finally { FlightCamera.SetTarget(FlightGlobals.ActiveVessel); }
            Check(Drawn() == null, "Q outside: every shown piece drawn");
            // as the player's screenshot: the game's camera on the bored-in craft, which may put the camera inside the rock
            if (d != null)
            {
                Vessel was = FlightGlobals.ActiveVessel;
                FlightGlobals.ForceSetActiveVessel(d);
                yield return Steps(30);
                FlightCamera.SetTarget(d);
                Trace("NOTE Q craft " + F((d.CoM - (Vector3d)_rock.transform.position).magnitude, "F1") + " m from the rock's centre");
                foreach (float dist in new[] { 25f, 60f, 80f })
                    for (int a = 0; a < 360; a += 90)
                    {
                        cam.SetDistance(dist);
                        FlightCamera.CamHdg = a * Mathf.Deg2Rad;
                        FlightCamera.CamPitch = 0.35f;
                        for (int i = 0; i < 30; i++) yield return null;
                        Vector3 eye = cam.mainCamera.transform.position;
                        double inRock = _m.Field.Evaluate(AsteroidCollision.D(_rock.transform.InverseTransformPoint(eye)));
                        Trace("NOTE Q craft camera " + dist + " m, " + a + " deg: camera " + F((eye - _rock.transform.position).magnitude, "F1") + " m from the centre, field there "
                            + F(inRock, "F2") + (inRock > 0 ? " (inside rock)" : " (open)") + ", near clip " + F(cam.mainCamera.nearClipPlane, "F2"));
                        ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-Q-craft-" + dist + "-" + a + (inRock > 0 ? "-inside" : "") + ".png");
                        yield return null; yield return null;
                    }
                FlightGlobals.ForceSetActiveVessel(was);
                yield return Steps(30);
            }
            if (d != null) d.Die();
        }

        // Shown pieces whose renderer is off, inactive, sharing a mesh with another, or not under the rock; null if none.
        private string Drawn()
        {
            var bad = new List<string>();
            var shown = _m.Surface.ShownMeshes().ToList();
            var filters = _rock.GetComponentsInChildren<MeshFilter>(true).Where(f => f.name == "piece").ToList();
            var byMesh = filters.GroupBy(f => f.sharedMesh).ToDictionary(g => g.Key, g => g.ToList());
            int noObject = 0, shared = 0, off = 0, empty = 0;
            var meshes = new HashSet<Mesh>();
            foreach (var x in shown)
            {
                if (!meshes.Add(x.Mesh)) shared++;
                if (x.Mesh == null || x.Mesh.vertexCount == 0) { empty++; continue; }
                if (!byMesh.TryGetValue(x.Mesh, out var fs)) { noObject++; continue; }
                if (fs.Count > 1) shared++;
                var r = fs[0].GetComponent<MeshRenderer>();
                if (r == null || !r.enabled || !r.gameObject.activeInHierarchy || r.forceRenderingOff) off++;
            }
            int extra = filters.Count(f => f.GetComponent<MeshRenderer>().enabled && !meshes.Contains(f.sharedMesh));
            if (noObject > 0) bad.Add(noObject + " without an object");
            if (shared > 0) bad.Add(shared + " sharing a mesh");
            if (off > 0) bad.Add(off + " switched off");
            if (empty > 0) bad.Add(empty + " empty");
            if (extra > 0) bad.Add(extra + " drawn but not in the set");
            return bad.Count == 0 ? null : string.Join(", ", bad) + " (" + shown.Count + " shown)";
        }

        // The shown set against a fresh build: every piece with a surface is there, with the same triangles, and nothing else is.
        private bool Coverage(string what)
        {
            AsteroidSurface s = _m.Surface;
            var shown = s.ShownMeshes().ToDictionary(x => x.Key, x => x.Mesh);
            double factor = s.Full ? double.PositiveInfinity : Settings.DetailDistance;
            Double3[] eyes = s.LastEyes ?? new Double3[0];
            var wanted = new LodTree(_m.Field, _m.Extent, factor, eyes).Select().ToList();
            var surface = new LodSurface { Field = _m.Field };
            var mesher = new LodMesher();
            int missing = 0, differ = 0, should = 0;
            var notes = new List<string>();
            foreach (LodKey k in wanted)
            {
                LodMesh m = mesher.Build(surface, k);
                shown.TryGetValue(k, out Mesh have);
                if (m == null) { if (have != null) { differ++; if (notes.Count < 6) notes.Add("extra " + Name(k)); } continue; }
                should++;
                if (have == null) { missing++; if (notes.Count < 6) notes.Add("missing " + Name(k) + " (" + m.Triangles.Length / 3 + " triangles)"); continue; }
                long t = 0;
                for (int i = 0; i < have.subMeshCount; i++) t += have.GetIndexCount(i) / 3;
                if (t != m.Triangles.Length / 3) { differ++; if (notes.Count < 6) notes.Add("stale " + Name(k) + " " + t + " not " + m.Triangles.Length / 3); }
            }
            int outside = shown.Keys.Count(k => !wanted.Contains(k));
            string drawn = Drawn();
            Trace("NOTE " + what + ": " + should + " pieces with surface, " + shown.Count + " shown, " + missing + " missing, " + differ + " different, "
                + outside + " shown but not wanted; " + (drawn ?? "all drawn") + (notes.Count > 0 ? "; " + string.Join(", ", notes) : ""));
            return missing == 0 && differ == 0 && outside == 0 && drawn == null;
        }

        private static string Name(LodKey k) => "L" + k.Level + " " + k.Coord.X + "," + k.Coord.Y + "," + k.Coord.Z;
    }
}
