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

namespace VolumetricAsteroids
{
    /// <summary>Planet shape recipes (VOLUMETRIC_PLANET_SHAPE) from all configs. Loaded once; a faulty one is logged and left out.</summary>
    public static class PlanetRecipes
    {
        private static List<PlanetRecipe> _all;

        public static List<PlanetRecipe> All => _all ?? (_all = Load());

        public static void Reload() { _all = null; }

        /// <summary>The recipe for a body, null for stock terrain; the first by name if several match (logged).</summary>
        public static PlanetRecipe For(string body)
        {
            List<PlanetRecipe> m = PlanetRecipe.For(All, body);
            if (m.Count > 1)
                Debug.LogWarning("[VolumetricAsteroids] several planet shapes for " + body + ": " + string.Join(", ", m.ConvertAll(r => r.Name).ToArray()) + "; using " + m[0].Name);
            return m.Count > 0 ? m[0] : null;
        }

        private static List<PlanetRecipe> Load()
        {
            var list = new List<PlanetRecipe>();
            foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes(PlanetRecipe.NodeName))
                try { list.Add(PlanetRecipe.Parse(ConfigNodeAdapter.ToShapeNode(n))); }
                catch (Exception e) { Debug.LogWarning("[VolumetricAsteroids] planet shape ignored: " + e.Message); }
            return list;
        }
    }
}
