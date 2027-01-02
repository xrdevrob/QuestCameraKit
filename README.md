# QuestCameraKit

**Build mixed reality experiences that can see the world around you.**

Unity 6 samples for **Meta Quest 3** and **Quest 3S** powered by **Meta XR SDK / MRUK 210** (`PassthroughCameraAccess`, `EnvironmentRaycastManager`, and native `MRUKTrackable` QR tracking): sample real-world colors, run on-device 3D object detection, track QR codes with zero external packages, render stereo passthrough shaders, ask a Vision LLM about your surroundings, and stream Quest camera video over WebRTC.

[![Repository checks](https://github.com/xrdevrob/QuestCameraKit/actions/workflows/check-repo.yml/badge.svg)](https://github.com/xrdevrob/QuestCameraKit/actions/workflows/check-repo.yml) [![Unity 6000.3.29f1](https://img.shields.io/badge/Unity-6000.3.29f1-222222?logo=unity)](Unity-QuestVisionKit/ProjectSettings/ProjectVersion.txt) [![Meta XR SDK 210](https://img.shields.io/badge/Meta%20XR%20SDK-210.0.0-0081FB)](Unity-QuestVisionKit/Packages/manifest.json) [![Discord](https://img.shields.io/badge/Discord-Join%20the%20community-5865F2?logo=discord&logoColor=white)](https://discord.gg/KkstGGwueN)

[Quick start](#quick-start) · [Setup window](#editor-setup--diagnostics) · [Samples](#samples) · [Troubleshooting](#troubleshooting) · [Builds & testing](docs/testing.md) · [Community showcase](docs/community.md)

## Quick start

### What you need

- **Meta Quest 3 or Quest 3S** with Developer Mode enabled (Horizon OS v74+, v85+ recommended for Link / Meta XR Simulator camera preview).
- **Unity 6000.3.29f1** with **Android Build Support**, Android SDK & NDK Tools, and OpenJDK.
- **Git and Git LFS** plus network access for Unity Package Manager.

> **Ready out of the box:** Native QR tracking (Meta MRUK), TextMesh Pro Essential Resources, Unity Inference Engine, and WebRTC are all pinned or bundled in the project. No NuGet, ZXing DLLs, manual TMP imports, or manifest edits are required.
>
> **Just want to try it on Quest 3 / 3S?** Download the prebuilt combined APK from [Releases](https://github.com/xrdevrob/QuestCameraKit/releases/latest) and sideload it with `adb install` or Meta Quest Developer Hub.

### Clone, open, build

```sh
git lfs install
git clone https://github.com/xrdevrob/QuestCameraKit.git
cd QuestCameraKit
git lfs pull
```

1. Open **`Unity-QuestVisionKit`** in Unity Hub with **Unity `6000.3.29f1`** and let Package Manager finish importing.
2. Open **`QuestCameraKit > Setup & Diagnostics`** in the Unity menu bar to verify readiness, optionally configure a gitignored local AI key, or trigger a one-click build.
3. Connect your Quest 3 / 3S and choose **Build and Run** (or **`QuestCameraKit > Build Combined Quest APK`**).

The combined APK bundles **all six headset samples** with an in-headset **Sample Hub** that requests camera and spatial permissions automatically, shows live permission and camera-feed status badges, and supports both Touch controllers and hand-tracking ray clicks.

| Action | Quest controller / hands | Editor keyboard |
| --- | --- | --- |
| Show or hide Sample Hub | **Y** | **M** |
| Choose sample | **Left thumbstick** or point & trigger / pinch | **↑ / ↓** or **1–6** |
| Open sample | **X** or trigger / pinch button | **Enter** |

![QuestCameraKit in-headset Sample Hub running over Quest 3 passthrough](Media/SampleHub-Quest3.jpg)

## Editor Setup & Diagnostics

Open **`QuestCameraKit > Setup & Diagnostics`** inside Unity for a single control panel covering:

- **Project & Meta XR Readiness:** Unity version, Android build target, Git LFS asset verification, TextMesh Pro Essential Resources check, live Meta UPST issue count with one-click **Fix All**, and `AndroidManifest.xml` sync.
- **Local AI Config (Gitignored):** Configure an API key and endpoint for **OpenAI**, **Google Gemini (OpenAI-compatible)**, or a local **Ollama / LM Studio** server. Saved to `Assets/Resources/QuestCameraKitLocalSecrets.json` (gitignored and blocked from commits by `scripts/check_repo.py`).
- **Scene Launcher & Quick Builds:** Open any of the 7 scenes, run maintenance checks or scene audits, and build either the combined 6-sample APK or an individual sample APK.

## Samples

Scenes live in [`Unity-QuestVisionKit/Assets/Samples`](Unity-QuestVisionKit/Assets/Samples).

| Sample | What it demonstrates | Scene |
| --- | --- | --- |
| [1. Color picker](#1-color-picker) | OpenXR depth raycast → camera pixel → live RGB/Hex HUD & swatch | `ColorPicker` |
| [2. Object detection](#2-object-detection) | On-device YOLOv9 (GPUCompute backbone + fast CPU NMS) → stabilized 3D markers | `ObjectDetection` |
| [3. Native QR tracking](#3-native-qr-tracking) | Zero-dependency QR payload & spatial bounds via Meta MRUK | `QRCodeDetection` |
| [4. Camera shaders](#4-camera-shaders) | 90 FPS dual-camera stereo frosted glass (Vision Pro style) + Mapping & Wavy Portal gallery | `CameraMappingForShaders` |
| [5. Image + voice AI](#5-image--voice-ai) | Spoken vision Q&A via OpenAI, Gemini, or local OpenAI-compatible LLMs | `ImageLLM` |
| [6. WebRTC streaming](#6-webrtc-streaming) | Stream live Quest camera video to a receiving peer | `WebRTC-Quest` |

### 1. Color picker

Aim at any real-world surface and press **A** (or **Space** in Editor) to sample its color; press **B** (or **Tab**) to toggle between **Environment Raycast** and **Manual Sphere** modes. A floating HUD shows the live color swatch, `#RRGGBB` hex code, and RGB values with haptic confirmation on sample.

![Color picker sampling real-world surfaces](https://media.githubusercontent.com/media/xrdevrob/QuestCameraKit/befec3b/Media/ColorPicker_Environment.gif)

### 2. Object detection

Runs the bundled YOLOv9 model with **Unity Inference Engine** using a **Split-NMS GPUCompute pipeline**: the 866-layer CNN backbone executes on Quest 3's GPU (`GPUCompute`) while trailing `NonMaxSuppression` is split off at load time onto a zero-allocation, threshold-first C# pass (~0.03 ms, ~200 KB readback)—avoiding Quest 3 Vulkan's 128 MB compute buffer cap on 8400-box GPU NMS while keeping smooth **72 FPS** (`Stale=0`) and real per-detection confidence labels. Captures the camera frame and pose atomically, projects 2D detections onto camera-facing depth planes via `EnvironmentRaycastManager`, and smoothly tracks 3D markers across frames. Configure **Label Filters** on `ObjectRenderer` to focus on specific [COCO classes](Unity-QuestVisionKit/Assets/Samples/2%20ObjectDetection/Scripts/YOLOv9Labels.cs).

![Object detection with spatial markers](https://media.githubusercontent.com/media/xrdevrob/QuestCameraKit/befec3b/Media/ObjectDetection.gif)

### 3. Native QR tracking

Detects, decodes, and spatially tracks QR codes using **Meta MRUK `MRUKTrackable`** with **zero third-party decoder packages** (no NuGet, no ZXing DLLs). Spatial data permission is requested automatically on startup, TextMesh Pro Essential Resources are bundled for marker labels, and the controller-mounted status panel uses Unity's New Input System (`InputSystemUIInputModule`) for both controller trigger rays and hand pinch.

See [Meta’s QR tracking guide](https://developers.meta.com/horizon/documentation/unity/unity-mr-utility-kit-qrcode-detection/) for supported QR versions and lighting guidance.

![Native QR tracking with payload and bounds](https://media.githubusercontent.com/media/xrdevrob/QuestCameraKit/befec3b/Media/QrCodeDetection.png)

### 4. Camera shaders

Streams **both left and right passthrough cameras simultaneously** at a locked **90 FPS** (`Stale = 0`) on Quest 3 / 3S. Opens with a full-sized, visionOS-style **Frosted Glass** spatial panel (`1.40 m × 0.82 m`) in real stereo passthrough, and pressing **A** (or **Space** in Editor) toggles the 3-panel showcase side-by-side:

1. **Optical Frosted Glass (90 FPS)** — camera-rate timestamp-gated **high-res `640×480` 2-stage separable 17-tap isotropic Gaussian** blur per eye (`DualKawaseBlur.shader`, preserving soft faded real-world outlines without downsampling blobs) paired with [`StereoPassthroughFrostedGlass.shader`](Unity-QuestVisionKit/Assets/Samples/4%20Shaders/Shaders/StereoPassthroughFrostedGlass.shader): neutral-warm frosted silica scattering, color vibrancy lift, continuous Apple squircle corners, 2-stage chamfered specular glass rim, subtle bevel refraction, and premultiplied alpha (`Blend One OneMinusSrcAlpha`) for zero passthrough bleed-through on Quest 3 Underlay Passthrough.
2. **Stereo Camera Mapping** — tinted stereo projection aligned to the real world.
3. **Wavy Portal** — animated radial ripple and swirl distortion.

All three shaders `#include` the reusable [`StereoPassthroughCamera.hlsl`](Unity-QuestVisionKit/Assets/Samples/4%20Shaders/Shaders/StereoPassthroughCamera.hlsl) library (matching MRUK 210's vertical principal-point flip and sensor crop region) and receive live left/right sharp and blurred feeds through global shader uniforms published by `StereoCameraMappingController`—so you can drop stereo camera materials into your own scenes without modifying `.mat` assets at runtime.

[![Apple Vision Pro style 90 FPS stereo frosted glass moving over live Quest 3 passthrough](https://github.com/xrdevrob/QuestCameraKit/releases/download/v210/frosted-glass-quest3.gif)](https://github.com/xrdevrob/QuestCameraKit/releases/download/v210/frosted-glass-quest3-1080p.mp4)

*[Watch the full 1080p 90 FPS Quest 3 motion recording (MP4)](https://github.com/xrdevrob/QuestCameraKit/releases/download/v210/frosted-glass-quest3-1080p.mp4) · [Full-resolution Quest 3 screenshot](Media/FrostedGlass-Quest3.jpg)*

### 5. Image + voice AI

Record a spoken question, transcribe it, capture an aspect-preserving frame (`768 px` max edge) from `PassthroughCameraAccess`, send it to a Vision LLM (`gpt-4.1-mini` default, or any custom OpenAI-compatible model/endpoint), and play the spoken TTS answer.

1. Open **`QuestCameraKit > Setup & Diagnostics`** and save your private API key (with presets for **OpenAI**, **Google Gemini OpenAI-compatible**, and **Ollama**). Settings are written to gitignored `Assets/Resources/QuestCameraKitLocalSecrets.json`.
   - You can also push a runtime config directly to a Quest without rebuilding:
     ```sh
     adb push questcamerakit-ai.json /sdcard/Android/data/<package-id>/files/questcamerakit-ai.json
     ```
2. Press **A**, **Menu/Start**, the on-canvas **Record** button (or **Space** in Editor) to start and stop recording.

Keep real keys out of commits and distributed APKs. For production apps, proxy requests through your own backend.

[Watch the image + voice demo](https://github.com/user-attachments/assets/a4cfbfc2-0306-40dc-a9a3-cdccffa7afea)

### 6. WebRTC streaming

Streams Quest passthrough camera video using Unity WebRTC `3.0.1`, SimpleWebRTC, and NativeWebSocket.

1. Configure your WebSocket signaling server on **both peers** (in `WebRTC-Quest` under `[BuildingBlock] Camera Rig/TrackingSpace/CenterEyeAnchor/Client-STUNConnection`, and in `WebRTC-SingleClient`).
2. Enable **WebSocket Connection Active** after replacing the placeholder URL.
3. Run `WebRTC-Quest` on the headset and `WebRTC-SingleClient` on desktop, then press **A** or **Menu/Start** (or **Space** in Editor) to start video transmission.

See the [signaling setup tutorial](https://www.youtube.com/watch?v=-CwJTgt_Z3M).

![Quest camera video streamed over WebRTC](https://media.githubusercontent.com/media/xrdevrob/QuestCameraKit/befec3b/Media/PCA_WebRTC.gif)

## Dependencies

All packages are pinned in [`manifest.json`](Unity-QuestVisionKit/Packages/manifest.json) and [`packages-lock.json`](Unity-QuestVisionKit/Packages/packages-lock.json):

| Component | Pinned version |
| --- | --- |
| Unity Editor | 6000.3.29f1 |
| Meta XR Core / MRUK | 210.0.0 |
| Unity Meta OpenXR / OpenXR | 2.7.1 / 1.19.1 |
| Unity Inference Engine | 2.6.1 |
| Universal Render Pipeline | 17.3.0 |
| Unity WebRTC | 3.0.1 |

SimpleWebRTC and NativeWebSocket are pinned to Git commits. See [third-party dependencies](docs/third-party.md) for provenance and licensing.

## Builds and testing

See [the testing guide](docs/testing.md) for CLI builds, regression checks, scene audits, automated **Geppetto + PuppetXR** OpenXR interaction tests (`geppetto-tests/`), and launching individual samples directly over ADB (`--es sample <SceneName>`).

Fast repository integrity and secrets check:

```sh
python3 scripts/check_repo.py
git diff --check
```

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Camera feed stays black | Accept `HEADSET_CAMERA` & `USE_SCENE` prompts (or open Sample Hub with **Y** and click **Grant Missing Permissions**), keep the headset awake/unlocked, and confirm you're on Quest 3 / 3S (or Horizon Link / Meta XR Simulator v85+). |
| QR codes do not appear | Confirm Spatial Data permission is granted and tracking is enabled on the controller panel; point at a clear, well-lit QR code (v1–v10) with room tracking locked. |
| ImageLLM says missing API key | Configure your private key in **`QuestCameraKit > Setup & Diagnostics`** (saved gitignored) or push `questcamerakit-ai.json` to `Application.persistentDataPath`. |
| WebRTC does not connect | Replace the placeholder signaling URL on both peers, toggle **WebSocket Connection Active**, and confirm both devices can reach the signaling server. |
| LFS assets missing after clone | Run `git lfs pull` and then `python3 scripts/check_repo.py`. |

## Community

Explore the [community showcase](docs/community.md) for tutorials, experiments, and projects built with Quest camera access. Contributions are welcome—see [CONTRIBUTING.md](CONTRIBUTING.md) and the [code of conduct](CODE_OF_CONDUCT.md).

[Report an issue](https://github.com/xrdevrob/QuestCameraKit/issues) · [Join Discord](https://discord.gg/KkstGGwueN) · [Follow on X](https://x.com/xrdevrob) · [LinkedIn](https://www.linkedin.com/in/robertocoviello/)

Please follow the [media-hosting guide](docs/media-hosting.md) when adding demo images or videos.

## Credits

- Thanks to **Meta** for the Passthrough Camera API, MRUK, and [**Passthrough Camera API Samples**](https://github.com/oculus-samples/Unity-PassthroughCameraApiSamples/).
- Thanks to shader wizard [Daniel Ilett](https://www.youtube.com/@danielilett) for helping with the shader samples.
- Special thanks to [Markus Altenhofer](https://www.linkedin.com/in/markus-altenhofer-176453155/) from [FireDragonGameStudio](https://www.youtube.com/@firedragongamestudio) for contributing the WebRTC sample scene.
- Special thanks to [Thomas Ratliff](https://x.com/devtom7) for contributing his [shader samples](https://x.com/devtom7/status/1902033672041091453) to the repo.

## License and support

QuestCameraKit is [MIT licensed](LICENSE). Included third-party code and packages retain their own licenses; see [third-party dependencies](docs/third-party.md). A credit or link back is always appreciated.

[GitHub Sponsors](https://github.com/sponsors/xrdevrob) · [Patreon](https://www.patreon.com/c/blackwhalestudio) · [Contact Roberto](mailto:roberto@blackwhale.dev)
