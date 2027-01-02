using System;
using System.Collections;
using Meta.XR;
using UnityEngine;
using UnityEngine.InputSystem;

namespace QuestCameraKit.CameraMapping
{
    /// <summary>
    /// Broadcasts Left & Right PassthroughCameraAccess textures, poses, intrinsics, calibration
    /// offsets, and Dual-Kawase pre-blurred stereo textures to global shader uniforms consumed
    /// by StereoPassthroughCamera.hlsl. Runs blur updates only when a new camera frame arrives
    /// so optical frosted glass renders cleanly at 90 FPS on Quest 3 / 3S.
    /// </summary>
    public class StereoCameraMappingController : MonoBehaviour
    {
        [SerializeField] private PassthroughCameraAccess leftCameraAccess;
        [SerializeField] private PassthroughCameraAccess rightCameraAccess;

        [Header("Display Performance")]
        [Tooltip("Target Quest display refresh rate (Hz). Applied when supported by the headset.")]
        [SerializeField] private float targetRefreshRate = 90f;

        [Header("High-Res Frosted Glass Blur")]
        [SerializeField] private bool enableKawaseBlur = true;
        [SerializeField] private Shader kawaseBlurShader;
        [SerializeField, Range(0.4f, 3.0f)] private float blurSpread = 1.45f;
        [SerializeField, Range(1, 4)] private int downsampleDivider = 2;

        [Header("Per-Eye UV Offset")]
        [SerializeField, Range(-0.2f, 0.2f)] private float leftUvOffsetX;
        [SerializeField, Range(-0.2f, 0.2f)] private float leftUvOffsetY;
        [SerializeField, Range(-0.2f, 0.2f)] private float rightUvOffsetX;
        [SerializeField, Range(-0.2f, 0.2f)] private float rightUvOffsetY;

        private sealed class EyeBlurPyramid
        {
            public RenderTexture Ping;
            public RenderTexture Pong;
            public DateTime LastTimestamp;
            public int SourceWidth;
            public int SourceHeight;

            public void EnsureAllocated(int width, int height, int divider)
            {
                var div = Mathf.Clamp(divider, 1, 4);
                var bW = Mathf.Max(160, width / div);
                var bH = Mathf.Max(120, height / div);

                if (Ping && Ping.width == bW && Ping.height == bH &&
                    Pong && Pong.width == bW && Pong.height == bH)
                {
                    return;
                }

                Release();
                Ping = CreateRt(bW, bH, "QCK_BlurHalfA");
                Pong = CreateRt(bW, bH, "QCK_BlurHalfB");
                SourceWidth = width;
                SourceHeight = height;
                LastTimestamp = default;
            }

            public void Release()
            {
                ReleaseRt(ref Ping);
                ReleaseRt(ref Pong);
                LastTimestamp = default;
            }

            private static void ReleaseRt(ref RenderTexture rt)
            {
                if (!rt) return;
                rt.Release();
                Destroy(rt);
                rt = null;
            }

            private static RenderTexture CreateRt(int w, int h, string name)
            {
                var rt = new RenderTexture(w, h, 0, RenderTextureFormat.Default)
                {
                    name = name,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    useMipMap = false,
                    autoGenerateMips = false
                };
                rt.Create();
                return rt;
            }
        }

        private Material _blurMaterial;
        private readonly EyeBlurPyramid _leftBlur = new();
        private readonly EyeBlurPyramid _rightBlur = new();
        private float _appliedRefreshRate;
        private bool _galleryMode;
        private GameObject _mappingPanel;
        private GameObject _wavyPanel;
        private GameObject _frostedCaption;
        private Transform _frostedSurface;
        private Vector3 _soloFrostedScale = new(1.4f, 0.82f, 1f);
        private static readonly Vector3 GalleryPanelScale = new(0.62f, 0.46f, 1f);

        public float AppliedRefreshRate
        {
            get
            {
                try
                {
                    var live = OVRPlugin.systemDisplayFrequency;
                    return live > 0f ? live : _appliedRefreshRate;
                }
                catch
                {
                    return _appliedRefreshRate;
                }
            }
        }
        public bool IsBlurReady => _blurMaterial != null && _leftBlur.Ping != null && _rightBlur.Ping != null;

        private static readonly int LeftTexId = Shader.PropertyToID("_QCK_LeftTex");
        private static readonly int RightTexId = Shader.PropertyToID("_QCK_RightTex");
        private static readonly int LeftBlurTexId = Shader.PropertyToID("_QCK_LeftBlurTex");
        private static readonly int RightBlurTexId = Shader.PropertyToID("_QCK_RightBlurTex");
        private static readonly int BlurReadyId = Shader.PropertyToID("_QCK_BlurReady");
        private static readonly int BlurOffsetId = Shader.PropertyToID("_Offset");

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
            ApplyTargetRefreshRate();
            InitBlurMaterial();
            BindShowcasePanels();

            leftCameraAccess = ResolveCamera(leftCameraAccess, PassthroughCameraAccess.CameraPositionType.Left);
            rightCameraAccess = ResolveCamera(rightCameraAccess, PassthroughCameraAccess.CameraPositionType.Right);

            Debug.Log($"[StereoCameraMappingController] Ready (targetHz={targetRefreshRate:F0}, appliedHz={_appliedRefreshRate:F0}, kawaseBlur={_blurMaterial != null}).");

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
            if (QuestXRInput.GetPrimaryActionDown() || Keyboard.current?.spaceKey.wasPressedThisFrame == true)
            {
                ToggleShowcaseLayout();
            }

            if (!leftCameraAccess || !rightCameraAccess || !leftCameraAccess.IsPlaying || !rightCameraAccess.IsPlaying)
            {
                return;
            }

            PublishAllGlobals();
        }

        private void BindShowcasePanels()
        {
            var gallery = GameObject.Find("Stereo Shader Gallery")?.transform;
            if (!gallery) return;
            _mappingPanel = gallery.Find("1. Stereo Camera Mapping")?.gameObject;
            _wavyPanel = gallery.Find("3. Wavy Portal")?.gameObject;
            var frosted = gallery.Find("2. Frosted Glass");
            if (frosted)
            {
                _frostedCaption = frosted.Find("Caption")?.gameObject;
                _frostedSurface = frosted.Find("Surface");
                if (_frostedSurface) _soloFrostedScale = _frostedSurface.localScale;
            }
            _galleryMode = (_mappingPanel && _mappingPanel.activeSelf) || (_wavyPanel && _wavyPanel.activeSelf);
        }

        public void ToggleShowcaseLayout()
        {
            _galleryMode = !_galleryMode;
            if (_mappingPanel) _mappingPanel.SetActive(_galleryMode);
            if (_wavyPanel) _wavyPanel.SetActive(_galleryMode);
            if (_frostedCaption) _frostedCaption.SetActive(_galleryMode);
            if (_frostedSurface) _frostedSurface.localScale = _galleryMode ? GalleryPanelScale : _soloFrostedScale;
            Debug.Log($"[StereoCameraMappingController] Showcase mode: {(_galleryMode ? "3-Panel Gallery" : "Solo VisionOS Frosted Glass")}");
        }

        private void OnDisable()
        {
            Shader.SetGlobalVector(LeftSensorResolutionId, Vector4.zero);
            Shader.SetGlobalVector(RightSensorResolutionId, Vector4.zero);
            Shader.SetGlobalFloat(BlurReadyId, 0f);
            _leftBlur.Release();
            _rightBlur.Release();
        }

        private void OnDestroy()
        {
            _leftBlur.Release();
            _rightBlur.Release();
            if (_blurMaterial)
            {
                Destroy(_blurMaterial);
                _blurMaterial = null;
            }
        }

        private void ApplyTargetRefreshRate()
        {
            if (targetRefreshRate <= 0f) return;
            try
            {
                var available = OVRPlugin.systemDisplayFrequenciesAvailable;
                if (available == null || available.Length == 0) return;

                var best = available[0];
                var bestDiff = Mathf.Abs(best - targetRefreshRate);
                for (var i = 1; i < available.Length; i++)
                {
                    var diff = Mathf.Abs(available[i] - targetRefreshRate);
                    if (diff < bestDiff)
                    {
                        best = available[i];
                        bestDiff = diff;
                    }
                }

                OVRPlugin.systemDisplayFrequency = best;
                _appliedRefreshRate = OVRPlugin.systemDisplayFrequency;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[StereoCameraMappingController] Could not set display refresh rate: {e.Message}");
            }
        }

        private void InitBlurMaterial()
        {
            Shader.SetGlobalFloat(BlurReadyId, 0f);
            if (!enableKawaseBlur) return;

            var shader = kawaseBlurShader ? kawaseBlurShader : Shader.Find("Hidden/QuestCameraKit/DualKawaseBlur");
            if (!shader)
            {
                Debug.LogWarning("[StereoCameraMappingController] DualKawaseBlur shader not found; frosted glass will use fallback sampling.");
                return;
            }

            _blurMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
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

            if (enableKawaseBlur && _blurMaterial && leftTexture && rightTexture)
            {
                UpdateBlurPyramid(leftTexture, leftCameraAccess.Timestamp, _leftBlur, LeftBlurTexId);
                UpdateBlurPyramid(rightTexture, rightCameraAccess.Timestamp, _rightBlur, RightBlurTexId);
                Shader.SetGlobalFloat(BlurReadyId, _leftBlur.Ping && _rightBlur.Ping ? 1f : 0f);
            }
            else
            {
                Shader.SetGlobalFloat(BlurReadyId, 0f);
            }
        }

        private void UpdateBlurPyramid(Texture source, DateTime timestamp, EyeBlurPyramid pyramid, int globalTexId)
        {
            pyramid.EnsureAllocated(source.width, source.height, downsampleDivider);
            if (timestamp != default && timestamp == pyramid.LastTimestamp && pyramid.Ping != null)
            {
                return;
            }

            pyramid.LastTimestamp = timestamp;
            var spread = Mathf.Clamp(blurSpread, 0.4f, 3.0f);

            // High-res 640x480 2-stage separable 17-tap isotropic Gaussian (camera-rate only):
            // Never drops below half camera resolution so faded room silhouettes & outlines stay
            // crisp and high-definition like Apple Vision Pro glass instead of low-res blobs.
            _blurMaterial.SetFloat(BlurOffsetId, 1.0f);
            Graphics.Blit(source, pyramid.Ping, _blurMaterial, 0);

            _blurMaterial.SetFloat(BlurOffsetId, spread);
            Graphics.Blit(pyramid.Ping, pyramid.Pong, _blurMaterial, 2);
            Graphics.Blit(pyramid.Pong, pyramid.Ping, _blurMaterial, 3);

            _blurMaterial.SetFloat(BlurOffsetId, spread * 1.45f);
            Graphics.Blit(pyramid.Ping, pyramid.Pong, _blurMaterial, 2);
            Graphics.Blit(pyramid.Pong, pyramid.Ping, _blurMaterial, 3);

            Shader.SetGlobalTexture(globalTexId, pyramid.Ping);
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
