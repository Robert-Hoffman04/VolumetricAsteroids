using System;
using System.Collections;
using System.Diagnostics;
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
            Check(far != null && far.DiscoveryInfo.Level == DiscoveryLevels.Presence && far.vesselName.EndsWith("(Class L)") && AsteroidSpawn.ClassOf(far) == "L"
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
    }
}
