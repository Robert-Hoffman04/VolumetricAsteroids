using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using UnityEngine;
using VolumetricAsteroids;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// "evaattach folder file": loads a save with a craft holding a rock, puts a kerbal on EVA by the rock's surface, opens EVA
    /// construction, moves the real cursor onto the rock and runs stock's own attach check (CheckAttach) for a surface part, with
    /// angle snap on and off. Then the same by a small class C rock spawned nearby.
    /// </summary>
    public sealed class EvaAttachTest : DevTest
    {
        public string Folder = "1km-asteroid", File = "quicksave";
        private bool _done;
        protected override bool Complete => _done;

        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.LoadGame(File, Folder, true, false);
            if (!Check(g != null && g.flightState != null, "save " + Folder + "/" + File + " loads")) yield break;
            HighLogic.CurrentGame = g;
            HighLogic.SaveFolder = Folder;
            FlightDriver.StartAndFocusVessel(g, g.flightState.activeVesselIdx);
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 240, "flight");
            Vessel craft = FlightGlobals.ActiveVessel;
            Part rock = craft.parts.FirstOrDefault(p => p.FindModuleImplementing<ModuleVolumetricAsteroid>() != null);
            if (!Check(rock != null, "the active craft " + craft.vesselName + " holds a volumetric rock")) yield break;
            yield return Probe(craft, rock, "held giant");

            Vessel small = SpawnAsteroid("Small rock", UntrackedObjectClass.C, 4242, 120);
            yield return Until(() => small.loaded && !small.packed && small.rootPart != null && small.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() is ModuleVolumetricAsteroid m && (m.Shown || m.HasFailed), 240, "the small rock");
            yield return Probe(FlightGlobals.ActiveVessel, small.rootPart, "small C");
            _done = true;
            yield return new WaitForSecondsRealtime(2);
            Application.Quit();
        }

        // the normal's bearing around the rock's radial line through the point, as the mod's snap measures it (whole steps when snapped)
        private static double NormalBearing(Part rock, Vector3 at, Vector3 normal)
        {
            Vector3 axis = (at - rock.transform.position).normalized, flat = Vector3.ProjectOnPlane(normal, axis);
            if (flat.sqrMagnitude < 1e-8f) return 0;
            Vector3 fw = Vector3.ProjectOnPlane(rock.transform.forward, axis).normalized;
            return Math.Round(KSPUtil.BearingDegrees(fw, flat.normalized, axis), 2);
        }

        private IEnumerator Probe(Vessel from, Part rock, string label)
        {
            var m = rock.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => m.Shown && m.Collision != null && m.Collision.Active, 240, label + " collision");
            Trace("NOTE " + label + ": " + rock.vessel.vesselName + ", reaches " + S(m.Extent) + " m, voxel " + S(m.Field?.VoxelSize) + ", recipe " + m.RecipeName);

            // a kerbal on EVA, if none yet
            Vessel kv = FlightGlobals.ActiveVessel;
            if (!kv.isEVA)
            {
                Part pod = from.parts.First(p => p.protoModuleCrew.Count > 0);
                KerbalEVA eva = FlightEVA.fetch.spawnEVA(pod.protoModuleCrew[0], pod, pod.airlock, true);
                if (!Check(eva != null, "kerbal out on EVA")) yield break;
                yield return Until(() => FlightGlobals.ActiveVessel == eva.vessel && !eva.vessel.packed, 60, "EVA kerbal active");
                kv = eva.vessel;
                yield return new WaitForSecondsRealtime(2);
            }

            // the loaded wall nearest the kerbal (walls exist only around bodies), 6 m along the surface from it
            Vector3 centre = rock.transform.position;
            if ((kv.transform.position - centre).magnitude > m.Extent + 20)
            {
                // the rock comes to the kerbal: a kerbal's own move is undone on a small rock's turn
                Vector3 at = kv.transform.position + (centre - kv.transform.position).normalized * (float)(m.Extent + 4);
                rock.vessel.SetPosition(at, true);
                foreach (Part p in rock.vessel.parts) if (p.rb != null) { p.rb.velocity = kv.rootPart.rb.velocity; p.rb.angularVelocity = Vector3.zero; }
                yield return new WaitForFixedUpdate();
                centre = rock.transform.position;
                yield return new WaitForSecondsRealtime(4);
            }
            Trace("NOTE kerbal " + S((kv.transform.position - centre).magnitude) + " m from the centre, " + m.Collision.Colliders.Count() + " walls loaded, active " + m.Collision.Active + ", kerbal packed " + kv.packed + ", rock packed " + rock.vessel.packed);
            Vector3 near = Vector3.zero; float best = float.MaxValue;
            foreach (Collider c in m.Collision.Colliders)
            {
                Vector3 q = c.ClosestPoint(kv.transform.position);
                float d = (q - kv.transform.position).sqrMagnitude;
                if (d < best) { best = d; near = q; }
            }
            Vector3 up = (near - centre).normalized;
            Vector3 side = Vector3.Cross(up, Vector3.up).normalized;
            Vector3 start = near + side * 6 + up * 20;
            RaycastHit surf = default;
            if (!Check(best < float.MaxValue && Physics.Raycast(start, -up, out surf, 60, LayerUtil.DefaultEquivalent) && FlightGlobals.GetPartUpwardsCached(surf.collider.gameObject) == rock,
                label + ": surface found " + S(Mathf.Sqrt(best)) + " m from the kerbal")) yield break;
            Vector3 put = surf.point + surf.normal * 1.5f;
            if (m.Extent < 100)
            {
                // a small rock: move the rock under the kerbal (the kerbal's own move is undone on its turn), until its surface is
                // 1.5 m below the kerbal
                for (int k = 0; k < 4; k++)
                {
                    Vector3 shift = kv.transform.position - put;
                    if (shift.magnitude < 0.5f) break;
                    rock.vessel.SetPosition(rock.vessel.transform.position + shift, true);
                    foreach (Part p in rock.vessel.parts) if (p.rb != null) { p.rb.velocity = kv.rootPart.rb.velocity; p.rb.angularVelocity = Vector3.zero; }
                    yield return new WaitForFixedUpdate(); yield return null;
                    centre = rock.transform.position;
                    up = (kv.transform.position - centre).normalized;
                    if (!Physics.Raycast(centre + up * (float)(m.Extent + 5), -up, out RaycastHit again, (float)(m.Extent + 5), LayerUtil.DefaultEquivalent)
                        || FlightGlobals.GetPartUpwardsCached(again.collider.gameObject) != rock) break;
                    surf = again; put = surf.point + surf.normal * 1.5f;
                }
                Trace("NOTE small rock moved: kerbal " + S(Vector3.Distance(kv.transform.position, surf.point)) + " m from its surface");
                put = kv.transform.position;
            }
            Vector3 vel = rock.rb.GetPointVelocity(put);
            kv.SetPosition(put, true);
            foreach (Part p in kv.parts) if (p.rb != null) { p.rb.velocity = vel; p.rb.angularVelocity = Vector3.zero; }
            yield return new WaitForFixedUpdate();
            foreach (Part p in kv.parts) if (p.rb != null) { p.rb.velocity = rock.rb.GetPointVelocity(p.rb.position); }
            FlightCamera.fetch.SetDistance(6);
            yield return new WaitForSecondsRealtime(2);
            Trace("NOTE kerbal " + S(Vector3.Distance(kv.transform.position, surf.point)) + " m above the rock, " + S((kv.transform.position - centre).magnitude) + " m from its centre");

            EVAConstructionModeController.Instance.OpenConstructionPanel();
            yield return new WaitForSecondsRealtime(2);
            EVAConstructionModeEditor ed = EVAConstructionModeController.Instance.evaEditor;
            Check(ed != null && EVAConstructionModeController.Instance.IsOpen, label + ": construction mode open");

            // the cursor on a bit of rock within 4 m of the kerbal
            kv.SetPosition(put, true);
            foreach (Part p in kv.parts) if (p.rb != null) { p.rb.velocity = rock.rb.GetPointVelocity(put); p.rb.angularVelocity = Vector3.zero; }
            yield return null;
            Camera cam = FlightCamera.fetch.mainCamera;
            Vector3 target = Vector3.zero; bool found = false;
            Vector3 ks = cam.WorldToScreenPoint(kv.transform.position);
            for (int r = 0; r < 400 && !found; r += 20)
                for (int a = 0; a < 360 && !found; a += 30)
                {
                    Vector3 sp = ks + new Vector3(Mathf.Cos(a * Mathf.Deg2Rad), Mathf.Sin(a * Mathf.Deg2Rad)) * r;
                    if (sp.x < 0 || sp.y < 0 || sp.x >= Screen.width || sp.y >= Screen.height) continue;
                    if (Physics.Raycast(cam.ScreenPointToRay(sp), out RaycastHit h, 10000, LayerUtil.DefaultEquivalent)
                        && FlightGlobals.GetPartUpwardsCached(h.collider.gameObject) == rock && Vector3.Distance(h.point, kv.transform.position) < 5)
                    { target = sp; found = true; }
                }
            if (!found)
            {
                // a small rock may fill little of the screen round the kerbal: aim at the surface point found above
                Vector3 sp = cam.WorldToScreenPoint(surf.point);
                found = sp.z > 0 && sp.x >= 0 && sp.y >= 0 && sp.x < Screen.width && sp.y < Screen.height
                    && Physics.Raycast(cam.ScreenPointToRay(sp), out RaycastHit h, 10000, LayerUtil.DefaultEquivalent)
                    && FlightGlobals.GetPartUpwardsCached(h.collider.gameObject) == rock;
                if (found) target = sp;
            }
            if (!Check(found, label + ": a screen point on the rock near the kerbal")) yield break;
            SetCursorPos((int)target.x, Screen.height - 1 - (int)target.y);
            yield return null; yield return null;
            Trace("NOTE cursor wanted " + target + ", Input.mousePosition " + Input.mousePosition);

            // the held part: a stock surface-attach light, as the editor checks it
            Part held = UnityEngine.Object.Instantiate(PartLoader.getPartInfoByName("spotLight1").partPrefab);
            held.gameObject.SetActive(true);
            foreach (Collider c in held.GetComponentsInChildren<Collider>()) c.enabled = false;
            if (held.rb != null) held.rb.isKinematic = true;
            held.transform.position = kv.transform.position + kv.transform.up * 2;
            MethodInfo check = typeof(EVAConstructionModeEditor).GetMethod("CheckAttach", BindingFlags.Instance | BindingFlags.NonPublic);
            bool userSnap = GameSettings.VAB_USE_ANGLE_SNAP;
            foreach (bool snap in new[] { true, false })
            {
                GameSettings.VAB_USE_ANGLE_SNAP = snap;
                yield return null; yield return null;
                object att = check.Invoke(ed, new object[] { held });
                Type t = att.GetType();
                bool possible = (bool)t.GetField("possible").GetValue(att);
                Vector3 pos = (Vector3)t.GetField("position").GetValue(att);
                Part parent = (Part)t.GetField("potentialParent").GetValue(att);
                float d = Vector3.Distance(pos, kv.ReferenceTransform.position);
                bool ok = possible && d < GameSettings.EVA_CONSTRUCTION_RANGE; // stock's attachmentPossible
                // how far the part's attach point is from the rock's real surface (field distance, clamped to 2 voxels)
                Quaternion rot = (Quaternion)t.GetField("rotation").GetValue(att);
                Vector3 node = pos + rot * held.attRotation * held.srfAttachNode.position;
                Physics.Raycast(cam.ScreenPointToRay(Input.mousePosition), out RaycastHit ch, 10000, LayerUtil.DefaultEquivalent);
                Vector3 cursorHit = ch.point;
                double depth = m.Field.Evaluate(AsteroidCollision.D(rock.transform.InverseTransformPoint(node)));
                Check(ok && Math.Abs(depth) < 0.5, label + ", angle snap " + (snap ? "on" : "off") + ": attach possible " + possible + ", parent "
                    + (parent != null ? parent.partInfo.name : "none") + ", position " + S(d) + " m from the kerbal (range " + S(GameSettings.EVA_CONSTRUCTION_RANGE) + "), attach point "
                    + S(depth) + " m into the rock, " + S(Vector3.Distance(node, cursorHit)) + " m from the cursor's hit, normal bearing " + S(NormalBearing(rock, node, rot * Quaternion.Inverse(Quaternion.LookRotation(held.srfAttachNode.orientation, Vector3.up)) * Vector3.forward)) + " deg");
                ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-eva-" + label.Replace(' ', '-') + (snap ? "-snap" : "-free") + ".png");
                yield return null; yield return null;
            }
            GameSettings.VAB_USE_ANGLE_SNAP = userSnap;
            Destroy(held.gameObject);
            EVAConstructionModeController.Instance.ClosePanel();
            yield return new WaitForSecondsRealtime(1);
        }
    }
}
