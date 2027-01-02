using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace QuestCameraKit
{
    /// <summary>
    /// Reads controller inputs from both Meta OVRInput (Quest 3 / 3S native) and standard
    /// Unity OpenXR InputDevices (PuppetXR / OpenXR simulators), combining press states before
    /// edge detection so each physical or simulated click fires exactly once per press.
    /// </summary>
    public static class QuestXRInput
    {
        private static int _lastUpdateFrame = -1;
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

        private static void EnsureUpdated()
        {
            var frame = Time.frameCount;
            if (_lastUpdateFrame == frame) return;
            _lastUpdateFrame = frame;

            RefreshDevicesIfNeeded();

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

        public static bool GetButtonYDown() { EnsureUpdated(); return _currY && !_prevY; }
        public static bool GetButtonXDown() { EnsureUpdated(); return _currX && !_prevX; }
        public static bool GetButtonADown() { EnsureUpdated(); return _currA && !_prevA; }
        public static bool GetButtonAUp() { EnsureUpdated(); return !_currA && _prevA; }
        public static bool GetButtonBDown() { EnsureUpdated(); return _currB && !_prevB; }
        public static bool GetMenuDown() { EnsureUpdated(); return _currMenu && !_prevMenu; }
        public static bool GetRightTriggerDown() { EnsureUpdated(); return _currRTrigger && !_prevRTrigger; }
        public static bool GetLeftTriggerDown() { EnsureUpdated(); return _currLTrigger && !_prevLTrigger; }
        public static Vector2 GetLeftThumbstick() { EnsureUpdated(); return _leftStick; }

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
