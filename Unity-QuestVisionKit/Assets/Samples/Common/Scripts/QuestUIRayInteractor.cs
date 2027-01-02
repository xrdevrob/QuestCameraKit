using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace QuestCameraKit
{
    /// <summary>
    /// Lightweight controller and hand-tracking ray interactor for World Space uGUI Buttons and Toggles.
    /// Works cleanly under Unity 6's New Input System without relying on legacy Input Manager or Interaction SDK.
    /// Stays invisible unless pointing at an interactable world-space UI element.
    /// </summary>
    public sealed class QuestUIRayInteractor : MonoBehaviour
    {
        [SerializeField] private float maxRayDistance = 6f;

        private LineRenderer _rayLine;
        private Transform _trackingSpace;
        private Transform _rightHandAnchor;
        private Transform _leftHandAnchor;
        private OVRHand _rightHand;
        private OVRHand _leftHand;
        private Selectable _hovered;
        private bool _wasRightPinching;
        private bool _wasLeftPinching;
        private readonly Vector3[] _corners = new Vector3[4];
        private readonly List<Selectable> _candidates = new();
        private float _nextAnchorSearchTime;

        private void Awake()
        {
            var lineGo = new GameObject("UI Ray");
            lineGo.transform.SetParent(transform, false);
            _rayLine = lineGo.AddComponent<LineRenderer>();
            _rayLine.useWorldSpace = true;
            _rayLine.positionCount = 2;
            _rayLine.startWidth = 0.0035f;
            _rayLine.endWidth = 0.0015f;
            _rayLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _rayLine.receiveShadows = false;
            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            if (shader)
            {
                var mat = new Material(shader);
                mat.color = new Color(0.45f, 0.87f, 1f, 0.9f);
                _rayLine.sharedMaterial = mat;
            }
            _rayLine.enabled = false;
        }

        private void OnDestroy()
        {
            if (_rayLine && _rayLine.sharedMaterial)
            {
                Destroy(_rayLine.sharedMaterial);
            }
        }

        private void LateUpdate()
        {
            ResolveAnchorsIfNeeded();
            if (!TryGetPointerRay(out var ray, out var triggerClicked))
            {
                HideRay();
                return;
            }

            if (TryFindHoveredSelectable(ray, out var hitSelectable, out var hitPoint))
            {
                _hovered = hitSelectable;
                _rayLine.enabled = true;
                _rayLine.SetPosition(0, ray.origin);
                _rayLine.SetPosition(1, hitPoint);

                if (triggerClicked)
                {
                    InvokeSelectable(hitSelectable);
                }
            }
            else
            {
                HideRay();
            }
        }

        private void HideRay()
        {
            _hovered = null;
            if (_rayLine) _rayLine.enabled = false;
        }

        private void ResolveAnchorsIfNeeded()
        {
            if ((_rightHandAnchor && _leftHandAnchor) || Time.unscaledTime < _nextAnchorSearchTime)
            {
                return;
            }

            _nextAnchorSearchTime = Time.unscaledTime + 1f;
            var rig = FindAnyObjectByType<OVRCameraRig>();
            if (rig)
            {
                _trackingSpace = rig.trackingSpace;
                _rightHandAnchor = rig.rightControllerAnchor ? rig.rightControllerAnchor : rig.rightHandAnchor;
                _leftHandAnchor = rig.leftControllerAnchor ? rig.leftControllerAnchor : rig.leftHandAnchor;
            }

            var hands = FindObjectsByType<OVRHand>(FindObjectsInactive.Exclude, FindObjectsSortMode.None);
            _rightHand = null;
            _leftHand = null;
            foreach (var hand in hands)
            {
                if (!hand) continue;
                var handName = hand.name.ToLowerInvariant();
                if (handName.Contains("right")) _rightHand = hand;
                else if (handName.Contains("left")) _leftHand = hand;
            }
        }

        private bool TryGetPointerRay(out Ray ray, out bool clicked)
        {
            clicked = false;
            var rightPinching = _rightHand && _rightHand.IsTracked && _rightHand.GetFingerIsPinching(OVRHand.HandFinger.Index);
            var leftPinching = _leftHand && _leftHand.IsTracked && _leftHand.GetFingerIsPinching(OVRHand.HandFinger.Index);
            var rightPinchDown = rightPinching && !_wasRightPinching;
            var leftPinchDown = leftPinching && !_wasLeftPinching;
            _wasRightPinching = rightPinching;
            _wasLeftPinching = leftPinching;

            if (_rightHand && _rightHand.IsTracked && _rightHand.IsPointerPoseValid)
            {
                var pose = _rightHand.PointerPose;
                ray = new Ray(pose.position, pose.forward);
                clicked = rightPinchDown;
                return true;
            }

            if (_rightHandAnchor && OVRInput.IsControllerConnected(OVRInput.Controller.RTouch))
            {
                ray = new Ray(_rightHandAnchor.position, _rightHandAnchor.forward);
                clicked = QuestXRInput.GetRightTriggerDown();
                return true;
            }

            if (_leftHand && _leftHand.IsTracked && _leftHand.IsPointerPoseValid)
            {
                var pose = _leftHand.PointerPose;
                ray = new Ray(pose.position, pose.forward);
                clicked = leftPinchDown;
                return true;
            }

            if (_leftHandAnchor && OVRInput.IsControllerConnected(OVRInput.Controller.LTouch))
            {
                ray = new Ray(_leftHandAnchor.position, _leftHandAnchor.forward);
                clicked = QuestXRInput.GetLeftTriggerDown();
                return true;
            }

            // Standard OpenXR controller ray fallback (e.g., PuppetXR / desktop OpenXR runtimes).
            if (QuestXRInput.TryGetOpenXRRay(true, _trackingSpace, out ray, out clicked))
            {
                return true;
            }

            if (QuestXRInput.TryGetOpenXRRay(false, _trackingSpace, out ray, out clicked))
            {
                return true;
            }

            ray = default;
            return false;
        }

        private bool TryFindHoveredSelectable(Ray ray, out Selectable best, out Vector3 bestPoint)
        {
            best = null;
            bestPoint = default;
            var bestDistance = maxRayDistance;

            _candidates.Clear();
            var selectables = Selectable.allSelectablesArray;
            for (var i = 0; i < selectables.Length; i++)
            {
                var s = selectables[i];
                if (!s || !s.isActiveAndEnabled || !s.interactable) continue;
                if (s is not Button && s is not Toggle) continue;
                var canvas = s.GetComponentInParent<Canvas>();
                if (!canvas || !canvas.isActiveAndEnabled || canvas.renderMode != RenderMode.WorldSpace) continue;

                var rect = s.transform as RectTransform;
                if (!rect) continue;

                rect.GetWorldCorners(_corners);
                var normal = Vector3.Cross(_corners[1] - _corners[0], _corners[3] - _corners[0]);
                if (normal.sqrMagnitude < 1e-8f) continue;

                var plane = new Plane(normal.normalized, _corners[0]);
                if (!plane.Raycast(ray, out var dist) || dist <= 0.05f || dist >= bestDistance) continue;

                var worldHit = ray.GetPoint(dist);
                var localHit = rect.InverseTransformPoint(worldHit);
                if (!rect.rect.Contains(new Vector2(localHit.x, localHit.y))) continue;

                bestDistance = dist;
                best = s;
                bestPoint = worldHit;
            }

            return best != null;
        }

        private static void InvokeSelectable(Selectable selectable)
        {
            Debug.Log($"[QuestUIRayInteractor] Clicked '{selectable.name}'");
            if (selectable is Button button)
            {
                button.onClick?.Invoke();
            }
            else if (selectable is Toggle toggle)
            {
                toggle.isOn = !toggle.isOn;
            }
        }
    }
}
