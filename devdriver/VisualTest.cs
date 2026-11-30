using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>Brightness of the drawn rock: pieces against stock's picture, dug walls under the game's lamps, colour at swaps.</summary>
    public partial class RenderTest
    {
        private static double Grey(Color32 c) => (c.r + c.g + c.b) / 3.0;

        private MeshRenderer[] Drawn() => _m.Surface.GetComponentsInChildren<MeshRenderer>().Where(x => x.enabled).ToArray();

        // Which piece each pixel shows: -1 none, -2 dug rock.
        private int[] Ids(MeshRenderer[] all)
        {
            Shader flat = Shader.Find("KSP/Unlit") ?? Shader.Find("Unlit/Color");
            var made = new List<Material>();
            Material M(Color32 c) { var m = new Material(flat) { mainTexture = Texture2D.whiteTexture, color = c }; made.Add(m); return m; }
            var old = all.Select(r => r.sharedMaterials).ToArray();
            Material dug = M(new Color32(4, 4, 252, 255));
            for (int i = 0; i < all.Length; i++)
            {
                all[i].SetPropertyBlock(null);
                Material id = M(new Color32((byte)(4 + i % 30 * 8), (byte)(4 + i / 30 * 8), 4, 255));
                all[i].sharedMaterials = old[i].Length > 1 ? new[] { id, dug } : new[] { id };
            }
            Color32[] p = Render();
            for (int i = 0; i < all.Length; i++) all[i].sharedMaterials = old[i];
            foreach (Material m in made) Destroy(m);
            return p.Select(c => Bg(c) ? -1 : c.b > 100 ? -2 : c.r / 8 + c.g / 8 * 30).ToArray();
        }

        private static string Say(Mesh m)
        {
            Vector3[] n = m.normals; Vector4[] t = m.tangents; Color32[] c = m.colors32; Vector2[] u = m.uv;
            string s = m.vertexCount + " vertices, submeshes " + m.subMeshCount + " of " + m.GetIndexCount(0) + (m.subMeshCount > 1 ? "+" + m.GetIndexCount(1) : "") + " indices, tangent channel " + m.HasVertexAttribute(VertexAttribute.Tangent)
                + ", zero tangents " + t.Count(x => x == Vector4.zero) + " of " + t.Length;
            return s + ", bad normals " + n.Count(x => !(Mathf.Abs(x.magnitude - 1) < 0.01f)) + ", colour " + (c.Length > 0 ? c.Min(x => x.r) + "-" + c.Max(x => x.r) : "none")
                + ", uv.x " + u.Min(x => x.x).ToString("F2") + "-" + u.Max(x => x.x).ToString("F2") + ", uv.y " + u.Min(x => x.y).ToString("F2") + "-" + u.Max(x => x.y).ToString("F2") + ", bounds " + m.bounds;
        }

        // Every piece's outside pixels against stock's picture of the same view under the same light.
        private int Pieces(string t, out int worst, out MeshRenderer[] all, out int[] ids)
        {
            all = Drawn(); ids = Ids(all);
            Color32[] ours = Render();
            _m.Surface.gameObject.SetActive(false); _m.StockRenderer.enabled = true;
            Color32[] stock = Render();
            _m.StockRenderer.enabled = false; _m.Surface.gameObject.SetActive(true);
            var a = new double[all.Length]; var b = new double[all.Length]; var n = new int[all.Length];
            double sumA = 0, sumB = 0; int dug = 0;
            for (int i = 0; i < ids.Length; i++)
            {
                int id = ids[i];
                if (id == -2) dug++;
                if (id < 0 || id >= a.Length || Bg(stock[i])) continue;
                a[id] += Grey(ours[i]); b[id] += Grey(stock[i]); n[id]++; sumA += Grey(ours[i]); sumB += Grey(stock[i]);
            }
            int bad = 0, judged = 0; worst = -1; double low = 9, high = 0;
            for (int i = 0; i < n.Length; i++)
            {
                if (n[i] < 150 || b[i] / n[i] < 8) continue;
                judged++;
                double k = a[i] / b[i];
                if (k < low) { low = k; worst = i; }
                high = Math.Max(high, k);
                if (k < 0.75 || k > 1.5) bad++; // a whole rock's own pieces: 0.87 to 1.415
            }
            Check(judged >= 5 && bad == 0, t + " brightness of each piece's outside against stock's: " + judged + " pieces judged, " + bad + " off; darkest " + S(Math.Round(low, 3))
                + ", brightest " + S(Math.Round(high, 3)) + " of stock's; whole " + S(Math.Round(sumA / Math.Max(1, sumB), 3)) + "; dug pixels " + dug);
            return bad;
        }

        private Light[] Suns() => FindObjectsOfType<Light>().Where(l => l.type == LightType.Directional && l.enabled).ToArray();

        // A tunnel dug, flown into and out of, so that meshes are reused; then each piece's brightness.
        private IEnumerator Patches(string t, bool dig)
        {
            Vector3 dir = Sunny(), side = Vector3.Cross(dir, Vector3.up).normalized;
            float ground = (float)SurfaceAlong(dir);
            Double3 D(Vector3 v) => new Double3(v.x, v.y, v.z);
            Vector3 outside = dir * (ground + 30) + side * 14;
            foreach (bool dug in dig ? new[] { false, true } : new[] { false })
            {
                Place(outside, dir * ground * 0.8f); yield return Settle();
                if (dug) { _m.Surface.Dig(new DigCapsule(D(dir * (ground + 6)), D(dir * (ground - 46)), 4)); yield return Settle(); }
                for (int pass = 0; pass < 2; pass++)
                    for (float h = 30; h > -40; h -= 5)
                    {
                        Place(dir * (ground + (dug ? h : Mathf.Abs(h) + 2)), dir * (ground - 60)); yield return Settle();
                    }
                Place(outside, dir * ground * 0.8f); yield return Settle();
                yield return Shot(t + (dug ? "-dug" : "-whole"));
                Light[] suns = Suns();
                string name = t + (dug ? " dug" : " undug");
                int badSun = Pieces(name + ", the game's sun", out int worst, out MeshRenderer[] all, out int[] ids);
                if (badSun > 0) Suspects(name + ", sun", worst, all, ids);
                var lamp = new GameObject("lamp").AddComponent<Light>();
                lamp.transform.position = Frame.TransformPoint(outside); lamp.range = 120; lamp.intensity = 2; lamp.renderMode = LightRenderMode.ForcePixel;
                foreach (Light l in suns) l.enabled = false;
                int badLamp = Pieces(name + ", lamp only", out worst, out all, out ids);
                if (badLamp > 0 && badSun == 0) Suspects(name + ", lamp", worst, all, ids);
                foreach (Light l in suns) l.enabled = true;
                Destroy(lamp.gameObject);
            }
        }

        private void Suspects(string t, int worst, MeshRenderer[] all, int[] ids)
        {
            if (worst < 0) return;
            MeshRenderer r = all[worst];
            MeshFilter f = r.GetComponent<MeshFilter>();
            Mesh mesh = f.sharedMesh;
            double Mean() { Color32[] p = Render(); double s = 0; int n = 0; for (int i = 0; i < p.Length; i++) if (ids[i] == worst) { s += Grey(p[i]); n++; } return s / Math.Max(1, n); }
            Trace("DUMP " + t + " darkest " + Say(mesh) + " layer " + r.gameObject.layer + " cast " + r.shadowCastingMode + " receive " + r.receiveShadows + " block " + r.HasPropertyBlock() + " mats " + string.Join(",", r.sharedMaterials.Select(m => m.shader.name)));
            var seen = ids.Where(i => i >= 0).GroupBy(i => i).Where(g => g.Count() > 150).Select(g => g.Key).Distinct().Where(i => i < all.Length && i != worst).Take(5);
            foreach (int i in seen) Trace("DUMP neighbour " + Say(all[i].GetComponent<MeshFilter>().sharedMesh));
            Trace("DUMP pieces with a zeroed tangent channel " + all.Count(x => { Vector4[] v = x.GetComponent<MeshFilter>().sharedMesh.tangents; return v.Length > 0 && v.Any(y => y == Vector4.zero); }) + " of " + all.Length
                + "; pixel lights " + QualitySettings.pixelLightCount + "; lights " + string.Join(", ", FindObjectsOfType<Light>().Where(l => l.enabled).Select(l => l.name + " " + l.type + " " + l.renderMode + " " + l.shadows + " mask " + l.cullingMask)));
            double was = Mean();
            void Try(string what, Action on, Action off) { on(); double v = Mean(); off(); Trace("TOGGLE " + t + ": " + what + ": " + S(Math.Round(was, 2)) + " -> " + S(Math.Round(v, 2)) + (v > was * 2 + 1 ? "  LIT" : "")); }
            Try("cast off, all", () => { foreach (var x in all) x.shadowCastingMode = ShadowCastingMode.Off; }, () => { foreach (var x in all) x.shadowCastingMode = ShadowCastingMode.On; });
            Try("receive off", () => r.receiveShadows = false, () => r.receiveShadows = true);
            Light[] suns = Suns();
            Try("sun off", () => { foreach (Light l in suns) l.enabled = false; }, () => { foreach (Light l in suns) l.enabled = true; });
            int lights = QualitySettings.pixelLightCount;
            Try("16 pixel lights", () => QualitySettings.pixelLightCount = 16, () => QualitySettings.pixelLightCount = lights);
            Material[] mats = r.sharedMaterials;
            var plain = new Material(Shader.Find("KSP/Diffuse")) { mainTexture = Texture2D.whiteTexture };
            Try("plain material", () => r.sharedMaterials = mats.Select(m => plain).ToArray(), () => r.sharedMaterials = mats);
            var flatBump = new Material(mats[0]); flatBump.SetTexture("_BumpMap", null);
            Try("no normal map", () => r.sharedMaterials = mats.Select(m => flatBump).ToArray(), () => r.sharedMaterials = mats);
            void Swap(string what, Action<Mesh> change)
            {
                Mesh c = Instantiate(mesh); change(c);
                Try(what, () => f.sharedMesh = c, () => f.sharedMesh = mesh); Destroy(c);
            }
            Swap("copy of the mesh", c => { });
            Swap("normals recalculated", c => c.RecalculateNormals());
            Swap("colours white", c => c.colors32 = Enumerable.Repeat(new Color32(255, 255, 255, 255), c.vertexCount).ToArray());
            Swap("uv = (0, 0.5)", c => c.uv = Enumerable.Repeat(new Vector2(0, 0.5f), c.vertexCount).ToArray());
            Swap("tangents (1,0,0,1)", c => c.tangents = Enumerable.Repeat(new Vector4(1, 0, 0, 1), c.vertexCount).ToArray());
            Swap("tangent channel removed", c => { var v = c.vertices; var n = c.normals; var u = c.uv; var k = c.colors32; var i = c.triangles; c.Clear(false); c.vertices = v; c.normals = n; c.uv = u; c.colors32 = k; c.triangles = i; });
            Destroy(plain); Destroy(flatBump);
        }

        // --- dug walls under the game's own lamps ---

        private IEnumerator Walls(string t)
        {
            CheatOptions.InfiniteElectricity = true;
            Vector3 dir = Sunny();
            float ground = (float)SurfaceAlong(dir);
            Vector3 at = dir * (ground - 22), end = dir * (ground - 46);
            Place(at, end); yield return Settle();
            Light[] suns = Suns();
            foreach (Light l in suns) l.enabled = false;
            ProtoCrewMember crew = HighLogic.CurrentGame.CrewRoster.GetNewKerbal(ProtoCrewMember.KerbalType.Crew);
            crew.rosterStatus = ProtoCrewMember.RosterStatus.Assigned;
            string suit = crew.gender == ProtoCrewMember.Gender.Female ? "kerbalEVAfemale" : "kerbalEVA";
            double ahead = 400;
            foreach (string part in new[] { "spotLight1", "spotLight2", suit })
            {
                if (PartLoader.getPartInfoByName(part) == null) { Check(false, t + " no part " + part); continue; }
                bool eva = part == suit;
                Vessel v = HighLogic.CurrentGame.AddVessel(ProtoVessel.CreateVesselNode("lamp " + part, eva ? VesselType.EVA : VesselType.Probe, Ahead(ahead += 60), 0,
                    new[] { eva ? ProtoVessel.CreatePartNode(part, NewPartId(), crew) : ProtoVessel.CreatePartNode(part, NewPartId()) })).vesselRef;
                v.vesselRanges.orbit.unpack = 3000; v.vesselRanges.orbit.pack = 4000; v.vesselRanges.orbit.load = 20000; v.vesselRanges.orbit.unload = 22000;
                yield return Until(() => v.loaded && v.rootPart != null && !v.packed, 60, part);
                yield return new WaitForSecondsRealtime(2);
                // the light's beam, not the craft, has to be where the camera is
                if (eva) { KerbalEVA k = v.FindPartModuleImplementing<KerbalEVA>(); if (!k.lampOn) k.ToggleLamp(); yield return new WaitForSecondsRealtime(1);
                    Trace("NOTE helmet lamp: on " + k.lampOn + ", object " + k.headLamp + ", lights " + string.Join(", ", v.GetComponentsInChildren<Light>(true).Select(l => l.name + " " + l.isActiveAndEnabled + " " + S(l.intensity))));
                    if (k.headLamp != null) k.headLamp.SetActive(true); }
                else v.FindPartModuleImplementing<ModuleLight>().LightsOn();
                yield return new WaitForSecondsRealtime(1.5f);
                Light[] on = v.GetComponentsInChildren<Light>().Where(l => l.enabled && l.intensity > 0).ToArray();
                if (!Check(on.Length > 0, t + " " + part + " shines: " + string.Join(", ", on.Select(l => l.type + " range " + S(l.range) + " intensity " + S(l.intensity) + " angle " + S(l.spotAngle) + " " + l.renderMode + " mask " + l.cullingMask)))) continue;
                Color32[] lit = null, dark = null;
                foreach (bool lamp in new[] { true, false })
                {
                    for (int i = 0; i < 3; i++)
                    {
                        Quaternion turn = Quaternion.FromToRotation(on[0].transform.forward, Frame.TransformDirection(end - at));
                        v.SetRotation(turn * v.transform.rotation);
                        v.SetPosition(v.transform.position + (Frame.TransformPoint(at) - on[0].transform.position));
                        v.SetWorldVelocity(_rock.rootPart.rb.velocity);
                        yield return null;
                    }
                    if (!lamp) foreach (Light l in on) l.enabled = false;
                    foreach (Renderer x in v.GetComponentsInChildren<Renderer>()) x.enabled = false; // not the lamp's own body
                    if (lamp) { lit = Render(); yield return Shot(t + "-" + part); } else dark = Render();
                }
                double Part(Color32[] p, double f) { var s = p.Select(Grey).OrderBy(x => x).ToArray(); return s[(int)(f * (s.Length - 1))]; }
                double m = lit.Average(c => Grey(c)), d = dark.Average(c => Grey(c));
                // measured with the sun off: the old material gave 6 and 7.6, too dark to fly by
                Check(lit.Count(Bg) == 0 && m >= 20 && m <= 150 && Part(lit, 0.9) >= 30 && lit.Count(c => Grey(c) > 250) < lit.Length * 0.02 && d >= 2 && d <= 20 && m > 1.5 * d && m > d + 8, t + " dug walls with " + part + ": mean " + S(Math.Round(m, 1)) + " (10 % " + S(Math.Round(Part(lit, 0.1)))
                    + ", half " + S(Math.Round(Part(lit, 0.5))) + ", 90 % " + S(Math.Round(Part(lit, 0.9))) + ", burnt out " + S(Math.Round(lit.Count(c => Grey(c) > 250) * 100.0 / lit.Length, 1)) + " %), no lamp " + S(Math.Round(d, 2))
                    + "; ambient " + RenderSettings.ambientLight + ", distance to lamp " + S(Math.Round((on[0].transform.position - Frame.TransformPoint(at)).magnitude, 2)));
                v.Die(); yield return null;
            }
            foreach (Light l in suns) l.enabled = true;
        }

        private void Picture(Color32[] p, string name)
        {
            // a PPM, which the run script moves by its name; no image module is referenced here
            var b = new List<byte>(System.Text.Encoding.ASCII.GetBytes("P6 " + W + " " + H + " 255\n"));
            for (int y = H - 1; y >= 0; y--) for (int i = 0; i < W; i++) { Color32 c = p[y * W + i]; b.Add(c.r); b.Add(c.g); b.Add(c.b); }
            System.IO.File.WriteAllBytes(KSPUtil.ApplicationRootPath + "volasteroids-" + name + ".ppm.png", b.ToArray());
        }

        // --- what a swap changes, with parts of the material switched off ---

        private IEnumerator Pop(string t)
        {
            Vector3 dir = Sunny();
            double ground = SurfaceAlong(dir);
            AsteroidSurface s = _m.Surface;
            Look(dir, (float)(ground + 2500)); yield return Settle();
            Material mat = Drawn()[0].sharedMaterials[0];
            string[] tilings = { "_lowNearTiling", "_lowMultiFactor", "_steepNearTiling", "_steepTiling", "_midNearTiling", "_midMultiFactor", "_highNearTiling", "_highMultiFactor" };
            var keep = new Material(mat);
            Light[] suns = Suns(); var shadows = suns.Select(l => l.shadows).ToArray();
            var plain = new Material(Shader.Find("KSP/Diffuse")) { mainTexture = Texture2D.whiteTexture };
            void Reset()
            {
                mat.CopyPropertiesFromMaterial(keep);
                for (int i = 0; i < suns.Length; i++) { suns[i].enabled = true; suns[i].shadows = shadows[i]; }
                foreach (var r in Drawn()) if (r.sharedMaterials.Length == 1 && r.sharedMaterial != mat) r.sharedMaterial = mat;
            }
            double still = 0;
            int cutPieces = 0;
            Trace("NOTE " + t + " tilings " + string.Join(" ", tilings.Where(mat.HasProperty).Select(x => x + "=" + S(mat.GetFloat(x)))));
            var variants = new Dictionary<string, Action>
            {
                ["as shipped"] = () => { },
                ["no normal map"] = () => mat.SetTexture("_BumpMap", null),
                ["all tilings as stock"] = () => { foreach (string x in tilings) if (mat.HasProperty(x)) mat.SetFloat(x, _m.StockRenderer.sharedMaterial.GetFloat(x)); },
                ["near tilings as stock"] = () => { foreach (string x in tilings) if (x.Contains("Near") && mat.HasProperty(x)) mat.SetFloat(x, _m.StockRenderer.sharedMaterial.GetFloat(x)); },
                ["no rock texture"] = () => mat.SetTexture("_lowTex", Texture2D.whiteTexture),
                ["no texture, no normal map"] = () => { mat.SetTexture("_lowTex", Texture2D.whiteTexture); mat.SetTexture("_BumpMap", null); },
                ["sun off"] = () => { foreach (Light l in suns) l.enabled = false; },
                ["no sun shadows"] = () => { foreach (Light l in suns) l.shadows = LightShadows.None; },
                ["plain material"] = () => { foreach (var r in Drawn()) r.sharedMaterials = r.sharedMaterials.Select(x => plain).ToArray(); },
                ["plain, no sun shadows"] = () => { foreach (Light l in suns) l.shadows = LightShadows.None; foreach (var r in Drawn()) r.sharedMaterials = r.sharedMaterials.Select(x => plain).ToArray(); },
                ["flat colours"] = () => { foreach (string x in new[] { "_lowColor", "_midColor", "_highColor", "_steepColor" }) if (mat.HasProperty(x)) mat.SetColor(x, Color.grey); },
            };
            var worst = variants.ToDictionary(x => x.Key, x => 0.0); var sum = variants.ToDictionary(x => x.Key, x => 0.0); var where = variants.ToDictionary(x => x.Key, x => 0.0); int swaps = 0;
            for (double h = 2500; h > 1.5; h *= 0.95)
            {
                s.HoldSwap = true;
                Look(dir, (float)(ground + h));
                yield return null; yield return null;
                while (s.Busy)
                {
                    yield return Until(() => s.SwapPending || !s.Busy, 120, "the next set");
                    if (!s.SwapPending) break;
                    var before = new Dictionary<string, Color32[]>();
                    foreach (var v in variants) { Reset(); v.Value(); before[v.Key] = Render(); }
                    // control: the same wait without a swap
                    Reset(); yield return null; yield return null;
                    Color32[] control = Render();
                    double moved = Compare(before["as shipped"], control).Colour;
                    if (moved > still) still = moved;
                    before["as shipped"] = control;
                    s.HoldSwap = false; yield return Until(() => !s.SwapPending, 20, "the swap"); s.HoldSwap = true;
                    foreach (var v in variants)
                    {
                        Reset(); v.Value();
                        Color32[] after = Render();
                        double c = Compare(before[v.Key], after).Colour;
                        if (v.Key == "as shipped" && c > worst[v.Key] && c > 4)
                        {
                            Trace("SWAP " + t + " at " + S(Math.Round(h)) + " m: " + S(Math.Round(c, 2)) + ", mean " + S(Math.Round(control.Where(x => !Bg(x)).Average(x => Grey(x)), 1)) + " -> " + S(Math.Round(after.Where(x => !Bg(x)).Average(x => Grey(x)), 1))
                                + ", pixels changed by over 10: " + S(Math.Round(Enumerable.Range(0, after.Length).Count(i => Math.Abs(Grey(after[i]) - Grey(control[i])) > 10) * 100.0 / after.Length, 1)) + " %");
                            Picture(control, t + "-before"); Picture(after, t + "-after");
                        }
                        sum[v.Key] += c; if (c > worst[v.Key]) { worst[v.Key] = c; where[v.Key] = h; }
                    }
                    Reset();
                    cutPieces = Math.Max(cutPieces, Drawn().Count(r => r.GetComponent<MeshFilter>().sharedMesh.subMeshCount > 1));
                    swaps++; yield return null;
                }
            }
            s.HoldSwap = false; Reset();
            Check(cutPieces == 0, t + " pieces with dug material on a rock nobody dug: at most " + cutPieces);
            Trace("POP " + t + " control without a swap: worst " + S(Math.Round(still, 2)));
            foreach (var v in variants) Trace("POP " + t + " " + v.Key + ": worst " + S(Math.Round(worst[v.Key], 2)) + " at " + S(Math.Round(where[v.Key])) + " m, mean " + S(Math.Round(sum[v.Key] / Math.Max(1, swaps), 2)) + " over " + swaps + " swaps");
            Check(swaps > 5 && worst["as shipped"] <= 4, t + " colour change at a swap, worst " + S(Math.Round(worst["as shipped"], 2)) + "/255");
            Destroy(keep);
        }
    }
}
