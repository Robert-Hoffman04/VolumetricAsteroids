using System;
using System.Collections;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Mass, ore and balance of a dug rock: candidate M.
    public sealed partial class PhysicsSpike
    {
        private ModuleAsteroidInfo Info => _rock.FindModuleImplementing<ModuleAsteroidInfo>();
        private static bool Near(double a, double b, double rel) => Math.Abs(a - b) <= rel * Math.Abs(b);
        private static string G(double d) => d.ToString("G9", System.Globalization.CultureInfo.InvariantCulture);

        private IEnumerator DigBall(Vector3 at, double r)
        {
            int n = _m.Surface.Digs;
            if (!_m.DigSphere(P(at), r)) throw new Exception("the dig was refused");
            yield return Dug(n, 1);
            yield return Steps(5);
        }

        private IEnumerator MassTest()
        {
            yield return Adopt(false);
            _rockId = _ast.id; _craftId = _homeCraft = _craft.id; _observerId = _observer.id;
            ModuleAsteroidInfo info = Info;
            double mass0 = info.currentMassVal, limit0 = info.massThresholdVal, v0 = _m.Volume.Original.V;
            var pa = _rock.GetComponentInChildren<PAsteroid>();
            // a craft is near, so the centre may still be on its way
            for (int i = 0; i < 40 && !_m.CentreSettled; i++) yield return Steps(50);
            Check(_m.Share == 1 && (_rock.CoMOffset - _m.CentreGoal).magnitude < 1e-3f && Near(mass0, pa.volume * _rock.FindModuleImplementing<ModuleAsteroid>().density, 1e-5),
                "M undug: mass " + G(mass0) + " limit " + G(limit0) + " volume " + F(v0) + ", stock's " + F(pa.volume) + ", recipe " + _m.RecipeName);

            // a ball deep inside
            Vector3 deep = -_outward * 12;
            double want = 1 - 4.0 / 3 * Math.PI * 1000 / v0;
            yield return DigBall(deep, 10);
            Check(Near(1 - _m.Share, 1 - want, 0.01) && Near(info.currentMassVal, mass0 * _m.Share, 1e-9) && Near(info.massThresholdVal, limit0 * _m.Share, 1e-9) && Near(_rock.mass, info.currentMassVal, 1e-5),
                "M ball of 10 m: share " + G(_m.Share) + " expected " + G(want) + ", mass " + G(info.currentMassVal) + " limit " + G(info.massThresholdVal) + " part " + G(_rock.mass));
            yield return Cave();

            // partly mined, with a stock drill
            double undug = -1, dug = -1;
            yield return Guarded(Drill(x => undug = x), "drill");
            double ore = info.currentMassVal - info.massThresholdVal;
            Check(Math.Abs(ore) < 1e-9 * mass0, "M drill stopped at the limit with " + G(ore) + " t left");
            double refill = undug, part = _m.Share;
            info.currentMassVal = info.massThresholdVal + refill;
            float ratio = (float)(info.massThresholdVal / info.currentMassVal);
            yield return DigBall(deep + Vector3.up * 14, 8);
            double k = _m.Share / part;
            Check(k < 0.999 && Near(info.currentMassVal - info.massThresholdVal, refill * k, 1e-7) && Near(info.massThresholdVal / info.currentMassVal, ratio, 1e-6), "M partly mined rock dug: ore " + G(refill) + " -> " + G(info.currentMassVal - info.massThresholdVal) + " t, factor " + G(k));
            yield return Guarded(Drill(x => dug = x), "drill again");
            Check(Near(dug, undug * k, 2e-3), "M same drill: " + G(undug) + " t before the dig, " + G(dug) + " t after, expected " + G(undug * k));

            // the centre moves, with a craft inside and the drill still attached
            Place(_craft, _chamber, Vector3.right, Vector3.zero);
            yield return Until(() => _m.CentreSettled, 60, "the centre");
            StillRock();
            Place(_craft, _chamber, Vector3.right, Vector3.zero);
            yield return Steps(10);
            Vector3 com = _rock.CoMOffset, at = InRock(_craft);
            Part held = _rock.vessel.parts.FirstOrDefault(p => p != _rock);
            Vector3 heldAt = held == null ? Vector3.zero : _rock.transform.InverseTransformPoint(held.transform.position);
            yield return DigBall(deep - Vector3.up * 8, 12);
            float kick = 0, spin = 0, heldMoved = 0;
            Vector3 v = _rock.rb.GetPointVelocity(_rock.transform.position), cv = _craft.rootPart.rb.velocity;
            Vector3 v1 = v, rel0 = v - cv;
            float t = Time.realtimeSinceStartup;
            while (!_m.CentreSettled && Time.realtimeSinceStartup - t < 40)
            {
                yield return new WaitForFixedUpdate();
                Vector3 rel = _rock.rb.GetPointVelocity(_rock.transform.position) - _craft.rootPart.rb.velocity;
                kick = Math.Max(kick, (rel - rel0).magnitude); rel0 = rel;
                spin = Math.Max(spin, _rock.rb.angularVelocity.magnitude);
                if (held != null) heldMoved = Math.Max(heldMoved, (_rock.transform.InverseTransformPoint(held.transform.position) - heldAt).magnitude);
            }
            float dt = Time.realtimeSinceStartup - t;
            Check(_m.CentreSettled && (_rock.CoMOffset - com).magnitude > 0.05f && (_rock.rb.centerOfMass - _rock.CoMOffset).magnitude < 1e-3f,
                "M centre went from " + com.ToString("F3") + " to " + _rock.CoMOffset.ToString("F3") + " in " + F(dt, "F1") + " s, body " + _rock.rb.centerOfMass.ToString("F3"));
            float moved = (InRock(_craft) - at).magnitude;
            Check(kick < 0.01f && moved < 0.05f + 0.005f * dt && heldMoved < 0.02f, "M no kick: largest change of relative speed in a step " + G(kick) + " m/s, craft inside moved " + G(moved) + " m, attached part " + G(heldMoved) + " m (" + (held == null ? "none" : held.partInfo.name) + "), spin " + G(spin));

            // saves
            yield return Settled();
            Vector3 c0 = _rock.CoMOffset;
            double m0 = info.currentMassVal, l0 = info.massThresholdVal, s0 = _m.Share;
            SaveAs("m5a");
            for (int i = 0; i < 2; i++)
            {
                yield return LoadBack("m5a");
                yield return Settled();
                info = Info;
                Check(Near(info.currentMassVal, m0, 1e-9) && Near(info.massThresholdVal, l0, 1e-9) && Near(_m.Share, s0, 1e-12) && (_rock.CoMOffset - c0).magnitude < 1e-3f && (_rock.rb.centerOfMass - c0).magnitude < 1e-3f,
                    "M load " + (i + 1) + ": mass " + G(m0) + " -> " + G(info.currentMassVal) + ", limit " + G(l0) + " -> " + G(info.massThresholdVal) + ", share " + G(s0) + " -> " + G(_m.Share) + ", centre " + c0.ToString("F4") + " -> " + _rock.CoMOffset.ToString("F4"));
                SaveAs("m5a");
            }

            // everything
            yield return DigBall(Vector3.zero, _m.Extent + 20);
            yield return Steps(20);
            Check(!_m.HasFailed && _m.Share >= VolumetricAsteroids.Core.RockMass.Least && _m.Share < 0.005 && info.massThresholdVal > 0 && info.currentMassVal >= info.massThresholdVal && _rock.mass > 0 && !float.IsNaN(_rock.rb.centerOfMass.x),
                "M all dug: share " + G(_m.Share) + ", mass " + G(info.currentMassVal) + " limit " + G(info.massThresholdVal) + " part " + G(_rock.mass));
        }

        // The stock drill module on a ship joined to the rock, until it has all it may take; a tonne is left for it the first time.
        private Part _drill;
        private IEnumerator Drill(Action<double> got)
        {
            ModuleAsteroidInfo info = Info;
            if (_drill == null)
            {
                Vessel ship = null, tool = null;
                yield return Spawn("ore tank", VesselType.Probe, -60, Stack("LargeTank", "batteryBankLarge"), x => ship = x);
                yield return Spawn("drill", VesselType.Probe, -80, Stack("RadialDrill"), x => tool = x);
                Vector3 up = _outward * (_mouth.magnitude + 10);
                Place(ship, up, _outward, Vector3.zero);
                Place(tool, up + Vector3.Cross(_outward, Vector3.up).normalized * 9, _outward, Vector3.zero);
                yield return Steps(2);
                _drill = tool.rootPart;
                _drill.Couple(ship.rootPart);
                ship.rootPart.Couple(_rock);
                yield return Steps(20);
                Check(_drill.vessel == _rock.vessel && _rock.vessel.parts.Count == 4, "M drill ship is on the rock");
                info.currentMassVal = info.massThresholdVal + 1;
            }
            var d = _drill.FindModuleImplementing<ModuleAsteroidDrill>();
            PartResource tank = _rock.vessel.parts.SelectMany(p => p.Resources).First(r => r.resourceName == "Ore");
            tank.amount = 0;
            d.DirectAttach = false; d.GeneratesHeat = false; d.ImpactRange = 60; d.PowerConsumption = 0.01f; d.Efficiency = 20;
            Transform hit = _drill.FindModelTransform(d.ImpactTransform);
            Vector3 down = (_rock.transform.position - hit.position).normalized;
            hit.rotation = Quaternion.LookRotation(down);
            float ab = _rock.FindModuleImplementing<ModuleAsteroidResource>().abundance;
            double before = info.currentMassVal;
            d.UseSpecialistBonus = false;
            var group = _drill.FindModuleImplementing<ModuleAnimationGroup>();
            if (group != null && !group.isDeployed) { group.DeployModule(); yield return Until(() => group.isDeployed, 20, "the drill to deploy"); yield return new WaitForSecondsRealtime(4); }
            hit.rotation = Quaternion.LookRotation((_rock.transform.position - hit.position).normalized);
            Data("drill", Physics.Raycast(hit.position, hit.forward, out RaycastHit h, 60) ? "aims at " + h.collider.name + " of " + h.collider.gameObject.GetComponentInParent<Part>() : "aims at nothing");
            d.EnableModule();
            d.StartResourceConverter();
            float t = Time.realtimeSinceStartup;
            while (info.currentMassVal - info.massThresholdVal > 1e-9 && Time.realtimeSinceStartup - t < 25)
            {
                hit.rotation = Quaternion.LookRotation((_rock.transform.position - hit.position).normalized);
                yield return new WaitForFixedUpdate();
            }
            string status = d.status + ", active " + d.IsActivated;
            yield return Steps(20);
            d.StopResourceConverter();
            double ore = tank.amount * tank.info.density;
            Data("drill", "abundance " + G(ab) + ", took " + G(ore) + " t, rock lost " + G(before - info.currentMassVal) + " t, status " + status + " in " + F(Time.realtimeSinceStartup - t, "F1") + " s");
            Check(ore > 0.1, "M stock drill obtained " + G(ore) + " t");
            got(ore);
        }
    }
}
