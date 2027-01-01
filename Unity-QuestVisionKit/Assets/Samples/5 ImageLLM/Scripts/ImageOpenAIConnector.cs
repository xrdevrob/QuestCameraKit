using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using OVRSimpleJSON;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Networking;

namespace QuestCameraKit.OpenAI
{
    #region Enums and Extensions

    public enum TtsModel
    {
        Tts1 = 0,
        Tts1Hd = 1,
        Gpt4OMiniTts = 2,
    }

    public static class TtsModelExtensions
    {
        public static string EnumToString(this TtsModel model)
        {
            return model switch
            {
                TtsModel.Tts1 => "tts-1",
                TtsModel.Tts1Hd => "tts-1-hd",
                TtsModel.Gpt4OMiniTts => "gpt-4o-mini-tts",
                _ => "gpt-4o-mini-tts"
            };
        }
    }

    public enum TtsVoice
    {
        Alloy,
        Echo,
        Fable,
        Onyx,
        Nova,
        Shimmer
    }

    public enum OpenAIVisionModel
    {
        O1 = 0,
        Gpt4O = 1,
        Gpt4OMini = 2,
        Gpt4Turbo = 3,
        Gpt41Mini = 4,
        Gpt41 = 5,
        Gpt5Mini = 6,
        Custom = 7
    }

    public static class OpenAIVisionModelExtensions
    {
        public static string ToModelString(this OpenAIVisionModel model, string customModelId = null)
        {
            return model switch
            {
                OpenAIVisionModel.O1 => "o1",
                OpenAIVisionModel.Gpt4O => "gpt-4o",
                OpenAIVisionModel.Gpt4OMini => "gpt-4o-mini",
                OpenAIVisionModel.Gpt4Turbo => "gpt-4-turbo",
                OpenAIVisionModel.Gpt41Mini => "gpt-4.1-mini",
                OpenAIVisionModel.Gpt41 => "gpt-4.1",
                OpenAIVisionModel.Gpt5Mini => "gpt-5-mini",
                OpenAIVisionModel.Custom => string.IsNullOrWhiteSpace(customModelId) ? "gpt-4.1-mini" : customModelId.Trim(),
                _ => "gpt-4.1-mini"
            };
        }
    }

    public enum OpenAICommandMode
    {
        ImageAndText,
        ImageOnly,
        TextOnly
    }

    #endregion

    public class ImageOpenAIConnector : MonoBehaviour
    {
        [Header("API & Model Settings")]
        [Tooltip("Leave as YOUR_API_KEY in tracked scenes and configure your real key in QuestCameraKit > Setup & Diagnostics (gitignored).")]
        public string apiKey = "YOUR_API_KEY";

        [Tooltip("OpenAI-compatible API base URL (e.g. https://api.openai.com/v1, Gemini OpenAI-compat, or local Ollama).")]
        [SerializeField] private string apiBaseUrl = "https://api.openai.com/v1";

        [SerializeField] private OpenAIVisionModel selectedModel = OpenAIVisionModel.Gpt41Mini;
        [SerializeField] private string customModelId = "gpt-4.1-mini";
        [SerializeField] private string transcriptionModel = "whisper-1";
        [SerializeField, Range(256, 1280)] private int maxImageDimension = 768;

        [Header("Command Settings")]
        public OpenAICommandMode commandMode = OpenAICommandMode.ImageAndText;
        [SerializeField] private string instructions = "Be concise and helpful. Describe what you see in 1-2 short sentences suitable for speech.";
        [SerializeField] private TtsManager ttsManager;
        [SerializeField] private SttManager sttManager;

        [Header("Events")]
        public UnityEvent<string> onResponseReceived;
        public UnityEvent<string> onError;

        [Header("Processing Sound")]
        [Tooltip("Assign an AudioSource that plays a waiting sound.")]
        [SerializeField] private AudioSource processingAudioSource;

        private const string OutputFormat = "mp3";
        private OpenAILocalSettings _localSettings;
        private UnityWebRequest _activeRequest;

        public bool IsRequestInFlight => _activeRequest != null;

        public string ActiveApiKey
        {
            get
            {
                if (_localSettings != null && !OpenAILocalConfig.IsPlaceholderKey(_localSettings.apiKey))
                    return _localSettings.apiKey.Trim();
                return apiKey?.Trim() ?? string.Empty;
            }
        }

        public string ActiveBaseUrl
        {
            get
            {
                var url = _localSettings != null && !string.IsNullOrWhiteSpace(_localSettings.baseUrl)
                    ? _localSettings.baseUrl
                    : apiBaseUrl;
                return (string.IsNullOrWhiteSpace(url) ? "https://api.openai.com/v1" : url).Trim().TrimEnd('/');
            }
        }

        public string ActiveVisionModel
        {
            get
            {
                if (_localSettings != null && !string.IsNullOrWhiteSpace(_localSettings.visionModel))
                    return _localSettings.visionModel.Trim();
                return selectedModel.ToModelString(customModelId);
            }
        }

        public string ActiveTranscriptionModel
        {
            get
            {
                if (_localSettings != null && !string.IsNullOrWhiteSpace(_localSettings.transcriptionModel))
                    return _localSettings.transcriptionModel.Trim();
                return string.IsNullOrWhiteSpace(transcriptionModel) ? "whisper-1" : transcriptionModel.Trim();
            }
        }

        public string ActiveTtsModelOverride => _localSettings != null && !string.IsNullOrWhiteSpace(_localSettings.ttsModel)
            ? _localSettings.ttsModel.Trim()
            : null;

        public string ActiveTtsVoiceOverride => _localSettings != null && !string.IsNullOrWhiteSpace(_localSettings.ttsVoice)
            ? _localSettings.ttsVoice.Trim().ToLowerInvariant()
            : null;

        public bool HasApiKey => !OpenAILocalConfig.IsPlaceholderKey(ActiveApiKey);

        [Serializable]
        private class TtsPayload
        {
            public string model;
            public string input;
            public string voice;
            public string response_format;
            public float speed;
        }

        #region Lifecycle & Audio Feedback

        private void Awake()
        {
            if (OpenAILocalConfig.TryLoad(out var loaded, out var source))
            {
                _localSettings = loaded;
                Debug.Log($"[ImageOpenAIConnector] Loaded local AI config from {source} (model={ActiveVisionModel}, base={ActiveBaseUrl}).");
            }

            if (sttManager) sttManager.onRequestSent.AddListener(StartProcessingSound);
            onResponseReceived?.AddListener(StopProcessingSound);
        }

        private void OnDisable()
        {
            _activeRequest?.Abort();
            _activeRequest = null;
            StopProcessingSound("");
        }

        private void OnDestroy()
        {
            if (sttManager) sttManager.onRequestSent.RemoveListener(StartProcessingSound);
            onResponseReceived?.RemoveListener(StopProcessingSound);
        }

        private void StartProcessingSound()
        {
            if (!processingAudioSource) return;
            processingAudioSource.loop = true;
            processingAudioSource.Play();
        }

        public void StopProcessingSound(string response)
        {
            if (processingAudioSource) processingAudioSource.Stop();
        }

        #endregion

        #region Text-To-Speech Functionality

        public IEnumerator RequestTextToSpeech(string text, Action<byte[]> onSuccess, Action<string> onErrorCallback,
            TtsModel model = TtsModel.Gpt4OMiniTts, TtsVoice voice = TtsVoice.Alloy, float speed = 1f)
        {
            if (!HasApiKey)
            {
                onErrorCallback?.Invoke("Configure an API key in QuestCameraKit > Setup & Diagnostics.");
                yield break;
            }

            var payload = new TtsPayload
            {
                model = ActiveTtsModelOverride ?? model.EnumToString(),
                input = text,
                voice = ActiveTtsVoiceOverride ?? voice.ToString().ToLowerInvariant(),
                response_format = OutputFormat,
                speed = speed
            };

            var jsonPayload = JsonUtility.ToJson(payload);
            using var request = new UnityWebRequest($"{ActiveBaseUrl}/audio/speech", "POST");
            var bodyRaw = Encoding.UTF8.GetBytes(jsonPayload);

            request.timeout = 60;
            request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Authorization", "Bearer " + ActiveApiKey);

            yield return request.SendWebRequest();
            StopProcessingSound("");

            if (request.result != UnityWebRequest.Result.Success)
            {
                var detail = $"TTS Request Error ({request.responseCode}): {request.error}";
                Debug.LogError(detail);
                onErrorCallback?.Invoke(detail);
            }
            else
            {
                onSuccess?.Invoke(request.downloadHandler.data);
            }
        }

        #endregion

        #region Image and Chat Functionality

        public void SendImage(Texture2D image, string command)
        {
            if (!HasApiKey)
            {
                StopProcessingSound("");
                const string msg = "Configure your private API key in QuestCameraKit > Setup & Diagnostics (gitignored).";
                Debug.LogWarning(msg);
                onError?.Invoke(msg);
                return;
            }

            if (IsRequestInFlight)
            {
                Debug.LogWarning("[ImageOpenAIConnector] A request is already in flight; ignoring duplicate request.");
                return;
            }

            StartCoroutine(SendImageRequest(image, command));
        }

        private IEnumerator SendImageRequest(Texture2D image, string command)
        {
            var base64Image = "";
            if (commandMode == OpenAICommandMode.ImageAndText || commandMode == OpenAICommandMode.ImageOnly)
            {
                if (!image)
                {
                    StopProcessingSound("");
                    const string msg = "An image is required for the selected command mode.";
                    Debug.LogError(msg);
                    onError?.Invoke(msg);
                    yield break;
                }

                var processedImage = ResizeTexturePreservingAspect(image, Mathf.Max(256, maxImageDimension));
                var imageBytes = processedImage.EncodeToJPG(85);
                if (processedImage != image) Destroy(processedImage);
                if (imageBytes == null || imageBytes.Length == 0)
                {
                    StopProcessingSound("");
                    const string msg = "Failed to encode image to JPG. Check that the texture is readable and uncompressed.";
                    Debug.LogError(msg);
                    onError?.Invoke(msg);
                    yield break;
                }

                base64Image = Convert.ToBase64String(imageBytes);
            }

            var contentElements = new List<string>();
            if (!string.IsNullOrEmpty(instructions))
            {
                contentElements.Add($"{{\"type\":\"text\",\"text\":\"{EscapeJson(instructions)}\"}}");
            }

            switch (commandMode)
            {
                case OpenAICommandMode.ImageAndText:
                    contentElements.Add($"{{\"type\":\"text\",\"text\":\"{EscapeJson(command)}\"}}");
                    contentElements.Add($"{{\"type\":\"image_url\",\"image_url\":{{\"url\":\"data:image/jpeg;base64,{base64Image}\"}}}}");
                    break;
                case OpenAICommandMode.ImageOnly:
                    contentElements.Add($"{{\"type\":\"image_url\",\"image_url\":{{\"url\":\"data:image/jpeg;base64,{base64Image}\"}}}}");
                    break;
                case OpenAICommandMode.TextOnly:
                    contentElements.Add($"{{\"type\":\"text\",\"text\":\"{EscapeJson(command)}\"}}");
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }

            var contentJson = string.Join(",", contentElements);
            var payloadJson = "{" +
                              $"\"model\":\"{EscapeJson(ActiveVisionModel)}\"," +
                              "\"messages\":[{" +
                              $"\"role\":\"user\",\"content\":[{contentJson}]" +
                              "}]," +
                              "\"max_completion_tokens\":300" +
                              "}";

            using var request = new UnityWebRequest($"{ActiveBaseUrl}/chat/completions", "POST");
            var bodyRaw = Encoding.UTF8.GetBytes(payloadJson);

            request.timeout = 60;
            request.uploadHandler = new UploadHandlerRaw(bodyRaw);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.SetRequestHeader("Content-Type", "application/json");
            request.SetRequestHeader("Authorization", "Bearer " + ActiveApiKey);

            _activeRequest = request;
            StartProcessingSound();
            try
            {
                yield return request.SendWebRequest();
            }
            finally
            {
                _activeRequest = null;
                StopProcessingSound("");
            }

            if (request.result != UnityWebRequest.Result.Success)
            {
                var body = request.downloadHandler?.text;
                var detail = $"API Error ({request.responseCode}): {request.error}" +
                             (string.IsNullOrEmpty(body) ? "" : $"\n{body}");
                Debug.LogError(detail);
                onError?.Invoke(detail);
            }
            else
            {
                var jsonResponse = JSON.Parse(request.downloadHandler.text);
                var responseContent = jsonResponse["choices"][0]["message"]["content"].Value;
                onResponseReceived?.Invoke(responseContent);

                if (ttsManager)
                {
                    ttsManager.SynthesizeAndPlay(responseContent);
                }

                Debug.Log(responseContent);
            }
        }

        #endregion

        #region Utility Methods

        /// <summary>
        /// Resizes the texture so its longest edge fits within maxDimension while preserving aspect ratio.
        /// </summary>
        private static Texture2D ResizeTexturePreservingAspect(Texture2D source, int maxDimension)
        {
            var srcW = Mathf.Max(1, source.width);
            var srcH = Mathf.Max(1, source.height);
            var scale = Mathf.Min(1f, (float)maxDimension / Mathf.Max(srcW, srcH));
            var targetWidth = Mathf.Max(1, Mathf.RoundToInt(srcW * scale));
            var targetHeight = Mathf.Max(1, Mathf.RoundToInt(srcH * scale));

            if (targetWidth == srcW && targetHeight == srcH && source.format == TextureFormat.RGBA32 && source.isReadable)
            {
                return source;
            }

            var rt = RenderTexture.GetTemporary(targetWidth, targetHeight);
            rt.filterMode = FilterMode.Bilinear;
            var previous = RenderTexture.active;
            RenderTexture.active = rt;
            Graphics.Blit(source, rt);

            var result = new Texture2D(targetWidth, targetHeight, TextureFormat.RGBA32, false);
            result.ReadPixels(new Rect(0, 0, targetWidth, targetHeight), 0, 0);
            result.Apply();

            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            return result;
        }

        /// <summary>
        /// Escapes quotes, backslashes and control characters using the SDK JSON serializer.
        /// </summary>
        private string EscapeJson(string input)
        {
            var json = new JSONString(input ?? string.Empty).ToString();
            return json.Substring(1, json.Length - 2);
        }

        #endregion
    }
}
