using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>A PQS's mod stack as it runs it, and which of its mods change heights or vertex colour / texture coordinates.</summary>
    public static class PlanetStack
    {
        private static readonly FieldInfo ModsField = typeof(PQS).GetField("mods", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo CountField = typeof(PQS).GetField("modCount", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>The mods in the order PQS runs them: its own list once set up, else what its SetupMods would make (enabled,
        /// active, not expansion-disabled, by order).</summary>
        public static PQSMod[] Mods(PQS pqs)
        {
            var mods = ModsField.GetValue(pqs) as PQSMod[];
            if (mods != null)
            {
                int n = (int)CountField.GetValue(pqs);
                var r = new PQSMod[n];
                Array.Copy(mods, r, n);
                return r;
            }
            return pqs.GetComponentsInChildren<PQSMod>(true).Where(m => Owner(m) == pqs && m.modEnabled && m.gameObject.activeSelf && !ExpansionDisabled(m))
                .OrderBy(m => m.order).ToArray();
        }

        private static readonly FieldInfo ExpansionField = typeof(PQSMod).GetField("modExpansionDisabled", BindingFlags.NonPublic | BindingFlags.Instance);
        private static bool ExpansionDisabled(PQSMod m) => ExpansionField != null && (bool)ExpansionField.GetValue(m);

        private static PQS Owner(PQSMod m)
        {
            for (Transform t = m.transform; t != null; t = t.parent) { PQS p = t.GetComponent<PQS>(); if (p != null) return p; }
            return null;
        }

        private static bool Overrides(Type t, string method)
        {
            MethodInfo m = t.GetMethod(method, BindingFlags.Public | BindingFlags.Instance, null, new[] { typeof(PQS.VertexBuildData) }, null);
            return m != null && m.DeclaringType != typeof(PQSMod);
        }

        /// <summary>Whether a mod type can change a vertex's height.</summary>
        public static bool Height(Type t) => Overrides(t, "OnVertexBuildHeight");
        /// <summary>Whether a mod type can change a vertex's colour or texture coordinates.</summary>
        public static bool Paint(Type t) => Overrides(t, "OnVertexBuild");

        /// <summary>Per body: its height mods and paint mods in run order, as "Type" lines; and a table of types over all bodies.</summary>
        public static string Inventory(IEnumerable<CelestialBody> bodies, out Dictionary<string, Dictionary<string, int>> heightCounts, out Dictionary<string, Dictionary<string, int>> paintCounts)
        {
            heightCounts = new Dictionary<string, Dictionary<string, int>>();
            paintCounts = new Dictionary<string, Dictionary<string, int>>();
            var s = new System.Text.StringBuilder();
            foreach (CelestialBody b in bodies)
            {
                PQSMod[] mods = Mods(b.pqsController);
                var h = mods.Where(m => Height(m.GetType())).ToList();
                var p = mods.Where(m => Paint(m.GetType())).ToList();
                s.Append("[VolumetricAsteroids] planet mods ").Append(b.bodyName).Append(": height [")
                    .Append(string.Join(", ", h.Select(m => m.GetType().Name + "@" + m.order).ToArray())).Append("] paint [")
                    .Append(string.Join(", ", p.Select(m => m.GetType().Name + "@" + m.order).ToArray())).Append("]\n");
                foreach (var m in h) Count(heightCounts, m.GetType().Name, b.bodyName);
                foreach (var m in p) Count(paintCounts, m.GetType().Name, b.bodyName);
            }
            foreach (var (title, table) in new[] { ("height", heightCounts), ("paint", paintCounts) })
                foreach (var kv in table.OrderByDescending(kv => kv.Value.Count))
                    s.Append("[VolumetricAsteroids] planet mod type ").Append(title).Append(' ').Append(kv.Key).Append(": ").Append(kv.Value.Count).Append(" bodies (")
                        .Append(string.Join(", ", kv.Value.Select(x => x.Key + (x.Value > 1 ? "x" + x.Value : "")).ToArray())).Append(")\n");
            return s.ToString();
        }

        private static void Count(Dictionary<string, Dictionary<string, int>> t, string type, string body)
        {
            if (!t.TryGetValue(type, out var d)) t[type] = d = new Dictionary<string, int>();
            d[body] = d.TryGetValue(body, out int n) ? n + 1 : 1;
        }
    }
}
