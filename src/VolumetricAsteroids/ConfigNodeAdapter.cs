using VolumetricAsteroids.Core;

namespace VolumetricAsteroids
{
    /// <summary>Turns KSP's config nodes into Core's, so that recipes come from plain configs and ModuleManager.</summary>
    public static class ConfigNodeAdapter
    {
        public static ShapeNode ToShapeNode(ConfigNode node)
        {
            var result = new ShapeNode(node.name);
            foreach (ConfigNode.Value v in node.values) result.Add(v.name, v.value);
            foreach (ConfigNode n in node.nodes) result.Add(ToShapeNode(n));
            return result;
        }

        public static ConfigNode ToConfigNode(ShapeNode node)
        {
            var result = new ConfigNode(node.Name);
            foreach (var v in node.Values) result.AddValue(v.Key, v.Value);
            foreach (ShapeNode n in node.Nodes) result.AddNode(ToConfigNode(n));
            return result;
        }
    }
}
