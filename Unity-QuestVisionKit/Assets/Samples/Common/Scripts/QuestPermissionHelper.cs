using System;
using System.Collections.Generic;
using UnityEngine;

namespace QuestCameraKit
{
    /// <summary>
    /// Centralized runtime permission helper for QuestCameraKit samples.
    /// Wraps Meta Horizon OS permissions (HEADSET_CAMERA, USE_SCENE) and Android RECORD_AUDIO
    /// because PassthroughCameraAccess and EnvironmentRaycastManager wait passively for grants.
    /// </summary>
    public static class QuestPermissionHelper
    {
        public const string HeadsetCameraPermission = OVRPermissionsRequester.PassthroughCameraAccessPermission;
        public const string ScenePermission = OVRPermissionsRequester.ScenePermission;
        public const string MicrophonePermission = OVRPermissionsRequester.RecordAudioPermission;

        private static bool _hasRequestedStartupPermissions;

        public static bool HasCameraPermission => HasPermission(HeadsetCameraPermission);
        public static bool HasScenePermission => HasPermission(ScenePermission);
        public static bool HasMicrophonePermission => HasPermission(MicrophonePermission);

        public static bool HasPermission(string permissionId)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            return UnityEngine.Android.Permission.HasUserAuthorizedPermission(permissionId);
#else
            return true;
#endif
        }

        public static void RequestStartupCameraAndScenePermissionsOnce(Action onComplete = null)
        {
            if (_hasRequestedStartupPermissions)
            {
                onComplete?.Invoke();
                return;
            }

            _hasRequestedStartupPermissions = true;
            RequestPermissions(camera: true, scene: true, microphone: false, onComplete: onComplete);
        }

        public static void RequestPermission(string permissionId, Action<bool> onComplete = null)
        {
            if (string.IsNullOrEmpty(permissionId))
            {
                onComplete?.Invoke(false);
                return;
            }

            if (HasPermission(permissionId))
            {
                onComplete?.Invoke(true);
                return;
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            callbacks.PermissionGranted += _ => onComplete?.Invoke(HasPermission(permissionId));
            callbacks.PermissionDenied += perm =>
            {
                Debug.LogWarning($"[QuestPermissionHelper] Permission denied: {perm}");
                onComplete?.Invoke(HasPermission(permissionId));
            };
            UnityEngine.Android.Permission.RequestUserPermission(permissionId, callbacks);
#else
            onComplete?.Invoke(true);
#endif
        }

        public static void RequestPermissions(bool camera, bool scene, bool microphone = false, Action onComplete = null)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            var missing = new List<string>(3);
            if (camera && !HasCameraPermission) missing.Add(HeadsetCameraPermission);
            if (scene && !HasScenePermission) missing.Add(ScenePermission);
            if (microphone && !HasMicrophonePermission) missing.Add(MicrophonePermission);

            if (missing.Count == 0)
            {
                onComplete?.Invoke();
                return;
            }

            var remaining = missing.Count;
            var callbacks = new UnityEngine.Android.PermissionCallbacks();
            void Done(string perm, bool granted)
            {
                if (!granted) Debug.LogWarning($"[QuestPermissionHelper] Permission denied: {perm}");
                if (--remaining <= 0) onComplete?.Invoke();
            }

            callbacks.PermissionGranted += perm => Done(perm, true);
            callbacks.PermissionDenied += perm => Done(perm, false);
            UnityEngine.Android.Permission.RequestUserPermissions(missing.ToArray(), callbacks);
#else
            onComplete?.Invoke();
#endif
        }
    }
}
