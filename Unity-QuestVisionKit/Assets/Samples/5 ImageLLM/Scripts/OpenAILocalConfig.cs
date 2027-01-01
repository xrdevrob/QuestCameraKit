using System;
using System.IO;
using UnityEngine;

namespace QuestCameraKit.OpenAI
{
    [Serializable]
    public sealed class OpenAILocalSettings
    {
        public string apiKey = "";
        public string baseUrl = "https://api.openai.com/v1";
        public string visionModel = "gpt-4.1-mini";
        public string transcriptionModel = "whisper-1";
        public string ttsModel = "gpt-4o-mini-tts";
        public string ttsVoice = "alloy";
    }

    /// <summary>
    /// Loads private AI provider credentials from untracked local storage so real API keys
    /// are never committed in Unity scenes or prefabs.
    /// Precedence:
    ///   1. Application.persistentDataPath/questcamerakit-ai.json (can be pushed to Quest via adb without rebuilding)
    ///   2. Resources/QuestCameraKitLocalSecrets.json (gitignored, written by QuestCameraKit > Setup & Diagnostics)
    /// </summary>
    public static class OpenAILocalConfig
    {
        public const string ResourcesAssetName = "QuestCameraKitLocalSecrets";
        public const string ResourcesRelativePath = "Assets/Resources/QuestCameraKitLocalSecrets.json";
        public const string PersistentFileName = "questcamerakit-ai.json";

        public static string PersistentFilePath => Path.Combine(Application.persistentDataPath, PersistentFileName);

        public static bool IsPlaceholderKey(string key)
        {
            if (string.IsNullOrWhiteSpace(key)) return true;
            var trimmed = key.Trim();
            return trimmed == "YOUR_API_KEY" || trimmed == "YOUR_OPENAI_API_KEY";
        }

        public static bool TryLoad(out OpenAILocalSettings settings, out string source)
        {
            settings = null;
            source = null;

            // 1. Device/local runtime override in persistentDataPath
            try
            {
                var persistentPath = PersistentFilePath;
                if (File.Exists(persistentPath))
                {
                    var json = File.ReadAllText(persistentPath);
                    var parsed = JsonUtility.FromJson<OpenAILocalSettings>(json);
                    if (parsed != null)
                    {
                        settings = parsed;
                        source = persistentPath;
                        return true;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[OpenAILocalConfig] Failed reading persistent config: {e.Message}");
            }

            // 2. Gitignored local Resources JSON written via Setup Window
            var asset = Resources.Load<TextAsset>(ResourcesAssetName);
            if (asset && !string.IsNullOrWhiteSpace(asset.text))
            {
                try
                {
                    var parsed = JsonUtility.FromJson<OpenAILocalSettings>(asset.text);
                    if (parsed != null)
                    {
                        settings = parsed;
                        source = ResourcesRelativePath;
                        return true;
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning($"[OpenAILocalConfig] Failed parsing {ResourcesRelativePath}: {e.Message}");
                }
            }

            return false;
        }
    }
}
