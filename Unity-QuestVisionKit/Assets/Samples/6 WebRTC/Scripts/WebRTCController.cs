using System.Collections;
using Meta.XR;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
#if WEBRTC_ENABLED
using SimpleWebRTC;
#endif

namespace QuestCameraKit.WebRTC
{
    public class WebRTCController : MonoBehaviour
    {
        [SerializeField] private PassthroughCameraAccess cameraAccess;
        [SerializeField] private RawImage canvasRawImage;
        [SerializeField] private GameObject connectionGameObject;
        [SerializeField] private bool adaptFovToCustomValue;
        [SerializeField] private float customFovValue;
        [SerializeField] private Camera[] streamingCameras;

#if WEBRTC_ENABLED
        private Texture _cameraTexture;
        private WebRTCConnection _webRTCConnection;

        private IEnumerator Start()
        {
            QuestPermissionHelper.RequestStartupCameraAndScenePermissionsOnce();
            cameraAccess = ResolveCameraAccess(cameraAccess);
            if (!cameraAccess || !connectionGameObject || !canvasRawImage)
            {
                Debug.LogError("[WebRTCController] Assign camera, connection and preview references.");
                enabled = false;
                yield break;
            }

            _webRTCConnection = connectionGameObject.GetComponent<WebRTCConnection>();
            if (!_webRTCConnection)
            {
                Debug.LogError("[WebRTCController] WebRTCConnection component not found on connectionGameObject.");
                enabled = false;
                yield break;
            }

            yield return new WaitUntil(() => !cameraAccess || cameraAccess.IsPlaying);
            if (!cameraAccess)
            {
                Debug.LogWarning("[WebRTCController] Passthrough camera unavailable.");
                yield break;
            }

            _cameraTexture = cameraAccess.GetTexture();
            canvasRawImage.texture = _cameraTexture;
        }

        private void Update()
        {
            if (!_webRTCConnection || !cameraAccess || !cameraAccess.IsPlaying) return;

            var latestTexture = cameraAccess.GetTexture();
            if (latestTexture && latestTexture != _cameraTexture)
            {
                _cameraTexture = latestTexture;
                canvasRawImage.texture = _cameraTexture;
            }

            var triggerStream = QuestXRInput.GetPrimaryActionDown() || QuestXRInput.GetMenuDown();
#if UNITY_EDITOR
            triggerStream |= Keyboard.current?.spaceKey.wasPressedThisFrame == true;
#endif
            if (triggerStream)
            {
                Debug.Log("[WebRTCController] StartVideoTransmission requested");
                _webRTCConnection.StartVideoTransmission();
            }

            if (adaptFovToCustomValue && streamingCameras != null)
            {
                var clampedFov = Mathf.Clamp(customFovValue, 1f, 179f);
                foreach (var cam in streamingCameras)
                {
                    if (cam) cam.fieldOfView = clampedFov;
                }
            }
        }
#endif

        private static PassthroughCameraAccess ResolveCameraAccess(PassthroughCameraAccess configuredAccess)
        {
            if (configuredAccess)
            {
                return configuredAccess;
            }

            return FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
        }
    }
}
