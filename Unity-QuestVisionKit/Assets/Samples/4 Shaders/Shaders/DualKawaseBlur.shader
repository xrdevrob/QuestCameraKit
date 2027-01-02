Shader "Hidden/QuestCameraKit/DualKawaseBlur"
{
    Properties
    {
        _MainTex("Source", 2D) = "white" {}
        _Offset("Blur Spread", Float) = 1.0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);
        float4 _MainTex_TexelSize;
        float _Offset;

        struct Attributes
        {
            float4 positionOS : POSITION;
            float2 uv : TEXCOORD0;
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        Varyings Vert(Attributes IN)
        {
            Varyings OUT;
            OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
            OUT.uv = IN.uv;
            return OUT;
        }

        // Exact 17-tap isotropic Gaussian (sigma = 3.2) packed into 9 bilinear hardware fetches.
        half4 SeparableGaussian17(float2 uv, float2 axisStep)
        {
            half4 sum = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv) * 0.1256307h;

            float2 o1 = axisStep * 1.463444;
            float2 o2 = axisStep * 3.415373;
            float2 o3 = axisStep * 5.368860;
            float2 o4 = axisStep * 7.324663;

            sum += (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + o1, 0.001, 0.999)) +
                    SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv - o1, 0.001, 0.999))) * 0.2229847h;
            sum += (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + o2, 0.001, 0.999)) +
                    SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv - o2, 0.001, 0.999))) * 0.1384729h;
            sum += (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + o3, 0.001, 0.999)) +
                    SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv - o3, 0.001, 0.999))) * 0.0587253h;
            sum += (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv + o4, 0.001, 0.999)) +
                    SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, clamp(uv - o4, 0.001, 0.999))) * 0.0170017h;
            return sum;
        }
        ENDHLSL

        // Pass 0: Crisp 5-tap anti-aliased Downsample (1280x960 -> 640x480)
        Pass
        {
            Name "KawaseDown"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragDown

            half4 FragDown(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 hp = _MainTex_TexelSize.xy * 0.5 * _Offset;

                half4 sum = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv) * 4.0h;
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv - hp);
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + hp);
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(hp.x, -hp.y));
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv - float2(hp.x, -hp.y));
                return sum * 0.125h;
            }
            ENDHLSL
        }

        // Pass 1: Dual-Kawase 8-tap Tent Upsample
        Pass
        {
            Name "KawaseUp"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragUp

            half4 FragUp(Varyings IN) : SV_Target
            {
                float2 uv = IN.uv;
                float2 hp = _MainTex_TexelSize.xy * 0.5 * _Offset;

                half4 sum = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(-hp.x * 2.0, 0.0));
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(-hp.x, hp.y)) * 2.0h;
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(0.0, hp.y * 2.0));
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(hp.x, hp.y)) * 2.0h;
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(hp.x * 2.0, 0.0));
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(hp.x, -hp.y)) * 2.0h;
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(0.0, -hp.y * 2.0));
                sum += SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv + float2(-hp.x, -hp.y)) * 2.0h;
                return sum * (1.0h / 12.0h);
            }
            ENDHLSL
        }

        // Pass 2: High-Res Separable 17-Tap Gaussian Horizontal (9 bilinear fetches)
        Pass
        {
            Name "HighResGaussH"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragGaussH

            half4 FragGaussH(Varyings IN) : SV_Target
            {
                return SeparableGaussian17(IN.uv, float2(_MainTex_TexelSize.x * _Offset, 0.0));
            }
            ENDHLSL
        }

        // Pass 3: High-Res Separable 17-Tap Gaussian Vertical (9 bilinear fetches)
        Pass
        {
            Name "HighResGaussV"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment FragGaussV

            half4 FragGaussV(Varyings IN) : SV_Target
            {
                return SeparableGaussian17(IN.uv, float2(0.0, _MainTex_TexelSize.y * _Offset));
            }
            ENDHLSL
        }
    }
}
