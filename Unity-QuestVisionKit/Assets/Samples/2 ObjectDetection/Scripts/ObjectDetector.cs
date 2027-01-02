using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Meta.XR;
using QuestCameraKit;
using Unity.InferenceEngine;
using UnityEngine;

public class ObjectDetector : MonoBehaviour
{
    [Header("Inference")]
    [SerializeField] private ModelAsset sentisModel;
    [SerializeField] private BackendType backend = BackendType.GPUCompute;
    [SerializeField, Min(0f)] private float inferenceInterval = 0.03f;
    [SerializeField, Min(1)] private int kLayersPerFrame = 32;

    [Header("Split-NMS Settings (GPU Backbone + Fast CPU NMS)")]
    [Tooltip("Splits trailing NonMaxSuppression off GPUCompute onto a fast threshold-first C# pass so YOLOv9 runs on Quest 3 GPU without exceeding Adreno Vulkan's 128 MB compute buffer limit.")]
    [SerializeField] private bool enableSplitGpuNms = true;
    [SerializeField, Range(0.05f, 0.95f)] private float scoreThreshold = 0.25f;
    [SerializeField, Range(0.1f, 0.95f)] private float iouThreshold = 0.45f;
    [SerializeField, Range(1, 64)] private int maxDetections = 32;

    // Unsplit 8400-box NonMaxSuppression on GPUCompute allocates an 8400x8400 int bitmask (~282 MB),
    // exceeding Quest 3 Adreno Vulkan's 128 MB SystemInfo.maxGraphicsBufferSize.
    private const long MinComputeBufferBytesForGpuNms = 300L * 1024L * 1024L;

    private PassthroughCameraAccess _cameraAccess;
    private ObjectRenderer _objectRenderer;
    private Model _model;
    private Worker _engine;
    private Tensor<float> _input;
    private Tensor<float> _coords;
    private Tensor<int> _labels;
    private Tensor<float> _confidences;
    private DateTime _lastProcessedTimestamp;
    private bool _usingSplitNms;
    private readonly List<int> _nmsCandidateIndices = new(128);
    private readonly List<Detection2D> _nmsResults = new(32);
    private const int InputSize = 640;

    public int CompletedInferenceCount { get; private set; }
    public BackendType ActiveBackend { get; private set; }
    public bool IsUsingSplitNms => _usingSplitNms;

    private void OnEnable()
    {
        QuestPermissionHelper.RequestStartupCameraAndScenePermissionsOnce();
        _cameraAccess = GetComponent<PassthroughCameraAccess>() ?? FindAnyObjectByType<PassthroughCameraAccess>(FindObjectsInactive.Include);
        _objectRenderer = GetComponent<ObjectRenderer>();
        if (!_cameraAccess || !_objectRenderer || !sentisModel)
        {
            Debug.LogError("[ObjectDetector] Assign a model, PassthroughCameraAccess and ObjectRenderer.");
            enabled = false;
            return;
        }

        _lastProcessedTimestamp = default;
        StartCoroutine(InitializeAndRun());
    }

    private IEnumerator InitializeAndRun()
    {
        // Let the first couple of XR frames present before compiling inference kernels.
        yield return null;
        yield return null;

        if (!isActiveAndEnabled) yield break;

        try
        {
            _model = ModelLoader.Load(sentisModel);
            if (_model.outputs.Count < 2)
                throw new InvalidOperationException("Model needs coordinates and integer label outputs.");

            _usingSplitNms = enableSplitGpuNms && TryRewriteModelForSplitNms(_model);
            ActiveBackend = ResolveBackend(backend, _model);
            try
            {
                _engine = new Worker(_model, ActiveBackend);
            }
            catch (Exception gpuEx) when (ActiveBackend != BackendType.CPU)
            {
                Debug.LogWarning($"[ObjectDetector] {ActiveBackend} backend unavailable ({gpuEx.Message}); falling back to CPU.");
                ActiveBackend = BackendType.CPU;
                _engine = new Worker(_model, BackendType.CPU);
            }

            _input = new Tensor<float>(new TensorShape(1, 3, InputSize, InputSize));
            Debug.Log($"[ObjectDetector] Initialized (backend={ActiveBackend}, splitNms={_usingSplitNms}, layers={_model.layers.Count}).");
        }
        catch (Exception e)
        {
            Debug.LogError("[ObjectDetector] Failed to load model: " + e.Message);
            enabled = false;
            yield break;
        }

        yield return InferenceLoop();
    }

    /// <summary>
    /// Structurally strips a trailing NonMaxSuppression + post-NMS GatherElements tail from a
    /// YOLO Sentis model, exposing the compact pre-NMS [N,4] boxes, [N] max scores, and [N] class IDs
    /// (~200 KB total for YOLOv9) so the entire CNN backbone executes on GPUCompute without hitting
    /// mobile Vulkan compute buffer limits.
    /// </summary>
    public static bool TryRewriteModelForSplitNms(Model model)
    {
        if (model == null || model.layers == null || model.outputs == null || model.outputs.Count < 2)
        {
            return false;
        }

        var nmsIdx = -1;
        for (var i = model.layers.Count - 1; i >= 0; i--)
        {
            var layer = model.layers[i];
            if (layer != null && layer.GetType().Name.Equals("NonMaxSuppression", StringComparison.Ordinal))
            {
                nmsIdx = i;
                break;
            }
        }

        if (nmsIdx < 0) return false;
        var nmsLayer = model.layers[nmsIdx];
        if (nmsLayer.inputs == null || nmsLayer.inputs.Length < 2 || nmsLayer.outputs == null || nmsLayer.outputs.Length < 1)
        {
            return false;
        }

        var boxesOutIdx = model.outputs[0].index;
        var labelsOutIdx = model.outputs[1].index;
        Layer boxesGather = null;
        Layer labelsGather = null;
        for (var i = nmsIdx + 1; i < model.layers.Count; i++)
        {
            var l = model.layers[i];
            if (l?.outputs == null) continue;
            if (l.outputs.Contains(boxesOutIdx)) boxesGather = l;
            if (l.outputs.Contains(labelsOutIdx)) labelsGather = l;
        }

        if (boxesGather == null || labelsGather == null ||
            boxesGather.inputs == null || boxesGather.inputs.Length < 1 ||
            labelsGather.inputs == null || labelsGather.inputs.Length < 1)
        {
            return false;
        }

        var preNmsBoxesTensor = boxesGather.inputs[0];
        var preNmsScoresTensor = nmsLayer.inputs[1];
        var preNmsLabelsTensor = labelsGather.inputs[0];

        // Collect all layers downstream of NonMaxSuppression (keeps independent ArgMax intact).
        var taintedTensors = new HashSet<int>(nmsLayer.outputs);
        var toRemove = new HashSet<int> { nmsIdx };
        for (var i = nmsIdx + 1; i < model.layers.Count; i++)
        {
            var l = model.layers[i];
            if (l?.inputs == null) continue;
            var dependsOnNms = false;
            for (var k = 0; k < l.inputs.Length; k++)
            {
                if (taintedTensors.Contains(l.inputs[k]))
                {
                    dependsOnNms = true;
                    break;
                }
            }

            if (!dependsOnNms) continue;
            toRemove.Add(i);
            if (l.outputs != null)
            {
                for (var k = 0; k < l.outputs.Length; k++) taintedTensors.Add(l.outputs[k]);
            }
        }

        if (taintedTensors.Contains(preNmsBoxesTensor) ||
            taintedTensors.Contains(preNmsScoresTensor) ||
            taintedTensors.Contains(preNmsLabelsTensor))
        {
            return false;
        }

        for (var i = model.layers.Count - 1; i >= 0; i--)
        {
            if (toRemove.Contains(i)) model.layers.RemoveAt(i);
        }

        model.outputs.Clear();
        model.AddOutput("boxes_prenms", preNmsBoxesTensor);
        model.AddOutput("scores_prenms", preNmsScoresTensor);
        model.AddOutput("labels_prenms", preNmsLabelsTensor);
        return true;
    }

    /// <summary>
    /// Threshold-first greedy NMS in (centerX, centerY, width, height) pixel coordinates.
    /// Filtering by scoreThreshold first eliminates >99% of anchor boxes before IoU checks.
    /// </summary>
    public static int RunFastCpuNms(
        Tensor<float> boxes,
        Tensor<float> scores,
        Tensor<int> classIds,
        float scoreThreshold,
        float iouThreshold,
        int maxDetections,
        List<int> scratchCandidates,
        List<Detection2D> results)
    {
        results.Clear();
        scratchCandidates.Clear();
        if (boxes == null || scores == null || classIds == null || boxes.shape.rank != 2 || boxes.shape[1] < 4)
        {
            return 0;
        }

        var count = Mathf.Min(boxes.shape[0], Mathf.Min(scores.shape.length, classIds.shape.length));
        for (var i = 0; i < count; i++)
        {
            var s = scores[i];
            if (s >= scoreThreshold && float.IsFinite(s))
            {
                scratchCandidates.Add(i);
            }
        }

        if (scratchCandidates.Count == 0) return 0;

        // Sort candidate indices descending by score (insertion sort is fastest for typical <= 40 items).
        for (var i = 1; i < scratchCandidates.Count; i++)
        {
            var keyIdx = scratchCandidates[i];
            var keyScore = scores[keyIdx];
            var j = i - 1;
            while (j >= 0 && scores[scratchCandidates[j]] < keyScore)
            {
                scratchCandidates[j + 1] = scratchCandidates[j];
                j--;
            }
            scratchCandidates[j + 1] = keyIdx;
        }

        for (var i = 0; i < scratchCandidates.Count && results.Count < maxDetections; i++)
        {
            var idx = scratchCandidates[i];
            var cx = boxes[idx, 0];
            var cy = boxes[idx, 1];
            var w = boxes[idx, 2];
            var h = boxes[idx, 3];
            if (!float.IsFinite(cx) || !float.IsFinite(cy) || !float.IsFinite(w) || !float.IsFinite(h) || w <= 0f || h <= 0f)
            {
                continue;
            }

            var suppressed = false;
            for (var k = 0; k < results.Count; k++)
            {
                if (ComputeCenterBoxIoU(cx, cy, w, h, results[k]) > iouThreshold)
                {
                    suppressed = true;
                    break;
                }
            }

            if (!suppressed)
            {
                results.Add(new Detection2D(cx, cy, w, h, classIds[idx], Mathf.Clamp01(scores[idx])));
            }
        }

        return results.Count;
    }

    private static float ComputeCenterBoxIoU(float cxA, float cyA, float wA, float hA, Detection2D b)
    {
        var aMinX = cxA - wA * 0.5f;
        var aMinY = cyA - hA * 0.5f;
        var aMaxX = cxA + wA * 0.5f;
        var aMaxY = cyA + hA * 0.5f;

        var bMinX = b.CenterX - b.Width * 0.5f;
        var bMinY = b.CenterY - b.Height * 0.5f;
        var bMaxX = b.CenterX + b.Width * 0.5f;
        var bMaxY = b.CenterY + b.Height * 0.5f;

        var interW = Mathf.Max(0f, Mathf.Min(aMaxX, bMaxX) - Mathf.Max(aMinX, bMinX));
        var interH = Mathf.Max(0f, Mathf.Min(aMaxY, bMaxY) - Mathf.Max(aMinY, bMinY));
        var interArea = interW * interH;
        if (interArea <= 0f) return 0f;

        var unionArea = wA * hA + b.Width * b.Height - interArea;
        return unionArea > 1e-6f ? interArea / unionArea : 0f;
    }

    private static BackendType ResolveBackend(BackendType requested, Model model)
    {
        if (requested == BackendType.CPU)
        {
            return BackendType.CPU;
        }

        var hasNms = model?.layers != null && model.layers.Any(l =>
            l != null && l.GetType().Name.IndexOf("NonMaxSuppression", StringComparison.OrdinalIgnoreCase) >= 0);

        if (requested == BackendType.GPUPixel && hasNms)
        {
            Debug.LogWarning("[ObjectDetector] GPUPixel backend does not support NonMaxSuppression; using Burst CPU backend.");
            return BackendType.CPU;
        }

        if (requested == BackendType.GPUCompute)
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Debug.LogWarning("[ObjectDetector] Compute shaders unsupported on this device; using Burst CPU backend.");
                return BackendType.CPU;
            }

            if (hasNms && SystemInfo.maxGraphicsBufferSize < MinComputeBufferBytesForGpuNms)
            {
                Debug.Log($"[ObjectDetector] Using Burst CPU backend because unsplit GPUCompute NonMaxSuppression requires ~282 MB compute buffer (device maxGraphicsBufferSize={SystemInfo.maxGraphicsBufferSize} bytes).");
                return BackendType.CPU;
            }
        }

        return requested;
    }

    private bool TryFallbackToCpu(Exception ex)
    {
        if (ActiveBackend == BackendType.CPU || _model == null)
        {
            return false;
        }

        Debug.LogWarning($"[ObjectDetector] {ActiveBackend} execution failed ({ex.Message}); falling back to Burst CPU backend.");
        ReleaseReadbacks();
        _engine?.Dispose();
        ActiveBackend = BackendType.CPU;
        _engine = new Worker(_model, BackendType.CPU);
        _lastProcessedTimestamp = default;
        return true;
    }

    private void OnDisable()
    {
        StopAllCoroutines();
        ReleaseReadbacks();
        _engine?.Dispose();
        _engine = null;
        _input?.Dispose();
        _input = null;
    }

    private void ReleaseReadbacks()
    {
        _coords?.Dispose();
        _labels?.Dispose();
        _confidences?.Dispose();
        _coords = null;
        _labels = null;
        _confidences = null;
    }

    private IEnumerator InferenceLoop()
    {
        while (isActiveAndEnabled)
        {
            if (inferenceInterval > 0f)
                yield return new WaitForSeconds(inferenceInterval);
            else
                yield return null;

            if (!_cameraAccess || !_cameraAccess.IsPlaying) continue;

            // Avoid re-running inference on the exact same camera frame.
            var frameTimestamp = _cameraAccess.Timestamp;
            if (frameTimestamp != default && frameTimestamp == _lastProcessedTimestamp) continue;

            // Capture texture and camera pose atomically before async inference begins.
            var texture = _cameraAccess.GetTexture();
            if (!texture) continue;
            var capturePose = _cameraAccess.GetCameraPose();
            if (!IsValidPose(capturePose)) continue;

            _lastProcessedTimestamp = frameTimestamp;
            yield return PerformInference(texture, capturePose);
        }
    }

    private static bool IsValidPose(Pose pose)
    {
        return float.IsFinite(pose.position.x) && float.IsFinite(pose.position.y) && float.IsFinite(pose.position.z) &&
               (pose.rotation.x != 0f || pose.rotation.y != 0f || pose.rotation.z != 0f || pose.rotation.w != 0f);
    }

    private IEnumerator PerformInference(Texture texture, Pose capturePose)
    {
        IEnumerator schedule = null;
        try
        {
            TextureConverter.ToTensor(texture, _input);
            schedule = _engine.ScheduleIterable(_input);
            if (schedule == null)
            {
                _engine.Schedule(_input);
            }
        }
        catch (Exception ex)
        {
            if (TryFallbackToCpu(ex)) yield break;
            Debug.LogException(ex);
            enabled = false;
            yield break;
        }

        if (schedule != null)
        {
            var layers = 0;
            while (true)
            {
                bool hasMore;
                try
                {
                    hasMore = schedule.MoveNext();
                }
                catch (Exception ex)
                {
                    if (TryFallbackToCpu(ex)) yield break;
                    Debug.LogException(ex);
                    enabled = false;
                    yield break;
                }

                if (!hasMore) break;
                if (++layers % Mathf.Max(1, kLayersPerFrame) == 0) yield return null;
            }
        }

        if (_usingSplitNms)
        {
            var boxes = _engine.PeekOutput(0) as Tensor<float>;
            var scores = _engine.PeekOutput(1) as Tensor<float>;
            var classIds = _engine.PeekOutput(2) as Tensor<int>;
            if (boxes?.dataOnBackend == null || scores?.dataOnBackend == null || classIds?.dataOnBackend == null)
            {
                Debug.LogError("[ObjectDetector] Split-NMS model outputs are missing.");
                enabled = false;
                yield break;
            }

            boxes.ReadbackRequest();
            scores.ReadbackRequest();
            classIds.ReadbackRequest();
            while (!boxes.IsReadbackRequestDone() || !scores.IsReadbackRequestDone() || !classIds.IsReadbackRequestDone())
            {
                yield return null;
            }

            try
            {
                _coords = boxes.ReadbackAndClone();
                _confidences = scores.ReadbackAndClone();
                _labels = classIds.ReadbackAndClone();
                RunFastCpuNms(_coords, _confidences, _labels, scoreThreshold, iouThreshold, maxDetections, _nmsCandidateIndices, _nmsResults);
                if (_objectRenderer) _objectRenderer.RenderDetections(_nmsResults, capturePose);
                CompletedInferenceCount++;
            }
            finally
            {
                ReleaseReadbacks();
            }
            yield break;
        }

        var coords = _engine.PeekOutput(0) as Tensor<float>;
        var labels = _engine.PeekOutput(1) as Tensor<int>;
        var confidences = _model.outputs.Count > 2 ? _engine.PeekOutput(2) as Tensor<float> : null;
        if (coords?.dataOnBackend == null || labels?.dataOnBackend == null)
        {
            Debug.LogError("[ObjectDetector] Model must output float coordinates and integer label IDs.");
            enabled = false;
            yield break;
        }

        coords.ReadbackRequest();
        labels.ReadbackRequest();
        confidences?.ReadbackRequest();
        while (!coords.IsReadbackRequestDone() || !labels.IsReadbackRequestDone() ||
               (confidences != null && !confidences.IsReadbackRequestDone()))
        {
            yield return null;
        }

        try
        {
            _coords = coords.ReadbackAndClone();
            _labels = labels.ReadbackAndClone();
            _confidences = confidences?.ReadbackAndClone();
            if (_objectRenderer) _objectRenderer.RenderDetections(_coords, _labels, _confidences, capturePose);
            CompletedInferenceCount++;
        }
        finally
        {
            ReleaseReadbacks();
        }
    }
}
