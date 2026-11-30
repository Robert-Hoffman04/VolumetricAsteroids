// NEVER COMPILED. Written without a Unity editor; expect errors. See docs/RENDERING.md.
// Property names match stock's "Comet" and "Asteroid Emissive" shaders, so their materials' textures and colours carry over.
// Mesh: uv = (1 - dot(direction from centre, normal), relative height), colour = openness (1 outside, 0.25 deep inside).
// Object-space positions are relative to multiples of 1000 m, so object space is continuous across meshes.
Shader "VolumetricAsteroids/Rock"
{
    Properties
    {
        _lowTex ("Rock (RGB low/mid/high, A steep)", 2D) = "gray" {}
        _BumpMap ("Normal map", 2D) = "bump" {}
        _lowNearTiling ("Tiling", Float) = 1
        _lowColor ("Low colour", Color) = (0.31, 0.3, 0.3, 1)
        _midColor ("Middle colour", Color) = (0.7, 0.69, 0.67, 1)
        _highColor ("High colour", Color) = (0.66, 0.64, 0.63, 1)
        _emissiveColor ("Emissive (A = boost)", Color) = (0, 0, 0, 0)
        _RimColor ("Highlight", Color) = (0, 0, 0, 0)
        _RimFalloff ("Highlight falloff", Float) = 2
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" }
        CGPROGRAM
        #pragma surface surf Lambert vertex:vert fullforwardshadows addshadow
        #pragma target 3.5
        sampler2D _lowTex, _BumpMap;
        float _lowNearTiling, _RimFalloff;
        fixed4 _lowColor, _midColor, _highColor, _emissiveColor, _RimColor;

        struct Input { float3 pos; float3 nrm; float2 shape; float open; float3 viewDir; INTERNAL_DATA };

        void vert(inout appdata_full v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            o.pos = v.vertex.xyz; o.nrm = v.normal; o.shape = v.texcoord.xy; o.open = v.color.r;
            v.tangent = float4(normalize(cross(v.normal, abs(v.normal.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0))), 1);
        }

        void surf(Input i, inout SurfaceOutput o)
        {
            float3 w = pow(abs(normalize(i.nrm)), 4); w /= w.x + w.y + w.z;
            float3 p = i.pos * _lowNearTiling;
            fixed4 t = tex2D(_lowTex, p.zy) * w.x + tex2D(_lowTex, p.xz) * w.y + tex2D(_lowTex, p.xy) * w.z;
            fixed3 tint = lerp(_lowColor.rgb, _midColor.rgb, smoothstep(0.05, 0.57, i.shape.y));
            tint = lerp(tint, _highColor.rgb, smoothstep(0.67, 0.99, i.shape.y));
            fixed rock = lerp(t.g, t.a, saturate(i.shape.x * 2));
            float ambient = i.open * i.open; // deep rock gets less ambient light
            o.Albedo = rock * tint * lerp(0.5, 1, i.open);
            float rim = pow(1 - saturate(dot(normalize(i.viewDir), o.Normal)), _RimFalloff);
            o.Emission = _emissiveColor.rgb * _emissiveColor.a * t.r + _RimColor.rgb * _RimColor.a * rim;
            // Lambert adds ambient light after this function; take out the part that can't reach the inside.
            o.Emission -= o.Albedo * ShadeSH9(float4(UnityObjectToWorldNormal(i.nrm), 1)) * (1 - ambient);
        }
        ENDCG
    }
    Fallback "Diffuse"
}
