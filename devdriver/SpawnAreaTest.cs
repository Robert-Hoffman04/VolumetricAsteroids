using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // Recipes chosen by where a rock appeared, the spawn group that made it or the body it orbited then: candidate Y.
    public sealed partial class PhysicsSpike
    {
        private const string TestGroup = "VolAst Test Belt";

        private static ShapeNode AreaRecipe(string name, string key, string value, ShapeNode op) =>
            new ShapeNode(ShapeRecipe.NodeName).Add("name", name).Add(key, value).Add(op);

        private IEnumerator SpawnAreas()
        {
            string home = FlightGlobals.GetHomeBody().bodyName;
            Recipes.All.Clear();
            // the group's recipe also fits the home body's rocks: its weight makes it the one taken for the group's rock
            Recipes.All.Add(ShapeRecipe.Parse(AreaRecipe("devAreaHome", "bodies", home, new ShapeNode("OP").Add("type", "sphere"))));
            Recipes.All.Add(ShapeRecipe.Parse(AreaRecipe("devAreaGroup", "groups", TestGroup, new ShapeNode("OP").Add("type", "ellipsoid").Add("size", "1.6, 0.6, 0.6")).Add("weight", "1000000")));
            Recipes.All.Add(ShapeRecipe.Parse(AreaRecipe("devAreaDres", "bodies", "Dres", new ShapeNode("OP").Add("type", "capsule").Add("radius", "0.5").Add("length", "1.4"))));
            var rocks = new List<Vessel>();
            try
            {
                // as stock's spawner makes them: no group, the body is the one orbited
                rocks.Add(SpawnAsteroid("area stock", UntrackedObjectClass.B, 41001, 250));
                // as Kopernicus makes a group's rocks (DiscoverableObjects.SpawnAsteroid sets launchedFrom = "AST-" + the group's name)
                rocks.Add(SpawnAsteroid("area group", UntrackedObjectClass.B, 41002, 550, 1, n => n.SetValue("launchedFrom", "AST-" + TestGroup, true)));
                // a rock that appeared at Dres and has since come here: the body it was saved with counts
                rocks.Add(SpawnAsteroid("area drifted", UntrackedObjectClass.B, 41003, 850, 1, n => n.AddNode("VESSELMODULES").AddNode(nameof(AsteroidSpawn)).AddValue("spawnBody", "Dres")));
                string[] want = { "devAreaHome", "devAreaGroup", "devAreaDres" };
                for (int i = 0; i < rocks.Count; i++)
                {
                    Vessel v = rocks[i];
                    v.vesselRanges.orbit.load = 20000; v.vesselRanges.orbit.unload = 22000;
                    yield return Until(() => v.loaded && v.rootPart != null && v.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() != null, 60, v.vesselName);
                    var m = v.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
                    yield return Until(() => m.Shown || m.HasFailed, 120, v.vesselName + " surface");
                    Check(m.Shown && m.RecipeName == want[i], "Y " + v.vesselName + ": group " + (AsteroidSpawn.GroupOf(v) ?? "none") + ", body " + AsteroidSpawn.BodyOf(v)
                        + ", orbiting " + v.orbit.referenceBody.bodyName + " -> recipe " + m.RecipeName + " (want " + want[i] + "), reaches " + F(m.Extent, "F1") + " m " + m.Error);
                }
                // the body is saved with the vessel
                ConfigNode game = new ConfigNode();
                HighLogic.CurrentGame.Updated().Save(game);
                foreach (Vessel v in rocks)
                {
                    ConfigNode vn = (game.GetNode("GAME") ?? game).GetNode("FLIGHTSTATE")?.GetNodes("VESSEL").FirstOrDefault(x => x.GetValue("pid") == v.id.ToString("N") || x.GetValue("name") == v.vesselName);
                    string saved = vn?.GetNode("VESSELMODULES")?.GetNode(nameof(AsteroidSpawn))?.GetValue("spawnBody");
                    Check(saved == AsteroidSpawn.BodyOf(v), "Y " + v.vesselName + " saves spawnBody = " + (saved ?? "nothing") + ", launchedFrom = " + vn?.GetValue("launchedFrom"));
                }
            }
            finally
            {
                Recipes.Reload();
                foreach (Vessel v in rocks) if (v != null) v.Die();
            }
            yield return new WaitForSecondsRealtime(1);
        }
    }
}
