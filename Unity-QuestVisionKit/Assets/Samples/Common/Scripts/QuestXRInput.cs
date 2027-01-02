using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace QuestCameraKit
{
    /// <summary>
    /// Hands-first XR input layer for Meta Quest 3 / 3S (native OVRPlugin hand tracking)
    /// with seamless Touch controller and standard Unity OpenXR InputDevices fallback
    /// (PuppetXR / OpenXR simulators). Combines input states before edge detection so each
    /// pinch or button press fires cleanly once per frame, and suppresses scene pinches
    /// when a hand ray is clicking world-space UI.
    /// </summary>
    public static class QuestXRInput
    {
        private static int _lastUpdateFrame = -1;

        // Controller buttons (fallback + OpenXR simulators)
        private static bool _prevY, _currY;
        private static bool _prevX, _currX;
        private static bool _prevA, _currA;
        private static bool _prevB, _currB;
        private static bool _prevMenu, _currMenu;
        private static bool _prevRTrigger, _currRTrigger;
        private static bool _prevLTrigger, _currLTrigger;
        private static Vector2 _leftStick;
        private static InputDevice _leftDevice;
        private static InputDevice _rightDevice;
        private static readonly List<InputDevice> DeviceBuffer = new(4);

        // Native Meta XR hand tracking (works in every scene without per-scene OVRHand prefabs)
        private static OVRPlugin.HandState _leftHandState;
        private static OVRPlugin.HandState _rightHandState;
        private static bool _leftHandTracked;
        private static bool _rightHandTracked;
        private static bool _leftPointerValid;
        private static bool _rightPointerValid;
        private static bool _prevRIndexPinch, _currRIndexPinch;
        private static bool _prevLIndexPinch, _currLIndexPinch;
        private static bool _prevRMiddlePinch, _currRMiddlePinch;
        private static bool _prevLMiddlePinch, _currLMiddlePinch;
        private static bool _prevHandMenu, _currHandMenu;

        // UI pinch consumption guard (set by QuestUIRayInteractor at execution order -50)
        private static int _uiHoverFrame = -1;
        private static int _uiPinchConsumedFrame = -1;

        public static bool IsLeftHandTracked { get { EnsureUpdated(); return _leftHandTracked; } }
        public static bool IsRightHandTracked { get { EnsureUpdated(); return _rightHandTracked; } }
        public static bool IsUsingHands { get { EnsureUpdated(); return _rightHandTracked || _leftHandTracked; } }
        public static bool IsRightIndexPinching { get { EnsureUpdated(); return _currRIndexPinch; } }
        public static bool IsLeftIndexPinching { get { EnsureUpdated(); return _currLIndexPinch; } }

        public static void SetUiPointerHovering(bool hovering)
        {
            if (hovering) _uiHoverFrame = Time.frameCount;
        }

        public static void MarkUiPinchConsumed()
        {
            _uiPinchConsumedFrame = Time.frameCount;
        }

        private static bool IsUiBlockingHandPinch()
        {
            var frame = Time.frameCount;
            return _uiHoverFrame == frame || _uiPinchConsumedFrame == frame;
        }

        private static void EnsureUpdated()
        {
            var frame = Time.frameCount;
            if (_lastUpdateFrame == frame) return;
            _lastUpdateFrame = frame;

            RefreshDevicesIfNeeded();
            UpdateHandTracking();

            _prevY = _currY;
            _prevX = _currX;
            _prevA = _currA;
            _prevB = _currB;
            _prevMenu = _currMenu;
            _prevRTrigger = _currRTrigger;
            _prevLTrigger = _currLTrigger;

            _currY = OVRInput.Get(OVRInput.RawButton.Y) || ReadBool(_leftDevice, CommonUsages.secondaryButton);
            _currX = OVRInput.Get(OVRInput.RawButton.X) || ReadBool(_leftDevice, CommonUsages.primaryButton);
            _currA = OVRInput.Get(OVRInput.Button.One) || ReadBool(_rightDevice, CommonUsages.primaryButton);
            _currB = OVRInput.Get(OVRInput.Button.Two) || ReadBool(_rightDevice, CommonUsages.secondaryButton);
            _currMenu = OVRInput.Get(OVRInput.Button.Start) || ReadBool(_leftDevice, CommonUsages.menuButton);

            _currRTrigger = OVRInput.Get(OVRInput.RawButton.RIndexTrigger) || ReadTrigger(_rightDevice);
            _currLTrigger = OVRInput.Get(OVRInput.RawButton.LIndexTrigger) || ReadTrigger(_leftDevice);

            var ovrStick = OVRInput.Get(OVRInput.RawAxis2D.LThumbstick);
            if (ovrStick.sqrMagnitude > 0.001f)
            {
                _leftStick = ovrStick;
            }
            else if (_leftDevice.isValid && _leftDevice.TryGetFeatureValue(CommonUsages.primary2DAxis, out var xrStick))
            {
                _leftStick = xrStick;
            }
            else
            {
                _leftStick = Vector2.zero;
            }
        }

        private static void UpdateHandTracking()
        {
            _prevRIndexPinch = _currRIndexPinch;
            _prevLIndexPinch = _currLIndexPinch;
            _prevRMiddlePinch = _currRMiddlePinch;
            _prevLMiddlePinch = _currLMiddlePinch;
            _prevHandMenu = _currHandMenu;

            _leftHandTracked = false;
            _rightHandTracked = false;
            _leftPointerValid = false;
            _rightPointerValid = false;
            _currRIndexPinch = false;
            _currLIndexPinch = false;
            _currRMiddlePinch = false;
            _currLMiddlePinch = false;
            _currHandMenu = false;

            try
            {
                if (OVRPlugin.GetHandState(OVRPlugin.Step.Render, OVRPlugin.Hand.HandRight, ref _rightHandState) &&
                    OVRInput.GetControllerIsInHandState(OVRInput.Hand.HandRight) != OVRInput.ControllerInHandState.ControllerInHand)
                {
                    _rightHandTracked = (_rightHandState.Status & OVRPlugin.HandStatus.HandTracked) != 0;
                    _rightPointerValid = _rightHandTracked && (_rightHandState.Status & OVRPlugin.HandStatus.InputStateValid) != 0;
                    if (_rightHandTracked)
                    {
                        _currRIndexPinch = (_rightHandState.Pinches & OVRPlugin.HandFingerPinch.Index) != 0;
                        _currRMiddlePinch = (_rightHandState.Pinches & OVRPlugin.HandFingerPinch.Middle) != 0;
                    }
                }

                if (OVRPlugin.GetHandState(OVRPlugin.Step.Render, OVRPlugin.Hand.HandLeft, ref _leftHandState) &&
                    OVRInput.GetControllerIsInHandState(OVRInput.Hand.HandLeft) != OVRInput.ControllerInHandState.ControllerInHand)
                {
                    _leftHandTracked = (_leftHandState.Status & OVRPlugin.HandStatus.HandTracked) != 0;
                    _leftPointerValid = _leftHandTracked && (_leftHandState.Status & OVRPlugin.HandStatus.InputStateValid) != 0;
                    if (_leftHandTracked)
                    {
                        _currLIndexPinch = (_leftHandState.Pinches & OVRPlugin.HandFingerPinch.Index) != 0;
                        _currLMiddlePinch = (_leftHandState.Pinches & OVRPlugin.HandFingerPinch.Middle) != 0;
                        _currHandMenu = (_leftHandState.Status & OVRPlugin.HandStatus.MenuPressed) != 0;
                    }
                }
            }
            catch
            {
                // Non-Meta desktop runtimes without OVRPlugin hand tracking cleanly fall back to controllers/OpenXR.
            }
        }

        private static void RefreshDevicesIfNeeded()
        {
            if (!_leftDevice.isValid)
            {
                DeviceBuffer.Clear();
                InputDevices.GetDevicesAtXRNode(XRNode.LeftHand, DeviceBuffer);
                if (DeviceBuffer.Count > 0) _leftDevice = DeviceBuffer[0];
            }

            if (!_rightDevice.isValid)
            {
                DeviceBuffer.Clear();
                InputDevices.GetDevicesAtXRNode(XRNode.RightHand, DeviceBuffer);
                if (DeviceBuffer.Count > 0) _rightDevice = DeviceBuffer[0];
            }
        }

        private static bool ReadBool(InputDevice device, InputFeatureUsage<bool> usage)
        {
            return device.isValid && device.TryGetFeatureValue(usage, out var val) && val;
        }

        private static bool ReadTrigger(InputDevice device)
        {
            if (!device.isValid) return false;
            if (device.TryGetFeatureValue(CommonUsages.triggerButton, out var pressed) && pressed) return true;
            return device.TryGetFeatureValue(CommonUsages.trigger, out var axis) && axis >= 0.65f;
        }

        // Raw hand pinch edges (used directly by QuestUIRayInteractor)
        public static bool GetRightIndexPinchDown() { EnsureUpdated(); return _currRIndexPinch && !_prevRIndexPinch; }
        public static bool GetRightIndexPinchUp() { EnsureUpdated(); return !_currRIndexPinch && _prevRIndexPinch; }
        public static bool GetLeftIndexPinchDown() { EnsureUpdated(); return _currLIndexPinch && !_prevLIndexPinch; }
        public static bool GetLeftIndexPinchUp() { EnsureUpdated(); return !_currLIndexPinch && _prevLIndexPinch; }
        public static bool GetRightMiddlePinchDown() { EnsureUpdated(); return _currRMiddlePinch && !_prevRMiddlePinch; }
        public static bool GetLeftMiddlePinchDown() { EnsureUpdated(); return _currLMiddlePinch && !_prevLMiddlePinch; }

        // Hands-first semantic actions (pinch first, Touch controller buttons as fallback)
        public static bool GetPrimaryActionDown()
        {
            EnsureUpdated();
            if (!IsUiBlockingHandPinch())
            {
                if (_rightHandTracked && _currRIndexPinch && !_prevRIndexPinch) return true;
                if (!_rightHandTracked && _leftHandTracked && _currLIndexPinch && !_prevLIndexPinch) return true;
            }
            return _currA && !_prevA;
        }

        public static bool GetPrimaryActionUp()
        {
            EnsureUpdated();
            if (!IsUiBlockingHandPinch())
            {
                if (_rightHandTracked && !_currRIndexPinch && _prevRIndexPinch) return true;
                if (!_rightHandTracked && _leftHandTracked && !_currLIndexPinch && _prevLIndexPinch) return true;
            }
            return !_currA && _prevA;
        }

        public static bool GetSecondaryActionDown()
        {
            EnsureUpdated();
            if (!IsUiBlockingHandPinch())
            {
                if (_rightHandTracked && _currRMiddlePinch && !_prevRMiddlePinch) return true;
                if (!_rightHandTracked && _leftHandTracked && _currLMiddlePinch && !_prevLMiddlePinch) return true;
            }
            return _currB && !_prevB;
        }

        public static bool GetHandMenuToggleDown(Transform trackingSpace = null, Camera cam = null)
        {
            EnsureUpdated();
            if (_currHandMenu && !_prevHandMenu) return true;
            if (_leftHandTracked && _currLMiddlePinch && !_prevLMiddlePinch && IsLeftPalmFacingCamera(trackingSpace, cam))
            {
                return true;
            }
            return false;
        }

        public static bool GetMenuToggleDown(Transform trackingSpace = null, Camera cam = null)
        {
            return GetHandMenuToggleDown(trackingSpace, cam) || GetButtonYDown();
        }

        // Controller & OpenXR button accessors (fallback + automated tests)
        public static bool GetButtonYDown() { EnsureUpdated(); return _currY && !_prevY; }
        public static bool GetButtonXDown() { EnsureUpdated(); return _currX && !_prevX; }
        public static bool GetButtonADown() { EnsureUpdated(); return _currA && !_prevA; }
        public static bool GetButtonAUp() { EnsureUpdated(); return !_currA && _prevA; }
        public static bool GetButtonBDown() { EnsureUpdated(); return _currB && !_prevB; }
        public static bool GetMenuDown() { EnsureUpdated(); return _currMenu && !_prevMenu; }
        public static bool GetRightTriggerDown() { EnsureUpdated(); return _currRTrigger && !_prevRTrigger; }
        public static bool GetLeftTriggerDown() { EnsureUpdated(); return _currLTrigger && !_prevLTrigger; }
        public static Vector2 GetLeftThumbstick() { EnsureUpdated(); return _leftStick; }

        public static bool TryGetHandPointerRay(bool rightHand, Transform trackingSpace, out Ray ray)
        {
            EnsureUpdated();
            var valid = rightHand ? _rightPointerValid : _leftPointerValid;
            if (!valid)
            {
                ray = default;
                return false;
            }

            var state = rightHand ? _rightHandState : _leftHandState;
            var localPos = state.PointerPose.Position.FromFlippedZVector3f();
            var localRot = state.PointerPose.Orientation.FromFlippedZQuatf();
            var worldPos = trackingSpace ? trackingSpace.TransformPoint(localPos) : localPos;
            var worldDir = trackingSpace ? trackingSpace.TransformDirection(localRot * Vector3.forward) : (localRot * Vector3.forward);
            if (worldDir.sqrMagnitude < 1e-6f)
            {
                ray = default;
                return false;
            }

            ray = new Ray(worldPos, worldDir.normalized);
            return true;
        }

        public static bool TryGetHandRootPose(bool rightHand, Transform trackingSpace, out Pose worldPose)
        {
            EnsureUpdated();
            var tracked = rightHand ? _rightHandTracked : _leftHandTracked;
            if (!tracked)
            {
                worldPose = default;
                return false;
            }

            var state = rightHand ? _rightHandState : _leftHandState;
            var localPos = state.RootPose.Position.FromFlippedZVector3f();
            var localRot = state.RootPose.Orientation.FromFlippedZQuatf();
            var worldPos = trackingSpace ? trackingSpace.TransformPoint(localPos) : localPos;
            var worldRot = trackingSpace ? (trackingSpace.rotation * localRot) : localRot;
            worldPose = new Pose(worldPos, worldRot);
            return true;
        }

        public static bool IsLeftPalmFacingCamera(Transform trackingSpace, Camera cam)
        {
            EnsureUpdated();
            if (!_leftHandTracked) return false;
            if ((_leftHandState.Status & OVRPlugin.HandStatus.SystemGestureInProgress) != 0) return true;
            if (!cam || !TryGetHandRootPose(false, trackingSpace, out var rootPose)) return false;

            // On Meta XR left hand root pose, -up points out of the palm toward the viewer when palm is raised.
            var toCam = (cam.transform.position - rootPose.position).normalized;
            var palmNormal = -(rootPose.rotation * Vector3.up);
            return Vector3.Dot(palmNormal, toCam) > 0.55f;
        }

        public static bool TryGetOpenXRRay(bool rightHand, Transform trackingSpace, out Ray ray, out bool triggerClicked)
        {
            EnsureUpdated();
            var device = rightHand ? _rightDevice : _leftDevice;
            triggerClicked = rightHand ? GetRightTriggerDown() : GetLeftTriggerDown();

            if (!device.isValid ||
                !device.TryGetFeatureValue(CommonUsages.devicePosition, out var localPos) ||
                !device.TryGetFeatureValue(CommonUsages.deviceRotation, out var localRot))
            {
                ray = default;
                return false;
            }

            if (localRot.x == 0f && localRot.y == 0f && localRot.z == 0f && localRot.w == 0f)
            {
                ray = default;
                return false;
            }

            var worldPos = trackingSpace ? trackingSpace.TransformPoint(localPos) : localPos;
            var worldDir = trackingSpace ? trackingSpace.TransformDirection(localRot * Vector3.forward) : (localRot * Vector3.forward);
            ray = new Ray(worldPos, worldDir.normalized);
            return true;
        }
    }
}
