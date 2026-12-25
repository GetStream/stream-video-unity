# Stream Video & Audio Chat SDK

## Unreleased

- Livestream host and viewer state now follows the shared Stream protocol. `GoLiveAsync` and `StopLiveAsync` apply the returned call immediately. Optional `GoLiveOptions` and `StopLiveOptions` can start or keep HLS and recording. `GetCallAsync` watches the call, so a waiting viewer sees `Backstage`, `LiveStarted`, and `ParticipantCount` change without joining. After a coordinator reconnect, watched calls are fetched again so watch continues on the new connection. `GetCallAsync` and `GetOrCreateCallAsync` return `null` without updating the cache if `DisconnectAsync`, switching users, or `Dispose` happens while the request is in flight. HLS start and stop update `Egress`, including `CallEgressHLS.Status`. Added `ListRecordingsAsync`, recording ready and failed events, join-ahead, captioning, transcribing, and session on `IStreamCall`. Optional `JoinCallOptions.HintHighScaleLivestreamPublisher` is off by default. HLS layout is not exposed because the live settings payload did not include it. There is still no in-SDK HLS player and no anonymous users. These additive members break implementers and mocks only.

`IStreamCall` adds `StartScreenShareAsync`, `StopScreenShareAsync`, `IsScreenShareSupported`, and `IsLocalScreenSharing`. `IStreamVideoCallParticipant` adds `ScreenShareAudioTrack` and types `VideoTrack` (`StreamVideoTrack`), `AudioTrack` (`StreamAudioTrack`), `ScreenShareTrack` (`StreamScreenShareTrack`), and `ScreenShareAudioTrack` (`StreamScreenShareAudioTrack`) to their dedicated concrete track types, with shared `IStreamVideoTrack` / `BaseStreamVideoTrack` and `IStreamAudioTrack` / `BaseStreamAudioTrack` contracts. Types that implement or mock those interfaces, or callers that cast `ScreenShareTrack` to `StreamVideoTrack`, need to be updated and recompiled.

A joined call can publish the device screen on Android and iOS beside the camera. `StopScreenShareAsync`, leaving, ending the call, a server mute of the screen share, or losing the `screenshare` capability stops capture. Android shows the system consent dialog and a media-projection foreground-service notification. Apps targeting Android 14 or later must declare that foreground-service type in Play Console. iOS uses in-app ReplayKit. Capture pauses while the app is backgrounded and resumes on foreground unless iOS ends the session. It does not share other apps or the home screen. Windows, macOS, and Linux report `IsScreenShareSupported` false in this build. `call.Settings.Screensharing.TargetResolution` is now readable and caps the capture size.

Remote screen share is subscribed even when camera video is off and when the call has more than five participants. `participant.ScreenShareTrack` (`StreamScreenShareTrack`) renders it, and `participant.ScreenShareAudioTrack` (`StreamScreenShareAudioTrack`) plays `TRACK_TYPE_SCREEN_SHARE_AUDIO` when published. `participant.IsScreenSharing` can be `true` while `participant.ScreenShareTrack` is still `null` (for a remote participant before the track arrives, or for the local participant), so guard `ScreenShareTrack` against `null` or wait for `TrackAdded`. Because screen-share tracks use their own concrete types (sibling to `StreamVideoTrack` and `StreamAudioTrack`), `GetTracks()` and `TrackAdded` can dispatch all four track roles in one `switch (track)` without replacing the camera view or microphone `AudioSource` in existing views.

The new Android library adds `FOREGROUND_SERVICE` and `FOREGROUND_SERVICE_MEDIA_PROJECTION`. The microphone library is unchanged and still does not declare media projection. `STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO` does not remove the screen-share service.

Published screen share keeps the capture aspect ratio and stays within the requested maximum size. Stopping a share while consent is still open, leaving the call, or tapping Stop on the Android notification ends capture even if Unity is paused.

**Upgrade notice:** Android and iOS calls now keep audio and connection health checks running by default when the screen locks or the app enters the background. `STREAM_VIDEO_BACKGROUND_AUDIO` is no longer required. Review your app's microphone disclosures and store declarations before shipping.

- Video publishing pauses while the app is backgrounded. Camera video in the background is not supported.
- On iOS, while publishing camera video, Unity keeps running when an overlay such as Control Center or Notification Center leaves the app in the foreground. This avoids a video mute and camera restart. **All scripts** still receive focus changes, but `OnApplicationPause(true)` is deferred until iOS reports background entry. This applies to other temporary interruptions too. If iOS backgrounds the app or interrupts camera access, video can still stop. To keep Unity's original pause timing, add `STREAM_VIDEO_DISABLE_IOS_CAMERA_PAUSE_DEFERRAL` to the iOS scripting defines and rebuild.
- Microphone and speaker mute settings are preserved.
- Android shows an ongoing notification titled "Call in progress" and runs a microphone foreground service. The service stops when the call ends, when the task is removed, when the client is disposed, or while background audio is suspended.
- iOS builds add `audio` to `UIBackgroundModes`. They do not add `voip`. Modes the app already declared are kept.
- Health checks continue while Unity's player loop is paused. If the socket dies in the background, the existing reconnect runs when the player resumes. The SDK does not open a new peer connection while paused.
- The call is not left only because the app was in the background. This does not keep the call after the process is killed.

The Android plugin declares `FOREGROUND_SERVICE` and `FOREGROUND_SERVICE_MICROPHONE`. Apps targeting Android 14 or later must declare their microphone foreground service use in Google Play Console.

To pause microphone and speaker at runtime, set `IStreamAudioConfig.SuspendAudioOnBackground = true`. This does not change build permissions. To disable background audio for the entire build, add `STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO` to the target's Player Settings scripting defines (or use **Tools → Stream → Toggle Mobile Background Audio** for both platforms) and rebuild. This overrides the old define, excludes the SDK's Android service and its permissions, and skips adding the iOS audio mode. It does not remove capabilities declared by your app. Passing a define only through `BuildPlayerOptions.extraScriptingDefines` does not update the iOS plist.

Returning from background retries starting the active camera if the OS is still unlocking. If it produces no frames within 2 seconds, the same camera texture is restarted once. Only if it still produces no frames after another 2 seconds is the texture replaced. `GetSelectedDeviceWebCamTexture()` then returns the new texture without raising `SelectedDeviceChanged`. `GetLocalPreviewTexture()` is unaffected. Video still does not publish while the app is backgrounded.

With background audio enabled, iOS keeps a running audio device open on unlock. After an interruption or a stall, it reopens playback before reattaching the microphone and checks for audio frames, retrying up to five times. Android still restarts audio on resume, as does iOS without background audio. Restarts preserve mute settings and do not send a mute update.

Fixed Android microphone service startup failing with `NoSuchMethodError` and moved the service declaration into the library manifest Gradle merges.

While joining or in a call, the SDK retries the latest mute or unmute after a timeout or transient failure. A permanent SFU rejection stops retries for that update. Previously a resume unmute could fail after a pause mute had already reached the SFU, and `SetPublisher` did not clear that mute.

If the first subscriber negotiation fails, the SDK now rejoins the call to restore remote audio and video without waiting for the peer connection to fail.

A fast reconnect, returning from background on Android and iOS, or `SetEnabled(true)` on a camera or microphone that is already enabled in a joined call, now creates the video or audio track when the publisher has none. Previously the local user could show the camera as on while other participants received no video, until the camera was turned off and on or the call was joined again. `SetEnabled(true)` with a published track still does nothing.

Fixed a native crash when two WebRTC stats requests on the same peer connection overlapped and one `RTCStatsReport` was disposed while the other was still being read. Each request now gets its own `RTCStatsReport`, and the shared native report is freed after the last one is disposed.

The Windows native plugin is rebuilt from WebRTC M145 (`b47e68e696`), so video publishing no longer stops when a frame's pixels cannot be read; unreadable frames are dropped and software encoders verify readback. Android, iOS, and macOS already matched. Linux remains the M116 binary.

The Android native plugin smooths echo delay estimates, ignores invalid timestamps, and reuses 10 ms capture and echo-reference buffers. Android audio processing keeps the mobile echo canceller and gain profile when settings change. Mobile audio routing and volume controls are unchanged.

Fixed remote video blanking or flashing the placeholder during inbound resolution changes (such as simulcast layer switches). Render targets now keep showing the last live frame until the replacement texture has been uploaded. Android, iOS, and macOS native plugins keep a size-mismatched frame queued until the replacement texture can consume it.
