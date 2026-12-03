using System.Collections.Generic;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// For finding drawing faults: the report key writes the state of every loaded rock's surface pieces and every camera to the
    /// log, and takes a screenshot with the same number. Off unless reportKey is set in Settings.cfg.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class SurfaceReport : MonoBehaviour
    {
        private static int _count;

        private void Update()
        {
            if (Settings.ReportKey == KeyCode.None || !Input.GetKeyDown(Settings.ReportKey) || FlightCamera.fetch == null) return;
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) Renew();
            else Write();
        }

        /// <summary>Every rock's shown pieces get brand-new meshes; then a report (with its screenshot) a few frames later.</summary>
        public static void Renew()
        {
            int n = 0;
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                var m = v != null && v.rootPart != null ? v.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>() : null;
                if (m != null && m.Surface != null) n += m.Surface.Renew();
            }
            Debug.Log("[VolumetricAsteroids] renewed " + n + " surface meshes by hand; report follows");
            ScreenMessages.PostScreenMessage("Volumetric Asteroids: " + n + " surface meshes renewed", 3f, ScreenMessageStyle.UPPER_CENTER);
            FindObjectOfType<SurfaceReport>()?.StartCoroutine(Later());
        }

        private static System.Collections.IEnumerator Later()
        {
            for (int i = 0; i < 5; i++) yield return null;
            Write();
        }

        // Draws the view twice off-screen: with the game's own camera (its command buffers and image effects run too) and with a
        // plain copy of it. Pixels where the plain one has something and the game's camera has nothing are lost by that camera.
        private static string Compare(Camera main)
        {
            int w = Screen.width / 2, h = Screen.height / 2;
            var rt = new RenderTexture(w, h, 24);
            var read = new Texture2D(w, h, TextureFormat.RGB24, false);
            Color32[] Draw(Camera c)
            {
                RenderTexture keep = c.targetTexture;
                RenderTexture.active = rt;
                GL.Clear(true, true, new Color(1, 0, 1));
                c.targetTexture = rt;
                c.Render();
                c.targetTexture = keep;
                RenderTexture.active = rt;
                read.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                RenderTexture.active = null;
                return read.GetPixels32();
            }
            string result;
            try
            {
                Color32[] own = Draw(main);
                var copy = new GameObject("report eye").AddComponent<Camera>();
                copy.enabled = false;
                copy.CopyFrom(main);
                copy.clearFlags = CameraClearFlags.Depth;
                Color32[] plain = Draw(copy);
                Object.Destroy(copy.gameObject);
                int there = 0, lost = 0, extra = 0;
                for (int i = 0; i < plain.Length; i++)
                {
                    bool a = !(plain[i].r > 250 && plain[i].g < 5 && plain[i].b > 250), b = !(own[i].r > 250 && own[i].g < 5 && own[i].b > 250);
                    if (a) there++;
                    if (a && !b) lost++;
                    if (b && !a) extra++;
                }
                result = "off-screen drawing at " + w + "x" + h + ": plain camera covers " + there + " px; the game's camera has nothing at " + lost + " of them, and something at " + extra + " others";
            }
            catch (System.Exception e) { result = "off-screen drawing failed: " + e.Message; }
            Object.Destroy(rt); Object.Destroy(read);
            return result;
        }

        // The near and far planes a perspective projection matrix really has, which a mod setting the matrix can change.
        public static string Planes(Matrix4x4 p)
        {
            if (p.m32 == 0) return "orthographic";
            double n = p.m23 / (p.m22 - 1), f = p.m23 / (p.m22 + 1);
            return "near " + n.ToString("G4") + ", far " + f.ToString("G4");
        }

        private static IEnumerable<string> Hooks(Camera c)
        {
            foreach (UnityEngine.Rendering.CameraEvent e in System.Enum.GetValues(typeof(UnityEngine.Rendering.CameraEvent)))
                foreach (UnityEngine.Rendering.CommandBuffer b in c.GetCommandBuffers(e)) yield return "  command buffer at " + e + ": " + b.name + " (" + b.sizeInBytes + " bytes)";
            foreach (Behaviour b in c.GetComponents<Behaviour>()) yield return "  component " + b.GetType().FullName + (b.enabled ? "" : " (off)");
        }

        /// <summary>Writes a report now; returns its lines.</summary>
        public static List<string> Write()
        {
            int number = ++_count;
            string tag = "[VolumetricAsteroids] report " + number + ": ";
            var lines = new List<string>();
            Camera eye = FlightCamera.fetch.mainCamera;
            // with the report's own screen message out of the picture, and the screenshot first
            ScreenCapture.CaptureScreenshot(KSPUtil.ApplicationRootPath + "volasteroids-report-" + number + ".png");
            lines.Add("screenshot volasteroids-report-" + number + ".png; quality " + QualitySettings.GetQualityLevel() + ", textures at 1/" + (1 << QualitySettings.masterTextureLimit)
                + ", " + Screen.width + "x" + Screen.height + ", graphics memory " + SystemInfo.graphicsMemorySize + " MB");
            foreach (Camera c in Camera.allCameras)
                lines.Add("camera " + c.name + ": depth " + c.depth + ", near " + c.nearClipPlane + ", far " + c.farClipPlane + ", from its projection matrix " + Planes(c.projectionMatrix) + ", mask " + c.cullingMask + ", position " + c.transform.position.ToString("F1")
                    + ", rendering path " + c.actualRenderingPath + ", target " + (c.targetTexture != null ? c.targetTexture.name : "screen"));
            foreach (Camera c in Camera.allCameras) if (c == eye || c.name == "Camera 01") lines.AddRange(Hooks(c));
            lines.Add(Compare(eye));
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == null || v.rootPart == null) continue;
                var m = v.rootPart.FindModuleImplementing<ModuleVolumetricAsteroid>();
                if (m == null) continue;
                lines.Add("rock " + v.vesselName + ": shown " + m.Shown + ", back on stock " + m.HasFailed + ", error " + (m.Error ?? "none") + ", recipe " + m.RecipeName
                    + ", stock renderer " + (m.StockRenderer != null && m.StockRenderer.enabled) + ", " + ((Vector3)(v.transform.position - eye.transform.position)).magnitude.ToString("F1") + " m from the camera"
                    + ", packed " + v.packed + ", world position " + v.transform.position.ToString("F1"));
                if (m.Surface != null) { lines.AddRange(m.Surface.Report(eye)); lines.AddRange(m.Surface.DrawCheck(eye)); }
            }
            foreach (string l in lines) Debug.Log(tag + l);
            ScreenMessages.PostScreenMessage("Volumetric Asteroids: report " + number + " written to the log", 3f, ScreenMessageStyle.UPPER_CENTER);
            return lines;
        }
    }
}
