using System;
using System.Collections;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    // A recipe using several operations renders, collides and digs: candidate R.
    public sealed partial class PhysicsSpike
    {
        private static ShapeNode ManyOps() => new ShapeNode(ShapeRecipe.NodeName).Add("name", "devManyOps").Add("classes", "F")
            .Add(new ShapeNode("OP").Add("type", "ellipsoid").Add("size", "1.1, 0.9, 1"))
            .Add(new ShapeNode("OP").Add("type", "capsule").Add("radius", "0.4").Add("length", "1").Add("offset", "0.6, 0, 0").Add("blend", "0.1"))
            .Add(new ShapeNode("OP").Add("type", "warp").Add("amplitude", "0.04").Add("wavelength", "0.5"))
            .Add(new ShapeNode("OP").Add("type", "noise").Add("kind", "cellular").Add("amplitude", "0.03").Add("wavelength", "0.3"))
            .Add(new ShapeNode("OP").Add("type", "caves").Add("wavelength", "0.4").Add("threshold", "0.55"))
            .Add(new ShapeNode("OP").Add("type", "tunnels").Add("count", "1").Add("radius", "4m"))
            .Add(new ShapeNode("OP").Add("type", "voids").Add("count", "2").Add("radius", "5m"))
            .Add(new ShapeNode("OP").Add("type", "crater").Add("count", "4").Add("radius", "0.1-0.2"));

        private IEnumerator ShapeOps()
        {
            Recipes.All.Clear();
            Recipes.All.Add(ShapeRecipe.Parse(ManyOps()));
            try
            {
                yield return Adopt(false);
                Check(_m.RecipeName == "devManyOps" && _m.Shown, "R recipe " + _m.RecipeName + " shown, reaches " + F(_m.Extent, "F0") + " m");
                // colliders are made only around craft: bring the craft to the mouth first
                // this recipe has gaps: Adopt's mouth can lie in one, so take the outermost rock along the line
                float r = (float)_m.Extent + 2;
                while (r > 0 && _m.Field.Evaluate(P(_outward * r)) <= 0) r -= 0.1f;
                _mouth = _outward * r;
                Place(_craft, _mouth + _outward * 10, -_outward, Vector3.zero, 5);
                yield return Steps(150);
                Same("R collider matches the field", _mouth, 20);
                double share = _m.Share;
                Vector3 deep = _mouth - _outward * 5;
                yield return DigBall(deep, 8);
                Check(_m.Share < share && !_m.HasFailed, "R dug: share " + G(share) + " -> " + G(_m.Share));
                yield return Steps(100);
                Same("R collider after the dig", _mouth, 20);
            }
            finally { Recipes.Reload(); }
        }
    }
}
