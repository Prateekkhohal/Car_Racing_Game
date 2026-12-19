// Wet asphalt reflection, added on top of the lit road. Samples the planar reflection (rendered by WetRoad) in screen
// space, smears it vertically the way a soaked track stretches every light toward the viewer, ripples it with rain,
// and weights it by Fresnel and a puddle mask (standing water mirrors, damp asphalt only glistens).
Shader "ApexLine/WetReflect"
{
    Properties
    {
        _ReflTex ("Reflection", 2D) = "black" {}
        _Noise ("Puddle (r) ripple (gb)", 2D) = "gray" {}
        _Strength ("Strength", Float) = 1
        _Smear ("Vertical smear", Float) = .006
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-60" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Blend One One
            ZWrite Off
            ZTest LEqual
            Cull Off
            Offset -1, -1
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_ReflTex); SAMPLER(sampler_ReflTex);
            TEXTURE2D(_Noise); SAMPLER(sampler_Noise);
            CBUFFER_START(UnityPerMaterial)
                float4 _ReflTex_ST; float4 _Noise_ST; float _Strength; float _Smear;
            CBUFFER_END

            struct A { float4 pos : POSITION; float4 col : COLOR; };
            struct V { float4 pos : SV_POSITION; float4 sp : TEXCOORD0; float3 wp : TEXCOORD1; float fog : TEXCOORD2; float edge : TEXCOORD3; };

            V vert (A a)
            {
                V o;
                float3 wp = TransformObjectToWorld(a.pos.xyz);
                o.pos = TransformWorldToHClip(wp);
                o.sp = ComputeScreenPos(o.pos);
                o.wp = wp;
                o.fog = ComputeFogFactor(o.pos.z);
                o.edge = a.col.a;
                return o;
            }

            half4 frag (V i) : SV_Target
            {
                float2 uv = i.sp.xy / i.sp.w;
                float puddle = SAMPLE_TEXTURE2D(_Noise, sampler_Noise, i.wp.xz * .021).r;
                float wet = smoothstep(.5, .6, puddle);
                // asphalt grain: a fine and a mid-scale noise break the damp sheen into patches, so the road reads as
                // rough wet aggregate with distinct puddles, not one polished mirror
                float fine = SAMPLE_TEXTURE2D(_Noise, sampler_Noise, i.wp.xz * 3.7).r;
                float mid = SAMPLE_TEXTURE2D(_Noise, sampler_Noise, i.wp.xz * .17 + 7.3).r;
                float damp = lerp(.1, .36, smoothstep(.3, .72, mid)) * (.45 + 1.1 * fine);
                float2 rip = SAMPLE_TEXTURE2D(_Noise, sampler_Noise, i.wp.xz * .55 + _Time.y * float2(.031, .047)).gb
                           + SAMPLE_TEXTURE2D(_Noise, sampler_Noise, i.wp.xz * .83 - _Time.y * float2(.043, .021)).gb;
                float2 d = (rip - 1.) * lerp(.010, .004, wet);
                d.x += (fine - .5) * .012 * (1. - wet);

                float3 V = normalize(_WorldSpaceCameraPos - i.wp);
                float fres = .06 + .94 * pow(1. - saturate(V.y), 4.);

                // vertical smear, longer on damp asphalt than in standing water; blurrier (higher mip) when damp
                float lod = lerp(1.3, .3, wet);
                float smear = _Smear * lerp(1.6, .7, wet);
                half3 c = 0; float ws = 0;
                [unroll] for (int k = -2; k <= 7; k++)
                {
                    float w = exp(-abs(k) * .38);
                    c += SAMPLE_TEXTURE2D_LOD(_ReflTex, sampler_ReflTex, uv + d + float2(0, -k * smear), lod).rgb * w;
                    ws += w;
                }
                c /= ws;
                c *= lerp(damp, 1.1, wet) * fres * _Strength * i.edge;
                c = MixFogColor(c, half3(0, 0, 0), i.fog);
                return half4(c, 1);
            }
            ENDHLSL
        }
    }
}
