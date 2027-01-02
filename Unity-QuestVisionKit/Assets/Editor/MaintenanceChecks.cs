using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Meta.XR.EnvironmentDepth;
using QuestCameraKit.OpenAI;
using TMPro;
using Unity.InferenceEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace QuestCameraKit.Editor
{
    public static class MaintenanceChecks
    {
        private static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        public static void CheckWavStereo()
        {
            var clip = AudioClip.Create("stereo-regression", 3, 2, 44100, false);
            try
            {
                clip.SetData(new[] { 0f, 0.5f, -0.5f, 1f, -1f, 0.25f }, 0);
                var wav = SaveWav.Save("test.wav", clip);
                Require(wav.Length == 56, $"Stereo WAV lost channel samples: expected 56 bytes, got {wav.Length}.");
                Require(BitConverter.ToInt32(wav, 40) == wav.Length - 44, "WAV data length disagrees with header.");
                Require(BitConverter.ToInt16(wav, 22) == 2, "WAV channel count changed.");
                Require(BitConverter.ToInt16(wav, 46) > 0 && BitConverter.ToInt16(wav, 48) < 0, "Stereo samples are not interleaved correctly.");
                Debug.Log("PASS: stereo WAV preserves every channel and has a correct header.");
            }
            finally { Object.DestroyImmediate(clip); }
        }

        public static void Run()
        {
            Require(typeof(QuestCameraKit.WebRTC.WebRTCController).GetField("_webRTCConnection",
                BindingFlags.NonPublic | BindingFlags.Instance) != null, "WEBRTC_ENABLED must compile the streaming controller.");
            Require(SampleMenu.Label("Assets/Samples/3 QRCodeDetection/QRCodeDetection.unity") == "QR tracking (Meta native)",
                "Native QR must be clearly distinguished from the raw-camera sample.");
            Require(SampleMenu.AvailableScenes().Length == 6 && !SampleMenu.AvailableScenes().Any(path => path.Contains("WebRTC-SingleClient")),
                "The combined build must contain all six headset samples.");

            CheckNativeQrBounds();
            CheckWavStereo();
            CheckModelContract();
            CheckImageLlmHelpers();
            CheckManifestPermissions();
            CheckTextMeshProResources();
            CheckSampleSceneContracts();
            Debug.Log("PASS: QuestCameraKit maintenance regression checks.");
        }

        public static bool HasTmpEssentialResources()
        {
            var settings = Resources.Load<TMP_Settings>("TMP Settings");
            return settings != null && TMP_Settings.defaultFontAsset != null;
        }

        public static bool ImportTmpEssentialResources()
        {
            var candidates = new[]
            {
                Path.GetFullPath("Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage"),
            };
            var pkgPath = candidates.FirstOrDefault(File.Exists);
            if (string.IsNullOrEmpty(pkgPath))
            {
                var cacheRoot = Path.GetFullPath(Path.Combine(Application.dataPath, "../Library/PackageCache"));
                if (Directory.Exists(cacheRoot))
                {
                    pkgPath = Directory.GetFiles(cacheRoot, "TMP Essential Resources.unitypackage", SearchOption.AllDirectories)
                        .FirstOrDefault();
                }
            }

            if (string.IsNullOrEmpty(pkgPath) || !File.Exists(pkgPath))
            {
                Debug.LogError("[QuestCameraKit] Could not locate TMP Essential Resources.unitypackage in Packages/com.unity.ugui.");
                return false;
            }

            AssetDatabase.ImportPackage(pkgPath, interactive: false);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var ok = HasTmpEssentialResources();
            Debug.Log($"[QuestCameraKit] Imported TMP Essential Resources from {pkgPath} (ready={ok}).");
            return ok;
        }

        private static void CheckTextMeshProResources()
        {
            Require(HasTmpEssentialResources(),
                "TextMesh Pro Essential Resources (TMP Settings + default LiberationSans SDF font) are missing. " +
                "Run QuestCameraKit > Setup & Diagnostics > Import TMP Essentials.");
            Debug.Log("PASS: TextMesh Pro Essential Resources are present (TMP Settings + default SDF font).");
        }

        private static void CheckImageLlmHelpers()
        {
            Require(OpenAILocalConfig.IsPlaceholderKey(null), "Null key must be treated as placeholder.");
            Require(OpenAILocalConfig.IsPlaceholderKey("YOUR_API_KEY"), "Default placeholder must be rejected.");
            Require(!OpenAILocalConfig.IsPlaceholderKey("test-key-123"), "Non-placeholder key must be accepted.");
            Require(OpenAIVisionModel.Gpt41Mini.ToModelString() == "gpt-4.1-mini", "Gpt41Mini model ID mismatch.");
            Require(OpenAIVisionModel.Custom.ToModelString("gemini-2.5-flash") == "gemini-2.5-flash", "Custom model ID mismatch.");

            var escape = typeof(ImageOpenAIConnector).GetMethod("EscapeJson", BindingFlags.NonPublic | BindingFlags.Instance);
            var resize = typeof(ImageOpenAIConnector).GetMethod("ResizeTexturePreservingAspect", BindingFlags.NonPublic | BindingFlags.Static);
            Require(escape != null && resize != null, "Expected JSON escape and aspect-preserving resize helpers.");

            var owner = new GameObject("json-check");
            owner.SetActive(false);
            var srcTex = new Texture2D(1280, 960, TextureFormat.RGBA32, false);
            Texture2D resized = null;
            try
            {
                var connector = owner.AddComponent<ImageOpenAIConnector>();
                const string input = "quote \" slash \\ newline\n tab\t return\r";
                var escaped = (string)escape.Invoke(connector, new object[] { input });
                var decoded = OVRSimpleJSON.JSON.Parse("{\"text\":\"" + escaped + "\"}")["text"].Value;
                Require(decoded == input, "Command text must survive JSON encoding unchanged.");
                Require((string)escape.Invoke(connector, new object[] { null }) == "", "Null command must serialize safely.");

                resized = (Texture2D)resize.Invoke(null, new object[] { srcTex, 768 });
                Require(resized != null && resized.width == 768 && resized.height == 576,
                    $"Expected 1280x960 -> 768x576 aspect-preserving resize, got {resized?.width}x{resized?.height}.");
                Debug.Log("PASS: ImageLLM JSON escaping, model mapping, and aspect-preserving resize.");
            }
            finally
            {
                if (resized && resized != srcTex) Object.DestroyImmediate(resized);
                Object.DestroyImmediate(srcTex);
                Object.DestroyImmediate(owner);
            }
        }

        private static void CheckManifestPermissions()
        {
            var manifestPath = Path.Combine(Application.dataPath, "Plugins/Android/AndroidManifest.xml");
            Require(File.Exists(manifestPath), "AndroidManifest.xml must exist.");
            var xml = File.ReadAllText(manifestPath);
            Require(xml.Contains("com.unity3d.player.UnityPlayerGameActivity"), "AndroidManifest must use UnityPlayerGameActivity.");
            Require(xml.Contains("horizonos.permission.HEADSET_CAMERA"), "AndroidManifest must declare HEADSET_CAMERA.");
            Require(xml.Contains("com.oculus.permission.USE_SCENE"), "AndroidManifest must declare USE_SCENE.");
            Require(xml.Contains("com.oculus.permission.HAND_TRACKING"), "AndroidManifest must declare HAND_TRACKING.");
            Require(xml.Contains("android.permission.RECORD_AUDIO"), "AndroidManifest must declare RECORD_AUDIO.");
            Debug.Log("PASS: AndroidManifest declares GameActivity and required camera/spatial/hand/mic permissions.");
        }

        private static void CheckSampleSceneContracts()
        {
            var previousScene = EditorSceneManager.GetActiveScene().path;
            try
            {
                // Verify every headset sample scene has exactly one OVRPassthroughLayer and no leftover EnvironmentDepthManager.
                foreach (var scenePath in SampleMenu.AvailableScenes())
                {
                    EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
                    var layers = Object.FindObjectsByType<OVRPassthroughLayer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                    Require(layers.Length == 1, $"{scenePath} must have exactly 1 OVRPassthroughLayer, found {layers.Length}.");
                    var depthManagers = Object.FindObjectsByType<EnvironmentDepthManager>(FindObjectsInactive.Include, FindObjectsSortMode.None);
                    Require(depthManagers.Length == 0,
                        $"{scenePath} has an unneeded EnvironmentDepthManager alongside OpenXR EnvironmentRaycastManager.");
                }

                // Verify ObjectDetection uses GPUCompute with Split-NMS enabled (runs CNN backbone on Quest 3 GPU
                // and threshold-first NMS on CPU to stay well under Adreno Vulkan's 128 MB compute buffer cap).
                EditorSceneManager.OpenScene("Assets/Samples/2 ObjectDetection/ObjectDetection.unity", OpenSceneMode.Single);
                var detector = Object.FindAnyObjectByType<ObjectDetector>(FindObjectsInactive.Include);
                Require(detector != null, "ObjectDetection scene must contain an ObjectDetector.");
                var serializedDetector = new SerializedObject(detector);
                var backendVal = (BackendType)serializedDetector.FindProperty("backend").intValue;
                var splitNms = serializedDetector.FindProperty("enableSplitGpuNms").boolValue;
                Require(backendVal == BackendType.GPUCompute && splitNms,
                    $"ObjectDetection must use GPUCompute with Split-NMS enabled (got backend={backendVal}, splitNms={splitNms}).");

                // Verify 3-panel live shader gallery, Dual-Kawase blur shader reference, and 90 Hz target refresh rate
                EditorSceneManager.OpenScene("Assets/Samples/4 Shaders/CameraMappingForShaders.unity", OpenSceneMode.Single);
                var shaders = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                    .Select(r => r.sharedMaterial ? r.sharedMaterial.shader.name : "")
                    .ToHashSet();
                Require(shaders.Contains("QuestCameraKit/CameraMapping/StereoPassthroughCameraMapping"), "Missing CameraMapping panel in shader gallery.");
                Require(shaders.Contains("QuestCameraKit/CameraMapping/StereoPassthroughFrostedGlass"), "Missing FrostedGlass panel in shader gallery.");
                Require(shaders.Contains("QuestCameraKit/CameraMapping/StereoPassthroughWavyPortal"), "Missing WavyPortal panel in shader gallery.");
                var shaderController = Object.FindAnyObjectByType<CameraMapping.StereoCameraMappingController>(FindObjectsInactive.Include);
                Require(shaderController != null, "CameraMappingForShaders must include StereoCameraMappingController.");
                var serializedShaderCtrl = new SerializedObject(shaderController);
                Require(serializedShaderCtrl.FindProperty("kawaseBlurShader").objectReferenceValue != null,
                    "StereoCameraMappingController must serialize DualKawaseBlur shader so it is never stripped from builds.");
                Require(serializedShaderCtrl.FindProperty("targetRefreshRate").floatValue >= 90f,
                    "CameraMappingForShaders must target >= 90 Hz refresh rate.");

                // Verify QR scene uses New Input System UI module instead of legacy OVRInputModule
                EditorSceneManager.OpenScene("Assets/Samples/3 QRCodeDetection/QRCodeDetection.unity", OpenSceneMode.Single);
                Require(Object.FindAnyObjectByType<OVRInputModule>(FindObjectsInactive.Include) == null,
                    "QRCodeDetection must not rely on legacy OVRInputModule under New Input System.");
                Require(Object.FindAnyObjectByType<InputSystemUIInputModule>(FindObjectsInactive.Include) != null,
                    "QRCodeDetection must include InputSystemUIInputModule.");

                Debug.Log("PASS: All 6 headset scene contracts (Passthrough, Depth, ObjectDetector, Shaders, QR) verified.");
            }
            finally
            {
                if (!string.IsNullOrEmpty(previousScene) && File.Exists(Path.Combine(Application.dataPath, "../", previousScene)))
                {
                    EditorSceneManager.OpenScene(previousScene, OpenSceneMode.Single);
                }
            }
        }

        private static void CheckNativeQrBounds()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(
                "Assets/Samples/3 QRCodeDetection/Prefabs/QRCodePrefab.prefab");
            Require(prefab, "Native QR overlay prefab must exist.");
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
            try
            {
                var visualizer = instance.GetComponent<Meta.XR.MRUtilityKitSamples.QRCodeDetection.Bounded2DVisualizer>();
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var type = visualizer.GetType();
                var line = (LineRenderer)type.GetField("_lineRenderer", flags).GetValue(visualizer);
                var canvas = (RectTransform)type.GetField("_canvasRect", flags).GetValue(visualizer);
                var update = type.GetMethod("SetBounds", flags);
                Require(line && canvas, "Native QR prefab needs its boundary and payload canvas.");
                update.Invoke(visualizer, new object[] { null });
                Require(!line.enabled && !canvas.gameObject.activeSelf, "Missing native bounds must hide the overlay.");
                update.Invoke(visualizer, new object[] { new Rect(1, 2, 3, 4) });
                Require(line.enabled && canvas.gameObject.activeSelf && line.positionCount == 4 &&
                    line.GetPosition(0) == new Vector3(1, 2, 0) && line.GetPosition(2) == new Vector3(4, 6, 0),
                    "Native bounds must draw the correct rectangle immediately after becoming available.");
                update.Invoke(visualizer, new object[] { null });
                Require(!line.enabled && !canvas.gameObject.activeSelf, "Losing native bounds must hide stale geometry.");
                Debug.Log("PASS: native QR overlay handles missing, available, and lost bounds.");
            }
            finally { Object.DestroyImmediate(instance); }
        }

        private static void CheckModelContract()
        {
            var asset = AssetDatabase.LoadAssetAtPath<Unity.InferenceEngine.ModelAsset>(
                "Assets/Samples/2 ObjectDetection/Resources/yolov9sentis.sentis");
            Require(asset, "The bundled detection model must import successfully.");
            var model = Unity.InferenceEngine.ModelLoader.Load(asset);
            VerifyModelOnBackend(model, Unity.InferenceEngine.BackendType.CPU);
            if (SystemInfo.supportsComputeShaders && !Application.isBatchMode)
            {
                VerifyModelOnBackend(model, Unity.InferenceEngine.BackendType.GPUCompute);
            }

            // Verify Split-NMS graph rewrite and fast CPU NMS logic
            var splitModel = Unity.InferenceEngine.ModelLoader.Load(asset);
            Require(ObjectDetector.TryRewriteModelForSplitNms(splitModel),
                "TryRewriteModelForSplitNms must rewrite the bundled YOLOv9 model cleanly.");
            Require(splitModel.outputs.Count == 3,
                $"Split-NMS model must expose 3 pre-NMS outputs (boxes, scores, classIds); got {splitModel.outputs.Count}.");
            Require(!splitModel.layers.Any(l => l != null && l.GetType().Name.Contains("NonMaxSuppression")),
                "Split-NMS model must not contain a NonMaxSuppression layer.");
            VerifySplitNmsModelOnBackend(splitModel, Unity.InferenceEngine.BackendType.CPU);
            if (SystemInfo.supportsComputeShaders && !Application.isBatchMode)
            {
                VerifySplitNmsModelOnBackend(splitModel, Unity.InferenceEngine.BackendType.GPUCompute);
            }
            CheckFastCpuNms();
        }

        private static void VerifySplitNmsModelOnBackend(Unity.InferenceEngine.Model model, Unity.InferenceEngine.BackendType backend)
        {
            using var worker = new Unity.InferenceEngine.Worker(model, backend);
            using var input = new Unity.InferenceEngine.Tensor<float>(
                new Unity.InferenceEngine.TensorShape(1, 3, 640, 640), new float[3 * 640 * 640]);
            worker.Schedule(input);
            using var boxes = ((Unity.InferenceEngine.Tensor<float>)worker.PeekOutput(0)).ReadbackAndClone();
            using var scores = ((Unity.InferenceEngine.Tensor<float>)worker.PeekOutput(1)).ReadbackAndClone();
            using var classIds = ((Unity.InferenceEngine.Tensor<int>)worker.PeekOutput(2)).ReadbackAndClone();
            Require(boxes.shape.rank == 2 && boxes.shape[0] == 8400 && boxes.shape[1] == 4,
                $"{backend} Split-NMS: expected [8400, 4] boxes, got {boxes.shape}.");
            Require(scores.shape.length == 8400 && classIds.shape.length == 8400,
                $"{backend} Split-NMS: expected 8400 scores & classIds, got {scores.shape.length} / {classIds.shape.length}.");
            Debug.Log($"PASS: Split-NMS YOLOv9 backbone executes on {backend} ([8400, 4] boxes + 8400 scores/labels).");
        }

        private static void CheckFastCpuNms()
        {
            using var boxes = new Unity.InferenceEngine.Tensor<float>(new Unity.InferenceEngine.TensorShape(4, 4), new[]
            {
                100f, 100f, 50f, 50f, // box 0: high score
                105f, 102f, 50f, 50f, // box 1: heavily overlaps box 0 (must be suppressed)
                300f, 300f, 40f, 40f, // box 2: distinct object, medium score (must survive)
                400f, 400f, 40f, 40f  // box 3: below threshold (must be filtered)
            });
            using var scores = new Unity.InferenceEngine.Tensor<float>(new Unity.InferenceEngine.TensorShape(4), new[] { 0.90f, 0.80f, 0.60f, 0.10f });
            using var labels = new Unity.InferenceEngine.Tensor<int>(new Unity.InferenceEngine.TensorShape(4), new[] { 1, 1, 56, 2 });
            var scratch = new System.Collections.Generic.List<int>();
            var results = new System.Collections.Generic.List<Detection2D>();

            var count = ObjectDetector.RunFastCpuNms(boxes, scores, labels, 0.25f, 0.45f, 32, scratch, results);
            Require(count == 2, $"Expected 2 surviving detections after NMS, got {count}.");
            Require(results[0].LabelId == 1 && results[0].Confidence > 0.89f, "Highest-confidence detection must come first.");
            Require(results[1].LabelId == 56 && results[1].Confidence > 0.59f, "Non-overlapping detection must survive suppression.");
            Debug.Log("PASS: Fast CPU NMS filters threshold, sorts descending, and suppresses overlapping boxes.");
        }

        private static void VerifyModelOnBackend(Unity.InferenceEngine.Model model, Unity.InferenceEngine.BackendType backend)
        {
            using var worker = new Unity.InferenceEngine.Worker(model, backend);
            using var input = new Unity.InferenceEngine.Tensor<float>(
                new Unity.InferenceEngine.TensorShape(1, 3, 640, 640), new float[3 * 640 * 640]);
            worker.Schedule(input);
            Require(worker.PeekOutput(0) is Unity.InferenceEngine.Tensor<float>, $"{backend}: Coordinates must be floats.");
            Require(worker.PeekOutput(1) is Unity.InferenceEngine.Tensor<int>, $"{backend}: Class IDs must be integers.");
            using var coords = ((Unity.InferenceEngine.Tensor<float>)worker.PeekOutput(0)).ReadbackAndClone();
            using var labels = ((Unity.InferenceEngine.Tensor<int>)worker.PeekOutput(1)).ReadbackAndClone();
            Require(coords.shape.rank == 2 && coords.shape[1] >= 4, $"{backend}: Model coordinate shape changed.");
            Require(coords.shape[0] == labels.shape.length, $"{backend}: Detection and label counts disagree.");
            Debug.Log($"PASS: bundled model executes on {backend} and preserves the output contract (synthetic black input).");
        }

        public static void PreviewMenu()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Preview camera", typeof(Camera)).GetComponent<Camera>();
            camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.12f, 0.15f, 0.19f);
            var menu = new GameObject("Menu preview").AddComponent<SampleMenu>();
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            typeof(SampleMenu).GetMethod("Awake", flags).Invoke(menu, null);
            typeof(SampleMenu).GetMethod("Refresh", flags).Invoke(menu, null);
            typeof(SampleMenu).GetMethod("LateUpdate", flags).Invoke(menu, null);
            Canvas.ForceUpdateCanvases();
            var target = new RenderTexture(1200, 1000, 24);
            camera.targetTexture = target;
            camera.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = target;
            var image = new Texture2D(1200, 1000, TextureFormat.RGB24, false);
            image.ReadPixels(new Rect(0, 0, 1200, 1000), 0, 0);
            image.Apply();
            File.WriteAllBytes(Path.GetFullPath(Path.Combine(Application.dataPath, "../../menu-preview.png")), image.EncodeToPNG());
            RenderTexture.active = previous;
            camera.targetTexture = null;
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(menu.gameObject);
            Object.DestroyImmediate(camera.gameObject);
        }

        public static void AuditScenes()
        {
            var report = new StringBuilder();
            var missing = 0;
            foreach (var path in AssetDatabase.FindAssets("t:Scene", new[] { "Assets/Samples" }).Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p))
            {
                var scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
                report.AppendLine(path);
                foreach (var root in scene.GetRootGameObjects())
                    foreach (var transform in root.GetComponentsInChildren<Transform>(true))
                    {
                        var count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject);
                        if (count == 0) continue;
                        missing += count;
                        report.AppendLine($"  MISSING {count}: {transform.name}");
                    }
            }
            var output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../scene-audit.txt"));
            File.WriteAllText(output, report.ToString());
            Debug.Log($"Scene audit: {missing} missing scripts. Report: {output}");
            Require(missing == 0, "One or more sample scenes contain missing scripts; inspect scene-audit.txt.");
        }
    }
}
