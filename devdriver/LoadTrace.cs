using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;

namespace VolumetricAsteroidsDev
{
    // Where the rock and the craft are, frame by frame, while a save loads. "frames" makes the saves and loads them;
    // "bare" loads them in a run without the mod's patch (remove it from deploy/, then deploy again).
    public sealed partial class PhysicsSpike
    {
        private string IdFile => KSPUtil.ApplicationRootPath + "saves/frames-ids.txt";

        private IEnumerator LoadFrames()
        {
            SaveAs("m4a");
            File.WriteAllText(IdFile, _craftId + "|" + _rockId);
            yield return Watched("m4a", "in the tunnel, hold on");
            ModuleVolumetricAsteroid.NoHold = true;
            yield return Watched("m4a", "in the tunnel, hold off");
            ModuleVolumetricAsteroid.NoHold = false;
            yield return Watched("m4out", "outside, hold on");
        }

        private void MakeOutside()
        {
            Place(_craft, _outward * (_mouth.magnitude + 30), Vector3.right, Vector3.zero);
        }

        private IEnumerator BareFrames()
        {
            string[] ids = File.ReadAllText(IdFile).Split('|');
            _craftId = new Guid(ids[0]); _rockId = new Guid(ids[1]);
            foreach (string s in new[] { "m4a", "m4out", "m4out" })
                yield return Watched(s, s == "m4a" ? "in the rock, no mod" : "outside, no mod");
        }

        // the packed body's centre from one stage of a step to the next, and who changes it
        private readonly Dictionary<string, int> _centres = new Dictionary<string, int>();
        private string _centre = "", Resets = "";
        private void Stage(string stage)
        {
            Vessel v = HighLogic.LoadedSceneIsFlight && FlightGlobals.fetch != null ? FlightGlobals.Vessels.Find(x => x != null && x.id == _rockId) : null;
            if (v == null || !v.packed || v.rootPart == null || v.rootPart.rb == null) { _centre = ""; return; }
            Rigidbody rb = v.rootPart.rb;
            var auto = typeof(Rigidbody).GetProperty("automaticCenterOfMass");
            _centre += " " + stage + " " + F(rb.centerOfMass.magnitude, "F2") + (auto == null ? "" : (bool)auto.GetValue(rb, null) ? "auto" : "set");
            if (stage == "early") { Physics.SyncTransforms(); _centre += " synced " + F(rb.centerOfMass.magnitude, "F2"); }
            _centre += " localCoM " + F(v.localCoM.magnitude, "F2");
            if (stage != "last") return;
            if (Resets.Length == 0 && rb.centerOfMass != v.rootPart.CoMOffset)
            {
                Rigidbody b = rb; Vector3 was = b.centerOfMass, at = b.transform.position;
                b.centerOfMass = v.rootPart.CoMOffset; Resets = "set " + F(b.centerOfMass.magnitude, "F2");
                Physics.SyncTransforms(); Resets += ", synced unmoved " + F(b.centerOfMass.magnitude, "F2");
                b.transform.position = at + Vector3.right; Resets += ", moved " + F(b.centerOfMass.magnitude, "F2");
                Physics.SyncTransforms(); Resets += ", synced " + F(b.centerOfMass.magnitude, "F2");
                b.transform.position = at; b.centerOfMass = was; Physics.SyncTransforms();
                Trace("NOTE centre reset probe: " + Resets);
            }
            var m = v.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            _centre += " | CoMOffset " + F(v.rootPart.CoMOffset.magnitude, "F2") + ", physicsMass " + F(v.rootPart.physicsMass, "F0") + ", started " + v.rootPart.started + ", loaded " + v.loaded
                + ", module " + (m == null ? "none" : (m.KeepCentreCalls == 0 ? "never called" : m.CentreSets == 0 ? "called" : m.CentreSets == m.KeepCentreCalls ? "sets always" : "set sometimes")) + ", kinematic " + rb.isKinematic
                + ", scale " + v.rootPart.transform.lossyScale.ToString("F2") + ", colliders " + v.rootPart.GetComponentsInChildren<Collider>().Count(c => c.attachedRigidbody == rb && c.enabled);
            _centres.TryGetValue(_centre, out int n); _centres[_centre] = n + 1; _centre = "";
        }
        private void Stage1() { Stage("early"); }
        private void Stage2() { Stage("afterPrecalc"); }
        private void Stage3() { Stage("last"); }
        private void Stages(bool on)
        {
            if (on)
            {
                TimingManager.FixedUpdateAdd(TimingManager.TimingStage.Early, Stage1);
                TimingManager.FixedUpdateAdd(TimingManager.TimingStage.Earlyish, Stage2);
                TimingManager.FixedUpdateAdd(TimingManager.TimingStage.BetterLateThanNever, Stage3);
                return;
            }
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.Early, Stage1);
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.Earlyish, Stage2);
            TimingManager.FixedUpdateRemove(TimingManager.TimingStage.BetterLateThanNever, Stage3);
            foreach (var c in _centres) Trace("NOTE centre, " + c.Value + " steps:" + c.Key);
            _centres.Clear();
        }

        private IEnumerator Watched(string name, string what)
        {
            Game g = GamePersistence.LoadGame(name, Save, true, false);
            int at = g.flightState.protoVessels.FindIndex(v => v.vesselID == _craftId);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            _col = null; _m = null; _field = null; _rock = null;
            Destroy(_view);
            ProtoVessel pc = g.flightState.protoVessels[at], pr = g.flightState.protoVessels.Find(v => v.vesselID == _rockId);
            double ut = g.flightState.universalTime;
            Vector3d saved = pc.orbitSnapShot.Load().getRelativePositionAtUT(ut) - pr.orbitSnapShot.Load().getRelativePositionAtUT(ut);
            Trace("NOTE frames " + what + ": saved orbits " + saved.magnitude.ToString("F4") + " m apart, at " + ut.ToString("F3") + ", epochs " + pc.orbitSnapShot.epoch.ToString("F3") + " " + pr.orbitSnapShot.epoch.ToString("F3"));
            FlightDriver.StartAndFocusVessel(g, at);
            yield return null;
            Coroutine watch = StartCoroutine(Spikes(name));
            Stages(true);
            string last = null; int both = 0, lines = 0, frame = 0;
            float until = Time.realtimeSinceStartup + 60;
            Vessel craft = null, rock = null;
            foreach (bool _ in Enumerable.Repeat(true, 20000))
            {
                for (int phase = 0; phase < 2; phase++)
                {
                    if (phase == 0) yield return new WaitForFixedUpdate(); else yield return null;
                    if (!HighLogic.LoadedSceneIsFlight || FlightGlobals.fetch == null) continue;
                    craft = FlightGlobals.Vessels.Find(v => v.id == _craftId); rock = FlightGlobals.Vessels.Find(v => v.id == _rockId);
                    if (craft == null || rock == null || craft.rootPart == null || rock.rootPart == null) continue;
                    frame++;
                    double now = Planetarium.GetUniversalTime();
                    Vector3d o = (craft.orbit.getRelativePositionAtUT(now) - rock.orbit.getRelativePositionAtUT(now)).xzy;
                    Vector3d root = craft.rootPart.transform.position - rock.rootPart.transform.position, com = craft.CoMD - rock.CoMD;
                    Rigidbody cr = craft.rootPart.rb, rr = rock.rootPart.rb;
                    var mod = rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
                    string flags = "packed " + craft.packed + " " + rock.packed + ", started " + craft.rootPart.started + " " + rock.rootPart.started + ", kinematic " + (cr == null ? "none" : "" + cr.isKinematic) + " " + (rr == null ? "none" : "" + rr.isKinematic)
                        + ", ours " + (mod != null && mod.Collision != null && mod.Collision.Active);
                    string key = flags + F(root.magnitude, "F2") + F(o.magnitude, "F2");
                    if (key != last && lines++ < 60)
                        Trace("NOTE f" + frame + (phase == 0 ? "p" : "u") + " ut+" + F(now - ut, "F3") + ": orbits " + F(o.magnitude) + ", CoM " + F(com.magnitude) + ", root " + F(root.magnitude)
                            + "; off its orbit: craft " + Off(craft, now) + ", rock " + Off(rock, now) + "; vessel-root " + F((craft.vesselTransform.position - craft.rootPart.transform.position).magnitude) + " " + F((rock.vesselTransform.position - rock.rootPart.transform.position).magnitude)
                            + "; rock local CoM " + F(rock.localCoM.magnitude) + " craft " + F(craft.localCoM.magnitude) + "; origin " + FloatingOrigin.Offset.magnitude.ToString("F3") + "; modes " + craft.orbitDriver.updateMode + " " + rock.orbitDriver.updateMode + "; " + flags);
                    last = key;
                    if (!craft.packed && !rock.packed && ++both > 200) goto done;
                }
                if (Time.realtimeSinceStartup > until) break;
            }
            done:
            Stages(false);
            StopCoroutine(watch);
            Data("frame times, " + what, "worst: " + string.Join(" ", _spikes.OrderByDescending(x => x.Value).Take(5).Select(x => F(x.Value, "F0") + " ms at " + F(x.Key, "F2") + " s").ToArray()) + "; " + _spikes.Count + " frames");
            if (craft == null || rock == null) { Trace("NOTE frames " + what + ": vessels missing"); yield break; }
            Trace("NOTE frames " + what + " END: root " + F((craft.rootPart.transform.position - rock.rootPart.transform.position).magnitude) + " m, " + craft.parts.Count + " parts, local " + rock.rootPart.transform.InverseTransformPoint(craft.rootPart.transform.position).ToString("F3"));
            foreach (Vessel v in FlightGlobals.VesselsLoaded) Ranges(v);
        }

        private static string Off(Vessel v, double now)
        {
            Vector3d p = v.mainBody.position + v.orbit.getRelativePositionAtUT(now).xzy;
            return F((v.CoMD - p).magnitude);
        }
    }
}
