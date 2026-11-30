using System.Collections;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>Lists the stock asteroid materials and the shaders both games have, and draws a carved ball with each candidate.</summary>
    public class ShaderProbe : DevTest
    {
        private bool _done;
        protected override bool Complete => _done;

        protected override IEnumerator Run()
        {
            yield return EnterFlight("probe", () => new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
            foreach (string s in Resources.FindObjectsOfTypeAll<Shader>().Select(s => s.name).Distinct().Where(n => !n.StartsWith("Hidden")).OrderBy(n => n)
                .Select((n, i) => new { n, i }).GroupBy(x => x.i / 12).Select(g => string.Join(" ; ", g.Select(x => x.n)))) Trace("SHADERS " + s);
            Vessel v = SpawnAsteroid("rock", UntrackedObjectClass.C, 20012, 60);
            yield return Until(() => v.loaded && v.GetComponentInChildren<PAsteroid>() != null, 60, "asteroid");
            yield return new WaitForSecondsRealtime(3);
            var pa = v.GetComponentInChildren<PAsteroid>();
            Renderer r = pa.VisualRenderer;
            Mesh m = r.GetComponent<MeshFilter>().sharedMesh;
            Trace("MESH uv " + m.uv.Length + " uv2 " + m.uv2.Length + " tan " + m.tangents.Length + " col " + m.colors32.Length + " n " + m.vertexCount
                + " scale " + r.transform.lossyScale.ToString("F4") + " shadows " + r.shadowCastingMode + " " + r.receiveShadows);
            Dump("primary", r.sharedMaterial);
            var pf = Resources.FindObjectsOfTypeAll<ProceduralAsteroid>().Concat(Resources.LoadAll<ProceduralAsteroid>("Procedural")).FirstOrDefault();
            Trace("prefab " + (pf != null ? pf.name : "none"));
            foreach (Material x in Resources.FindObjectsOfTypeAll<Material>().Where(x => x.shader != null && new[] { "Comet", "Comet Triplanar", "Asteroid Emissive" }.Contains(x.shader.name)))
            { Trace("MAT " + x.name + " / " + x.shader.name); if (x.name.StartsWith("ProceduralAsteroidEm") || x.shader.name == "Comet Triplanar") Dump(x.name, x); }
            foreach (string n in new[] { "Comet", "Comet Triplanar", "Asteroid Emissive" }) { Shader s = Shader.Find(n); Trace("FIND " + n + " " + (s != null && s.isSupported)); }
            _done = true;
        }

        private void Dump(string label, Material m)
        {
            Shader s = m.shader;
            Trace("SHADER " + label + " = " + s.name + " queue " + m.renderQueue + " passes " + m.passCount + " kw " + string.Join(",", m.shaderKeywords));
            for (int i = 0; i < s.GetPropertyCount(); i++)
            {
                string n = s.GetPropertyName(i);
                ShaderPropertyType t = s.GetPropertyType(i);
                string val = t == ShaderPropertyType.Texture ? (m.GetTexture(n) is Texture x ? x.name + " " + x.width + "x" + x.height + " " + x.wrapMode + " " + m.GetTextureScale(n) : "null")
                    : t == ShaderPropertyType.Color ? m.GetColor(n).ToString() : t == ShaderPropertyType.Vector ? m.GetVector(n).ToString() : m.GetFloat(n).ToString("G5");
                Trace("  " + n + " [" + s.GetPropertyDescription(i) + "] " + t + " " + val);
            }
        }
    }
}
