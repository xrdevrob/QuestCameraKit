using System.Collections;
using System.Linq;
using Meta.XR;
using UnityEngine;

namespace QuestCameraKit.OpenAI
{
    public class VoiceCommandHandler : MonoBehaviour
    {
        [SerializeField] private PassthroughCameraAccess cameraAccess;
        [SerializeField] private ImageOpenAIConnector imageConnector;

        [Header("Image (Fallback when camera feed is inactive)")]
        [Tooltip("Optional fallback image used if PassthroughCameraAccess is not playing (e.g. Editor without Link/XR Sim).")]
        [SerializeField] private Texture2D dummyImage;

        private SttManager _sttManager;

        private void Awake()
        {
            _sttManager = FindFirstObjectByType<SttManager>();
            if (_sttManager == null)
            {
                Debug.LogError("SttManager not found in the scene.");
                return;
            }

            _sttManager.OnTranscriptionComplete += OnTranscriptionReceived;
        }

        private void OnDestroy()
        {
            if (_sttManager != null)
            {
                _sttManager.OnTranscriptionComplete -= OnTranscriptionReceived;
            }
        }

        private void OnTranscriptionReceived(string transcription)
        {
            StartCoroutine(CaptureAndSendImage(transcription));
        }

        private IEnumerator CaptureAndSendImage(string transcription)
        {
            Texture2D capturedTexture;

            if (!TryResolveCameraAccess(out var access) || !access.IsPlaying)
            {
                capturedTexture = dummyImage ? dummyImage : CreateFallbackTexture();
            }
            else
            {
                // Brief delay so controller/hand can move out of view before snapping a frame.
                yield return new WaitForSeconds(0.5f);
                yield return new WaitForEndOfFrame();
                capturedTexture = CapturePassthroughFrame(access);
                if (!capturedTexture)
                {
                    Debug.LogWarning("VoiceCommandHandler: Failed to capture passthrough frame, falling back to dummy image.");
                    capturedTexture = dummyImage ? dummyImage : CreateFallbackTexture();
                }
            }

            if (imageConnector)
            {
                // SendImage encodes synchronously before its first yield, so temporary textures can be released right away.
                imageConnector.SendImage(capturedTexture, transcription);
            }
            else
            {
                Debug.LogError("ImageOpenAIConnector not assigned in VoiceCommandHandler.");
            }

            if (capturedTexture && capturedTexture != dummyImage)
            {
                Destroy(capturedTexture);
            }
        }

        private bool TryResolveCameraAccess(out PassthroughCameraAccess access)
        {
            access = cameraAccess ? cameraAccess : FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
            cameraAccess = access;
            return access;
        }

        private static Texture2D CreateFallbackTexture()
        {
            var texture = new Texture2D(512, 512, TextureFormat.RGB24, false);
            var fillPixels = Enumerable.Repeat(Color.gray, 512 * 512).ToArray();
            texture.SetPixels(fillPixels);
            texture.Apply();
            return texture;
        }

        private static Texture2D CapturePassthroughFrame(PassthroughCameraAccess access)
        {
            var resolution = access.CurrentResolution;
            if (resolution == Vector2Int.zero)
            {
                return null;
            }

            var colors = access.GetColors();
            if (!colors.IsCreated || colors.Length != resolution.x * resolution.y)
            {
                return null;
            }

            var texture = new Texture2D(resolution.x, resolution.y, TextureFormat.RGBA32, false);
            texture.SetPixelData(colors, 0);
            texture.Apply();
            return texture;
        }
    }
}
