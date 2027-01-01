using System;
using System.Collections;
using System.Linq;
using Meta.XR;
using QuestCameraKit;
using Unity.InferenceEngine;
using UnityEngine;

public class ObjectDetector : MonoBehaviour
{
    [Header("Inference")]
    [SerializeField] private ModelAsset sentisModel;
    [SerializeField] private BackendType backend = BackendType.CPU;
    [SerializeField, Min(0f)] private float inferenceInterval = 0.08f;
    [SerializeField, Min(1)] private int kLayersPerFrame = 20;

    // YOLOv9 8400-box NonMaxSuppression on GPUCompute allocates an 8400x8400 int bitmask (~282 MB),
    // which exceeds Quest 3 Adreno Vulkan's 128 MB SystemInfo.maxGraphicsBufferSize.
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
    private const int InputSize = 640;

    public int CompletedInferenceCount { get; private set; }
    public BackendType ActiveBackend { get; private set; }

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

        try
        {
            _model = ModelLoader.Load(sentisModel);
            if (_model.outputs.Count < 2)
                throw new InvalidOperationException("Model needs coordinates and integer label outputs.");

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
        }
        catch (Exception e)
        {
            Debug.LogError("[ObjectDetector] Failed to load model: " + e.Message);
            enabled = false;
            return;
        }

        _lastProcessedTimestamp = default;
        StartCoroutine(InferenceLoop());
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
                Debug.Log($"[ObjectDetector] Using Burst CPU backend because GPUCompute NonMaxSuppression requires ~282 MB compute buffer (device maxGraphicsBufferSize={SystemInfo.maxGraphicsBufferSize} bytes).");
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
