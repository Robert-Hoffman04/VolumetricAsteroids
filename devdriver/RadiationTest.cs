using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Candidate Z: with Kerbalism, a crewed pod outside a dug rock, then in its chamber: habitat radiation (Kerbalism's
    // API.HabitatRadiation) falls inside, and comes back with the switch off. Words "spike Z none".
    public sealed partial class PhysicsSpike
    {
        private static double Habitat(Vessel v)
        {
            Type api = AssemblyLoader.loadedAssemblies.Select(a => a.assembly.GetType("KERBALISM.API")).FirstOrDefault(t => t != null);
            MethodInfo m = api?.GetMethod("HabitatRadiation", new[] { typeof(Vessel) });
            return m == null ? double.NaN : (double)m.Invoke(null, new object[] { v });
        }

        private IEnumerator RadiationShield()
        {
            Trace("=== rock shielding ===");
            if (!Check(RockShielding.Patched, "Kerbalism found and Radiation.Compute patched; active " + RockShielding.Active)) yield break;
            _keepModule = true;
            yield return SpawnRock(UntrackedObjectClass.F, Seed, 120);
            var m = _rock.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => m.HasFailed || m.Collision != null && m.Collision.Active, 60, "the module to take over");
            _col = m.Collision;
            Locate(m.Field.Shape, 10, 80);
            _parking = _outward * (_mouth.magnitude + 60);
            Func<Vector3, Double3> d = AsteroidCollision.D;
            Vector3 o = new Vector3(5, 0, 0);
            bool asked = m.DigCapsule(d(_chamber - o), d(_chamber + o), 5) & m.DigCapsule(d(_chamber), d(_chamber + _outward * 32), 4);
            yield return Until(() => m.Surface.Digs >= 2, 60, "the digs");
            Check(asked && m.Field.Evaluate(d(_chamber)) < 0, "digs accepted and the chamber is open; field at the mouth -3 m " + F(m.Field.Evaluate(d(_mouth - _outward * 3)), "F2") + ", mouth " + _mouth.ToString("F1"));
            _field = m.Field;
            StillRock();
            Park(_impactor, 40);
            ProtoCrewMember k = HighLogic.CurrentGame.CrewRoster.GetNextAvailableKerbal();
            k.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            ConfigNode[] parts = Stack("mk1pod_v2");
            parts[0].AddValue("crew", k.name);
            Vessel pod = null;
            yield return Spawn("crew pod", VesselType.Ship, -60, parts, v => pod = v);
            Check(pod.GetCrewCount() == 1, "pod has its kerbal " + k.name);
            Place(pod, _mouth + _outward * 30, -_outward, Vector3.zero, 5); // outside, in front of the open mouth
            yield return Steps(400);
            double outside = Habitat(pod), fOut = RockShielding.Exposure.TryGetValue(pod.id, out double a) ? a : 1;
            yield return Shot("radiation-outside", pod);
            Place(pod, _chamber + new Vector3(-3, 0, 0), Vector3.right, Vector3.zero);
            yield return Steps(400);
            double inside = Habitat(pod), fIn = RockShielding.Exposure.TryGetValue(pod.id, out double b) ? b : 1;
            yield return Shot("radiation-inside", pod);
            Trace("NOTE radiation: outside " + F(outside * 3600, "G4") + " rad/h (exposure " + F(fOut, "F3") + "), in the chamber " + F(inside * 3600, "G4") + " rad/h (exposure " + F(fIn, "F3") + ")");
            Check(fOut > 0.5 && fIn < fOut && inside < outside, "habitat radiation lower in the chamber");
            Settings.RockShielding = false;
            yield return Steps(400);
            double off = Habitat(pod);
            Settings.RockShielding = true;
            Trace("NOTE radiation with the switch off, in the chamber: " + F(off * 3600, "G4") + " rad/h");
            Check(off > inside, "switch off: no rock shielding");
            pod.Die();
            _col = null; _keepModule = false;
        }
    }
}
