using System;
using System.Collections.Generic;

namespace VolumetricAsteroids.Core
{
    /// <summary>A recipe that can't be used. The message names the recipe and operation.</summary>
    public sealed class ShapeException : Exception
    {
        public ShapeException(string message) : base(message) { }
    }

    /// <summary>Named values and child nodes, so Core can read recipes without KSP's ConfigNode.</summary>
    public sealed class ShapeNode
    {
        public readonly string Name;
        public readonly List<KeyValuePair<string, string>> Values = new List<KeyValuePair<string, string>>();
        public readonly List<ShapeNode> Nodes = new List<ShapeNode>();

        public ShapeNode(string name) { Name = name; }

        public ShapeNode Add(string key, string value) { Values.Add(new KeyValuePair<string, string>(key, value)); return this; }
        public ShapeNode Add(ShapeNode child) { Nodes.Add(child); return this; }

        public string Get(string key)
        {
            foreach (var v in Values) if (v.Key == key) return v.Value;
            return null;
        }
    }
}
