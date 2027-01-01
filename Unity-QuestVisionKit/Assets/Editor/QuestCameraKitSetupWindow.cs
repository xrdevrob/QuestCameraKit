using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using QuestCameraKit.OpenAI;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace QuestCameraKit.Editor
{
    public sealed class QuestCameraKitSetupWindow : EditorWindow
    {
        private Vector2 _scroll;
        private OpenAILocalSettings _aiSettings = new();
        private bool _aiConfigLoaded;
        private int _upstRequired = -1;
        private int _upstRecommended = -1;
        private bool _manifestOutdated;
        private bool _lfsOk;
        private bool _tmpOk;
        private string _statusMessage;
        private MessageType _statusType = MessageType.Info;

        private static readonly string[] SampleScenePaths =
        {
            "Assets/Samples/1 ColorPicker/ColorPicker.unity",
            "Assets/Samples/2 ObjectDetection/ObjectDetection.unity",
            "Assets/Samples/3 QRCodeDetection/QRCodeDetection.unity",
            "Assets/Samples/4 Shaders/CameraMappingForShaders.unity",
            "Assets/Samples/5 ImageLLM/ImageLLM.unity",
            "Assets/Samples/6 WebRTC/WebRTC-Quest.unity",
            "Assets/Samples/6 WebRTC/WebRTC-SingleClient.unity",
        };

        [MenuItem("QuestCameraKit/Setup & Diagnostics", priority = 0)]
        public static void ShowWindow()
        {
            var window = GetWindow<QuestCameraKitSetupWindow>("QuestCameraKit Setup");
            window.minSize = new Vector2(540, 620);
            window.RefreshDiagnostics();
        }

        [MenuItem("QuestCameraKit/Run Maintenance Checks", priority = 20)]
        public static void MenuRunMaintenanceChecks()
        {
            try
            {
                MaintenanceChecks.Run();
                EditorUtility.DisplayDialog("QuestCameraKit", "All maintenance regression checks passed!", "OK");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("QuestCameraKit Checks Failed", e.Message, "OK");
            }
        }

        [MenuItem("QuestCameraKit/Audit All Sample Scenes", priority = 21)]
        public static void MenuAuditScenes()
        {
            try
            {
                MaintenanceChecks.AuditScenes();
                EditorUtility.DisplayDialog("QuestCameraKit", "All 7 sample scenes passed with 0 missing scripts!", "OK");
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                EditorUtility.DisplayDialog("Scene Audit Failed", e.Message, "OK");
            }
        }

        [MenuItem("QuestCameraKit/Build Combined Quest APK", priority = 40)]
        public static void MenuBuildCombinedApk()
        {
            SampleBuild.BuildSceneInteractive("AllSamples");
        }

        private void OnEnable()
        {
            LoadLocalAiConfig();
            RefreshDiagnostics();
        }

        private void LoadLocalAiConfig()
        {
            var fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../", OpenAILocalConfig.ResourcesRelativePath));
            if (File.Exists(fullPath))
            {
                try
                {
                    _aiSettings = JsonUtility.FromJson<OpenAILocalSettings>(File.ReadAllText(fullPath)) ?? new OpenAILocalSettings();
                }
                catch
                {
                    _aiSettings = new OpenAILocalSettings();
                }
            }
            else
            {
                _aiSettings = new OpenAILocalSettings();
            }

            _aiConfigLoaded = true;
        }

        private void SaveLocalAiConfig()
        {
            var fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../", OpenAILocalConfig.ResourcesRelativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            File.WriteAllText(fullPath, JsonUtility.ToJson(_aiSettings, true));
            AssetDatabase.Refresh();
            SetStatus($"Saved gitignored AI config to {OpenAILocalConfig.ResourcesRelativePath}.", MessageType.Info);
        }

        private void ClearLocalAiConfig()
        {
            var fullPath = Path.GetFullPath(Path.Combine(Application.dataPath, "../", OpenAILocalConfig.ResourcesRelativePath));
            if (File.Exists(fullPath)) File.Delete(fullPath);
            var metaPath = fullPath + ".meta";
            if (File.Exists(metaPath)) File.Delete(metaPath);
            _aiSettings = new OpenAILocalSettings();
            AssetDatabase.Refresh();
            SetStatus("Cleared local AI config.", MessageType.Info);
        }

        private void RefreshDiagnostics()
        {
            CountUpstIssues(BuildTargetGroup.Android, out _upstRequired, out _upstRecommended);
            _manifestOutdated = OVRManifestPreprocessor.IsManifestOutdated(out _);
            _lfsOk = CheckLfsMaterialized();
            _tmpOk = MaintenanceChecks.HasTmpEssentialResources();
            Repaint();
        }

        private static bool CheckLfsMaterialized()
        {
            var modelPath = Path.Combine(Application.dataPath, "Samples/2 ObjectDetection/Resources/yolov9sentis.sentis");
            if (!File.Exists(modelPath)) return false;
            var header = File.ReadAllBytes(modelPath).Take(40).ToArray();
            var text = System.Text.Encoding.ASCII.GetString(header);
            return !text.StartsWith("version https://git-lfs.github.com/spec/v1");
        }

        private static void CountUpstIssues(BuildTargetGroup group, out int required, out int recommended)
        {
            required = 0;
            recommended = 0;
            try
            {
                var getTasks = typeof(OVRProjectSetup).GetMethod("GetTasks", BindingFlags.NonPublic | BindingFlags.Static);
                var tasks = getTasks?.Invoke(null, new object[] { group }) as IEnumerable;
                if (tasks == null) return;
                foreach (var task in tasks)
                {
                    var t = task.GetType();
                    var isDone = t.GetProperty("IsDone")?.GetValue(task) as Func<BuildTargetGroup, bool>;
                    if (isDone != null && isDone(group)) continue;
                    var lvlObj = t.GetProperty("Level")?.GetValue(task);
                    var level = lvlObj?.GetType().GetMethod("GetValue")?.Invoke(lvlObj, new object[] { group })?.ToString();
                    if (level == "Required") required++;
                    else if (level == "Recommended") recommended++;
                }
            }
            catch
            {
                required = -1;
                recommended = -1;
            }
        }

        private void SetStatus(string message, MessageType type)
        {
            _statusMessage = message;
            _statusType = type;
            Repaint();
        }

        private void OnGUI()
        {
            if (!_aiConfigLoaded) LoadLocalAiConfig();

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            GUILayout.Space(8);
            EditorGUILayout.LabelField("QuestCameraKit — Setup & Diagnostics", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Meta Quest 3 / 3S Passthrough Camera API & MRUK Samples", EditorStyles.miniLabel);

            if (!string.IsNullOrEmpty(_statusMessage))
            {
                GUILayout.Space(4);
                EditorGUILayout.HelpBox(_statusMessage, _statusType);
            }

            DrawEnvironmentSection();
            DrawAiConfigSection();
            DrawSamplesSection();
            DrawChecksSection();

            EditorGUILayout.EndScrollView();
        }

        private void DrawEnvironmentSection()
        {
            GUILayout.Space(10);
            EditorGUILayout.LabelField("1. Project & Meta XR Readiness", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Unity Version", Application.unityVersion);

                using (new EditorGUILayout.HorizontalScope())
                {
                    var isAndroid = EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android;
                    EditorGUILayout.LabelField("Build Target", isAndroid ? "Android (OK)" : $"{EditorUserBuildSettings.activeBuildTarget} (Switch to Android)");
                    if (!isAndroid && GUILayout.Button("Switch to Android", GUILayout.Width(140)))
                    {
                        EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
                        RefreshDiagnostics();
                    }
                }

                EditorGUILayout.LabelField("Git LFS Assets", _lfsOk ? "Materialized (OK)" : "Missing / LFS pointer! Run `git lfs pull`");

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("TMP Essentials", _tmpOk ? "Imported (OK)" : "Missing! QR & Object labels will fail");
                    if (!_tmpOk && GUILayout.Button("Import TMP", GUILayout.Width(140)))
                    {
                        var imported = MaintenanceChecks.ImportTmpEssentialResources();
                        RefreshDiagnostics();
                        SetStatus(imported ? "Imported TextMesh Pro Essential Resources." : "Failed to import TMP Essential Resources; check Console.",
                            imported ? MessageType.Info : MessageType.Error);
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    var upstText = _upstRequired < 0
                        ? "Unavailable"
                        : $"{_upstRequired} Required, {_upstRecommended} Recommended";
                    EditorGUILayout.LabelField("Meta UPST (Android)", upstText);
                    if (GUILayout.Button("Fix All", GUILayout.Width(76)))
                    {
                        OVRProjectSetup.FixAllAsync(BuildTargetGroup.Android);
                        SetStatus("Triggered OVRProjectSetup.FixAllAsync(Android). Click Refresh in a moment.", MessageType.Info);
                    }
                    if (GUILayout.Button("Refresh", GUILayout.Width(76)))
                    {
                        RefreshDiagnostics();
                    }
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("AndroidManifest.xml", _manifestOutdated ? "Differs from SDK template (custom perms ok)" : "Matches SDK template (OK)");
                    if (GUILayout.Button("Update Manifest", GUILayout.Width(156)))
                    {
                        OVRManifestPreprocessor.GenerateOrUpdateAndroidManifest(silentMode: true);
                        RefreshDiagnostics();
                        SetStatus("Updated AndroidManifest.xml via OVRManifestPreprocessor.", MessageType.Info);
                    }
                }
            }
        }

        private void DrawAiConfigSection()
        {
            GUILayout.Space(10);
            EditorGUILayout.LabelField("2. Image + Voice AI Local Config (Gitignored)", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.HelpBox(
                    "Stored locally in Assets/Resources/QuestCameraKitLocalSecrets.json (gitignored) so real keys never land in tracked scenes or prefabs. " +
                    "Works with OpenAI or any OpenAI-compatible Vision endpoint (Google Gemini, OpenRouter, Ollama).",
                    MessageType.None);

                using (new EditorGUILayout.HorizontalScope())
                {
                    EditorGUILayout.LabelField("Presets", GUILayout.Width(60));
                    if (GUILayout.Button("OpenAI"))
                    {
                        _aiSettings.baseUrl = "https://api.openai.com/v1";
                        _aiSettings.visionModel = "gpt-4.1-mini";
                        _aiSettings.transcriptionModel = "whisper-1";
                        _aiSettings.ttsModel = "gpt-4o-mini-tts";
                    }
                    if (GUILayout.Button("Gemini (OpenAI-Compat)"))
                    {
                        _aiSettings.baseUrl = "https://generativelanguage.googleapis.com/v1beta/openai";
                        _aiSettings.visionModel = "gemini-2.5-flash";
                    }
                    if (GUILayout.Button("Local (Ollama)"))
                    {
                        _aiSettings.baseUrl = "http://localhost:11434/v1";
                        _aiSettings.visionModel = "llama3.2-vision";
                        if (string.IsNullOrEmpty(_aiSettings.apiKey)) _aiSettings.apiKey = "ollama";
                    }
                }

                _aiSettings.apiKey = EditorGUILayout.PasswordField("API Key", _aiSettings.apiKey ?? "");
                _aiSettings.baseUrl = EditorGUILayout.TextField("Base URL", _aiSettings.baseUrl ?? "");
                _aiSettings.visionModel = EditorGUILayout.TextField("Vision Model", _aiSettings.visionModel ?? "");
                _aiSettings.transcriptionModel = EditorGUILayout.TextField("STT Model", _aiSettings.transcriptionModel ?? "");
                _aiSettings.ttsModel = EditorGUILayout.TextField("TTS Model", _aiSettings.ttsModel ?? "");
                _aiSettings.ttsVoice = EditorGUILayout.TextField("TTS Voice", _aiSettings.ttsVoice ?? "");

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Save Local Config (Gitignored)")) SaveLocalAiConfig();
                    if (GUILayout.Button("Clear", GUILayout.Width(76))) ClearLocalAiConfig();
                }
            }
        }

        private void DrawSamplesSection()
        {
            GUILayout.Space(10);
            EditorGUILayout.LabelField("3. Samples & Quick Build", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                foreach (var path in SampleScenePaths)
                {
                    var sceneName = Path.GetFileNameWithoutExtension(path);
                    var isDesktop = sceneName == "WebRTC-SingleClient";
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        EditorGUILayout.LabelField(SampleMenu.Label(path) + (isDesktop ? " (Desktop)" : ""), GUILayout.Width(240));
                        if (GUILayout.Button("Open Scene"))
                        {
                            if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                                EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                        }
                        if (!isDesktop && GUILayout.Button("Build APK", GUILayout.Width(96)))
                        {
                            SampleBuild.BuildSceneInteractive(sceneName);
                        }
                    }
                }
            }
        }

        private void DrawChecksSection()
        {
            GUILayout.Space(10);
            EditorGUILayout.LabelField("4. Verification & Combined App", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Run Maintenance Checks")) MenuRunMaintenanceChecks();
                    if (GUILayout.Button("Audit Scenes")) MenuAuditScenes();
                }
                GUILayout.Space(4);
                if (GUILayout.Button("Build Combined Quest APK (All 6 Samples)", GUILayout.Height(30)))
                {
                    MenuBuildCombinedApk();
                }
            }
        }
    }
}
