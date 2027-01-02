using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Meta.XR;
using Meta.XR.MRUtilityKit;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace QuestCameraKit
{
    public sealed class SampleMenu : MonoBehaviour
    {
        private string[] _paths;
        private Canvas _canvas;
        private Text _text;
        private Text _statusText;
        private Text _controlsText;
        private Button _permissionButton;
        private Canvas _hintCanvas;
        private Text _hintText;
        private float _hintHideTime;
        private Canvas _palmCanvas;
        private Camera _camera;
        private Transform _trackingSpace;
        private int _selected;
        private bool _stickHeld;
        private bool _loading;
        private float _nextStatusRefreshTime;
        private bool _openMenuRequestedByIntent;
        private bool _intentChecked;
        private Coroutine _diagnosticsCoroutine;
        private readonly List<(Button button, Image bg, Text label)> _sampleButtons = new();

        public bool IsVisible => _canvas && _canvas.enabled;
        public int SampleCount => _paths?.Length ?? 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Install()
        {
            if (AvailableScenes().Length > 1)
            {
                var root = new GameObject("Sample menu");
                root.AddComponent<SampleMenu>();
                root.AddComponent<QuestUIRayInteractor>();
            }
        }

        private void Awake()
        {
            _paths = AvailableScenes();
            if (Application.isPlaying)
            {
                DontDestroyOnLoad(gameObject);
                QuestPermissionHelper.RequestStartupCameraAndScenePermissionsOnce();
            }

            BuildMenuCanvas();
            BuildHintCanvas();
            BuildPalmMenuButton();
            SceneManager.sceneLoaded += SceneLoaded;
            Refresh();
        }

        private void OnDestroy() => SceneManager.sceneLoaded -= SceneLoaded;

        private void BuildMenuCanvas()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var panel = new GameObject("Samples", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image));
            panel.transform.SetParent(transform, false);
            _canvas = panel.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.WorldSpace;
            _canvas.sortingOrder = 100;
            var rect = panel.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(820, 760);
            rect.localScale = Vector3.one * 0.00115f;
            panel.GetComponent<Image>().color = new Color(0.04f, 0.06f, 0.10f, 0.96f);

            // Header accent bar
            var accent = new GameObject("Accent", typeof(RectTransform), typeof(Image));
            accent.transform.SetParent(panel.transform, false);
            var accentRect = accent.GetComponent<RectTransform>();
            accentRect.anchorMin = new Vector2(0f, 1f);
            accentRect.anchorMax = new Vector2(1f, 1f);
            accentRect.pivot = new Vector2(0.5f, 1f);
            accentRect.sizeDelta = new Vector2(0f, 6f);
            accent.GetComponent<Image>().color = new Color(0.28f, 0.80f, 1f, 1f);

            // Title & subtitle
            _text = CreateText(panel.transform, "Header", font, 24, TextAnchor.UpperLeft, Color.white);
            var headerRect = _text.rectTransform;
            headerRect.anchorMin = new Vector2(0f, 1f);
            headerRect.anchorMax = new Vector2(1f, 1f);
            headerRect.pivot = new Vector2(0.5f, 1f);
            headerRect.anchoredPosition = new Vector2(-42f, -24f);
            headerRect.sizeDelta = new Vector2(-148f, 78f);

            // Hands-first Close button in top-right header
            var closeGo = new GameObject("CloseHub", typeof(RectTransform), typeof(Image), typeof(Button));
            closeGo.transform.SetParent(panel.transform, false);
            var closeRect = closeGo.GetComponent<RectTransform>();
            closeRect.anchorMin = new Vector2(1f, 1f);
            closeRect.anchorMax = new Vector2(1f, 1f);
            closeRect.pivot = new Vector2(1f, 1f);
            closeRect.anchoredPosition = new Vector2(-28f, -24f);
            closeRect.sizeDelta = new Vector2(96f, 44f);
            var closeBg = closeGo.GetComponent<Image>();
            closeBg.color = new Color(0.16f, 0.22f, 0.31f, 0.94f);
            var closeBtn = closeGo.GetComponent<Button>();
            closeBtn.targetGraphic = closeBg;
            closeBtn.onClick.AddListener(() => SetHubVisible(false));
            var closeLabel = CreateText(closeGo.transform, "CloseLabel", font, 19, TextAnchor.MiddleCenter, Color.white);
            closeLabel.text = "<b>Close</b>";
            closeLabel.rectTransform.anchorMin = Vector2.zero;
            closeLabel.rectTransform.anchorMax = Vector2.one;
            closeLabel.rectTransform.offsetMin = Vector2.zero;
            closeLabel.rectTransform.offsetMax = Vector2.zero;

            // Permission & live camera status bar
            _statusText = CreateText(panel.transform, "StatusBar", font, 19, TextAnchor.MiddleLeft, new Color(0.82f, 0.89f, 0.96f, 1f));
            var statusRect = _statusText.rectTransform;
            statusRect.anchorMin = new Vector2(0f, 1f);
            statusRect.anchorMax = new Vector2(1f, 1f);
            statusRect.pivot = new Vector2(0.5f, 1f);
            statusRect.anchoredPosition = new Vector2(0f, -104f);
            statusRect.sizeDelta = new Vector2(-64f, 38f);

            // Sample buttons list
            _sampleButtons.Clear();
            const float startY = -156f;
            const float rowHeight = 68f;
            const float rowGap = 10f;
            for (var i = 0; i < _paths.Length; i++)
            {
                var idx = i;
                var row = new GameObject($"Sample_{i}", typeof(RectTransform), typeof(Image), typeof(Button));
                row.transform.SetParent(panel.transform, false);
                var rowRect = row.GetComponent<RectTransform>();
                rowRect.anchorMin = new Vector2(0f, 1f);
                rowRect.anchorMax = new Vector2(1f, 1f);
                rowRect.pivot = new Vector2(0.5f, 1f);
                rowRect.anchoredPosition = new Vector2(0f, startY - i * (rowHeight + rowGap));
                rowRect.sizeDelta = new Vector2(-64f, rowHeight);

                var bg = row.GetComponent<Image>();
                bg.color = new Color(0.10f, 0.14f, 0.21f, 0.92f);

                var btn = row.GetComponent<Button>();
                btn.targetGraphic = bg;
                btn.onClick.AddListener(() => SelectAndOpen(idx));

                var rowLabel = CreateText(row.transform, "Label", font, 21, TextAnchor.MiddleLeft, Color.white);
                rowLabel.rectTransform.anchorMin = Vector2.zero;
                rowLabel.rectTransform.anchorMax = Vector2.one;
                rowLabel.rectTransform.offsetMin = new Vector2(20f, 6f);
                rowLabel.rectTransform.offsetMax = new Vector2(-20f, -6f);

                _sampleButtons.Add((btn, bg, rowLabel));
            }

            // Request missing permissions button (hidden when all granted)
            var permGo = new GameObject("RequestPermissions", typeof(RectTransform), typeof(Image), typeof(Button));
            permGo.transform.SetParent(panel.transform, false);
            var permRect = permGo.GetComponent<RectTransform>();
            permRect.anchorMin = new Vector2(0f, 0f);
            permRect.anchorMax = new Vector2(1f, 0f);
            permRect.pivot = new Vector2(0.5f, 0f);
            permRect.anchoredPosition = new Vector2(0f, 92f);
            permRect.sizeDelta = new Vector2(-64f, 44f);
            var permBg = permGo.GetComponent<Image>();
            permBg.color = new Color(0.75f, 0.45f, 0.08f, 0.95f);
            _permissionButton = permGo.GetComponent<Button>();
            _permissionButton.targetGraphic = permBg;
            _permissionButton.onClick.AddListener(() =>
            {
                QuestPermissionHelper.RequestPermissions(camera: true, scene: true, microphone: true, onComplete: RefreshStatus);
            });
            var permLabel = CreateText(permGo.transform, "PermLabel", font, 20, TextAnchor.MiddleCenter, Color.white);
            permLabel.text = "<b>Grant Missing Camera / Spatial / Mic Permissions</b>";
            permLabel.rectTransform.anchorMin = Vector2.zero;
            permLabel.rectTransform.anchorMax = Vector2.one;
            permLabel.rectTransform.offsetMin = Vector2.zero;
            permLabel.rectTransform.offsetMax = Vector2.zero;
            permGo.SetActive(false);

            // Footer controls cheat-sheet
            _controlsText = CreateText(panel.transform, "Controls", font, 18, TextAnchor.LowerLeft, new Color(0.68f, 0.77f, 0.88f, 1f));
            var footerRect = _controlsText.rectTransform;
            footerRect.anchorMin = new Vector2(0f, 0f);
            footerRect.anchorMax = new Vector2(1f, 0f);
            footerRect.pivot = new Vector2(0.5f, 0f);
            footerRect.anchoredPosition = new Vector2(0f, 20f);
            footerRect.sizeDelta = new Vector2(-64f, 64f);
        }

        private void BuildHintCanvas()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var pill = new GameObject("MenuHint", typeof(RectTransform), typeof(Canvas), typeof(Image));
            pill.transform.SetParent(transform, false);
            _hintCanvas = pill.GetComponent<Canvas>();
            _hintCanvas.renderMode = RenderMode.WorldSpace;
            _hintCanvas.sortingOrder = 90;
            var rect = pill.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(560, 56);
            rect.localScale = Vector3.one * 0.0009f;
            pill.GetComponent<Image>().color = new Color(0.04f, 0.06f, 0.10f, 0.82f);

            _hintText = CreateText(pill.transform, "HintText", font, 20, TextAnchor.MiddleCenter, new Color(0.84f, 0.94f, 1f, 1f));
            _hintText.rectTransform.anchorMin = Vector2.zero;
            _hintText.rectTransform.anchorMax = Vector2.one;
            _hintText.rectTransform.offsetMin = new Vector2(12f, 4f);
            _hintText.rectTransform.offsetMax = new Vector2(-12f, -4f);
            _hintCanvas.enabled = false;
        }

        private void BuildPalmMenuButton()
        {
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var palmGo = new GameObject("PalmSamplesButton", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(Image), typeof(Button));
            palmGo.transform.SetParent(transform, false);
            _palmCanvas = palmGo.GetComponent<Canvas>();
            _palmCanvas.renderMode = RenderMode.WorldSpace;
            _palmCanvas.sortingOrder = 95;
            var rect = palmGo.GetComponent<RectTransform>();
            rect.sizeDelta = new Vector2(170f, 54f);
            rect.localScale = Vector3.one * 0.00055f;
            var bg = palmGo.GetComponent<Image>();
            bg.color = new Color(0.06f, 0.12f, 0.20f, 0.92f);
            var btn = palmGo.GetComponent<Button>();
            btn.targetGraphic = bg;
            btn.onClick.AddListener(() => SetHubVisible(true));
            var label = CreateText(palmGo.transform, "PalmLabel", font, 20, TextAnchor.MiddleCenter, new Color(0.86f, 0.96f, 1f, 1f));
            label.text = "<b>Samples</b>";
            label.rectTransform.anchorMin = Vector2.zero;
            label.rectTransform.anchorMax = Vector2.one;
            label.rectTransform.offsetMin = Vector2.zero;
            label.rectTransform.offsetMax = Vector2.zero;
            _palmCanvas.enabled = false;
        }

        private void SetHubVisible(bool visible)
        {
            if (!_canvas || _canvas.enabled == visible) return;
            _canvas.enabled = visible;
            if (visible && _hintCanvas) _hintCanvas.enabled = false;
            if (visible && _palmCanvas) _palmCanvas.enabled = false;
            _stickHeld = true;
            Refresh();
            Debug.Log(_canvas.enabled ? "[SampleMenu] Hub opened" : "[SampleMenu] Hub closed");
        }

        private static Text CreateText(Transform parent, string name, Font font, int size, TextAnchor anchor, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var txt = go.GetComponent<Text>();
            txt.font = font;
            txt.fontSize = size;
            txt.alignment = anchor;
            txt.color = color;
            txt.supportRichText = true;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            return txt;
        }

        private void SceneLoaded(Scene scene, LoadSceneMode mode)
        {
            _camera = Camera.main;
            var rig = FindAnyObjectByType<OVRCameraRig>();
            _trackingSpace = rig ? rig.trackingSpace : null;
            _selected = Mathf.Max(0, System.Array.IndexOf(_paths, scene.path));
            _loading = false;

            if (!_intentChecked)
            {
                _intentChecked = true;
                if (TryHandleLaunchIntent(scene.path))
                {
                    return;
                }
            }

            _canvas.enabled = _openMenuRequestedByIntent;
            if (!_canvas.enabled)
            {
                ShowHint($"{Label(scene.path)}  •  Look at left palm or pinch menu for Samples", 6f);
            }
            else if (_hintCanvas)
            {
                _hintCanvas.enabled = false;
            }
            Refresh();
            Debug.Log($"[SampleMenu] Scene loaded '{scene.name}' (hubVisible={IsVisible})");

            if (_diagnosticsCoroutine != null) StopCoroutine(_diagnosticsCoroutine);
            if (Debug.isDebugBuild)
            {
                _diagnosticsCoroutine = StartCoroutine(LogSceneDiagnostics(scene.name));
            }
        }

        private bool TryHandleLaunchIntent(string currentScenePath)
        {
            string sampleExtra = null;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using var intent = activity?.Call<AndroidJavaObject>("getIntent");
                if (intent != null)
                {
                    var openMenuExtra = intent.Call<string>("getStringExtra", "openMenu");
                    if (string.Equals(openMenuExtra, "true", StringComparison.OrdinalIgnoreCase) || openMenuExtra == "1")
                    {
                        _openMenuRequestedByIntent = true;
                    }
                    sampleExtra = intent.Call<string>("getStringExtra", "sample");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[QuestCameraKit] Could not read Android launch intent: {e.Message}");
            }
#else
            var args = Environment.GetCommandLineArgs();
            for (var i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], "-openMenu", StringComparison.OrdinalIgnoreCase))
                {
                    _openMenuRequestedByIntent = true;
                }
                else if (string.Equals(args[i], "-sample", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                {
                    sampleExtra = args[i + 1];
                }
            }
#endif
            if (string.IsNullOrWhiteSpace(sampleExtra)) return false;

            var targetIndex = ResolveSampleIndex(sampleExtra.Trim());
            if (targetIndex < 0 || targetIndex >= _paths.Length)
            {
                Debug.LogWarning($"[QuestCameraKit] Launch requested unknown sample '{sampleExtra}'.");
                return false;
            }

            Debug.Log($"[QuestCameraKit] Launch intent selecting sample '{Path.GetFileNameWithoutExtension(_paths[targetIndex])}' (openMenu={_openMenuRequestedByIntent}).");
            if (_paths[targetIndex] == currentScenePath) return false;

            _selected = targetIndex;
            _loading = true;
            SceneManager.LoadSceneAsync(_paths[targetIndex], LoadSceneMode.Single);
            return true;
        }

        private int ResolveSampleIndex(string token)
        {
            if (int.TryParse(token, out var oneBased) && oneBased >= 1 && oneBased <= _paths.Length)
            {
                return oneBased - 1;
            }

            for (var i = 0; i < _paths.Length; i++)
            {
                var fileName = Path.GetFileNameWithoutExtension(_paths[i]);
                if (string.Equals(fileName, token, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(Label(_paths[i]), token, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            return -1;
        }

        private IEnumerator LogSceneDiagnostics(string sceneName)
        {
            yield return new WaitForSecondsRealtime(2.5f);
            EmitSceneStatusLog(sceneName, "t+2.5s");
            yield return new WaitForSecondsRealtime(3.5f);
            EmitSceneStatusLog(sceneName, "t+6.0s");
        }

        private void EmitSceneStatusLog(string sceneName, string phase)
        {
            var pcas = FindObjectsByType<PassthroughCameraAccess>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            var pcaSummary = pcas.Length == 0
                ? "none"
                : string.Join(",", pcas.Select(p => $"{p.CameraPosition}:{(p.IsPlaying ? $"playing({p.CurrentResolution.x}x{p.CurrentResolution.y})" : "waiting")}"));

            var extras = "";
            var detector = FindAnyObjectByType<ObjectDetector>();
            if (detector) extras += $" | ObjectDetector(backend={detector.ActiveBackend},splitNms={detector.IsUsingSplitNms},inferences={detector.CompletedInferenceCount})";
            if (MRUK.Instance) extras += $" | MRUK(qrSupported={MRUK.Instance.QRCodeTrackingSupported},qrEnabled={MRUK.Instance.SceneSettings.TrackerConfiguration.QRCodeTrackingEnabled})";
            var shaderCtrl = FindAnyObjectByType<CameraMapping.StereoCameraMappingController>();
            if (shaderCtrl) extras += $" | Shaders(appliedHz={shaderCtrl.AppliedRefreshRate:F0},kawaseBlur={shaderCtrl.IsBlurReady})";
            var connector = FindAnyObjectByType<OpenAI.ImageOpenAIConnector>();
            if (connector) extras += $" | ImageLLM(model={connector.ActiveVisionModel},hasKey={connector.HasApiKey})";
            var webrtc = FindAnyObjectByType<WebRTC.WebRTCController>();
            if (webrtc) extras += $" | WebRTC(enabled={webrtc.enabled})";

            Debug.Log($"[QuestCameraKit] Status({phase}) scene={sceneName} hubVisible={IsVisible} " +
                      $"perms(cam={QuestPermissionHelper.HasCameraPermission},scene={QuestPermissionHelper.HasScenePermission},mic={QuestPermissionHelper.HasMicrophonePermission}) " +
                      $"pca=[{pcaSummary}] envRaycastSupported={EnvironmentRaycastManager.IsSupported}{extras}");
        }

        private void ShowHint(string message, float durationSeconds)
        {
            if (!_hintCanvas || !_hintText) return;
            _hintText.text = message;
            _hintCanvas.enabled = true;
            _hintHideTime = Time.unscaledTime + durationSeconds;
        }

        public static string[] AvailableScenes()
        {
#if UNITY_EDITOR
            // Editor sceneCountInBuildSettings also includes disabled scenes.
            return UnityEditor.EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray();
#else
            return Enumerable.Range(0, SceneManager.sceneCountInBuildSettings).Select(SceneUtility.GetScenePathByBuildIndex).ToArray();
#endif
        }

        public static string Label(string scenePath)
        {
            return Path.GetFileNameWithoutExtension(scenePath) switch
            {
                "ColorPicker" => "Color picker",
                "ObjectDetection" => "Object detection",
                "CameraMappingForShaders" => "Camera shaders",
                "ImageLLM" => "Image + voice AI",
                "WebRTC-Quest" => "WebRTC streaming",
                "QRCodeDetection" => "QR tracking (Meta native)",
                var name => name
            };
        }

        public static string Subtitle(string scenePath)
        {
            return Path.GetFileNameWithoutExtension(scenePath) switch
            {
                "ColorPicker" => "Raycast real surfaces & sample live RGB/Hex colors",
                "ObjectDetection" => "On-device YOLOv9 inference projected in 3D space",
                "CameraMappingForShaders" => "Stereo camera mapping, frosted glass & wavy portal",
                "ImageLLM" => "Ask spoken questions about your surroundings via Vision LLM",
                "WebRTC-Quest" => "Stream passthrough camera video to a receiving peer",
                "QRCodeDetection" => "Zero-dependency QR decoding & bounds via Meta MRUK",
                _ => "Mixed reality camera sample"
            };
        }

        public static string ControlsHint(string scenePath)
        {
            return Path.GetFileNameWithoutExtension(scenePath) switch
            {
                "ColorPicker" => "Pinch (or A): sample color   •   Middle pinch (or B): switch ray/manual mode",
                "ObjectDetection" => "Detects objects automatically   •   Look around to place 3D markers",
                "CameraMappingForShaders" => "Pinch (or A): toggle VisionOS Frosted Glass / 3-Panel Gallery",
                "ImageLLM" => "Pinch Record (or pinch anywhere): start/stop voice question (needs local API key)",
                "WebRTC-Quest" => "Pinch (or A): start WebRTC video stream (needs signaling server)",
                "QRCodeDetection" => "Look at any QR code   •   Pinch hand panel to toggle tracking",
                _ => "Left palm menu (or Y): toggle Sample Hub"
            };
        }

        private void SelectAndOpen(int index)
        {
            if (_loading || index < 0 || index >= _paths.Length) return;
            _selected = index;
            _canvas.enabled = false;
            var targetName = Path.GetFileNameWithoutExtension(_paths[_selected]);
            if (_paths[_selected] == SceneManager.GetActiveScene().path)
            {
                Debug.Log($"[SampleMenu] Hub closed (staying on '{targetName}')");
                Refresh();
                return;
            }
            _loading = true;
            Debug.Log($"[SampleMenu] Loading scene '{targetName}'");
            SceneManager.LoadSceneAsync(_paths[_selected], LoadSceneMode.Single);
        }

        private void Update()
        {
            if (_loading) return;

            var keyboard = Keyboard.current;
            if (QuestXRInput.GetMenuToggleDown(_trackingSpace, _camera) || keyboard?.mKey.wasPressedThisFrame == true)
            {
                SetHubVisible(!_canvas.enabled);
            }

            if (_hintCanvas && _hintCanvas.enabled && Time.unscaledTime >= _hintHideTime)
            {
                _hintCanvas.enabled = false;
            }

            if (!_canvas.enabled) return;

            if (Time.unscaledTime >= _nextStatusRefreshTime)
            {
                _nextStatusRefreshTime = Time.unscaledTime + 0.5f;
                RefreshStatus();
            }

            // Keyboard direct shortcuts 1-6 in Editor
            if (keyboard != null)
            {
                Key[] numKeys = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6 };
                for (var i = 0; i < numKeys.Length && i < _paths.Length; i++)
                {
                    if (keyboard[numKeys[i]].wasPressedThisFrame)
                    {
                        SelectAndOpen(i);
                        return;
                    }
                }
            }

            var axis = QuestXRInput.GetLeftThumbstick().y;
            var direction = keyboard?.downArrowKey.wasPressedThisFrame == true ? 1
                : keyboard?.upArrowKey.wasPressedThisFrame == true ? -1 : 0;
            if (!_stickHeld && Mathf.Abs(axis) > 0.6f) direction = axis < 0 ? 1 : -1;
            _stickHeld = Mathf.Abs(axis) > 0.3f;
            if (direction != 0 && _paths.Length > 0)
            {
                _selected = (_selected + direction + _paths.Length) % _paths.Length;
                Refresh();
                Debug.Log($"[SampleMenu] Selected '{Path.GetFileNameWithoutExtension(_paths[_selected])}'");
            }

            if (QuestXRInput.GetButtonXDown() || keyboard?.enterKey.wasPressedThisFrame == true)
            {
                SelectAndOpen(_selected);
            }
        }

        private void LateUpdate()
        {
            if (!_camera) _camera = Camera.main;
            if (!_camera) return;

            if (_canvas && _canvas.enabled)
            {
                _canvas.worldCamera = _camera;
                _canvas.transform.SetPositionAndRotation(
                    _camera.transform.position + _camera.transform.forward * 1.15f,
                    _camera.transform.rotation);
            }

            if (_hintCanvas && _hintCanvas.enabled)
            {
                _hintCanvas.worldCamera = _camera;
                var pos = _camera.transform.position + _camera.transform.forward * 1.1f + _camera.transform.up * 0.24f;
                _hintCanvas.transform.SetPositionAndRotation(pos, _camera.transform.rotation);
            }

            if (_palmCanvas)
            {
                Pose leftPose = default;
                var showPalm = (!_canvas || !_canvas.enabled) &&
                               QuestXRInput.IsLeftPalmFacingCamera(_trackingSpace, _camera) &&
                               QuestXRInput.TryGetHandRootPose(false, _trackingSpace, out leftPose);
                _palmCanvas.enabled = showPalm;
                if (showPalm)
                {
                    _palmCanvas.worldCamera = _camera;
                    var toCam = (_camera.transform.position - leftPose.position).normalized;
                    var pos = leftPose.position + Vector3.up * 0.065f + toCam * 0.045f;
                    var rot = Quaternion.LookRotation(pos - _camera.transform.position, Vector3.up);
                    _palmCanvas.transform.SetPositionAndRotation(pos, rot);
                }
            }
        }

        private void Refresh()
        {
            if (!_text) return;
            var activePath = SceneManager.GetActiveScene().path;
            var activeName = string.IsNullOrEmpty(activePath) ? "Sample Hub" : Label(activePath);
            _text.text = $"<size=34><b>QuestCameraKit</b></size>   <color=#74DEFF><size=20>Sample Hub</size></color>\n" +
                         $"<size=19><color=#9FB2C9>Active: <b>{activeName}</b></color></size>";

            for (var i = 0; i < _sampleButtons.Count && i < _paths.Length; i++)
            {
                var (_, bg, label) = _sampleButtons[i];
                var isSelected = i == _selected;
                var isActive = _paths[i] == activePath;
                bg.color = isSelected
                    ? new Color(0.11f, 0.30f, 0.45f, 0.98f)
                    : new Color(0.09f, 0.13f, 0.19f, 0.92f);

                var badge = isActive ? "  <color=#64F5A1>[ACTIVE]</color>" : "";
                var prefix = isSelected ? "<color=#74DEFF>›</color> " : "  ";
                label.text = $"{prefix}<b>{i + 1}. {Label(_paths[i])}</b>{badge}\n" +
                             $"<size=16><color=#A9BCD0>    {Subtitle(_paths[i])}</color></size>";
            }

            if (_controlsText)
            {
                _controlsText.text = $"<color=#D6E6F7>{ControlsHint(activePath)}</color>\n" +
                                     "<size=16>Hands: <b>Point & Pinch</b> to select  •  <b>Left palm menu</b> toggles hub  •  Controllers: <b>Y / Stick / X</b></size>";
            }

            RefreshStatus();
        }

        private void RefreshStatus()
        {
            if (!_statusText) return;
            var hasCam = QuestPermissionHelper.HasCameraPermission;
            var hasScene = QuestPermissionHelper.HasScenePermission;
            var hasMic = QuestPermissionHelper.HasMicrophonePermission;

            var pca = FindAnyObjectByType<PassthroughCameraAccess>();
            var feedInfo = pca && pca.IsPlaying
                ? $"<color=#64F5A1>Feed {pca.CurrentResolution.x}×{pca.CurrentResolution.y}</color>"
                : (pca ? "<color=#FFD166>Feed waiting…</color>" : "<color=#9FB2C9>No PCA in scene</color>");

            string Badge(string name, bool ok) => ok
                ? $"<color=#64F5A1>● {name}</color>"
                : $"<color=#FF7B7B>○ {name}</color>";

            _statusText.text = $"{Badge("Camera", hasCam)}   {Badge("Spatial", hasScene)}   {Badge("Mic", hasMic)}   |   {feedInfo}";

            if (_permissionButton)
            {
                _permissionButton.gameObject.SetActive(!hasCam || !hasScene);
            }
        }
    }
}
