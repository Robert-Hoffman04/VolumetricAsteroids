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
            // pushed in gently, slower than it cuts, as by a small engine
            while (Time.time - started < 70 && deepest < 8 && d != null)
            {
                foreach (Part p in d.parts) if (p.rb != null) p.rb.velocity = _rock.rb.velocity + WorldDir(-_outward) * 0.17f;
                yield return Steps(1);
                deepest = Mathf.Max(deepest, Vector3.Dot(_rock.transform.InverseTransformPoint(head.position) - _mouth, -_outward));
                if (drill.Cutting) seenCutting++;
            }
            Trace("  G cutter: " + drill.Digs + " digs, " + F(Time.time - started, "F0") + " s, status " + drill.status);
            Check(deepest > 6 && drill.Digs > 20 && _m.Share < share && !_m.HasFailed,
                "G craft cut its way " + F(deepest, "F1") + " m into the rock with " + drill.Digs + " digs; share " + G(share) + " -> " + G(_m.Share));
            yield return Steps(50);
            yield return Shot("drill-tunnel", d);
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
    }
}
