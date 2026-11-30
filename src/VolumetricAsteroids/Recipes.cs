using System;
using System.Collections.Generic;
using UnityEngine;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>Shape recipes from all configs. Loaded once; a faulty one is logged and left out.</summary>
    public static class Recipes
    {
        private static List<ShapeRecipe> _all;

        public static List<ShapeRecipe> All => _all ?? (_all = Load());

        /// <summary>Reads the configs again at the next use.</summary>
        public static void Reload() { _all = null; }

        private static List<ShapeRecipe> Load()
        {
            var list = new List<ShapeRecipe>();
            foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes(ShapeRecipe.NodeName))
                try { list.Add(ShapeRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n))); }
                catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] recipe ignored: " + e.Message); }
            return list;
        }
    }
}
