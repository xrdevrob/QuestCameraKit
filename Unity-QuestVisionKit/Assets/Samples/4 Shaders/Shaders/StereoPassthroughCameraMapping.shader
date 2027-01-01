Shader "QuestCameraKit/CameraMapping/StereoPassthroughCameraMapping"
{
    Properties
    {
        _Tint("Tint", Color) = (0.2,0.55,1,1)
        _TintStrength("Tint Strength", Range(0, 1)) = 0.45
        _LeftUvOffset("Left UV Offset", Vector) = (0,0,0,0)
        _RightUvOffset("Right UV Offset", Vector) = (0,0,0,0)
        _PreviewEye("Preview Eye (0 Left, 1 Right)", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" "RenderType"="Opaque" }

        Pass
        {
            Name "StereoPassthroughMapping"
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "StereoPassthroughCamera.hlsl"

            float4 _Tint;
            float _TintStrength;
            float _PreviewEye;
            float2 _LeftUvOffset;
            float2 _RightUvOffset;

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                Varyings OUT;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                int eyeIndex = QckGetStereoEyeIndex(_PreviewEye);
                float4 projected = QckProjectStereoWorldPos(IN.worldPos, eyeIndex, _LeftUvOffset, _RightUvOffset);

                if (projected.w < 0.5)
                {
                    return half4(_Tint.rgb * 0.25, 1.0);
                }

                float2 uv = projected.xy;
                if (any(uv < 0.0) || any(uv > 1.0))
                {
                    discard;
                }

                half4 color = QckSampleStereoEye(eyeIndex, uv);
                half3 tintedRgb = lerp(color.rgb, color.rgb * _Tint.rgb, _TintStrength);
                return half4(tintedRgb, 1.0);
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/InternalErrorShader"
}
