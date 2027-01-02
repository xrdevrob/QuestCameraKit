using System.Collections;
using Meta.XR;
using QuestCameraKit;
using Unity.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public enum SamplingMode
{
    Environment,
    Manual
}

public class ColorPicker : MonoBehaviour
{
    [SerializeField] private SamplingMode samplingMode = SamplingMode.Environment;

    [Header("Environment Sampling")]
    [SerializeField] private Transform raySampleOrigin;
    [SerializeField] private LineRenderer lineRenderer;

    [Header("Manual Sampling")]
    [SerializeField] private Transform manualSamplingOrigin;

    [Header("Brightness Correction")]
    [SerializeField, Range(0f, 1f)] private float targetBrightness = 0.8f;
    [SerializeField, Range(0f, 1f)] private float correctionSmoothing = 0.5f;
    [SerializeField] private int roiSize = 3;
    [SerializeField] private float minCorrection = 0.8f;
    [SerializeField] private float maxCorrection = 1.5f;

    [Header("HUD")]
    [SerializeField] private bool showColorHud = true;

    private float _prevCorrectionFactor = 1f;
    private Vector3? _lastHitPoint;
    private MaterialPropertyBlock _sampleProperties;
    private Renderer _manualRenderer;
    [SerializeField] private PassthroughCameraAccess cameraAccess;
    private EnvironmentRaycastManager _raycastManager;
    private Vector2Int _cameraResolution;

    private Canvas _hudCanvas;
    private Image _swatchImage;
    private Text _hudText;
    private Color _lastColor = Color.white;
    private bool _hasSampledColor;
    private Camera _mainCamera;
    private Transform _trackingSpace;

    private void Start()
    {
        QuestPermissionHelper.RequestStartupCameraAndScenePermissionsOnce();
        cameraAccess = ResolveCameraAccess(cameraAccess);
        _raycastManager = GetComponent<EnvironmentRaycastManager>() ?? FindAnyObjectByType<EnvironmentRaycastManager>(FindObjectsInactive.Include);
        _mainCamera = Camera.main;
        var rig = FindAnyObjectByType<OVRCameraRig>();
        _trackingSpace = rig ? rig.trackingSpace : null;

        if (!cameraAccess ||
            (samplingMode == SamplingMode.Environment && (!raySampleOrigin || !_raycastManager)) ||
            (samplingMode == SamplingMode.Manual && !manualSamplingOrigin))
        {
            Debug.LogError("ColorPicker: Missing required references.");
            enabled = false;
            return;
        }

        if (manualSamplingOrigin)
        {
            _manualRenderer = manualSamplingOrigin.GetComponent<Renderer>();
            _sampleProperties = new MaterialPropertyBlock();
        }

        SetupLineRenderer();
        if (showColorHud)
        {
            CreateColorHud();
            RefreshHud("Aim with your hand & pinch to sample");
        }
    }

    private static PassthroughCameraAccess ResolveCameraAccess(PassthroughCameraAccess configuredAccess)
    {
        if (configuredAccess)
        {
            return configuredAccess;
        }
        return FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
    }

    private void Update()
    {
        var keyboard = Keyboard.current;
        if (QuestXRInput.GetSecondaryActionDown() || keyboard?.tabKey.wasPressedThisFrame == true)
        {
            ToggleSamplingMode();
        }

        UpdateSamplingPoint();

        if (QuestXRInput.GetPrimaryActionUp() || keyboard?.spaceKey.wasPressedThisFrame == true)
        {
            PickColor();
        }

        UpdateHudPose();
    }

    private void ToggleSamplingMode()
    {
        var next = samplingMode == SamplingMode.Environment ? SamplingMode.Manual : SamplingMode.Environment;
        if (next == SamplingMode.Environment && (!raySampleOrigin || !_raycastManager)) return;
        if (next == SamplingMode.Manual && !manualSamplingOrigin) return;

        samplingMode = next;
        Debug.Log($"[ColorPicker] Mode: {samplingMode}");
        RefreshHud(samplingMode == SamplingMode.Environment ? "Mode: Environment Ray" : "Mode: Manual Sphere");
    }

    private bool TryGetActiveSamplingRay(out Ray ray)
    {
        // Hands-first: use tracked right or left hand pointer pose before controller anchor fallback.
        if (QuestXRInput.TryGetHandPointerRay(true, _trackingSpace, out ray)) return true;
        if (QuestXRInput.TryGetHandPointerRay(false, _trackingSpace, out ray)) return true;
        if (raySampleOrigin)
        {
            ray = new Ray(raySampleOrigin.position, raySampleOrigin.forward);
            return true;
        }
        ray = default;
        return false;
    }

    private Vector3 GetActiveManualPoint()
    {
        if (QuestXRInput.TryGetHandRootPose(true, _trackingSpace, out var rightPose))
        {
            return rightPose.position + rightPose.rotation * new Vector3(0f, 0f, 0.09f);
        }
        if (QuestXRInput.TryGetHandRootPose(false, _trackingSpace, out var leftPose))
        {
            return leftPose.position + leftPose.rotation * new Vector3(0f, 0f, 0.09f);
        }
        return manualSamplingOrigin ? manualSamplingOrigin.position : Vector3.zero;
    }

    private void UpdateSamplingPoint()
    {
        if (samplingMode == SamplingMode.Environment)
        {
            if (!TryGetActiveSamplingRay(out var ray))
            {
                if (lineRenderer) lineRenderer.enabled = false;
                _lastHitPoint = null;
                return;
            }

            EnvironmentRaycastHit hit = default;
            var hitSuccess = EnvironmentRaycastManager.IsSupported && _raycastManager && _raycastManager.Raycast(ray, out hit);

            if (lineRenderer)
            {
                lineRenderer.enabled = true;
                lineRenderer.SetPosition(0, ray.origin);
                lineRenderer.SetPosition(1, hitSuccess ? hit.point : ray.origin + ray.direction * 5f);
            }

            _lastHitPoint = hitSuccess ? hit.point : null;
        }
        else
        {
            if (lineRenderer) lineRenderer.enabled = false;
            _lastHitPoint = GetActiveManualPoint();
        }
    }

    private void PickColor()
    {
        if (_lastHitPoint == null || !cameraAccess || !cameraAccess.IsPlaying)
        {
            var reason = !cameraAccess || !cameraAccess.IsPlaying
                ? "Passthrough camera not ready yet"
                : "No surface hit under ray";
            Debug.LogWarning($"[ColorPicker] Pick skipped: {reason}.");
            RefreshHud(reason);
            return;
        }

        _cameraResolution = cameraAccess.CurrentResolution;
        if (_cameraResolution == Vector2Int.zero || !TryGetPixelCoordinate(_lastHitPoint.Value, out var pixel))
        {
            Debug.LogWarning("ColorPicker: Unable to project sampling point onto the camera.");
            RefreshHud("Point outside camera field of view");
            return;
        }

        var colors = cameraAccess.GetColors();
        if (!colors.IsCreated || colors.Length != _cameraResolution.x * _cameraResolution.y)
        {
            Debug.LogWarning("ColorPicker: Camera colors not ready.");
            RefreshHud("Camera pixels not ready");
            return;
        }

        var color = SampleAndCorrectColor(pixel, colors, _cameraResolution);
        _lastColor = color;
        _hasSampledColor = true;

        if (_manualRenderer)
        {
            _manualRenderer.GetPropertyBlock(_sampleProperties);
            _sampleProperties.SetColor("_BaseColor", color);
            _sampleProperties.SetColor("_Color", color);
            _manualRenderer.SetPropertyBlock(_sampleProperties);
        }

        if (!QuestXRInput.IsUsingHands)
        {
            StartCoroutine(PulseHaptics());
        }
        RefreshHud("Sampled!");
    }

    private IEnumerator PulseHaptics()
    {
        OVRInput.SetControllerVibration(0.25f, 0.2f, OVRInput.Controller.RTouch);
        yield return new WaitForSecondsRealtime(0.06f);
        OVRInput.SetControllerVibration(0f, 0f, OVRInput.Controller.RTouch);
    }

    private bool TryGetPixelCoordinate(Vector3 worldPoint, out Vector2Int pixel)
    {
        pixel = default;
        if (!cameraAccess || !cameraAccess.IsPlaying || _cameraResolution == Vector2Int.zero)
        {
            return false;
        }

        var pose = cameraAccess.GetCameraPose();
        if (Vector3.Dot(worldPoint - pose.position, pose.rotation * Vector3.forward) <= 0f) return false;
        var viewport = cameraAccess.WorldToViewportPoint(worldPoint, pose);
        if (!float.IsFinite(viewport.x) || !float.IsFinite(viewport.y) || viewport.x < 0f || viewport.x > 1f || viewport.y < 0f || viewport.y > 1f)
        {
            return false;
        }

        // PassthroughCameraAccess flips the texture vertically so viewport (0,0) = bottom-left matches row 0 of GetColors().
        pixel = new Vector2Int(
            Mathf.Clamp(Mathf.RoundToInt(viewport.x * (_cameraResolution.x - 1)), 0, _cameraResolution.x - 1),
            Mathf.Clamp(Mathf.RoundToInt(viewport.y * (_cameraResolution.y - 1)), 0, _cameraResolution.y - 1));
        return true;
    }

    private Color SampleAndCorrectColor(Vector2Int pixel, NativeArray<Color32> colors, Vector2Int resolution)
    {
        var sampledColor = (Color)colors[pixel.y * resolution.x + pixel.x];
        var brightness = CalculateRoiBrightness(pixel, colors, resolution);

        var factor = Mathf.Clamp(targetBrightness / Mathf.Max(brightness, 0.001f), minCorrection, maxCorrection);
        _prevCorrectionFactor = Mathf.Lerp(_prevCorrectionFactor, factor, correctionSmoothing);

        var corrected = (sampledColor.linear * _prevCorrectionFactor).gamma;
        return new Color(Mathf.Clamp01(corrected.r), Mathf.Clamp01(corrected.g), Mathf.Clamp01(corrected.b), sampledColor.a);
    }

    private float CalculateRoiBrightness(Vector2Int centerPixel, NativeArray<Color32> colors, Vector2Int resolution)
    {
        var sum = 0f;
        var count = 0;
        var half = Mathf.Max(1, roiSize) / 2;

        for (var i = -half; i <= half; i++)
        {
            for (var j = -half; j <= half; j++)
            {
                int xi = centerPixel.x + i, yj = centerPixel.y + j;
                if (xi < 0 || xi >= resolution.x || yj < 0 || yj >= resolution.y)
                {
                    continue;
                }

                var pixel = ((Color)colors[yj * resolution.x + xi]).linear;
                sum += 0.2126f * pixel.r + 0.7152f * pixel.g + 0.0722f * pixel.b;
                count++;
            }
        }

        return count > 0 ? sum / count : 0f;
    }

    private void CreateColorHud()
    {
        var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        var root = new GameObject("ColorPickerHUD", typeof(RectTransform), typeof(Canvas), typeof(Image));
        root.transform.SetParent(transform, false);
        _hudCanvas = root.GetComponent<Canvas>();
        _hudCanvas.renderMode = RenderMode.WorldSpace;
        var rect = root.GetComponent<RectTransform>();
        rect.sizeDelta = new Vector2(360, 108);
        rect.localScale = Vector3.one * 0.00055f;
        root.GetComponent<Image>().color = new Color(0.04f, 0.06f, 0.10f, 0.88f);

        var swatchGo = new GameObject("Swatch", typeof(RectTransform), typeof(Image));
        swatchGo.transform.SetParent(root.transform, false);
        var swatchRect = swatchGo.GetComponent<RectTransform>();
        swatchRect.anchorMin = new Vector2(0f, 0.5f);
        swatchRect.anchorMax = new Vector2(0f, 0.5f);
        swatchRect.pivot = new Vector2(0f, 0.5f);
        swatchRect.anchoredPosition = new Vector2(14f, 0f);
        swatchRect.sizeDelta = new Vector2(72f, 72f);
        _swatchImage = swatchGo.GetComponent<Image>();
        _swatchImage.color = _lastColor;

        var txtGo = new GameObject("Info", typeof(RectTransform), typeof(Text));
        txtGo.transform.SetParent(root.transform, false);
        _hudText = txtGo.GetComponent<Text>();
        _hudText.font = font;
        _hudText.fontSize = 18;
        _hudText.color = Color.white;
        _hudText.supportRichText = true;
        _hudText.alignment = TextAnchor.MiddleLeft;
        _hudText.rectTransform.anchorMin = Vector2.zero;
        _hudText.rectTransform.anchorMax = Vector2.one;
        _hudText.rectTransform.offsetMin = new Vector2(100f, 8f);
        _hudText.rectTransform.offsetMax = new Vector2(-12f, -8f);
    }

    private void RefreshHud(string status)
    {
        if (!_hudText) return;
        if (_swatchImage) _swatchImage.color = _lastColor;
        var modeLabel = samplingMode == SamplingMode.Environment ? "Env Ray" : "Manual";
        if (_hasSampledColor)
        {
            var c32 = (Color32)_lastColor;
            var hex = ColorUtility.ToHtmlStringRGB(_lastColor);
            _hudText.text = $"<b>#{hex}</b>  <size=15><color=#A9BCD0>({modeLabel})</color></size>\n" +
                            $"<size=15>RGB({c32.r}, {c32.g}, {c32.b})</size>\n" +
                            $"<size=14><color=#74DEFF>{status}</color></size>";
        }
        else
        {
            _hudText.text = $"<b>Color Picker</b>  <size=15><color=#A9BCD0>({modeLabel})</color></size>\n" +
                            $"<size=15><color=#74DEFF>{status}</color></size>\n" +
                            "<size=13>Pinch: sample   •   Middle pinch: mode</size>";
        }
    }

    private void UpdateHudPose()
    {
        if (!_hudCanvas) return;

        Vector3 anchorPos;
        Quaternion anchorRot;
        if (QuestXRInput.TryGetHandRootPose(true, _trackingSpace, out var rightPose))
        {
            anchorPos = rightPose.position;
            anchorRot = rightPose.rotation;
        }
        else if (QuestXRInput.TryGetHandRootPose(false, _trackingSpace, out var leftPose))
        {
            anchorPos = leftPose.position;
            anchorRot = leftPose.rotation;
        }
        else
        {
            var anchor = samplingMode == SamplingMode.Environment && raySampleOrigin ? raySampleOrigin : manualSamplingOrigin;
            if (!anchor) return;
            anchorPos = anchor.position;
            anchorRot = anchor.rotation;
        }

        if (!_mainCamera) _mainCamera = Camera.main;
        var pos = anchorPos + Vector3.up * 0.11f;
        var rot = _mainCamera
            ? Quaternion.LookRotation(pos - _mainCamera.transform.position, Vector3.up)
            : anchorRot;
        _hudCanvas.transform.SetPositionAndRotation(pos, rot);
    }

    private void SetupLineRenderer()
    {
        if (!lineRenderer)
        {
            return;
        }

        lineRenderer.enabled = true;
        lineRenderer.positionCount = 2;
        lineRenderer.startWidth = lineRenderer.endWidth = 0.01f;
    }
}
