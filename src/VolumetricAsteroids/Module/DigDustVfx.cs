using System;
using UnityEngine;

namespace VolumetricAsteroids
{
    /// <summary>
    /// Procedural dust/debris particle plume for digging drills and EVA tools. Emits bursts scaled by the removed rock
    /// volume, tinted from the local terrain/asteroid colour, with ballistic gravity in vacuum and billowy drag in atmosphere.
    /// Uses a shared procedural radial-gradient texture so no AssetBundle is required (works in stock KSP, Retooled, and Deferred).
    /// </summary>
    public sealed class DigDustVfx
    {
        private static Texture2D _tex;
        private static Material _mat;
        private readonly GameObject _go;
        private readonly ParticleSystem _ps;
        private ParticleSystem.EmitParams _emit;

        private DigDustVfx(GameObject go, ParticleSystem ps)
        {
            _go = go;
            _ps = ps;
        }

        public static DigDustVfx Attach(Transform head)
        {
            if (head == null) return null;
            EnsureMaterial();
            var go = new GameObject("VADigDust");
            go.transform.SetParent(head, false);
            go.transform.localPosition = Vector3.zero;
            go.transform.localRotation = Quaternion.identity;
            go.layer = 0;

            var ps = go.AddComponent<ParticleSystem>();
            var main = ps.main;
            main.playOnAwake = false;
            main.loop = false;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = 300;
            main.startLifetime = new ParticleSystem.MinMaxCurve(1.4f, 2.8f);
            main.startSize = new ParticleSystem.MinMaxCurve(0.4f, 1.2f);
            main.startSpeed = 0f;
            main.gravityModifier = 0f;

            var emission = ps.emission;
            emission.enabled = false;

            var shape = ps.shape;
            shape.enabled = false;

            var sizeLife = ps.sizeOverLifetime;
            sizeLife.enabled = true;
            var sizeCurve = new AnimationCurve(new Keyframe(0f, 0.35f), new Keyframe(0.35f, 1.1f), new Keyframe(1f, 2.2f));
            sizeLife.size = new ParticleSystem.MinMaxCurve(1f, sizeCurve);

            var colLife = ps.colorOverLifetime;
            colLife.enabled = true;
            var grad = new Gradient();
            grad.colorKeys = new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) };
            grad.alphaKeys = new[] { new GradientAlphaKey(0f, 0f), new GradientAlphaKey(0.65f, 0.12f), new GradientAlphaKey(0.35f, 0.65f), new GradientAlphaKey(0f, 1f) };
            colLife.color = new ParticleSystem.MinMaxGradient(grad);

            var limit = ps.limitVelocityOverLifetime;
            limit.enabled = true;
            limit.dampen = 0.08f;
            limit.limit = 12f;

            var force = ps.forceOverLifetime;
            force.enabled = true;
            force.space = ParticleSystemSimulationSpace.World;

            var rend = go.GetComponent<ParticleSystemRenderer>();
            rend.renderMode = ParticleSystemRenderMode.Billboard;
            rend.sharedMaterial = _mat;
            rend.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            rend.receiveShadows = false;

            ps.Play();
            return new DigDustVfx(go, ps);
        }

        /// <summary>Emits a dust burst scaled to the cut volume (m^3) from the drill tip, tinted with rockColor.</summary>
        public void Burst(Vector3 tip, Vector3 ejectDir, float digRadius, double cutVolumeM3, Color rockColor, Vessel vessel)
        {
            if (_ps == null) return;
            // Scale particle count and size smoothly with cut volume (VADrill ~0.15 m^3/cut -> ~6 puffs; VABoreHead ~2.5 m^3/cut -> ~24 puffs)
            float scale = Mathf.Clamp(Mathf.Pow((float)Math.Max(0.05, cutVolumeM3), 0.45f), 0.45f, 3.5f);
            int count = Mathf.Clamp(Mathf.RoundToInt(10f * scale), 4, 32);

            bool hasAtmo = vessel != null && vessel.staticPressurekPa > 0.05;
            var limit = _ps.limitVelocityOverLifetime;
            limit.dampen = hasAtmo ? 0.14f : 0.0f;

            Vector3 grav = vessel != null ? (Vector3)vessel.graviticAcceleration : Vector3.zero;
            var force = _ps.forceOverLifetime;
            // Dust settles slower than solid rocks in atmosphere, ballistically in vacuum
            Vector3 accel = hasAtmo ? grav * 0.25f : grav * 0.65f;
            force.x = accel.x; force.y = accel.y; force.z = accel.z;

            Vector3 up = ejectDir.sqrMagnitude > 1e-6f ? ejectDir.normalized : Vector3.up;
            Vector3 side1 = Vector3.Cross(up, Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 side2 = Vector3.Cross(up, side1);
            Vector3 baseVel = vessel != null ? (Vector3)vessel.srf_velocity : Vector3.zero;

            Color c = new Color(
                Mathf.Clamp01(rockColor.r * 0.95f + 0.08f),
                Mathf.Clamp01(rockColor.g * 0.95f + 0.08f),
                Mathf.Clamp01(rockColor.b * 0.95f + 0.08f),
                hasAtmo ? 0.55f : 0.42f);

            float spreadR = Mathf.Max(0.2f, digRadius * 0.65f);
            float baseSize = Mathf.Clamp(0.45f * Mathf.Sqrt(Mathf.Max(0.25f, digRadius)), 0.35f, 2.2f);
            for (int i = 0; i < count; i++)
            {
                float a = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
                float r = Mathf.Sqrt(UnityEngine.Random.value) * spreadR;
                Vector3 radial = side1 * Mathf.Cos(a) + side2 * Mathf.Sin(a);
                Vector3 pos = tip + radial * r;
                float ejectSpd = UnityEngine.Random.Range(1.2f, 3.8f) * Mathf.Sqrt(Mathf.Max(0.5f, digRadius));
                float outSpd = UnityEngine.Random.Range(0.8f, 2.8f) * Mathf.Sqrt(Mathf.Max(0.5f, digRadius));
                _emit.position = pos;
                _emit.velocity = baseVel + up * ejectSpd + radial * outSpd;
                _emit.startSize = baseSize * UnityEngine.Random.Range(0.7f, 1.45f);
                _emit.startLifetime = (hasAtmo ? 2.4f : 1.5f) * UnityEngine.Random.Range(0.7f, 1.3f);
                _emit.startColor = c;
                _emit.rotation = UnityEngine.Random.Range(0f, 360f);
                _emit.angularVelocity = UnityEngine.Random.Range(-45f, 45f);
                _ps.Emit(_emit, 1);
            }
        }

        public void Destroy()
        {
            if (_go != null) UnityEngine.Object.Destroy(_go);
        }

        private static void EnsureMaterial()
        {
            if (_tex == null)
            {
                const int N = 64;
                _tex = new Texture2D(N, N, TextureFormat.RGBA32, false);
                var px = new Color32[N * N];
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float dx = (x + 0.5f) / N * 2f - 1f;
                        float dy = (y + 0.5f) / N * 2f - 1f;
                        float d = Mathf.Sqrt(dx * dx + dy * dy);
                        float a = Mathf.Clamp01(1f - d);
                        a = a * a * (3f - 2f * a); // smoothstep soft puff
                        byte ab = (byte)(a * 255f);
                        px[y * N + x] = new Color32(255, 255, 255, ab);
                    }
                _tex.SetPixels32(px);
                _tex.Apply(false, true);
            }
            if (_mat == null)
            {
                Shader sh = Shader.Find("Particles/Standard Unlit")
                    ?? Shader.Find("Legacy Shaders/Particles/Alpha Blended")
                    ?? Shader.Find("KSP/Particles/Alpha Blended");
                _mat = new Material(sh);
                _mat.mainTexture = _tex;
                // Ensure alpha blending on Particles/Standard Unlit
                if (_mat.HasProperty("_Mode")) _mat.SetFloat("_Mode", 2f);
                if (_mat.HasProperty("_SrcBlend")) _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                if (_mat.HasProperty("_DstBlend")) _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                if (_mat.HasProperty("_ZWrite")) _mat.SetInt("_ZWrite", 0);
                _mat.renderQueue = 3000;
            }
        }
    }
}
