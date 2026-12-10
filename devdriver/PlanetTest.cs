using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;
using VolumetricAsteroids;
using VolumetricAsteroids.Core;

namespace VolumetricAsteroidsDev
{
    /// <summary>
    /// Planets milestone 1: detection, blacklist, the field's surface against PQS's own heights per body, and screenshots of
    /// the drawn planet surface over stock's terrain. Words: body names to land on (default Kerbin Mun Minmus Duna plus the
    /// first modded rocky bodies found).
    /// </summary>
    public class PlanetTest : DevTest
    {
        public string[] Only = new string[0];
        private bool _done;
        protected override bool Complete => _done;

        private static readonly HashSet<string> Stock = new HashSet<string> { "Sun", "Kerbin", "Mun", "Minmus", "Moho", "Eve", "Gilly", "Duna", "Ike", "Dres", "Jool", "Laythe", "Vall", "Tylo", "Bop", "Pol", "Eeloo" };

        // dev only: switch off per-game first-run popups (ClickThroughBlocker's showPopup) so they don't cover the shots
        private static void NoPopups(Game g)
        {
            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
            foreach (var f in typeof(GameParameters).GetFields(F))
            {
                if (!(f.GetValue(g.Parameters) is System.Collections.IEnumerable list)) continue;
                foreach (object o in list)
                {
                    object node = o;
                    var vp = o?.GetType().GetProperty("Value"); if (vp != null && o.GetType().Name.StartsWith("KeyValuePair")) node = vp.GetValue(o, null);
                    if (!(node is GameParameters.CustomParameterNode)) continue;
                    var sf = node.GetType().GetField("showPopup", F);
                    if (sf != null && sf.FieldType == typeof(bool)) { sf.SetValue(node, false); Debug.Log("[VolAsteroids] devdriver: " + node.GetType().FullName + ".showPopup = false"); }
                }
            }
        }

        protected override IEnumerator Run()
        {
            yield return new WaitForSecondsRealtime(5);
            Game g = GamePersistence.CreateNewGame(Save, Game.Modes.SANDBOX, GameParameters.GetDefaultParameters(Game.Modes.SANDBOX,
                GameParameters.Preset.Normal), "Squad/Flags/default", GameScenes.SPACECENTER, EditorFacility.VAB);
            HighLogic.CurrentGame = g; HighLogic.SaveFolder = Save;
            NoPopups(g);
            g.Start();
            yield return Until(() => HighLogic.LoadedScene == GameScenes.SPACECENTER, 120, "space center");
            yield return new WaitForSecondsRealtime(5);

            // detection
            var survey = Planets.Survey();
            Trace("survey " + Planets.Describe(survey));
            string V(string n) => survey.Where(s => s.Key.bodyName == n).Select(s => s.Value ?? "replaced").FirstOrDefault() ?? "absent";
            foreach (string n in new[] { "Kerbin", "Mun", "Minmus", "Duna" }) Check(V(n) == "replaced", n + " replaced: " + V(n));
            foreach (string n in new[] { "Sun", "Jool", "Sarnus", "Urlum", "Neidon" }) Check(V(n) != "replaced" && V(n) != "absent", n + " exempt: " + V(n));
            Settings.PlanetBlacklist.Add("Minmus");
            Check(Planets.Exempt(FlightGlobals.GetBodyByName("Minmus")) == "blacklisted", "blacklisted Minmus exempt");
            Settings.PlanetBlacklist.Remove("Minmus");
            Check(Planets.Exempt(FlightGlobals.GetBodyByName("Minmus")) == null, "Minmus back once off the blacklist");
            List<string> modded = survey.Where(s => s.Value == null && !Stock.Contains(s.Key.bodyName)).Select(s => s.Key.bodyName).ToList();
            Trace("modded rocky bodies: " + string.Join(", ", modded.ToArray()));
            string inv = PlanetStack.Inventory(survey.Where(v => v.Value == null).Select(v => v.Key), out _, out _);
            foreach (string line in inv.Split('\n')) if (line.Length > 0) Trace(line.Replace("[VolumetricAsteroids] ", ""));
            if (Only.Length == 1 && Only[0] == "inventory") { _done = true; yield break; }

            var bodies = Only.Length > 0 ? Only.ToList() : new List<string> { "Kerbin", "Mun", "Minmus", "Duna" };
            if (Only.Length == 0)
            {
                string opm = modded.FirstOrDefault(n => new[] { "Tekto", "Thatmo", "Hale", "Ovok", "Eeloo", "Slate", "Tal", "Wal", "Nissee", "Polta", "Priax", "Plock", "Karen" }.Contains(n));
                string mpm = modded.FirstOrDefault(n => n != opm && !new[] { "Tekto", "Thatmo", "Hale", "Ovok", "Slate", "Tal", "Wal", "Nissee", "Polta", "Priax", "Plock", "Karen" }.Contains(n));
                if (opm != null) bodies.Add(opm);
                if (mpm != null) bodies.Add(mpm);
                Check(opm != null && mpm != null, "an OPM (" + opm + ") and an MPM (" + mpm + ") rocky body found");
            }
            foreach (string n in bodies) yield return Guarded(Visit(n), n);
            _done = true;
        }

        private IEnumerator Visit(string name)
        {
            CelestialBody b = FlightGlobals.GetBodyByName(name);
            if (!Check(b != null, name + " exists")) yield break;
            double lat = 0.2, lon = 10;
            if (name == "Kerbin") { lat = -0.0972; lon = -74.5577; } // the launch pad
            else
            {
                // in daylight: 25 degrees from the point under the sun, so slopes cast some shade
                Vector3d sun = (FlightGlobals.Bodies[0].position - b.position).normalized;
                Vector3d under = b.position + sun * b.Radius;
                lat = Math.Max(-70, Math.Min(70, b.GetLatitude(under) + 25)); lon = b.GetLongitude(under);
                Trace(name + ": landing at lat " + S(Math.Round(lat, 2)) + " lon " + S(Math.Round(lon, 2)) + " (sun overhead at lat " + S(Math.Round(b.GetLatitude(under), 2)) + ")");
            }
            double terrain = b.TerrainAltitude(lat, lon, true);
            double alt = Math.Max(terrain, b.ocean ? 0 : terrain) + 2;
            var orbit = new Orbit(0, 0, b.Radius + 200000, 0, 0, 0, Planetarium.GetUniversalTime(), b);
            ConfigNode vn = ProtoVessel.CreateVesselNode("planet " + name, VesselType.Probe, orbit, 0, new[] { ProtoVessel.CreatePartNode("probeCoreCube", NewPartId()) });
            vn.SetValue("sit", b.ocean && terrain < 0 ? "SPLASHED" : "LANDED");
            vn.SetValue("landed", (!(b.ocean && terrain < 0)).ToString());
            vn.SetValue("splashed", (b.ocean && terrain < 0).ToString());
            vn.SetValue("lat", S(lat)); vn.SetValue("lon", S(lon)); vn.SetValue("alt", S(alt));
            Guid me = HighLogic.CurrentGame.AddVessel(vn).vesselRef.id;
            var watch = new GameObject("planet frame watch").AddComponent<StockFrameWatch>();
            UnityEngine.Object.DontDestroyOnLoad(watch.gameObject);
            GamePersistence.SaveGame(HighLogic.CurrentGame.Updated(), "persistent", Save, SaveMode.OVERWRITE);
            Game g2 = GamePersistence.LoadGame("persistent", Save, true, false);
            FlightDriver.StartAndFocusVessel(g2, g2.flightState.protoVessels.FindIndex(v => v.vesselID == me));
            yield return Until(() => HighLogic.LoadedSceneIsFlight && FlightGlobals.ready && FlightGlobals.ActiveVessel != null
                && FlightGlobals.ActiveVessel.id == me && !FlightGlobals.ActiveVessel.packed, 180, "flight at " + name);
            if (!Settings.Planets)
            {
                // dev-only reference mode (planets setting off): stock PQS (+Parallax) from the same vessel spot and camera
                UnityEngine.Object.Destroy(watch.gameObject);
                yield return new WaitForSecondsRealtime(8);
                yield return StockShots(b, name);
                PlxDump(b);
                HighLogic.CurrentGame = g2;
                yield break;
            }
            yield return Until(() => PlanetTerrain.Instance != null && PlanetTerrain.Instance.Surface != null && PlanetTerrain.Instance.Surface.Ready, 240, name + " surface ready");
            PlanetTerrain t = PlanetTerrain.Instance;
            Trace(name + " never-stock frame check: " + watch.Report() + "; GetSurfaceHeight answered by ours " + PlanetQueries.Answered + " times");
            Check(watch.FramesWithStock == 0, name + ": no stock quad drawn in any frame from scene start (" + watch.FramesWithStock + " of " + watch.Frames + " frames had some)");
            UnityEngine.Object.Destroy(watch.gameObject);
            Check(t.Body == b, name + ": terrain built for it (" + (t.Body != null ? t.Body.bodyName : "none") + "), ported in " + S(Math.Round(t.PortMs)) + " ms");
            Measure(t, b);
            Probe(t, b);
            yield return new WaitForSecondsRealtime(3);
            Scatter(t, b);
            yield return Shots(t, name);
            HighLogic.CurrentGame = g2;
        }

        private void Measure(PlanetTerrain t, CelestialBody b)
        {
            PQS pqs = b.pqsController;
            Vessel v = FlightGlobals.ActiveVessel;
            // the vessel stands on the PQS terrain: our frame must put it there
            Vector3 lv = pqs.transform.InverseTransformPoint(v.transform.position);
            var vd = new Double3(lv.x, lv.y, lv.z);
            double vr = vd.Length, vh = pqs.GetSurfaceHeight(new Vector3d(vd.Normalized.X, vd.Normalized.Y, vd.Normalized.Z)), terrainAlt = b.TerrainAltitude(v.latitude, v.longitude, true) + b.Radius;
            Trace(b.bodyName + ": vessel " + S(Math.Round(vr - vh, 2)) + " m above PQS height in our frame; PQS height there vs TerrainAltitude " + S(Math.Round(vh - terrainAlt, 3)) + " m");
            Check(Math.Abs(vh - terrainAlt) < 0.5 && Math.Abs(vr - vh) < 30, b.bodyName + ": PQS frame matches the vessel's place");
            var rng = new System.Random(7);
            Double3 e1 = Double3.Cross(t.Around, new Double3(0.6, 0.8, 0)).Normalized, e2 = Double3.Cross(t.Around, e1);
            foreach (double span in new[] { 200.0, 5000.0, 100000.0, -1 })
            {
                double worst = 0, worstField = 0, sum = 0; int n = 200;
                for (int i = 0; i < n; i++)
                {
                    Double3 d = span < 0 ? new Double3(Gauss(rng), Gauss(rng), Gauss(rng)).Normalized
                        : (t.Around + e1 * ((rng.NextDouble() * 2 - 1) * span / b.Radius) + e2 * ((rng.NextDouble() * 2 - 1) * span / b.Radius)).Normalized;
                    double truth = pqs.GetSurfaceHeight(new Vector3d(d.X, d.Y, d.Z)), ours = t.Stack.Height(d);
                    worst = Math.Max(worst, Math.Abs(ours - truth)); sum += Math.Abs(ours - truth);
                    if (span > 0 && span <= 5000)
                    {
                        // where the field's voxels put the surface: bisect the sampled density along the ray
                        double lo = ours - 3, hi = ours + 3;
                        for (int k = 0; k < 30; k++) { double m = (lo + hi) / 2; if (t.Field.Evaluate(d * m) > 0) lo = m; else hi = m; }
                        worstField = Math.Max(worstField, Math.Abs((lo + hi) / 2 - truth));
                    }
                }
                string where = span < 0 ? "whole body" : "within " + S(span) + " m";
                Trace(b.bodyName + " error " + where + ": heights max " + S(Math.Round(worst, 3)) + " m, mean " + S(Math.Round(sum / n, 3)) + " m"
                    + (span > 0 && span <= 5000 ? "; voxel surface max " + S(Math.Round(worstField, 3)) + " m" : ""));
                if (span > 0 && span <= 200) Check(worst < 0.5 && worstField < 1.0, b.bodyName + ": surface within 1 m of PQS near the vessel");
            }
            Check(t.Surface.Pieces > 0, b.bodyName + ": " + t.Surface.Pieces + " pieces, " + t.Surface.Triangles + " triangles drawn");
        }

        /// <summary>What stock's quads carry and their material reads, for texturing parity.</summary>
        private void Probe(PlanetTerrain t, CelestialBody b)
        {
            PQS pqs = b.pqsController;
            var f = typeof(PQS).GetField("modRequirements", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Trace(b.bodyName + " probe: requirements " + f?.GetValue(pqs) + ", useSharedMaterial " + pqs.useSharedMaterial + ", surfaceRelativeQuads " + pqs.surfaceRelativeQuads
                + ", TERRAIN_SHADER_QUALITY " + GameSettings.TERRAIN_SHADER_QUALITY + ", scatter " + GameSettings.PLANET_SCATTER);
            Trace(b.bodyName + " probe: mods " + string.Join(", ", pqs.GetComponentsInChildren<PQSMod>(true).Where(m => m.sphere == pqs).Select(m => m.GetType().Name + (m.modEnabled ? "" : "(off)") + " r=" + (int)m.requirements).ToArray()));
            Material sm = pqs.surfaceMaterial;
            Trace(b.bodyName + " probe: material " + sm.name + " shader " + sm.shader.name + " keywords [" + string.Join(" ", sm.shaderKeywords) + "]");
            for (int i = 0; i < sm.shader.GetPropertyCount(); i++)
            {
                string n = sm.shader.GetPropertyName(i); var ty = sm.shader.GetPropertyType(i);
                string val = ty == UnityEngine.Rendering.ShaderPropertyType.Texture ? (sm.GetTexture(n) != null ? sm.GetTexture(n).name : "null") + " st " + sm.GetTextureScale(n) + sm.GetTextureOffset(n)
                    : ty == UnityEngine.Rendering.ShaderPropertyType.Color || ty == UnityEngine.Rendering.ShaderPropertyType.Vector ? sm.GetVector(n).ToString("G4") : sm.GetFloat(n).ToString("G4");
                Trace("  prop " + n + " = " + val);
            }
            Vector3 vp = FlightGlobals.ActiveVessel.transform.position;
            var quads = pqs.GetComponentsInChildren<PQ>(false).Where(q => q.meshRenderer != null && q.meshRenderer.enabled && q.mesh != null).OrderBy(q => (q.transform.position - vp).sqrMagnitude).Take(2).ToList();
            foreach (PQ q in quads)
            {
                Mesh m = q.mesh; var mr = q.meshRenderer;
                Trace(b.bodyName + " quad " + q.name + " sub " + q.subdivision + " mat " + (mr.sharedMaterial == sm ? "same" : mr.sharedMaterial != null ? mr.sharedMaterial.name + "/" + mr.sharedMaterial.shader.name : "null")
                    + " block " + mr.HasPropertyBlock() + " localPos " + pqs.transform.InverseTransformPoint(q.transform.position).ToString("F1") + " rot " + (Quaternion.Inverse(pqs.transform.rotation) * q.transform.rotation).eulerAngles.ToString("F1")
                    + " layer " + q.gameObject.layer + " verts " + m.vertexCount + " colors " + m.colors.Length + " uv " + m.uv.Length + " uv2 " + m.uv2.Length + " uv3 " + m.uv3.Length + " uv4 " + m.uv4.Length + " tangents " + m.tangents.Length);
                for (int i = 0; i < m.vertexCount; i += m.vertexCount / 4)
                {
                    Vector3 w = q.transform.TransformPoint(m.vertices[i]); Vector3 l = pqs.transform.InverseTransformPoint(w);
                    Trace("  v" + i + " pqs " + l.ToString("F1") + " vtx " + m.vertices[i].ToString("F1") + " n " + m.normals[i].ToString("F3")
                        + (m.colors.Length > 0 ? " c " + m.colors[i].ToString("F3") : "") + (m.uv.Length > 0 ? " uv " + m.uv[i].ToString("G6") : "")
                        + (m.uv2.Length > 0 ? " uv2 " + m.uv2[i].ToString("G6") : "") + (m.uv3.Length > 0 ? " uv3 " + m.uv3[i].ToString("G6") : "")
                        + (m.uv4.Length > 0 ? " uv4 " + m.uv4[i].ToString("G6") : "") + (m.tangents.Length > 0 ? " t " + m.tangents[i].ToString("F3") : ""));
                }
            }
        }

        private static double Gauss(System.Random r) => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());

        // dev only: full renderer-state dump of the ground renderer nearest the camera (stock quad when planets are off, ours when on)
        private static string PathOf(Transform t) { string s = t.name; while (t.parent != null) { t = t.parent; s = t.name + "/" + s; } return s; }

        private static void DumpNearest(CelestialBody b, string name, Transform ours)
        {
            Camera c = FlightCamera.fetch.mainCamera; Vector3 cp = c.transform.position; Transform pqsT = b.pqsController.transform;
            MeshRenderer best = null; float bd = float.MaxValue;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<MeshRenderer>())
            {
                if (!r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (ours != null) { if (!r.transform.IsChildOf(ours)) continue; }
                else { var sm = r.sharedMaterial; if (sm == null || sm.shader == null || !sm.shader.name.Contains("Parallax") || sm.shader.name.Contains("Scatter") || ours != null) continue; if (r.GetComponentInParent<PQS>() == null) continue; }
                var mf = r.GetComponent<MeshFilter>(); if (mf == null || mf.sharedMesh == null) continue;
                float d = Vector3.Distance(r.bounds.ClosestPoint(cp), cp); if (d < bd) { bd = d; best = r; }
            }
            string P = "DUMP " + name + " ";
            if (best == null) { Trace(P + "no renderer"); return; }
            Transform t = best.transform; Mesh m = best.GetComponent<MeshFilter>().sharedMesh;
            Trace(P + "go " + best.name + " dist " + bd.ToString("F1") + " layer " + best.gameObject.layer + " shadows " + best.shadowCastingMode + " receive " + best.receiveShadows
                + " lightProbe " + best.lightProbeUsage + " reflProbe " + best.reflectionProbeUsage + " motion " + best.motionVectorGenerationMode + " sortLayer " + best.sortingLayerID + "/" + best.sortingOrder
                + " lightmap " + best.lightmapIndex + " bounds " + best.bounds.center.ToString("F1") + " ext " + best.bounds.extents.ToString("F1"));
            Trace(P + "transform pos(pqs) " + pqsT.InverseTransformPoint(t.position).ToString("F1") + " rot(pqs) " + (Quaternion.Inverse(pqsT.rotation) * t.rotation).eulerAngles.ToString("F1") + " lossyScale " + t.lossyScale.ToString("F4"));
            var attrs = new List<UnityEngine.Rendering.VertexAttributeDescriptor>(); m.GetVertexAttributes(attrs);
            Trace(P + "mesh " + m.name + " verts " + m.vertexCount + " tris " + (m.triangles.Length / 3) + " sub " + m.subMeshCount + " layout " + string.Join(",", attrs.Select(a => a.attribute + ":" + a.format + "x" + a.dimension + "@s" + a.stream)));
            Vector3[] v = m.vertices, n = m.normals; Color[] col = m.colors; double dot = 0, mn = 1; int cnt = 0;
            for (int i = 0; i < v.Length && n.Length == v.Length; i++)
            {
                Vector3 w = t.TransformPoint(v[i]); Vector3 rad = (w - pqsT.position).normalized; float dd = Vector3.Dot(t.TransformDirection(n[i]).normalized, rad);
                dot += dd; mn = Math.Min(mn, dd); cnt++;
            }
            Trace(P + "normal.radial mean " + (cnt > 0 ? dot / cnt : 0).ToString("F4") + " min " + mn.ToString("F4") + " normals " + n.Length + " colors " + col.Length
                + (col.Length > 0 ? " c0 " + col[0].ToString("F3") + " cMid " + col[col.Length / 2].ToString("F3") : ""));
            {
                var uv0 = new List<Vector4>(); var lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue); var hi = -lo;
                foreach (var x in v) { lo = Vector3.Min(lo, x); hi = Vector3.Max(hi, x); }
                string R(int ch) { var l = new List<Vector4>(); m.GetUVs(ch, l); if (l.Count == 0) return "uv" + ch + " none"; var a = l[0]; var b2 = l[0]; foreach (var q in l) { a = Vector4.Min(a, q); b2 = Vector4.Max(b2, q); } return "uv" + ch + " " + a.ToString("F3") + ".." + b2.ToString("F3"); }
                var tg = m.tangents; string T = tg.Length == 0 ? "tangents none" : "tan0 " + tg[0].ToString("F3") + " tanMid " + tg[tg.Length / 2].ToString("F3");
                Trace(P + "local verts " + lo.ToString("F1") + ".." + hi.ToString("F1") + " worldPos " + t.position.ToString("F1") + " parent " + (t.parent ? t.parent.name : "-") + " " + R(0) + " " + R(1) + " " + R(2) + " " + R(3) + " " + T + " bounds " + m.bounds.ToString());
                float ca = 0; foreach (var cc in col) ca += cc.a; Trace(P + "color alpha mean " + (col.Length > 0 ? ca / col.Length : 0).ToString("F3"));
            }
            var block = new MaterialPropertyBlock(); best.GetPropertyBlock(block);
            Trace(P + "propertyBlock empty " + block.isEmpty);
            {
                var owner = best.GetComponentInParent<VolumetricAsteroids.AsteroidSurface>();
                Trace(P + "path " + PathOf(t) + " owner " + (owner != null ? owner.Describe(best) : "NONE") + " comps " + string.Join(",", best.GetComponents<Component>().Select(x => x.GetType().Name)));
            }
            foreach (Material mat in best.sharedMaterials)
            {
                if (mat == null) { Trace(P + "null material"); continue; }
                Shader sh = mat.shader;
                Trace(P + "material " + mat.name + " shader " + sh.name + " queue " + mat.renderQueue + " keywords [" + string.Join(" ", mat.shaderKeywords) + "] passes " + mat.passCount);
                for (int i = 0; i < sh.GetPropertyCount(); i++)
                {
                    string pn = sh.GetPropertyName(i); var ty = sh.GetPropertyType(i); string val;
                    switch (ty)
                    {
                        case UnityEngine.Rendering.ShaderPropertyType.Color: val = mat.GetColor(pn).ToString("F4") + (block.isEmpty ? "" : " blk " + block.GetColor(pn).ToString("F4")); break;
                        case UnityEngine.Rendering.ShaderPropertyType.Vector: val = mat.GetVector(pn).ToString("F4") + (block.isEmpty ? "" : " blk " + block.GetVector(pn).ToString("F4")); break;
                        case UnityEngine.Rendering.ShaderPropertyType.Texture: { var tx = mat.GetTexture(pn); val = (tx == null ? "null" : tx.name + " " + tx.width + "x" + tx.height) + " st " + mat.GetTextureScale(pn).ToString("F4") + mat.GetTextureOffset(pn).ToString("F4") + (block.isEmpty ? "" : " blk " + (block.GetTexture(pn)?.name ?? "-")); break; }
                        default: val = mat.GetFloat(pn).ToString("G6") + (block.isEmpty ? "" : " blk " + block.GetFloat(pn).ToString("G6")); break;
                    }
                    Trace(P + "prop " + pn + " " + ty + " = " + val);
                }
            }
            foreach (string g in new[] { "_PlanetOrigin", "_TerrainShaderOffset", "_PlanetRadius", "_PlanetOpacity" })
                Trace(P + "global " + g + " " + Shader.GetGlobalVector(g).ToString("F3") + " f " + Shader.GetGlobalFloat(g).ToString("G6"));
        }

        private IEnumerator StockShots(CelestialBody b, string name)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(40);
            PQS pqs = b.pqsController;
            foreach (float pitch in new[] { 0.35f, 0.08f })
            {
                cam.camPitch = pitch; cam.camHdg = 0.6f;
                yield return new WaitForSecondsRealtime(2);
                for (int k = 0; k < 40; k++)
                {
                    Vector3 cl0 = pqs.transform.InverseTransformPoint(cam.mainCamera.transform.position);
                    Vector3d dir = ((Vector3d)cl0).normalized;
                    if (cl0.magnitude > pqs.GetSurfaceHeight(dir) + 3) break;
                    cam.camPitch += 0.03f; yield return new WaitForSecondsRealtime(0.25f);
                }
                Trace(name + " stock camera pitch after keeping above PQS ground " + cam.camPitch.ToString("F3"));
                yield return new WaitForSecondsRealtime(3);
                string tag = KSPUtil.ApplicationRootPath + "volasteroids-planet-" + name + "-" + (pitch > 0.2f ? "high" : "low");
                if (pitch < 0.2f) DumpNearest(b, name, null);
                ScreenCapture.CaptureScreenshot(tag + "-stockpqs.png"); yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
            }
            GameEvents.onShowUI.Fire();
        }

        private IEnumerator Shots(PlanetTerrain t, string name)
        {
            GameEvents.onHideUI.Fire();
            FlightCamera cam = FlightCamera.fetch;
            cam.SetDistance(40);
            var tint = new Material(Shader.Find("Unlit/Color")) { color = Color.magenta };
            foreach (float pitch in new[] { 0.35f, 0.08f })
            {
                cam.camPitch = pitch; cam.camHdg = 0.6f;
                yield return new WaitForSecondsRealtime(2);
                // Stock FlightCamera only keeps the camera minHeight above the layer-15 ground straight below the pivot (and only in
                // SRF_* frames), so on a slope the camera itself can sit in the hill, stock terrain or ours. Aim like a player: lift
                // the pitch until the camera is a few metres above our surface where it actually is.
                {
                    Transform pt0 = t.Surface.transform.parent;
                    bool hit = Physics.Raycast(FlightGlobals.ActiveVessel.transform.position + (Vector3)FlightGlobals.upAxis * 40, -(Vector3)FlightGlobals.upAxis, out RaycastHit rh, 80, 1 << 15, QueryTriggerInteraction.Ignore);
                    Trace(name + " camera mode " + cam.mode + " FoR " + cam.FoRMode + " pitch " + cam.camPitch.ToString("F3") + "; stock ground ray under pivot " + (hit ? "hits " + rh.collider.name : "misses"));
                    for (int k = 0; k < 40; k++)
                    {
                        Vector3 cl0 = pt0.InverseTransformPoint(cam.mainCamera.transform.position); var c0d = new Double3(cl0.x, cl0.y, cl0.z);
                        if (c0d.Length > t.Stack.Height(c0d.Normalized) + 3) break;
                        cam.camPitch += 0.03f; yield return new WaitForSecondsRealtime(0.25f);
                    }
                    Trace(name + " camera pitch after keeping above our ground " + cam.camPitch.ToString("F3"));
                }
                yield return Until(() => !t.Surface.Busy, 60, "surface settles");
                yield return new WaitForSecondsRealtime(1);
                string tag = KSPUtil.ApplicationRootPath + "volasteroids-planet-" + name + "-" + (pitch > 0.2f ? "high" : "low");
                {
                    Transform pt = t.Surface.transform.parent; Camera c0 = FlightCamera.fetch.mainCamera;
                    Vector3 cl = pt.InverseTransformPoint(c0.transform.position), vl = pt.InverseTransformPoint(FlightGlobals.ActiveVessel.transform.position);
                    var cd = new Double3(cl.x, cl.y, cl.z); double cr = cd.Length; var vd = new Double3(vl.x, vl.y, vl.z);
                    Trace(name + " shot camera " + (pitch > 0.2f ? "high" : "low") + ": " + cr.ToString("F1") + " m from centre, surface there " + t.Stack.Height(cd.Normalized).ToString("F1")
                        + " m; vessel " + vd.Length.ToString("F1") + " m, surface there " + t.Stack.Height(vd.Normalized).ToString("F1") + " m; view angle to centre "
                        + Vector3.Angle(c0.transform.forward, pt.position - c0.transform.position).ToString("F1") + " deg, near " + c0.nearClipPlane + " far " + c0.farClipPlane);
                }
                if (pitch < 0.2f) DumpNearest(t.Body, name, t.Surface.transform);
                ScreenCapture.CaptureScreenshot(tag + "-oursonly.png"); yield return null; yield return null; yield return new WaitForSecondsRealtime(1);
                // ours in one flat colour: anything else on the ground is not ours
                var pieces = t.Surface.GetComponentsInChildren<MeshRenderer>().ToList();
                var was = pieces.Select(r => r.sharedMaterials).ToList();
                foreach (var r in pieces) r.sharedMaterials = r.sharedMaterials.Select(_ => tint).ToArray();
                yield return null;
                ScreenCapture.CaptureScreenshot(tag + "-tinted.png"); yield return null; yield return null; yield return new WaitForSecondsRealtime(0.5f);
                if (pitch < 0.2f) yield return BandProbe(t, tag);
                for (int i = 0; i < pieces.Count; i++) if (pieces[i] != null) pieces[i].sharedMaterials = was[i];
            }
            UnityEngine.Object.Destroy(tint);
            GameEvents.onShowUI.Fire();
        }

        /// <summary>Which renderers lie along camera rays into the low shot's lower band, and shots with candidate groups hidden.</summary>
        private IEnumerator BandProbe(PlanetTerrain t, string tag)
        {
            var ours = new HashSet<Renderer>(t.Surface.GetComponentsInChildren<Renderer>(true));
            var all = UnityEngine.Object.FindObjectsOfType<Renderer>().Where(r => r.enabled && r.gameObject.activeInHierarchy && !ours.Contains(r)).ToList();
            foreach (Camera c in Camera.allCameras)
            {
                foreach (var vp in new[] { new Vector3(0.5f, 0.15f, 0), new Vector3(0.2f, 0.12f, 0), new Vector3(0.85f, 0.1f, 0), new Vector3(0.5f, 0.05f, 0) })
                {
                    Ray ray = c.ViewportPointToRay(vp);
                    foreach (var r in all)
                    {
                        if ((c.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                        if (!r.bounds.IntersectRay(ray, out float d)) continue;
                        string path = r.name; for (Transform p = r.transform.parent; p != null; p = p.parent) path = p.name + "/" + path;
                        var m = r.sharedMaterial;
                        string owners = string.Join(",", r.GetComponents<Component>().Concat(r.GetComponentsInParent<MonoBehaviour>(true).Cast<Component>()).Select(x => x?.GetType().Assembly.GetName().Name).Distinct().ToArray());
                        Trace("band hit cam " + c.name + " vp " + vp.ToString("F2") + " d " + S(Math.Round(d)) + " " + r.GetType().Name + " " + path + " layer " + r.gameObject.layer
                            + " mat " + (m != null ? m.name + "/" + m.shader.name : "null") + " owners " + owners);
                    }
                }
            }
            // hide groups one at a time
            var groups = new List<KeyValuePair<string, List<Renderer>>>
            {
                new KeyValuePair<string, List<Renderer>>("noscaled", all.Where(r => r.gameObject.layer == 10 || r.gameObject.layer == 9).ToList()),
                new KeyValuePair<string, List<Renderer>>("nolocal", all.Where(r => r.gameObject.layer == 15 || r.gameObject.layer == 4).ToList()),
                new KeyValuePair<string, List<Renderer>>("noothers", all.Where(r => r.gameObject.layer != 10 && r.gameObject.layer != 9 && r.gameObject.layer != 15 && r.gameObject.layer != 4 && r.gameObject.layer != 0).ToList()),
            };
            foreach (var g in groups)
            {
                foreach (var r in g.Value) r.enabled = false;
                yield return null;
                ScreenCapture.CaptureScreenshot(tag + "-" + g.Key + ".png"); yield return null; yield return null; yield return new WaitForSecondsRealtime(0.5f);
                foreach (var r in g.Value) if (r != null) r.enabled = true;
            }
        }

        /// <summary>Stock's scatter near the vessel: still made, and where its objects' lowest points sit against our surface and PQS's.</summary>
        private void Scatter(PlanetTerrain t, CelestialBody b)
        {
            PQS pqs = b.pqsController;
            Vector3 vp = FlightGlobals.ActiveVessel.transform.position;
            var all = UnityEngine.Object.FindObjectsOfType<PQSMod_LandClassScatterQuad>().Where(q => q.quad != null && q.quad.sphereRoot == pqs).ToList();
            var near = all.Where(q => q.mesh != null && q.mesh.vertexCount > 0 && (q.transform.position - vp).magnitude < 6000).ToList();
            int shown = near.Count(q => q.mr != null && q.mr.enabled && q.obj != null && q.obj.activeInHierarchy);
            Trace(b.bodyName + " scatter: " + all.Count + " scatter quads, " + near.Count + " with objects within 6 km, " + shown + " drawn; PLANET_SCATTER " + GameSettings.PLANET_SCATTER);
            var ours = new List<double>(); var stock = new List<double>();
            foreach (var q in near)
            {
                Vector3[] vs = q.mesh.vertices;
                Transform tr = q.mr != null ? q.mr.transform : q.transform;
                // the scatter mesh is many objects: bin its vertices to 2 m cells across the surface and take each cell's lowest
                var low = new Dictionary<long, Double3>();
                foreach (Vector3 v in vs)
                {
                    Vector3 l = pqs.transform.InverseTransformPoint(tr.TransformPoint(v));
                    var d = new Double3(l.x, l.y, l.z);
                    long key = ((long)Math.Floor(l.x / 2) * 73856093) ^ ((long)Math.Floor(l.y / 2) * 19349663) ^ ((long)Math.Floor(l.z / 2) * 83492791);
                    if (!low.TryGetValue(key, out Double3 o) || d.Length < o.Length) low[key] = d;
                }
                foreach (Double3 d in low.Values)
                {
                    ours.Add(d.Length - t.Stack.Height(d)); stock.Add(d.Length - pqs.GetSurfaceHeight(new Vector3d(d.Normalized.X, d.Normalized.Y, d.Normalized.Z)));
                }
            }
            string Stat(List<double> x) { if (x.Count == 0) return "none"; x.Sort(); return "median " + S(Math.Round(x[x.Count / 2], 2)) + " m, 10% " + S(Math.Round(x[x.Count / 10], 2)) + " m, min " + S(Math.Round(x[0], 2)) + " m"; }
            Trace(b.bodyName + " scatter lowest points above surface (" + ours.Count + " cells): ours " + Stat(ours) + "; PQS " + Stat(stock));
            int plxq = PlanetScatter.ParallaxQuads;
            Trace(b.bodyName + " Parallax scatter quads: " + plxq);
            PlxDump(b);
            if (b.bodyName == "Kerbin") Check(near.Count > 0 || plxq > 0, "Kerbin: scatter spawns near the vessel with our surface drawn");
        }
        // dev: Parallax per-quad scatter data near the vessel (quadPlanetUVs + scatters per quad), same in planets-on and -off runs
        void PlxDump(CelestialBody b)
        {
            try
            {
                Type comp = null, mod = null;
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
                { comp = comp ?? a.GetType("Parallax.ScatterComponent"); mod = mod ?? a.GetType("Parallax.PQSMod_Parallax"); }
                if (comp == null) { Trace("PLX no Parallax"); return; }
                var sqd = (System.Collections.IDictionary)comp.GetField("scatterQuadData").GetValue(null);
                var uvd = (System.Collections.IDictionary)mod.GetField("quadPlanetUVs").GetValue(null);
                Vector3 vp = FlightGlobals.ActiveVessel.transform.position;
                var rows = new List<KeyValuePair<float, string>>();
                var tot = new Dictionary<string, int>();
                foreach (System.Collections.DictionaryEntry e in sqd)
                {
                    var q = (PQ)e.Key; if (q == null || q.sphereRoot != b.pqsController) continue;
                    float d = (q.transform.position - vp).magnitude;
                    var qs = (System.Collections.IList)e.Value.GetType().GetField("quadScatters", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).GetValue(e.Value);
                    var names = new List<string>();
                    foreach (object sd in qs)
                    {
                        object sc = sd.GetType().GetField("scatter").GetValue(sd);
                        string n = (string)sc.GetType().GetField("scatterName").GetValue(sc);
                        names.Add(n); tot[n] = tot.TryGetValue(n, out int c) ? c + 1 : 1;
                    }
                    var cb = (string[])e.Value.GetType().GetField("cornerBiomes", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(e.Value);
                    var uv = uvd.Contains(q) ? (Vector3[])uvd[q] : null;
                    string us = uv == null ? "none" : uv[0].ToString("F5") + " " + uv[112].ToString("F5") + " " + uv[224].ToString("F5") + " allow " + uv.Count(v => v.z > 0.5f);
                    Color[] col = q.mesh != null ? q.mesh.colors : null;
                    rows.Add(new KeyValuePair<float, string>(d, q.name + " sub " + q.subdivision + " d " + Math.Round(d) + " min/max " + Math.Round(q.meshVertMin, 1) + "/" + Math.Round(q.meshVertMax, 1)
                        + " uv " + us + " col112 " + (col != null && col.Length > 112 ? col[112].ToString() : "none") + " rot " + q.transform.rotation.eulerAngles
                        + " biomes " + string.Join(",", cb) + " blocked " + (e.Value.GetType().GetField("blockMapPQSMod").GetValue(e.Value) != null) + " scatters " + string.Join(",", names)));
                }
                Trace("PLX " + b.bodyName + " quads " + rows.Count + " totals " + string.Join(" ", tot.Select(k => k.Key + "=" + k.Value)));
                foreach (var r in rows.OrderBy(r => r.Key).Take(6)) Trace("PLX " + b.bodyName + " " + r.Value);
            }
            catch (Exception ex) { Trace("PLX dump failed " + ex); }
        }
    }

    /// <summary>From the flight scene's first frame: per frame, on every replaced body, the PQ quads that are drawn (renderer on,
    /// not forced off, active) and those that exist at all (built).</summary>
    public class StockFrameWatch : MonoBehaviour
    {
        public int FirstQuads = -1, Frames, FramesWithStock, FramesWithQuads, Most, MostBuilt, FirstClear = -1, LastWithStock = -1, ActiveSpheres;
        private readonly List<PQ> _q = new List<PQ>();
        private void LateUpdate()
        {
            if (!HighLogic.LoadedSceneIsFlight || FlightGlobals.Bodies == null) return;
            Frames++;
            int n = 0, built = 0;
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                if (b == null || b.pqsController == null || !PlanetSphere.Off(b.pqsController)) continue;
                b.pqsController.GetComponentsInChildren(true, _q);
                foreach (PQ q in _q)
                {
                    if (q.gameObject.activeInHierarchy || q.isBuilt) built++;
                    if (q.meshRenderer != null && q.meshRenderer.enabled && !q.meshRenderer.forceRenderingOff && q.gameObject.activeInHierarchy) n++;
                }
                if (b.pqsController.isActive || b.pqsController.isAlive) ActiveSpheres++;
            }
            if (n > 0) { FramesWithStock++; LastWithStock = Frames; } else if (FirstClear < 0) FirstClear = Frames;
            if (built > 0) { FramesWithQuads++; if (FirstQuads < 0) FirstQuads = Frames; }
            Most = Math.Max(Most, n); MostBuilt = Math.Max(MostBuilt, built);
        }
        public string Report() => Frames + " frames; drawn PQ in " + FramesWithStock + " (most " + Most + "), built PQ in " + FramesWithQuads + " (first frame " + FirstQuads + ", scene " + HighLogic.LoadedScene + ", most " + MostBuilt + "), sphere active/alive in " + ActiveSpheres;

    }
}
