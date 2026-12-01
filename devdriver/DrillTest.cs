using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;

namespace VolumetricAsteroidsDev
{
    // The digging drill part (M6): a craft with it cuts a tunnel, then a kerbal on EVA flies in. Candidate G.
    public sealed partial class PhysicsSpike
    {
        private IEnumerator DrillTunnel()
        {
            yield return Adopt(false);
            Check(PartLoader.getPartInfoByName("VADrill") != null, "G drill part loaded, title " + PartLoader.getPartInfoByName("VADrill")?.title);
            Vessel d = null;
            yield return Spawn("cutter", VesselType.Probe, -60, Stack("probeCoreOcto2_v2", "VADrill"), v => d = v);
            Part dp = d.parts.First(p => p.partInfo.name == "VADrill");
            var drill = dp.FindModuleImplementing<ModuleAsteroidDigger>();
            Transform head = dp.FindModelTransform("DrillHead");
            Check(drill != null && head != null && dp.collider != null, "G drill has its module, head and collider; head " + F((head.position - dp.transform.position).magnitude, "F2") + " m from the part");
            // outside the rock, the tip about 0.7 m from it, pointing in
            float tipBelowRoot = Vector3.Dot(d.rootPart.transform.position - head.position, d.rootPart.transform.up);
            Place(d, _mouth + _outward * (tipBelowRoot + 0.7f), _outward, Vector3.zero, 0.3);
            yield return Steps(25);
            double share = _m.Share;
            drill.StartCutting();
            Check(drill.running && drill.Events["StopCutting"].active, "G started from its event, status " + drill.status);
            float started = Time.time, deepest = 0;
            int seenCutting = 0;
            var frames = new System.Collections.Generic.List<float>();
            long heapBefore = GC.GetTotalMemory(false);
            if (_m.Surface != null) _m.Surface.WorstUploadMs = 0;
            // pushed in gently, slower than it cuts, as by a small engine
            while (Time.time - started < 70 && deepest < 8 && d != null)
            {
                foreach (Part p in d.parts) if (p.rb != null) p.rb.velocity = _rock.rb.velocity + WorldDir(-_outward) * 0.17f;
                yield return Steps(1);
                deepest = Mathf.Max(deepest, Vector3.Dot(_rock.transform.InverseTransformPoint(head.position) - _mouth, -_outward));
                if (drill.Cutting) seenCutting++;
                frames.Add(Time.unscaledDeltaTime * 1000);
            }
            Trace("  G cutter: " + drill.Digs + " digs, " + F(Time.time - started, "F0") + " s, status " + drill.status);
            Check(deepest > 6 && drill.Digs > 20 && _m.Share < share && !_m.HasFailed,
                "G craft cut its way " + F(deepest, "F1") + " m into the rock with " + drill.Digs + " digs; share " + G(share) + " -> " + G(_m.Share));
            frames.Sort();
            Trace("  G cost while cutting: frame median " + F(frames[frames.Count / 2], "F2") + " ms, 99th " + F(frames[frames.Count * 99 / 100], "F1") + " ms, worst upload "
                + (_m.Surface != null ? F(_m.Surface.WorstUploadMs, "F2") : "?") + " ms, worst dig swap " + (_m.Surface != null ? F(_m.Surface.WorstDigSwapMs, "F2") : "?")
                + " ms; surface " + (_m.Surface?.Triangles ?? 0) + " triangles; colliders " + (_m.Collision != null ? _m.Collision.ColliderCount + ", " + F(_m.Collision.MeshBytes / 1048576.0, "F1") + " MB of mesh" : "?")
                + "; managed heap " + F((GC.GetTotalMemory(false) - heapBefore) / 1048576.0, "F1") + " MB more, total " + F(GC.GetTotalMemory(false) / 1048576.0, "F0") + " MB; process " + F(System.Diagnostics.Process.GetCurrentProcess().WorkingSet64 / 1048576.0, "F0") + " MB");
            yield return Steps(50);
            yield return Shot("drill-tunnel", d);
            yield return Shot("drill-mouth", d, 6);
            drill.StopCutting();
            Check(!drill.running && drill.status.Length > 0, "G stopped, status " + drill.status);
            double open = _m.Field.Evaluate(P(_mouth - _outward * 3));
            Check(open < 0, "G tunnel open 3 m in: field " + F(open, "F2") + " m");
            // back out, then a kerbal flies in
            Place(d, _parking + new Vector3(60, 0, 0), Vector3.up, Vector3.zero, 20);
            yield return Steps(25);
            ProtoCrewMember crew = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            crew.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            Vessel k = null;
            yield return Spawn(crew.name, VesselType.EVA, 60, new[] { ProtoVessel.CreatePartNode(crew.gender == ProtoCrewMember.Gender.Female ? "kerbalEVAfemale" : "kerbalEVA", NewPartId(), crew) }, v => k = v);
            FlightGlobals.ForceSetActiveVessel(k);
            yield return Steps(100);
            Place(k, _mouth + _outward * 4, _outward, Vector3.zero, 0.5);
            yield return Steps(10);
            Tracker t = Tracker.On(k, _rock, _m.Field);
            float inside = -99; started = Time.time;
            while (k != null && Time.time - started < 40 && inside < 4)
            {
                Vector3 local = _rock.transform.InverseTransformPoint(k.rootPart.transform.position);
                inside = Vector3.Dot(local - _mouth, -_outward);
                Vector3 rel = k.rootPart.rb.velocity - _rock.rb.velocity, want = WorldDir(-_outward) * 0.6f; // the jetpack
                k.rootPart.rb.AddForce((want - rel) * 0.1f, ForceMode.VelocityChange);
                yield return Steps(1);
            }
            Check(k != null && inside >= 4 && t.MaxField < 0.05, "G kerbal flew " + F(inside, "F1") + " m into the cut tunnel; deepest field value " + F(t.MaxField, "F2") + " m");
            yield return Shot("drill-kerbal", k);
            FlightGlobals.ForceSetActiveVessel(_craft);
            yield return Steps(50);
            if (k != null) k.Die();
            if (d != null) d.Die();
        }
    

        // TweakScale (candidate W): the drill at 5 m instead of 1.25 m cuts a tunnel four times as wide and draws sixteen times the power.
        private IEnumerator ScaledDrill()
        {
            yield return Adopt(false);
            Check(AssemblyLoader.loadedAssemblies.Any(a => a.name == "Scale"), "W TweakScale loaded");
            ConfigNode[] parts = Stack("probeCoreOcto2_v2", "batteryBank", "batteryBank", "batteryBank", "batteryBank", "VADrill");
            ConfigNode ts = parts[5].AddNode("MODULE");
            ts.AddValue("name", "TweakScale"); ts.AddValue("isEnabled", "True"); ts.AddValue("currentScale", "5"); ts.AddValue("defaultScale", "1.25");
            Vessel d = null;
            yield return Spawn("big cutter", VesselType.Probe, -60, parts, v => d = v);
            yield return Steps(25);
            Part dp = d.parts.First(p => p.partInfo.name == "VADrill");
            var drill = dp.FindModuleImplementing<ModuleAsteroidDigger>();
            var prefab = dp.partInfo.partPrefab.FindModuleImplementing<ModuleAsteroidDigger>();
            Transform head = dp.FindModelTransform("DrillHead");
            float headOut = Vector3.Dot(head.position - dp.transform.position, -dp.transform.up), prefabOut = Vector3.Dot(dp.partInfo.partPrefab.FindModelTransform("DrillHead").position - dp.partInfo.partPrefab.transform.position, -dp.partInfo.partPrefab.transform.up);
            Check(Mathf.Abs(drill.digRadius - 4 * prefab.digRadius) < 0.01f && Mathf.Abs(drill.reach - 4 * prefab.reach) < 0.01f && Mathf.Abs(drill.ecRate - 16 * prefab.ecRate) < 0.2f,
                "W scaled module: radius " + F(drill.digRadius, "F2") + " (1.25 m: " + F(prefab.digRadius, "F2") + "), reach " + F(drill.reach, "F2") + ", EC/s " + F(drill.ecRate, "F2") + ", digSpeed " + F(drill.digSpeed, "F2"));
            Check(Mathf.Abs(Mathf.Abs(headOut) - 4 * Mathf.Abs(prefabOut)) < 0.1f, "W model scaled: head " + F(headOut, "F2") + " m from the part, 1.25 m: " + F(prefabOut, "F2"));
            float tipBelowRoot = Vector3.Dot(d.rootPart.transform.position - head.position, d.rootPart.transform.up);
            Place(d, _mouth + _outward * (tipBelowRoot + 3.5f), _outward, Vector3.zero, 0.3);
            yield return Steps(25);
            double share = _m.Share;
            drill.StartCutting();
            float started = Time.time, deepest = 0;
            while (Time.time - started < 90 && deepest < 6 && d != null)
            {
                foreach (Part p in d.parts) if (p.rb != null) p.rb.velocity = _rock.rb.velocity + WorldDir(-_outward) * 0.17f;
                yield return Steps(1);
                deepest = Mathf.Max(deepest, Vector3.Dot(_rock.transform.InverseTransformPoint(head.position) - _mouth, -_outward));
            }
            drill.StopCutting();
            Check(deepest > 3 && drill.Digs > 10 && _m.Share < share && !_m.HasFailed, "W cut " + F(deepest, "F1") + " m with " + drill.Digs + " digs, status " + drill.status);
            // 3 m in from the mouth: 3 m off the axis is open; a 1.25 m drill's tunnel (radius 1) would leave rock there
            Vector3 side = Vector3.Cross(_outward, Vector3.right).normalized, other = Vector3.Cross(_outward, side).normalized, at = _mouth - _outward * 3;
            double[] f = { _m.Field.Evaluate(P(at + side * 3f)), _m.Field.Evaluate(P(at - side * 3f)), _m.Field.Evaluate(P(at + other * 3f)), _m.Field.Evaluate(P(at - other * 3f)), _m.Field.Evaluate(P(at + side * 5f)) };
            Check(f.Take(4).All(x => x < 0), "W tunnel 3 m off the axis is open all round: " + string.Join(", ", f.Take(4).Select(x => F(x, "F2")).ToArray()) + "; 5 m off: " + F(f[4], "F2"));
            yield return Steps(30);
            yield return Shot("scaled-drill", d);
            yield return Shot("scaled-mouth", d, 8);
            if (d != null) d.Die();
        }

        // Like a player: a 5 m drill (TweakScale) on a craft pushed by a steady force into a rock with 1 m voxels. Candidate K.
        // Every second: where the rock's colliders are along the drill's axis and at its rim, against where the density field says rock starts.
        private IEnumerator PushedDrill()
        {
            yield return Adopt(true);
            ConfigNode[] parts = Stack("probeCoreOcto2_v2", "batteryBank", "batteryBank", "batteryBank", "batteryBank", "VADrill");
            ConfigNode ts = parts[5].AddNode("MODULE");
            ts.AddValue("name", "TweakScale"); ts.AddValue("isEnabled", "True"); ts.AddValue("currentScale", "5"); ts.AddValue("defaultScale", "1.25");
            Vessel d = null;
            yield return Spawn("big cutter", VesselType.Probe, -60, parts, v => d = v);
            yield return Steps(25);
            Part dp = d.parts.First(p => p.partInfo.name == "VADrill");
            var drill = dp.FindModuleImplementing<ModuleAsteroidDigger>();
            Transform head = dp.FindModelTransform("DrillHead");
            float tipBelowRoot = Vector3.Dot(d.rootPart.transform.position - head.position, d.rootPart.transform.up);
            Place(d, _mouth + _outward * (tipBelowRoot + 6f), _outward, Vector3.zero, 0.3);
            yield return Steps(25);
            drill.StartCutting();
            float deepest = -9, started = Time.time, next = 0;
            while (Time.time - started < 90 && d != null)
            {
                // 0.3 m/s², like an engine, throttled off above 0.3 m/s
                if (Vector3.Dot(d.rootPart.rb.velocity - _rock.rb.velocity, WorldDir(-_outward)) < 0.3f)
                    foreach (Part p in d.parts) if (p.rb != null) p.rb.AddForce(WorldDir(-_outward) * 0.3f * p.rb.mass, ForceMode.Force);
                yield return Steps(1);
                deepest = Mathf.Max(deepest, Vector3.Dot(_rock.transform.InverseTransformPoint(head.position) - _mouth, -_outward));
                if (Time.time - started < next) continue;
                next += 1;
                Vector3 ahead = -dp.transform.up, side = Vector3.Cross(ahead, Mathf.Abs(Vector3.Dot(ahead, Vector3.up)) < 0.9f ? Vector3.up : Vector3.right).normalized;
                string line = "  K t " + F(Time.time - started, "F0") + " tip " + F(deepest, "F2") + " m in, status " + drill.status + ", digs " + drill.Digs + ", rel speed " + F(Vector3.Dot(d.rootPart.rb.velocity - _rock.rb.velocity, ahead), "F3");
                foreach (float r in new[] { 0f, 1.25f, 2.4f })
                {
                    Vector3 from = head.position + side * r - ahead * (r == 0 ? 0.5f : 4.5f);
                    float col = -1;
                    foreach (RaycastHit h in Physics.RaycastAll(from, ahead, 12).OrderBy(h => h.distance))
                        if (h.collider.attachedRigidbody == null || !d.parts.Any(p => p.rb == h.collider.attachedRigidbody)) { col = h.distance; break; }
                    float fld = -1;
                    for (float x = 0; x < 12; x += 0.02f) if (_m.Field.Evaluate(P(_rock.transform.InverseTransformPoint(from + ahead * x))) > 0) { fld = x; break; }
                    line += "; r " + F(r, "F1") + ": collider at " + F(col, "F2") + ", field rock at " + F(fld, "F2");
                }
                Trace(line);
            }
            Check(deepest > 4, "K pushed 5 m drill reached " + F(deepest, "F2") + " m in");
            yield return Shot("pushed-drill", d);
            if (d != null) d.Die();
        }

        // The drill in the VAB: the scene opens, the part comes from the part list and attaches under a probe core, no errors logged.
        private IEnumerator EditorCheck()
        {
            int errors = 0;
            Application.LogCallback count = (m, st, ty) => { if (ty == LogType.Exception || ty == LogType.Error) { errors++; Trace("  V logged: " + m); } };
            Application.logMessageReceived += count;
            EditorDriver.StartupBehaviour = EditorDriver.StartupBehaviours.START_CLEAN;
            EditorDriver.editorFacility = EditorFacility.VAB;
            HighLogic.LoadScene(GameScenes.EDITOR);
            float t0 = Time.realtimeSinceStartup;
            while ((HighLogic.LoadedScene != GameScenes.EDITOR || EditorLogic.fetch == null) && Time.realtimeSinceStartup - t0 < 60) yield return null;
            for (int i = 0; i < 120; i++) yield return null;
            Check(HighLogic.LoadedScene == GameScenes.EDITOR && EditorLogic.fetch != null, "V VAB opened");
            AvailablePart ap = PartLoader.getPartInfoByName("VADrill"), coreInfo = PartLoader.getPartInfoByName("probeCoreOcto2_v2");
            Check(ap != null && PartLoader.Instance.loadedParts.Contains(ap) && ap.category != PartCategories.none, "V drill is in the part list, category " + ap?.category);
            Part core = Instantiate(coreInfo.partPrefab), drill = Instantiate(ap.partPrefab);
            foreach (Part p in new[] { core, drill }) { p.gameObject.SetActive(true); p.name = p.partInfo.name; p.persistentId = FlightGlobals.CheckPartpersistentId(p.persistentId, p, false, true); }
            AttachNode under = core.FindAttachNode("bottom"), top = drill.FindAttachNode("top");
            Check(under != null && top != null, "V attach nodes: probe bottom " + (under != null) + ", drill top " + (top != null));
            if (under != null && top != null)
            {
                drill.transform.rotation = core.transform.rotation;
                drill.transform.position = core.transform.TransformPoint(under.position) - drill.transform.TransformVector(top.position);
                drill.setParent(core);
                under.attachedPart = drill; top.attachedPart = core;
                EditorLogic.fetch.ship.Add(core); EditorLogic.fetch.ship.Add(drill);
                GameEvents.onEditorPartEvent.Fire(ConstructionEventType.PartAttached, drill);
                GameEvents.onEditorShipModified.Fire(EditorLogic.fetch.ship);
            }
            for (int i = 0; i < 60; i++) yield return null;
            Check(drill.parent == core && drill.FindModuleImplementing<ModuleAsteroidDigger>() != null, "V drill attached under the probe core with its module; ship mass " + F(EditorLogic.fetch.ship.GetTotalMass(), "F3") + " t");
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-V-editor.png");
            for (int i = 0; i < 10; i++) yield return null;
            Application.logMessageReceived -= count;
            Check(errors == 0, "V no errors or exceptions logged in the VAB (" + errors + ")");
        }
    }
}
