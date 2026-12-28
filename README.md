<p align="center">
  <img alt="Stream Video SDK for Unity" src="ReadmeAssets/stream_unity_logo.png"/>
</p>

# Official [Stream Video](https://getstream.io/video/docs/) SDK for Unity Engine

This is the official [Stream Video](https://getstream.io/video) SDK for Unity, a service for building **video calls**, **audio rooms**, and **live-streaming** inside a Unity Project. This library includes a stateful video client that is automatically synchronized with Stream servers.
This greatly reduces the integration complexity and allows you to build any kind of Video & Audio streaming experience in a matter of days.

## 🔗 Quick Links

- [Documentation](https://getstream.io/video/docs/unity/)
- [Video & Audio Calling Tutorial](https://getstream.io/video/docs/unity/tutorials/video-calling/)
- [Audio Rooms Tutorial](https://getstream.io/video/docs/unity/tutorials/audio-room/)
- [AI Agent Skills](https://getstream.io/agent-skills/docs/skills/stream-unity/) for Claude Code, Cursor, and Codex
- [MCP Server](https://mcp.getstream.io/mcp)
- [GitHub releases](https://github.com/GetStream/stream-video-unity/releases)

<a href="https://getstream.io">
<img src="https://user-images.githubusercontent.com/24237865/138428440-b92e5fb7-89f8-41aa-96b1-71a5486c5849.png" align="right" width="12%"/>
</a>

## 🛥 What is Stream?

Stream allows developers to rapidly deploy scalable feeds, chat messaging and video with an industry leading 99.999% uptime SLA guarantee.

Stream provides state handling that make it easy to build video calling for your app. All calls run on Stream's network of edge servers around the world, ensuring optimal latency and reliability.

## Current Version

The latest tagged release is **0.11.0**. This README documents `main`, which is still pre-1.0. Read the [documentation](https://getstream.io/video/docs/unity/), and find tagged releases on the [releases page](https://github.com/GetStream/stream-video-unity/releases).

What you get:

- **Automatic reconnection**: a fast reconnect that keeps the call's connections, falling back to a full rejoin
- **Echo cancellation and noise reduction** on iOS
- **Adaptive video quality**: published video follows the quality the server asks for, and the server can pause remote video to save bandwidth
- **Pinning participants** locally
- **Reactions and custom events**
- **Background blur** on Android and iOS
- **Token refresh** through `ITokenProvider`
- **Capture permissions** through `RequestCapturePermissionAsync`

## &#11088; Platforms and editors

Players are IL2CPP only:

- Android ARM64, minimum API 23, Compile SDK 33 or higher
- iOS 17.0 or higher, device ARM64
- Windows x64
- macOS 12.0 or higher, Apple Silicon

Not targets: Linux, WebGL, UWP, Mono, the iOS simulator, and Intel Mac. An older Linux library is still in the package. Linux is not a supported player.

The minimum editor is Unity 2021.3. CI tests Android IL2CPP on 2021.3.36f1, 2021.3.45f2, 2022.3.62f2, 2023.2.20f1, 6000.0.63f1, 6000.1.17f1, and 6000.2.12f1. Unity 6000.6 opens the project. Platform details are in the [platform overview](https://getstream.io/video/docs/unity/platforms/overview/).

<p align="center">
  <img alt="Cross-platform support" src="ReadmeAssets/stream_unity_cross_platform.jpg"/>
</p>

## &#9889; How to install

These URLs have no version suffix, so Unity installs `main`.

Unity Package Manager, **Add package from git URL**:

```
https://github.com/GetStream/stream-video-unity.git?path=/Packages/StreamVideo
```

Or in `Packages/manifest.json`:

```
"io.getstream.video": "https://github.com/GetStream/stream-video-unity.git?path=/Packages/StreamVideo"
```

More information is in the [installation guide](https://getstream.io/video/docs/unity/basics/installation/).

## Quick start

From the main thread, in this order:

1. `StreamVideoClient.CreateDefaultClient`
2. Connect with `ITokenProvider`
3. `JoinCallAsync`
4. Bind participant media with `SetVideoRenderTarget` / `SetScreenShareRenderTarget` / `SetAudioSourceTarget` (and dispose the returned handles when the view is removed)
5. `RequestCapturePermissionAsync` on mobile devices before capture

What this client does not do is listed in [Limits](https://getstream.io/video/docs/unity/guides/limits/).

```csharp
var client = StreamVideoClient.CreateDefaultClient();
var tokenProvider = new StreamDependenciesFactory().CreateTokenProvider(
    userId => new Uri($"https://example.com/token?user_id={Uri.EscapeDataString(userId)}"));
await client.ConnectUserAsync("api-key", "user-id", tokenProvider);
var call = await client.JoinCallAsync(StreamCallType.Default, "my-call-id", create: true, ring: false, notify: false);

foreach (var participant in call.Participants)
{
    // Give each participant its own RawImage; dispose the handle when its view is destroyed or recycled
    var participantImage = CreateParticipantRawImage(participant);
    _bindings.Add(participant.SetVideoRenderTarget(participantImage));
}

await client.VideoDeviceManager.RequestCapturePermissionAsync();
await client.AudioDeviceManager.RequestCapturePermissionAsync();
```

## 📕 Tutorials

- **[Video & Audio Calling Tutorial](https://getstream.io/video/docs/unity/tutorials/video-calling/)**
- **[Audio Rooms Tutorial](https://getstream.io/video/docs/unity/tutorials/audio-room/)**

## 👔 Samples

The package includes two samples. Import them from Package Manager. Steps are in the [example project guide](https://getstream.io/video/docs/unity/basics/example-project/).

- **Video & Audio Chat Example Project** (`Samples~/VideoChat`)
- **Video Chat UI Toolkit Example** (`Samples~/VideoChatUIToolkit`)

## 👩‍💻 Free for Makers 👨‍💻

Stream is free for most side and hobby projects. To qualify, your project/company needs to have < 5 team members and < $10k in monthly revenue. Makers get $100 in monthly credit for video for free.
For more details, check out the [Maker Account](https://getstream.io/maker-account?utm_source=Github&utm_medium=Github_Repo_Content_Ad&utm_content=Developer&utm_campaign=Github_Unity_Video_SDK&utm_term=DevRelOss).

## 💡 Supported features 💡

The Unity client supports:

- Calls and audio rooms
- Create, join, and end a call by ID
- Ring members when joining, and accept or reject a ringing call
- Livestream go-live
- Receiving a screen share, including a separate screenshare audio track when the publisher sends one
- Publishing a screen share from Android and iOS device builds. Windows, macOS, and Linux publish are not in this build. iOS shares the app only, not the whole device.
- Enabling and disabling the camera and microphone during a call
- Local and server mute
- Active speaker
- Pinning participants locally
- Reactions and custom events
- Custom data
- Permissions
- Block and unblock participants
- Recording start and stop
- HLS start and stop
- Automatic reconnect
- Adaptive receive quality
- Opus DTX and RED
- Background blur on Android and iOS

The server adapts published video and can pause a remote video. Control subscriptions with `SetIncomingVideoPreference` and `UpdateRequestedVideoResolution`.

## License

```
Copyright (c) 2014-2026 Stream.io Inc. All rights reserved.

Licensed under the Stream License;
you may not use this file except in compliance with the License.
You may obtain a copy of the License at

   https://github.com/GetStream/stream-video-unity/blob/main/LICENSE

Unless required by applicable law or agreed to in writing, software
distributed under the License is distributed on an "AS IS" BASIS,
WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
See the License for the specific language governing permissions and
limitations under the License.
```
