Shader "QuestCameraKit/CameraMapping/StereoPassthroughFrostedGlass"
{
    Properties
    {
        [Header(VisionOS Glass Optics)]
        _FrostAmount("Blur Blend (0 Clear, 1 Frosted)", Range(0, 1)) = 1.0
        _GlassExposure("Transmission Exposure", Range(0.4, 1.35)) = 0.92
        _GlassFloor("Ambient Scatter Floor (Linear)", Range(0.0, 0.08)) = 0.036
        _Saturation("Color Vibrancy", Range(0.6, 2.0)) = 1.38
        _Tint("Neutral Frosted Veil", Color) = (1.0, 0.994, 0.986, 1.0)
        _TintStrength("Frosted Veil Blend", Range(0, 0.4)) = 0.125

        [Header(Polished Glass Reflection and Rim)]
        _EdgeTint("Specular Rim Color", Color) = (1.0, 0.992, 0.982, 1.0)
        _FresnelPower("Fresnel Power", Range(1.5, 8.0)) = 4.6
        _FresnelIntensity("Fresnel Sheen (Linear)", Range(0.0, 0.25)) = 0.032
        _SpecularPower("Specular Sharpness", Range(8.0, 128.0)) = 56.0
        _SpecularIntensity("Surface Specular (Linear)", Range(0.0, 0.2)) = 0.018

        [Header(Apple Squircle Corners and Chamfered Bevel)]
        _CornerRadius("Corner Radius (Height Fraction)", Range(0.01, 0.48)) = 0.054
        _RimWidth("Hairline Specular Width", Range(0.001, 0.02)) = 0.0032
        _RimTopHighlight("Top/Side Specular Rim (Linear)", Range(0.0, 0.6)) = 0.20
        _RimBaseHighlight("Bottom Specular Rim (Linear)", Range(0.0, 0.25)) = 0.055
        _InnerDepthShadow("Inner Chamfer Glow (Linear)", Range(0.0, 0.15)) = 0.044

        [Header(Optional Subtle Glass Refraction)]
        _RefractionStrength("Edge Bevel Refraction", Range(0.0, 0.01)) = 0.0022
        _FallbackBlurRadius("Fallback Blur Radius", Range(0.0, 0.02)) = 0.006

        [Header(Stereo Calibration)]
        _LeftUvOffset("Left UV Offset", Vector) = (0,0,0,0)
        _RightUvOffset("Right UV Offset", Vector) = (0,0,0,0)
        _PreviewEye("Preview Eye (0 Left, 1 Right)", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }

        Pass
        {
            Name "StereoPassthroughFrostedGlass"
            // Premultiplied alpha blending: inside the glass pane alpha = 1.0 so Quest 3 Underlay
            // Passthrough never bleeds sharp unblurred pixels through the glass, while the
            // anti-aliased squircle corners feather seamlessly onto real-world passthrough.
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "StereoPassthroughCamera.hlsl"

            float4 _Tint;
            float4 _EdgeTint;
            float _FrostAmount;
            float _GlassExposure;
            float _GlassFloor;
            float _Saturation;
            float _TintStrength;
            float _FresnelPower;
            float _FresnelIntensity;
            float _SpecularPower;
            float _SpecularIntensity;
            float _CornerRadius;
            float _RimWidth;
            float _RimTopHighlight;
            float _RimBaseHighlight;
            float _InnerDepthShadow;
            float _RefractionStrength;
            float _FallbackBlurRadius;
            float _PreviewEye;
            float2 _LeftUvOffset;
            float2 _RightUvOffset;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                float2 meshUv : TEXCOORD2;
                float panelAspect : TEXCOORD3;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                Varyings OUT;
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.worldPos = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.worldNormal = TransformObjectToWorldNormal(IN.normalOS);
                OUT.meshUv = IN.uv;

                float scaleX = length(float3(unity_ObjectToWorld._m00, unity_ObjectToWorld._m10, unity_ObjectToWorld._m20));
                float scaleY = length(float3(unity_ObjectToWorld._m01, unity_ObjectToWorld._m11, unity_ObjectToWorld._m21));
                OUT.panelAspect = scaleY > 1e-5 ? (scaleX / scaleY) : 1.0;
                return OUT;
            }

            // Aspect-corrected Apple continuous-curvature squircle SDF (unit height = 1.0, width = aspect).
            half RoundedGlassSdf(float2 uv, float aspect, float radius, out float2 edgeNormal2D)
            {
                float2 halfSize = float2(aspect * 0.5, 0.5);
                float2 p = (uv - 0.5) * float2(aspect, 1.0);
                float r = clamp(radius, 0.005, min(halfSize.x, halfSize.y) * 0.96);
                float2 inner = halfSize - r;
                float2 d = abs(p) - inner;
                float2 outside = max(d, 0.0);

                // Superellipse corner curve (p = 2.6) for Apple continuous-curvature squircle corners
                float outsideLen = 0.0;
                if (outside.x > 1e-5 || outside.y > 1e-5)
                {
                    float2 cn = outside / r;
                    outsideLen = r * pow(pow(max(cn.x, 1e-6), 2.6) + pow(max(cn.y, 1e-6), 2.6), 1.0 / 2.6);
                    float2 grad = float2(pow(max(cn.x, 1e-6), 1.6), pow(max(cn.y, 1e-6), 1.6));
                    edgeNormal2D = sign(p) * normalize(grad);
                }
                else
                {
                    edgeNormal2D = (d.x > d.y) ? float2(sign(p.x), 0.0) : float2(0.0, sign(p.y));
                }

                float insideDist = min(max(d.x, d.y), 0.0);
                return (half)(outsideLen + insideDist - r);
            }

            half3 SampleGlassPassthrough(int eyeIndex, float2 uv)
            {
                float2 clampedUv = clamp(uv, 0.002, 0.998);
                if (_QCK_BlurReady > 0.5)
                {
                    half3 blurCol = QckSampleStereoEyeBlur(eyeIndex, clampedUv).rgb;
                    if (_FrostAmount >= 0.99)
                    {
                        return blurCol;
                    }
                    half3 sharpCol = QckSampleStereoEye(eyeIndex, clampedUv).rgb;
                    return lerp(sharpCol, blurCol, (half)_FrostAmount);
                }

                // Fallback 5-tap blur when Dual-Kawase blur pyramid is not running
                float r = _FallbackBlurRadius * max(0.25, _FrostAmount);
                half3 acc = QckSampleStereoEye(eyeIndex, clampedUv).rgb * 2.0h;
                acc += QckSampleStereoEye(eyeIndex, clamp(clampedUv + float2( r,  r), 0.002, 0.998)).rgb;
                acc += QckSampleStereoEye(eyeIndex, clamp(clampedUv + float2(-r,  r), 0.002, 0.998)).rgb;
                acc += QckSampleStereoEye(eyeIndex, clamp(clampedUv + float2( r, -r), 0.002, 0.998)).rgb;
                acc += QckSampleStereoEye(eyeIndex, clamp(clampedUv + float2(-r, -r), 0.002, 0.998)).rgb;
                return acc * (1.0h / 6.0h);
            }

            half4 frag(Varyings IN, bool isFrontFace : SV_IsFrontFace) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 edgeNormal2D;
                half sdf = RoundedGlassSdf(IN.meshUv, IN.panelAspect, _CornerRadius, edgeNormal2D);
                half aa = max((half)fwidth(sdf), 0.0009h);
                half shapeAlpha = 1.0h - smoothstep(-aa, aa, sdf);
                if (shapeAlpha <= 0.005h)
                {
                    discard;
                }

                // Smooth polished glass normal with subtle curved edge bevel bending near the perimeter
                float3 N = normalize(IN.worldNormal) * (isFrontFace ? 1.0 : -1.0);
                float3 V = normalize(_WorldSpaceCameraPos.xyz - IN.worldPos);
                float3 upRef = abs(N.y) < 0.95 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
                float3 T = normalize(cross(N, upRef));
                float3 B = cross(T, N);

                // Two-stage visionOS physical chamfered glass rim:
                // 1) Razor-thin ~1.5 px outer specular catchlight
                // 2) Soft ~5-6 px inner glass-thickness chamfer glow (no dark shadow ring)
                half rimW = max((half)_RimWidth, aa * 1.4h);
                half rimMask = (1.0h - smoothstep(0.0h, rimW, -sdf)) * shapeAlpha;
                half innerChamferMask = smoothstep(-rimW * 5.2h, -rimW * 0.4h, sdf) * (1.0h - rimMask) * shapeAlpha;
                half bevelBand = smoothstep(-rimW * 5.2h, 0.0h, sdf);

                // Subtle lens-like edge refraction bending ONLY near the curved glass bevel
                float3 bevelN = normalize(N + (T * edgeNormal2D.x + B * edgeNormal2D.y) * (bevelBand * 0.24));
                float2 edgeRefractionUv = edgeNormal2D * (_RefractionStrength * (0.15 + 1.8 * bevelBand));

                int eyeIndex = QckGetStereoEyeIndex(_PreviewEye);
                float4 projected = QckProjectStereoWorldPos(IN.worldPos, eyeIndex, _LeftUvOffset, _RightUvOffset);

                half3 glassBase;
                half outAlpha = shapeAlpha;
                half envLuma = 0.12h;

                if (projected.w > 0.5 && all(projected.xy >= -0.08) && all(projected.xy <= 1.08))
                {
                    half3 blurred = SampleGlassPassthrough(eyeIndex, projected.xy + edgeRefractionUv);

                    // Apple Vision Pro luminous neutral-warm frosted glass transfer (Unity Linear space):
                    // transmits vivid wide-bokeh room colors cleanly (orange couch, green wall, warm lamps)
                    // with neutral frosted silica light-scatter and gentle highlight compression.
                    envLuma = dot(blurred, half3(0.2126h, 0.7152h, 0.0722h));
                    half3 vibrant = max(half3(0.0h, 0.0h, 0.0h), lerp(envLuma.xxx, blurred, (half)_Saturation));

                    // Soft shoulder keeps bright sunlit areas luminous without washing out faded room outlines
                    half3 transmitted = (vibrant * (half)_GlassExposure) / (1.0h + 0.18h * envLuma);

                    // Luminance-proportional frosted silica light-scatter:
                    // scales with actual ambient room light so faded tree branches, furniture silhouettes,
                    // and colors remain crisp & rich in indoor rooms while matching visionOS in sunlit rooms.
                    half roomLit = smoothstep(0.001h, 0.012h, envLuma);
                    half3 roomChroma = min(vibrant / max(envLuma, 0.03h), half3(1.5h, 1.5h, 1.5h));
                    half3 scatterColor = lerp((half3)_Tint.rgb, (half3)_Tint.rgb * roomChroma, 0.28h);
                    half scatterLift = lerp(0.006h, (half)_GlassFloor + 0.14h * envLuma, roomLit);
                    half3 frosted = transmitted + scatterColor * scatterLift;

                    // Subtle translucent neutral frost veil (gives physical frosted silica substance without opaque fog)
                    half milkyLuma = lerp(0.012h, 0.105h + 0.60h * envLuma, roomLit);
                    glassBase = lerp(frosted, (half3)_Tint.rgb * milkyLuma, (half)_TintStrength);
                }
                else
                {
                    // Luminous neutral frosted glass fallback when passthrough cameras are inactive (simulator)
                    half verticalGrad = lerp(0.06h, 0.10h, (half)IN.meshUv.y);
                    glassBase = (half3)_Tint.rgb * verticalGrad;
                    outAlpha = shapeAlpha * 0.76h;
                }

                // Ultra-smooth ambient glass face sheen (no artificial Phong blob)
                half ndotv = saturate((half)dot(bevelN, V));
                half fresnel = pow(1.0h - ndotv, (half)_FresnelPower) * (half)_FresnelIntensity;

                float3 L = normalize(float3(0.15, 0.92, -0.36));
                float3 H = normalize(L + V);
                half faceSpec = pow(saturate((half)dot(bevelN, H)), (half)_SpecularPower) * (half)_SpecularIntensity;

                half envAdapt = lerp(0.45h, 1.0h, smoothstep(0.002h, 0.04h, envLuma));
                half overheadGlow = smoothstep(0.25h, 1.0h, (half)IN.meshUv.y) * 0.011h * envAdapt;

                // VisionOS 2-stage specular glass rim:
                // Brightest along top edge & upper-right/left corners, subtle warm specular along bottom edge.
                half topAlign = saturate((half)edgeNormal2D.y * 0.5h + 0.5h);
                half sideCatch = abs((half)edgeNormal2D.x) * (0.45h + 0.55h * saturate((half)IN.meshUv.y));
                half rimWeight = saturate(max(topAlign * topAlign, sideCatch * 0.85h));

                half outerSpecular = rimMask * lerp((half)_RimBaseHighlight, (half)_RimTopHighlight, rimWeight) * envAdapt;
                half innerChamfer = innerChamferMask * (half)_InnerDepthShadow * lerp(0.35h, 1.0h, rimWeight) * envAdapt;

                half3 specularAndRim = (half3)_EdgeTint.rgb * (fresnel * envAdapt + faceSpec * envAdapt + overheadGlow + outerSpecular + innerChamfer);
                half3 finalColor = saturate(glassBase + specularAndRim);

                // Premultiplied output for clean Quest 3 Underlay Passthrough compositing
                return half4(finalColor * outAlpha, outAlpha);
            }
            ENDHLSL
        }
    }

    FallBack "Hidden/InternalErrorShader"
}
