using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace QuestCameraKit
{
    /// <summary>
    /// Hands-first ray interactor for World Space uGUI Buttons and Toggles (with Touch controller
    /// and OpenXR fallback). Runs before sample Update() scripts so pinching a UI control cleanly
    /// clicks the button without leaking the pinch to background sample actions.
    /// </summary>
    [DefaultExecutionOrder(-50)]
    public sealed class QuestUIRayInteractor : MonoBehaviour
    {
        [SerializeField] private float maxRayDistance = 6f;

        private LineRenderer _rayLine;
        private Transform _reticle;
        private Material _rayMaterial;
        private Material _reticleMaterial;
        private Transform _trackingSpace;
        private Transform _rightHandAnchor;
        private Transform _leftHandAnchor;
        private Selectable _hovered;
        private readonly Vector3[] _corners = new Vector3[4];
        private float _nextAnchorSearchTime;

        private static readonly Color IdleRayColor = new(0.65f, 0.90f, 1f, 0.85f);
        private static readonly Color PinchRayColor = new(1f, 1f, 1f, 1f);

        private void Awake()
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");

            var lineGo = new GameObject("UI Ray");
            lineGo.transform.SetParent(transform, false);
            _rayLine = lineGo.AddComponent<LineRenderer>();
            _rayLine.useWorldSpace = true;
            _rayLine.positionCount = 2;
            _rayLine.startWidth = 0.0028f;
            _rayLine.endWidth = 0.0012f;
            _rayLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _rayLine.receiveShadows = false;
            if (shader)
            {
                _rayMaterial = new Material(shader) { color = IdleRayColor };
                _rayLine.sharedMaterial = _rayMaterial;
            }
            _rayLine.enabled = false;

            var reticleGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            reticleGo.name = "UI Ray Reticle";
            reticleGo.transform.SetParent(transform, false);
            reticleGo.transform.localScale = Vector3.one * 0.014f;
            var col = reticleGo.GetComponent<Collider>();
            if (col) Destroy(col);
            var mr = reticleGo.GetComponent<MeshRenderer>();
            if (mr)
            {
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                if (shader)
                {
                    _reticleMaterial = new Material(shader) { color = IdleRayColor };
                    mr.sharedMaterial = _reticleMaterial;
                }
            }
            _reticle = reticleGo.transform;
            _reticle.gameObject.SetActive(false);
        }

        private void OnDestroy()
        {
            if (_rayMaterial) Destroy(_rayMaterial);
            if (_reticleMaterial) Destroy(_reticleMaterial);
        }

        private void Update()
        {
            ResolveAnchorsIfNeeded();
            if (!TryGetPointerRay(out var ray, out var clicked, out var holding, out var isHand))
            {
                HideRay();
                return;
            }

            if (TryFindHoveredSelectable(ray, out var hitSelectable, out var hitPoint, out var hitNormal))
            {
                _hovered = hitSelectable;
                QuestXRInput.SetUiPointerHovering(true);

                var col = holding ? PinchRayColor : IdleRayColor;
                if (_rayMaterial) _rayMaterial.color = col;
                if (_reticleMaterial) _reticleMaterial.color = col;

                _rayLine.enabled = true;
                _rayLine.SetPosition(0, ray.origin);
                _rayLine.SetPosition(1, hitPoint);

                if (_reticle)
                {
                    _reticle.gameObject.SetActive(true);
                    _reticle.position = hitPoint + hitNormal * 0.002f;
                    _reticle.localScale = Vector3.one * (holding ? 0.010f : 0.014f);
                }

                if (clicked)
                {
                    if (isHand) QuestXRInput.MarkUiPinchConsumed();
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
            if (_reticle) _reticle.gameObject.SetActive(false);
        }

        private void ResolveAnchorsIfNeeded()
        {
            if ((_trackingSpace && _rightHandAnchor && _leftHandAnchor) || Time.unscaledTime < _nextAnchorSearchTime)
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
        }

        private bool TryGetPointerRay(out Ray ray, out bool clicked, out bool holding, out bool isHand)
        {
            clicked = false;
            holding = false;
            isHand = false;

            // Hands-first: prioritize native Quest hand pointer rays (right hand, then left hand).
            if (QuestXRInput.TryGetHandPointerRay(true, _trackingSpace, out ray))
            {
                clicked = QuestXRInput.GetRightIndexPinchDown();
                holding = QuestXRInput.IsRightIndexPinching;
                isHand = true;
                return true;
            }

            if (QuestXRInput.TryGetHandPointerRay(false, _trackingSpace, out ray))
            {
                clicked = QuestXRInput.GetLeftIndexPinchDown();
                holding = QuestXRInput.IsLeftIndexPinching;
                isHand = true;
                return true;
            }

            // Secondary fallback: Meta Touch controllers when hands are not tracked.
            if (_rightHandAnchor && OVRInput.IsControllerConnected(OVRInput.Controller.RTouch))
            {
                ray = new Ray(_rightHandAnchor.position, _rightHandAnchor.forward);
                clicked = QuestXRInput.GetRightTriggerDown();
                holding = OVRInput.Get(OVRInput.RawButton.RIndexTrigger);
                return true;
            }

            if (_leftHandAnchor && OVRInput.IsControllerConnected(OVRInput.Controller.LTouch))
            {
                ray = new Ray(_leftHandAnchor.position, _leftHandAnchor.forward);
                clicked = QuestXRInput.GetLeftTriggerDown();
                holding = OVRInput.Get(OVRInput.RawButton.LIndexTrigger);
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

        private bool TryFindHoveredSelectable(Ray ray, out Selectable best, out Vector3 bestPoint, out Vector3 bestNormal)
        {
            best = null;
            bestPoint = default;
            bestNormal = -ray.direction;
            var bestDistance = maxRayDistance;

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

                var unitNormal = normal.normalized;
                var plane = new Plane(unitNormal, _corners[0]);
                if (!plane.Raycast(ray, out var dist) || dist <= 0.05f || dist >= bestDistance) continue;

                var worldHit = ray.GetPoint(dist);
                var localHit = rect.InverseTransformPoint(worldHit);
                if (!rect.rect.Contains(new Vector2(localHit.x, localHit.y))) continue;

                bestDistance = dist;
                best = s;
                bestPoint = worldHit;
                bestNormal = Vector3.Dot(unitNormal, ray.direction) < 0f ? unitNormal : -unitNormal;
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
