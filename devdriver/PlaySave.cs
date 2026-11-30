using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// "play": makes a sandbox save to try the mod by hand, a craft with the drill and Jeb in it near a rock 1 km across, then leaves the
    /// game to the player. Runs once: the word is taken out of the file first.
    /// </summary>
    public sealed class PlaySave : DevTest
    {
        private const string Name = "volasteroids-play";
        private bool _done;
        protected override bool Complete => _done;

        protected override IEnumerator Run()
        {
            File.Delete(KSPUtil.ApplicationRootPath + "volasteroids-test.txt");
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Name, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g;
            HighLogic.SaveFolder = Name;
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(8);

            ProtoCrewMember jeb = HighLogic.CurrentGame.CrewRoster.Crew.FirstOrDefault(c => c.name.StartsWith("Jebediah")) ?? HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            jeb.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            CelestialBody home = FlightGlobals.GetHomeBody();
            var orbit = new Orbit(0, 0, home.Radius + 120000, 0, 0, 0, Planetarium.GetUniversalTime(), home);
            Guid me = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode("Rock Cutter", VesselType.Ship, orbit, 0, Craft(jeb))).vesselRef.id;
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Name, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Name, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(v => v.vesselID == me));
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null && !FlightGlobals.ActiveVessel.packed, 120, "flight");
            yield return new WaitForSecondsRealtime(3);

            // stock's shape at 10.6 times its size; the saved recipe keeps it so after this session
            ConfigNode n = GameDatabase.Instance.GetConfigNodes(ShapeRecipe.NodeName).First(c => c.GetValue("name") == "devKilometre").CreateCopy();
            n.name = ShapeRecipe.NodeName;
            n.SetValue("classes", "F");
            Recipes.All.Clear();
            Recipes.All.Add(ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n)));
            Vessel rock = SpawnAsteroid("Kilometre rock", UntrackedObjectClass.F, 31337, 1100);
            yield return Until(() => rock.loaded && rock.rootPart != null && rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() != null, 120, "the rock");
            var m = rock.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
            yield return Until(() => m.Shown || m.HasFailed, 300, "the rock's surface");
            Trace("play: rock " + (m.Shown ? "shown" : "FAILED " + m.Error) + ", recipe " + m.RecipeName + ", reaches " + S(m.Extent) + " m, voxel " + S(m.Field?.VoxelSize)
                + ", mass " + S(rock.rootPart.FindModuleImplementing<ModuleAsteroidInfo>()?.currentMassVal) + " t, centre " + S((rock.GetWorldPos3D() - FlightGlobals.ActiveVessel.GetWorldPos3D()).magnitude) + " m away");
            yield return new WaitForSecondsRealtime(3);
            GamePersistence.SaveGame("persistent", Name, SaveMode.OVERWRITE);
            GamePersistence.SaveGame("start", Name, SaveMode.OVERWRITE);
            Trace("play: saved as " + Name + " (persistent and start); the game is the player's now");
            _done = true;
            for (;;) yield return null;
        }

        // pod with Jeb, tank, battery and engine below it; the drill on the pod's top, cutting forward
        private static ConfigNode[] Craft(ProtoCrewMember jeb)
        {
            ConfigNode[] stack = PhysicsSpike.Stack("mk1pod_v2", "fuelTankSmall", "batteryBank", "liquidEngine3_v2");
            stack[0].AddValue("crew", jeb.name);
            Part pod = PartLoader.getPartInfoByName("mk1pod_v2").partPrefab, drill = PartLoader.getPartInfoByName("VADrill").partPrefab;
            Quaternion flip = Quaternion.AngleAxis(180, Vector3.right);
            ConfigNode d = ProtoVessel.CreatePartNode("VADrill", NewPartId());
            int me = stack.Length;
            d.SetValue("parent", 0, true);
            d.SetValue("position", KSPUtil.WriteVector(pod.FindAttachNode("top").position - flip * drill.FindAttachNode("top").position), true);
            d.SetValue("rotation", KSPUtil.WriteQuaternion(flip), true);
            PhysicsSpike.Link(d, "top", 0);
            PhysicsSpike.Link(stack[0], "top", me);
            return stack.Concat(new[] { d }).ToArray();
        }
    }
}
