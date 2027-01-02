using System;
using System.Collections.Generic;
using Meta.XR;
using UnityEngine;

public readonly struct Detection2D
{
    public readonly float CenterX;
    public readonly float CenterY;
    public readonly float Width;
    public readonly float Height;
    public readonly int LabelId;
    public readonly float Confidence;

    public Detection2D(float centerX, float centerY, float width, float height, int labelId, float confidence)
    {
        CenterX = centerX;
        CenterY = centerY;
        Width = width;
        Height = height;
        LabelId = labelId;
        Confidence = confidence;
    }
}

public class ObjectRenderer : MonoBehaviour
{
    [Header("Camera & Raycast Settings")]
    [SerializeField] private float mergeThreshold = 0.25f;
    [SerializeField, Range(0.05f, 1f)] private float smoothingFactor = 0.45f;

    [Header("Marker Settings")]
    [SerializeField] private GameObject markerPrefab;
    [SerializeField, Min(0.2f)] private float markerTimeout = 1.5f;

    [Header("Label Filtering")]
    [SerializeField] private YOLOv9Labels[] labelFilters;
    [SerializeField, Range(0f, 1f)] private float minConfidence = 0.2f;

    private sealed class TrackedMarker
    {
        public YOLOv9Labels Label;
        public MarkerController Controller;
        public Vector3 Position;
        public Quaternion Rotation;
        public Vector3 Scale;
        public float LastSeenTime;
    }

    private const float ModelInputSize = 640f;
    private const float MinMarkerDimensionMeters = 0.04f;
    private const float MaxMarkerDimensionMeters = 3.5f;

    private PassthroughCameraAccess _cameraAccess;
    private EnvironmentRaycastManager _envRaycastManager;
    private readonly List<TrackedMarker> _trackedMarkers = new();
    private readonly List<MarkerController> _markerPool = new();

    private void Awake()
    {
        _cameraAccess = GetComponent<PassthroughCameraAccess>() ?? FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
        _envRaycastManager = GetComponent<EnvironmentRaycastManager>() ?? FindAnyObjectByType<EnvironmentRaycastManager>(FindObjectsInactive.Include);
        if (!_cameraAccess || !_envRaycastManager)
        {
            Debug.LogWarning("[ObjectRenderer] PassthroughCameraAccess or EnvironmentRaycastManager is missing.");
        }
    }

    public void RenderDetections(
        Unity.InferenceEngine.Tensor<float> coords,
        Unity.InferenceEngine.Tensor<int> labelIDs,
        Unity.InferenceEngine.Tensor<float> confidences = null,
        Pose? capturePose = null)
    {
        if (coords == null || labelIDs == null || coords.shape.rank != 2 || coords.shape[1] < 4)
        {
            return;
        }

        if (!_cameraAccess || !_cameraAccess.IsPlaying || !_envRaycastManager || !EnvironmentRaycastManager.IsSupported || !markerPrefab)
        {
            return;
        }

        var camPose = capturePose ?? _cameraAccess.GetCameraPose();
        var invCamRot = Quaternion.Inverse(camPose.rotation);
        var now = Time.time;
        var numDetections = Mathf.Min(coords.shape[0], labelIDs.shape.length);

        for (var i = 0; i < numDetections; i++)
        {
            var detectedCenterX = coords[i, 0];
            var detectedCenterY = coords[i, 1];
            var detectedWidth = coords[i, 2];
            var detectedHeight = coords[i, 3];

            var labelId = labelIDs[i];
            if (!Enum.IsDefined(typeof(YOLOv9Labels), labelId)) continue;
            var detectedLabel = (YOLOv9Labels)labelId;

            if (labelFilters is { Length: > 0 } && !Array.Exists(labelFilters, label => label == detectedLabel)) continue;
            var confidence = GetConfidence(coords, confidences, i);
            if (confidence >= 0f && confidence < minConfidence) continue;
            if (!float.IsFinite(detectedCenterX) || !float.IsFinite(detectedCenterY) ||
                !float.IsFinite(detectedWidth) || !float.IsFinite(detectedHeight) ||
                detectedWidth <= 0f || detectedHeight <= 0f) continue;

            // Convert center+size in model-input pixel space (Y-down) to normalized viewport rect (origin bottom-left, Y-up).
            var x1 = Mathf.Clamp01((detectedCenterX - detectedWidth * 0.5f) / ModelInputSize);
            var y1 = Mathf.Clamp01((detectedCenterY - detectedHeight * 0.5f) / ModelInputSize);
            var x2 = Mathf.Clamp01((detectedCenterX + detectedWidth * 0.5f) / ModelInputSize);
            var y2 = Mathf.Clamp01((detectedCenterY + detectedHeight * 0.5f) / ModelInputSize);

            var viewportRect = new Rect(x1, 1f - y2, Mathf.Max(0.001f, x2 - x1), Mathf.Max(0.001f, y2 - y1));

            // 1. Cast center ray through the captured camera pose to find depth via EnvironmentRaycastManager.
            var centerRay = _cameraAccess.ViewportPointToRay(viewportRect.center, camPose);
            if (!_envRaycastManager.Raycast(centerRay, out var centerHit))
            {
                continue;
            }

            var distance = Vector3.Distance(camPose.position, centerHit.point);
            if (distance < 0.1f || distance > 12f) continue;

            // 2. Build a camera-facing plane perpendicular to the camera-to-object axis at the hit depth.
            //    Avoids skewed/exploded boxes from slanted or invalid depth normals.
            var worldCenter = centerRay.GetPoint(distance);
            var viewNormal = (worldCenter - camPose.position).normalized;
            if (viewNormal.sqrMagnitude < 1e-6f) continue;
            var plane = new Plane(viewNormal, worldCenter);

            // 3. Project viewport min/max corners onto that plane and measure meters in camera-local space.
            var minRay = _cameraAccess.ViewportPointToRay(viewportRect.min, camPose);
            var maxRay = _cameraAccess.ViewportPointToRay(viewportRect.max, camPose);
            if (!plane.Raycast(minRay, out var dMin) || !plane.Raycast(maxRay, out var dMax))
            {
                continue;
            }

            var worldMin = minRay.GetPoint(dMin);
            var worldMax = maxRay.GetPoint(dMax);
            var minLocal = invCamRot * (worldMin - camPose.position);
            var maxLocal = invCamRot * (worldMax - camPose.position);

            var widthMeters = Mathf.Clamp(Mathf.Abs(maxLocal.x - minLocal.x), MinMarkerDimensionMeters, MaxMarkerDimensionMeters);
            var heightMeters = Mathf.Clamp(Mathf.Abs(maxLocal.y - minLocal.y), MinMarkerDimensionMeters, MaxMarkerDimensionMeters);
            var markerScale = new Vector3(widthMeters, heightMeters, 1f);
            var markerRotation = Quaternion.LookRotation(viewNormal, Vector3.up);

            var labelText = confidence >= 0f
                ? $"{detectedLabel} ({confidence * 100f:F0}%)"
                : detectedLabel.ToString();

            UpsertMarker(detectedLabel, worldCenter, markerRotation, markerScale, labelText, now);
        }

        PruneExpiredMarkers(now);
    }

    public void RenderDetections(IReadOnlyList<Detection2D> detections, Pose? capturePose = null)
    {
        if (detections == null || !_cameraAccess || !_cameraAccess.IsPlaying || !_envRaycastManager || !EnvironmentRaycastManager.IsSupported || !markerPrefab)
        {
            return;
        }

        var camPose = capturePose ?? _cameraAccess.GetCameraPose();
        var invCamRot = Quaternion.Inverse(camPose.rotation);
        var now = Time.time;

        for (var i = 0; i < detections.Count; i++)
        {
            var det = detections[i];
            if (!Enum.IsDefined(typeof(YOLOv9Labels), det.LabelId)) continue;
            var detectedLabel = (YOLOv9Labels)det.LabelId;

            if (labelFilters is { Length: > 0 } && !Array.Exists(labelFilters, label => label == detectedLabel)) continue;
            if (det.Confidence >= 0f && det.Confidence < minConfidence) continue;
            if (!float.IsFinite(det.CenterX) || !float.IsFinite(det.CenterY) ||
                !float.IsFinite(det.Width) || !float.IsFinite(det.Height) ||
                det.Width <= 0f || det.Height <= 0f) continue;

            var x1 = Mathf.Clamp01((det.CenterX - det.Width * 0.5f) / ModelInputSize);
            var y1 = Mathf.Clamp01((det.CenterY - det.Height * 0.5f) / ModelInputSize);
            var x2 = Mathf.Clamp01((det.CenterX + det.Width * 0.5f) / ModelInputSize);
            var y2 = Mathf.Clamp01((det.CenterY + det.Height * 0.5f) / ModelInputSize);

            var viewportRect = new Rect(x1, 1f - y2, Mathf.Max(0.001f, x2 - x1), Mathf.Max(0.001f, y2 - y1));

            var centerRay = _cameraAccess.ViewportPointToRay(viewportRect.center, camPose);
            if (!_envRaycastManager.Raycast(centerRay, out var centerHit)) continue;

            var distance = Vector3.Distance(camPose.position, centerHit.point);
            if (distance < 0.1f || distance > 12f) continue;

            var worldCenter = centerRay.GetPoint(distance);
            var viewNormal = (worldCenter - camPose.position).normalized;
            if (viewNormal.sqrMagnitude < 1e-6f) continue;
            var plane = new Plane(viewNormal, worldCenter);

            var minRay = _cameraAccess.ViewportPointToRay(viewportRect.min, camPose);
            var maxRay = _cameraAccess.ViewportPointToRay(viewportRect.max, camPose);
            if (!plane.Raycast(minRay, out var dMin) || !plane.Raycast(maxRay, out var dMax)) continue;

            var worldMin = minRay.GetPoint(dMin);
            var worldMax = maxRay.GetPoint(dMax);
            var minLocal = invCamRot * (worldMin - camPose.position);
            var maxLocal = invCamRot * (worldMax - camPose.position);

            var widthMeters = Mathf.Clamp(Mathf.Abs(maxLocal.x - minLocal.x), MinMarkerDimensionMeters, MaxMarkerDimensionMeters);
            var heightMeters = Mathf.Clamp(Mathf.Abs(maxLocal.y - minLocal.y), MinMarkerDimensionMeters, MaxMarkerDimensionMeters);
            var markerScale = new Vector3(widthMeters, heightMeters, 1f);
            var markerRotation = Quaternion.LookRotation(viewNormal, Vector3.up);

            var labelText = det.Confidence >= 0f
                ? $"{detectedLabel} ({det.Confidence * 100f:F0}%)"
                : detectedLabel.ToString();

            UpsertMarker(detectedLabel, worldCenter, markerRotation, markerScale, labelText, now);
        }

        PruneExpiredMarkers(now);
    }

    private void UpsertMarker(
        YOLOv9Labels label,
        Vector3 worldPos,
        Quaternion rotation,
        Vector3 scale,
        string text,
        float now)
    {
        TrackedMarker match = null;
        var bestDist = mergeThreshold;
        for (var i = 0; i < _trackedMarkers.Count; i++)
        {
            var item = _trackedMarkers[i];
            if (item.Label != label || !item.Controller) continue;
            var dist = Vector3.Distance(item.Position, worldPos);
            if (dist < bestDist)
            {
                bestDist = dist;
                match = item;
            }
        }

        if (match != null)
        {
            match.Position = Vector3.Lerp(match.Position, worldPos, smoothingFactor);
            match.Rotation = Quaternion.Slerp(match.Rotation, rotation, smoothingFactor);
            match.Scale = Vector3.Lerp(match.Scale, scale, smoothingFactor);
            match.LastSeenTime = now;
            match.Controller.UpdateMarker(match.Position, match.Rotation, match.Scale, text);
            return;
        }

        var controller = AcquireMarker();
        if (!controller) return;

        controller.UpdateMarker(worldPos, rotation, scale, text);
        _trackedMarkers.Add(new TrackedMarker
        {
            Label = label,
            Controller = controller,
            Position = worldPos,
            Rotation = rotation,
            Scale = scale,
            LastSeenTime = now
        });
    }

    private MarkerController AcquireMarker()
    {
        for (var i = 0; i < _markerPool.Count; i++)
        {
            var item = _markerPool[i];
            if (item && !item.gameObject.activeSelf)
            {
                return item;
            }
        }

        var markerGo = Instantiate(markerPrefab);
        var marker = markerGo.GetComponent<MarkerController>();
        if (!marker)
        {
            Destroy(markerGo);
            Debug.LogError("[ObjectRenderer] Marker prefab needs a MarkerController.");
            return null;
        }

        _markerPool.Add(marker);
        return marker;
    }

    private void PruneExpiredMarkers(float now)
    {
        for (var i = _trackedMarkers.Count - 1; i >= 0; i--)
        {
            var item = _trackedMarkers[i];
            if (!item.Controller || now - item.LastSeenTime > markerTimeout)
            {
                if (item.Controller && item.Controller.gameObject)
                {
                    item.Controller.gameObject.SetActive(false);
                }
                _trackedMarkers.RemoveAt(i);
            }
        }
    }

    private void ClearAllMarkers()
    {
        foreach (var item in _trackedMarkers)
        {
            if (item.Controller && item.Controller.gameObject)
            {
                item.Controller.gameObject.SetActive(false);
            }
        }
        _trackedMarkers.Clear();
    }

    private void OnDisable() => ClearAllMarkers();

    private void OnDestroy()
    {
        foreach (var marker in _markerPool)
        {
            if (marker) Destroy(marker.gameObject);
        }
        _markerPool.Clear();
    }

    private static float GetConfidence(Unity.InferenceEngine.Tensor<float> coords, Unity.InferenceEngine.Tensor<float> confidenceTensor, int index)
    {
        var sampled = SampleConfidence(confidenceTensor, index);
        if (sampled >= 0f)
        {
            return Mathf.Clamp01(sampled);
        }

        if (coords == null || coords.shape.rank < 2)
        {
            return -1f;
        }

        var channels = coords.shape[coords.shape.rank - 1];
        if (channels <= 4)
        {
            return -1f;
        }

        try
        {
            return Mathf.Clamp01(coords[index, 4]);
        }
        catch (Exception)
        {
            return -1f;
        }
    }

    private static float SampleConfidence(Unity.InferenceEngine.Tensor<float> tensor, int index)
    {
        if (tensor == null)
        {
            return -1f;
        }

        var length = tensor.shape.length;
        if (index < 0 || index >= length)
        {
            return -1f;
        }

        try
        {
            return tensor[index];
        }
        catch
        {
            return -1f;
        }
    }
}
