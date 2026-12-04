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
    // Candidate P: cost of rock shielding with one craft of 20 crewed pods in a dug shaft, slid in from outside through
    // the open mouth. Words "spike P none".
    public sealed partial class PhysicsSpike
    {
        private IEnumerator RadiationCost()
        {
            Trace("=== rock shielding cost ===");
            if (!Check(RockShielding.Patched, "Kerbalism found and Radiation.Compute patched; active " + RockShielding.Active)) yield break;
            _keepModule = true;
            yield return SpawnRock(UntrackedObjectClass.F, Seed, 120);
            var m = _rock.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => m.HasFailed || m.Collision != null && m.Collision.Active, 60, "the module to take over");
            _col = m.Collision;
            Locate(m.Field.Shape, 10, 80);
            _parking = _outward * (_mouth.magnitude + 60);
            Func<Vector3, Double3> d = AsteroidCollision.D;
            // one craft: 20 mk1 pods stacked, each with a kerbal, spawned outside and slid nose first down a long dug shaft
            var names = Enumerable.Repeat("mk1pod_v2", 20).ToArray();
            ConfigNode[] parts = Stack(names);
            var crew = new List<string>();
            foreach (ConfigNode n in parts)
            {
                ProtoCrewMember k = HighLogic.CurrentGame.CrewRoster.GetNextOrNewKerbal(ProtoCrewMember.KerbalType.Crew);
                k.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
                n.AddValue("crew", k.name); crew.Add(k.name);
            }
            float len = -KSPUtil.ParseVector3(parts[19].GetValue("position")).y + 1.5f;
            Vector3 deep = _mouth - _outward * (len + 3);
            bool asked = m.DigCapsule(d(deep), d(_mouth + _outward * 6), 4);
            yield return Until(() => m.Surface.Digs >= 1, 60, "the dig");
            _field = m.Field;
            double beyond = m.Field.Evaluate(d(deep - _outward * 8));
            Trace("NOTE craft length " + F(len, "F1") + " m, mouth at " + F(_mouth.magnitude, "F1") + " m from the centre, shaft bottom " + F((deep - _outward * 4).magnitude, "F1") + " m from it; field 4 m past the bottom " + F(beyond, "F2"));
            Check(asked && m.Field.Evaluate(d(deep)) < 0 && beyond > 0, "shaft dug, closed at the bottom");
            StillRock();
            Park(_impactor, 40);
            Vessel ship = null;
            yield return Spawn("crew stack", VesselType.Ship, -80, parts, v => ship = v);
            Check(ship.parts.Count == 20 && ship.GetCrewCount() == 20, "one craft with " + ship.parts.Count + " parts and " + ship.GetCrewCount() + " kerbals");
            Vector3 top = _mouth + _outward * 30;
            Check(m.Field.Evaluate(d(top)) < -0.5, "starts outside the rock, field " + F(m.Field.Evaluate(d(top)), "F2"));
            for (float s = 0; s <= (top - deep).magnitude; s += 1f) { Place(ship, top - _outward * s, -_outward, Vector3.zero, 0.15); yield return Steps(1); }
            Place(ship, deep, -_outward, Vector3.zero, 0.15);
            yield return Steps(100);
            float tail = Vector3.Dot(_rock.transform.InverseTransformPoint(ship.parts[19].transform.position) - _mouth, _outward);
            Check(ship.loaded && (ship.rootPart.transform.position - World(deep)).magnitude < 2 && tail < -0.5f, "the whole craft is in the shaft, last pod " + F(-tail, "F1") + " m below the mouth");
            yield return Draw(60);
            yield return Shot("stack-inside", ship, 8);
            yield return Shot("stack-mouth", ship, 30);
            // the scenario's update, timed: collect rocks, then measure every crewed vessel
            var rocks = new List<ModuleVolumetricAsteroid>();
            var whole = new List<double>(); var per = new List<double>(); var gc = new List<long>();
            for (int n = 0; n < 15; n++)
            {
                long mem = GC.GetTotalMemory(false);
                var sw = Stopwatch.StartNew();
                rocks.Clear();
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                    foreach (Part p in v.parts) { var r = p.FindModuleImplementing<ModuleVolumetricAsteroid>(); if (r != null && r.Field != null && !r.HasFailed) rocks.Add(r); }
                foreach (Vessel v in FlightGlobals.VesselsLoaded)
                {
                    if (v.GetCrewCount() == 0) continue;
                    long t0 = sw.ElapsedTicks;
                    double f = RockShielding.Measure(v, rocks);
                    per.Add((sw.ElapsedTicks - t0) * 1000.0 / Stopwatch.Frequency);
                    if (f < 1) RockShielding.Exposure[v.id] = f;
                }
                whole.Add(sw.ElapsedTicks * 1000.0 / Stopwatch.Frequency);
                long after = GC.GetTotalMemory(false);
                if (after >= mem) gc.Add(after - mem);
                yield return null;
            }
            Func<List<double>, string> st = l => "min " + F(l.Min(), "F3") + " mean " + F(l.Average(), "F3") + " max " + F(l.Max(), "F3") + " ms";
            int rays = Settings.RockShieldingRays;
            Trace("NOTE cost per update (1 craft, 20 crewed parts, " + rocks.Count + " rock, " + rays + " rays): " + st(whole));
            
            Trace("NOTE per crewed part: " + F(whole.Average() / 20, "F3") + " ms; Measure() alone " + st(per));
            Trace("NOTE per crewed part per ray: " + F(whole.Average() / (20.0 * rays) * 1000, "F2") + " us");
            Trace("NOTE GC per update: " + (gc.Count == 0 ? "n/a" : "mean " + F(gc.Average() / 1024, "F1") + " KB over " + gc.Count + " samples"));
            double all = RockShielding.Exposure.TryGetValue(ship.id, out double ex) ? ex : 1;
            Trace("NOTE craft exposure " + F(all, "F3"));
            // each pod alone: its own share, from the same rays (the craft's figure is their mean, floored)
            var keep = new List<ProtoCrewMember>[20];
            for (int i = 0; i < 20; i++) { keep[i] = ship.parts[i].protoModuleCrew; }
            int shielded = 0;
            foreach (bool withParts in new[] { true, false })
            {
                Settings.RockShieldingParts = withParts;
                var each = new List<string>();
                for (int i = 0; i < 20; i++)
                {
                    for (int j = 0; j < 20; j++) ship.parts[j].protoModuleCrew = j == i ? keep[j] : new List<ProtoCrewMember>();
                    double e = RockShielding.Measure(ship, rocks);
                    if (withParts && e < 0.5) shielded++;
                    each.Add(F(e, "F3"));
                }
                for (int j = 0; j < 20; j++) ship.parts[j].protoModuleCrew = keep[j];
                Trace("NOTE parts counting " + (withParts ? "on " : "off") + ": craft " + F(RockShielding.Measure(ship, rocks), "F3") + "; per crewed part (root deepest): " + string.Join(" ", each.ToArray()));
            }
            Settings.RockShieldingParts = true;
            Check(all < 0.5 && shielded == 20, "craft shielded, " + shielded + " of 20 crewed parts under 0.5");
            // frame time, same scene, switch on then off; updates every 0.5 s so each window holds about 12 of them
            double interval = Settings.RockShieldingInterval;
            Settings.RockShieldingInterval = 0.5;
            foreach (bool on in new[] { true, false, true })
            {
                Settings.RockShielding = on;
                yield return null;
                var dt = new List<double>();
                float until = Time.realtimeSinceStartup + 6;
                while (Time.realtimeSinceStartup < until) { yield return null; dt.Add(Time.unscaledDeltaTime * 1000.0); }
                dt.Sort();
                Trace("NOTE frame time shielding " + (on ? "on " : "off") + ": " + dt.Count + " frames, mean " + F(dt.Average(), "F2") + " median " + F(dt[dt.Count / 2], "F2") + " p95 " + F(dt[dt.Count * 95 / 100], "F2") + " max " + F(dt.Last(), "F2") + " ms");
            }
            Settings.RockShielding = true;
            Settings.RockShieldingInterval = interval;
            ship.Die();
            _col = null; _keepModule = false;
        }
    }
}
