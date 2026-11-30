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
            foreach (string s in new[] { "m4a", "m4out" })
                yield return Watched(s, s == "m4a" ? "in the rock, no mod" : "outside, no mod");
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
