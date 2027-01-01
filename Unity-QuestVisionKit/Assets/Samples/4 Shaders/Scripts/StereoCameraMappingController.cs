using System.Collections;
using Meta.XR;
using UnityEngine;

namespace QuestCameraKit.CameraMapping
{
    /// <summary>
    /// Broadcasts Left & Right PassthroughCameraAccess textures, poses, intrinsics, and calibration
    /// offsets to global shader uniforms consumed by StereoPassthroughCamera.hlsl.
    /// Any number of materials using the stereo shaders update live with zero .mat asset dirtying.
    /// </summary>
    public class StereoCameraMappingController : MonoBehaviour
    {
        [SerializeField] private PassthroughCameraAccess leftCameraAccess;
        [SerializeField] private PassthroughCameraAccess rightCameraAccess;

        [Header("Per-Eye UV Offset")]
        [SerializeField, Range(-0.2f, 0.2f)] private float leftUvOffsetX;
        [SerializeField, Range(-0.2f, 0.2f)] private float leftUvOffsetY;
        [SerializeField, Range(-0.2f, 0.2f)] private float rightUvOffsetX;
        [SerializeField, Range(-0.2f, 0.2f)] private float rightUvOffsetY;

        private static readonly int LeftTexId = Shader.PropertyToID("_QCK_LeftTex");
        private static readonly int RightTexId = Shader.PropertyToID("_QCK_RightTex");

        private static readonly int LeftCameraPosId = Shader.PropertyToID("_QCK_LeftCameraPos");
        private static readonly int RightCameraPosId = Shader.PropertyToID("_QCK_RightCameraPos");
        private static readonly int LeftCameraRotationMatrixId = Shader.PropertyToID("_QCK_LeftCameraRotationMatrix");
        private static readonly int RightCameraRotationMatrixId = Shader.PropertyToID("_QCK_RightCameraRotationMatrix");

        private static readonly int LeftFocalLengthId = Shader.PropertyToID("_QCK_LeftFocalLength");
        private static readonly int RightFocalLengthId = Shader.PropertyToID("_QCK_RightFocalLength");
        private static readonly int LeftPrincipalPointId = Shader.PropertyToID("_QCK_LeftPrincipalPoint");
        private static readonly int RightPrincipalPointId = Shader.PropertyToID("_QCK_RightPrincipalPoint");

        private static readonly int LeftSensorResolutionId = Shader.PropertyToID("_QCK_LeftSensorResolution");
        private static readonly int RightSensorResolutionId = Shader.PropertyToID("_QCK_RightSensorResolution");
        private static readonly int LeftCurrentResolutionId = Shader.PropertyToID("_QCK_LeftCurrentResolution");
        private static readonly int RightCurrentResolutionId = Shader.PropertyToID("_QCK_RightCurrentResolution");
        private static readonly int LeftUvOffsetId = Shader.PropertyToID("_QCK_LeftUvOffset");
        private static readonly int RightUvOffsetId = Shader.PropertyToID("_QCK_RightUvOffset");

        private IEnumerator Start()
        {
            QuestPermissionHelper.RequestStartupCameraAndScenePermissionsOnce();
            leftCameraAccess = ResolveCamera(leftCameraAccess, PassthroughCameraAccess.CameraPositionType.Left);
            rightCameraAccess = ResolveCamera(rightCameraAccess, PassthroughCameraAccess.CameraPositionType.Right);

            if (!leftCameraAccess || !rightCameraAccess)
            {
                Debug.LogError("[StereoCameraMappingController] Left and Right PassthroughCameraAccess components are required.");
                yield break;
            }

            yield return new WaitUntil(() => !this || (leftCameraAccess && rightCameraAccess && leftCameraAccess.IsPlaying && rightCameraAccess.IsPlaying));
            if (!this || !leftCameraAccess || !rightCameraAccess) yield break;

            PublishAllGlobals();
        }

        private void Update()
        {
            if (!leftCameraAccess || !rightCameraAccess || !leftCameraAccess.IsPlaying || !rightCameraAccess.IsPlaying)
            {
                return;
            }

            PublishAllGlobals();
        }

        private void OnDisable()
        {
            Shader.SetGlobalVector(LeftSensorResolutionId, Vector4.zero);
            Shader.SetGlobalVector(RightSensorResolutionId, Vector4.zero);
        }

        private void PublishAllGlobals()
        {
            Shader.SetGlobalVector(LeftUvOffsetId, new Vector4(leftUvOffsetX, leftUvOffsetY, 0f, 0f));
            Shader.SetGlobalVector(RightUvOffsetId, new Vector4(rightUvOffsetX, rightUvOffsetY, 0f, 0f));

            var leftTexture = leftCameraAccess.GetTexture();
            if (leftTexture) Shader.SetGlobalTexture(LeftTexId, leftTexture);

            var rightTexture = rightCameraAccess.GetTexture();
            if (rightTexture) Shader.SetGlobalTexture(RightTexId, rightTexture);

            PublishEyeData(leftCameraAccess, true);
            PublishEyeData(rightCameraAccess, false);
        }

        private static void PublishEyeData(PassthroughCameraAccess cameraAccess, bool leftEye)
        {
            var pose = cameraAccess.GetCameraPose();
            var intrinsics = cameraAccess.Intrinsics;
            var currentResolution = cameraAccess.CurrentResolution;

            Shader.SetGlobalVector(leftEye ? LeftCameraPosId : RightCameraPosId, pose.position);
            Shader.SetGlobalMatrix(leftEye ? LeftCameraRotationMatrixId : RightCameraRotationMatrixId, Matrix4x4.Rotate(Quaternion.Inverse(pose.rotation)));
            Shader.SetGlobalVector(leftEye ? LeftFocalLengthId : RightFocalLengthId, intrinsics.FocalLength);
            Shader.SetGlobalVector(leftEye ? LeftPrincipalPointId : RightPrincipalPointId, intrinsics.PrincipalPoint);
            Shader.SetGlobalVector(leftEye ? LeftSensorResolutionId : RightSensorResolutionId, new Vector4(intrinsics.SensorResolution.x, intrinsics.SensorResolution.y, 0f, 0f));
            Shader.SetGlobalVector(leftEye ? LeftCurrentResolutionId : RightCurrentResolutionId, new Vector4(currentResolution.x, currentResolution.y, 0f, 0f));
        }

        private static PassthroughCameraAccess ResolveCamera(PassthroughCameraAccess configuredAccess, PassthroughCameraAccess.CameraPositionType cameraPosition)
        {
            if (configuredAccess)
            {
                if (configuredAccess.CameraPosition == cameraPosition)
                {
                    return configuredAccess;
                }

                Debug.LogWarning($"[StereoCameraMappingController] Assigned camera has position {configuredAccess.CameraPosition} but {cameraPosition} was expected.");
            }

            var allCameras = FindObjectsByType<PassthroughCameraAccess>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            foreach (var cameraAccess in allCameras)
            {
                if (cameraAccess && cameraAccess.CameraPosition == cameraPosition)
                {
                    return cameraAccess;
                }
            }

            return null;
        }
    }
}
