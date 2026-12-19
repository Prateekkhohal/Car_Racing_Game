// Camera-facing additive glow quads for floodlight halos. Every vertex of a quad sits at the lamp centre; uv0 holds
// the corner (-1..1) and uv1.x the half-size in metres, so the quad is expanded in view space and always faces the
// camera. One static mesh, one draw, never culled by a particle system's bounds.
Shader "ApexLine/GlowBillboard"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        [HDR] _Color ("Color", Color) = (1, 1, 1, 1)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Blend One One
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST; float4 _Color;
            CBUFFER_END
            struct A { float4 pos : POSITION; float2 uv : TEXCOORD0; float2 size : TEXCOORD1; float4 col : COLOR; };
            struct V { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; float4 col : COLOR; float fog : TEXCOORD1; };
            V vert (A a)
            {
                V o;
                float3 c = TransformObjectToWorld(a.pos.xyz);
                float3 vs = TransformWorldToView(c);
                // pull the quad toward the camera a little, so it is not cut by the lamp housing
                vs += normalize(-vs) * min(a.size.x * .5, -vs.z * .3);
                vs.xy += a.uv * a.size.x;
                o.pos = TransformWViewToHClip(vs);
                o.uv = a.uv * .5 + .5;
                o.col = a.col;
                o.fog = ComputeFogFactor(o.pos.z);
                return o;
            }
            half4 frag (V i) : SV_Target
            {
                half4 t = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
                half3 c = t.rgb * t.a * _Color.rgb * i.col.rgb * i.col.a;
                c = MixFogColor(c, half3(0, 0, 0), i.fog);
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
