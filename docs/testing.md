# Building and testing QuestCameraKit

Use **Unity 6000.3.29f1** with Android Build Support (Android SDK & NDK Tools and OpenJDK). Open `Unity-QuestVisionKit`, let Package Manager finish importing the pinned dependencies, and run `git lfs pull` if any binary assets appear as LFS pointers. No extra manual package installs are needed for QR tracking or WebRTC.

## Fast repository and Unity checks

From the repository root:

```sh
python3 scripts/check_repo.py
git diff --check
```

Inside Unity, you can run all checks from **`QuestCameraKit > Setup & Diagnostics`** or **`QuestCameraKit > Run Maintenance Checks`**. From the command line:

```sh
Unity -batchmode -nographics -quit \
  -projectPath /absolute/path/QuestCameraKit/Unity-QuestVisionKit \
  -buildTarget Android \
  -executeMethod QuestCameraKit.Editor.MaintenanceChecks.Run \
  -logFile /absolute/path/checks.log
```

The maintenance checks verify:

- Stereo PCM/WAV headers and interleaved sample preservation (`CheckWavStereo`).
- Bundled YOLOv9 model import, original output contract, Split-NMS pre-NMS graph rewrite (`[8400, 4]` boxes + 8400 scores & labels), and fast CPU NMS suppression unit test (`CheckModelContract`).
- ImageLLM JSON escaping, model mapping, placeholder API key guard, and aspect-preserving resize (`1280x960 -> 768x576`).
- `AndroidManifest.xml` declaring `UnityPlayerGameActivity`, `HEADSET_CAMERA`, `USE_SCENE`, and `RECORD_AUDIO`.
- TextMesh Pro Essential Resources present (`TMP Settings` and default `LiberationSans SDF` font).
- Headset sample scene contracts: single `OVRPassthroughLayer` per scene, no redundant `EnvironmentDepthManager` alongside OpenXR `EnvironmentRaycastManager`, `GPUCompute` + Split-NMS in `ObjectDetection`, all three stereo shader materials + `DualKawaseBlur` shader reference + `90 Hz` target refresh rate in `CameraMappingForShaders.unity`, and `InputSystemUIInputModule` (no legacy `OVRInputModule`) in `QRCodeDetection.unity`.
- Native MRUK QR overlay bounds handling (`CheckNativeQrBounds`).
- `WEBRTC_ENABLED` compiling `WebRTCController` and the combined build containing all six headset samples.

Run `QuestCameraKit.Editor.MaintenanceChecks.AuditScenes` (or **`QuestCameraKit > Audit All Sample Scenes`**) to inspect all seven scenes for missing MonoBehaviours. It writes `scene-audit.txt` at the repository root without modifying scenes.

## Build for Quest 3 / 3S

**Build and Run** (or **`QuestCameraKit > Build Combined Quest APK`**) builds all six headset samples with hands-first interaction (point and pinch to interact; turn your left palm toward you or pinch the left-hand menu gesture to switch samples; Touch controllers **Y / Stick / X** remain supported as an optional fallback).

To build a combined or single-sample Android ARM64 IL2CPP development APK from the command line:

```sh
Unity -batchmode -nographics -quit \
  -projectPath /absolute/path/QuestCameraKit/Unity-QuestVisionKit \
  -buildTarget Android \
  -executeMethod QuestCameraKit.Editor.SampleBuild.Build \
  -sampleScene AllSamples \
  -apk /absolute/path/Builds/AllSamples.apk \
  -logFile /absolute/path/build.log
```

Pass `AllSamples` or any headset scene name (`ColorPicker`, `ObjectDetection`, `QRCodeDetection`, `CameraMappingForShaders`, `ImageLLM`, `WebRTC-Quest`). Add `-release` to produce a non-debuggable release APK (`BuildOptions.None`) instead of a development build. `WebRTC-SingleClient` is the desktop receiving peer.

## On-device verification checklist

Keep the headset awake and unlocked, grant camera (`HEADSET_CAMERA`), spatial (`USE_SCENE`), and microphone (`RECORD_AUDIO`) permissions when prompted, and verify each workflow on hardware (or preview PCA via Horizon Link / Meta XR Simulator v85+):

- **ColorPicker:** confirm hand-ray hit, live swatch/Hex HUD following your hand, index-pinch color sampling, and middle-pinch mode toggle.
- **ObjectDetection:** confirm smooth 3D bounding markers stay aligned during head motion without flickering.
- **QRCodeDetection:** confirm auto-permission prompt, decoded payload + bounding rect on a well-lit QR code, and hand-ray pinch on the status panel.
- **CameraMappingForShaders:** confirm the large solo frosted glass window aligns cleanly with real-world perspective at 90 FPS in both eyes, and pinch (or press **A**) to toggle the 3-panel showcase (Mapping, Frosted Glass, Wavy Portal).
- **ImageLLM:** configure a private key via `QuestCameraKit > Setup & Diagnostics` (gitignored) or `adb push questcamerakit-ai.json`, pinch Record (or pinch anywhere), and verify transcription, Vision LLM reply, and TTS audio playback.
- **WebRTC:** configure a reachable signaling server on both peers, pinch to start streaming, and verify live video frames arrive in `WebRTC-SingleClient`.

### Automated sample launch via ADB / `metavr`

When testing the combined `AllSamples.apk` over USB/ADB, you can launch directly into any sample scene (and optionally open the Sample Hub immediately) via Android Intent extras:

```sh
adb shell am start -n com.xrdevrob.questcamerakit.allsamples/com.unity3d.player.UnityPlayerGameActivity \
  --es sample CameraMappingForShaders
```

Supported extras:
- `--es sample <SceneName|1-6>` — loads `ColorPicker`, `ObjectDetection`, `QRCodeDetection`, `CameraMappingForShaders`, `ImageLLM`, or `WebRTC-Quest` on startup.
- `--es openMenu true` — opens the Sample Hub overlay immediately on launch.

Each scene emits structured `[QuestCameraKit] Status(t+2.5s / t+6.0s)` logcat lines (in development builds) reporting active permissions, live `PassthroughCameraAccess` stream resolutions, `EnvironmentRaycastManager.IsSupported`, `ObjectDetector` backend/Split-NMS/inference counts, shader refresh rate/Kawase blur readiness, and MRUK QR tracking readiness.

## Automated OpenXR tests with Geppetto & PuppetXR

The repository includes an evidence-backed v2 test suite under [`geppetto-tests/`](../geppetto-tests) covering Sample Hub controller navigation, world-space ray clicking (`QuestUIRayInteractor`), ColorPicker mode toggling, the 3-panel Dual-Kawase shader gallery under head motion, and loading all six headset samples without exceptions. No extra Unity package is required in `manifest.json`.

1. Build the macOS Standalone OpenXR player:

```sh
Unity -batchmode -nographics -quit \
  -projectPath /absolute/path/QuestCameraKit/Unity-QuestVisionKit \
  -buildTarget OSXUniversal \
  -executeMethod QuestCameraKit.Editor.SampleBuild.BuildMacOS \
  -out /absolute/path/QuestCameraKit/Builds/QuestCameraKit-macOS.app \
  -logFile /absolute/path/macos-build.log
```

2. Validate and run the suite on PuppetXR:

```sh
geppetto validate geppetto-tests/
geppetto run geppetto-tests/ \
  --app Builds/QuestCameraKit-macOS.app \
  --runtime ~/.local/opt/puppetxr-0.2.0/share/openxr/1/puppetxr.json \
  --fresh-app --fixed-step \
  --app-arg=-logFile --app-arg=/tmp/qck-geppetto.log \
  --app-log /tmp/qck-geppetto.log
geppetto report
```

Receipts, composited left-eye screenshots, and `junit.xml` are written to `geppetto-runs/` (gitignored). Note that PuppetXR tests prove OpenXR controller/ray/UI behavior and exception-free scene loading on simulated hardware; physical Quest 3 passthrough camera streaming, 90 FPS shader rendering, and GPUCompute YOLOv9 inference still require on-device verification.
