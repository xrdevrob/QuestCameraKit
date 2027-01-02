#ifndef QUESTCAMERAKIT_STEREO_PASSTHROUGH_CAMERA_INCLUDED
#define QUESTCAMERAKIT_STEREO_PASSTHROUGH_CAMERA_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

// Global stereo passthrough camera feed uniforms broadcast by StereoCameraMappingController.
// Using global properties lets any number of materials/objects render live stereo effects
// without mutating shared .mat assets in the Editor.
TEXTURE2D(_QCK_LeftTex);
SAMPLER(sampler_QCK_LeftTex);
TEXTURE2D(_QCK_RightTex);
SAMPLER(sampler_QCK_RightTex);

// Pre-filtered Dual-Kawase blurred stereo feeds (updated only on new camera frames).
TEXTURE2D(_QCK_LeftBlurTex);
SAMPLER(sampler_QCK_LeftBlurTex);
TEXTURE2D(_QCK_RightBlurTex);
SAMPLER(sampler_QCK_RightBlurTex);
float _QCK_BlurReady;

float3 _QCK_LeftCameraPos;
float3 _QCK_RightCameraPos;
float4x4 _QCK_LeftCameraRotationMatrix;
float4x4 _QCK_RightCameraRotationMatrix;

float2 _QCK_LeftFocalLength;
float2 _QCK_RightFocalLength;
float2 _QCK_LeftPrincipalPoint;
float2 _QCK_RightPrincipalPoint;
float2 _QCK_LeftSensorResolution;
float2 _QCK_RightSensorResolution;
float2 _QCK_LeftCurrentResolution;
float2 _QCK_RightCurrentResolution;
float2 _QCK_LeftUvOffset;
float2 _QCK_RightUvOffset;

int QckGetStereoEyeIndex(float previewEye)
{
    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED) || defined(UNITY_SINGLE_PASS_STEREO)
        return unity_StereoEyeIndex;
    #else
        return (int)round(saturate(previewEye));
    #endif
}

// Matches Meta.XR.PassthroughCameraAccess.WorldToViewportPoint (MRUK 210+):
// mirrors principalPoint.y to match the vertically flipped bottom-up PCA texture,
// then maps through the active sensor crop region.
float4 QckProjectToViewport(
    float3 worldPos,
    float3 cameraPos,
    float4x4 inverseCameraRotation,
    float2 focalLength,
    float2 principalPoint,
    float2 sensorResolution,
    float2 currentResolution)
{
    if (sensorResolution.x <= 0.0 || sensorResolution.y <= 0.0 ||
        currentResolution.x <= 0.0 || currentResolution.y <= 0.0)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    float3 localPos = mul(inverseCameraRotation, float4(worldPos - cameraPos, 1.0)).xyz;
    if (localPos.z <= 0.0001)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    float2 viewportPrincipalPoint = float2(principalPoint.x, sensorResolution.y - principalPoint.y);
    float2 sensorPoint = float2(
        (localPos.x / localPos.z) * focalLength.x + viewportPrincipalPoint.x,
        (localPos.y / localPos.z) * focalLength.y + viewportPrincipalPoint.y);

    float2 scaleFactor = currentResolution / sensorResolution;
    scaleFactor /= max(scaleFactor.x, scaleFactor.y);

    float2 cropMin = sensorResolution * (1.0 - scaleFactor) * 0.5;
    float2 cropSize = sensorResolution * scaleFactor;
    float2 uv = (sensorPoint - cropMin) / cropSize;

    return float4(uv, localPos.z, 1.0);
}

float4 QckProjectStereoWorldPos(float3 worldPos, int eyeIndex, float2 materialLeftOffset, float2 materialRightOffset)
{
    float4 projected = eyeIndex == 0
        ? QckProjectToViewport(
            worldPos,
            _QCK_LeftCameraPos,
            _QCK_LeftCameraRotationMatrix,
            _QCK_LeftFocalLength,
            _QCK_LeftPrincipalPoint,
            _QCK_LeftSensorResolution,
            _QCK_LeftCurrentResolution)
        : QckProjectToViewport(
            worldPos,
            _QCK_RightCameraPos,
            _QCK_RightCameraRotationMatrix,
            _QCK_RightFocalLength,
            _QCK_RightPrincipalPoint,
            _QCK_RightSensorResolution,
            _QCK_RightCurrentResolution);

    if (projected.w > 0.5)
    {
        float2 offset = eyeIndex == 0
            ? (_QCK_LeftUvOffset + materialLeftOffset)
            : (_QCK_RightUvOffset + materialRightOffset);
        projected.xy += offset;
    }

    return projected;
}

half4 QckSampleStereoEye(int eyeIndex, float2 uv)
{
    return eyeIndex == 0
        ? SAMPLE_TEXTURE2D(_QCK_LeftTex, sampler_QCK_LeftTex, uv)
        : SAMPLE_TEXTURE2D(_QCK_RightTex, sampler_QCK_RightTex, uv);
}

half4 QckSampleStereoEyeBlur(int eyeIndex, float2 uv)
{
    return eyeIndex == 0
        ? SAMPLE_TEXTURE2D(_QCK_LeftBlurTex, sampler_QCK_LeftBlurTex, uv)
        : SAMPLE_TEXTURE2D(_QCK_RightBlurTex, sampler_QCK_RightBlurTex, uv);
}

#endif
