# Third-party dependencies

## Native QR tracking & Passthrough Camera Access

QR tracking and Passthrough Camera Access use the official **Meta XR Core SDK** and **Meta MR Utility Kit (MRUK) 210.0.0** packages under their bundled Oculus SDK licenses. No separate QR decoder (such as ZXing or NuGet for Unity) is shipped or required.

## On-device Object Detection

Object detection uses **Unity Inference Engine** (`com.unity.ai.inference@2.6.1`) with the bundled `yolov9sentis.sentis` model asset.

## WebRTC

The manifest pins **Unity WebRTC 3.0.1**, **SimpleWebRTC 1.6.0** at commit `d3fc983d0c91c150a41f42e6ceb5124baaba5891` (MIT), and **NativeWebSocket 1.1.6** at `ea014c9ae534d56111962d96f89f8a046e302dc9` (Apache-2.0). Their licenses remain in their packages. A signaling server and receiving peer are still required to stream video.
