# Stream Video & Audio Chat SDK

## Unreleased

Android and iOS can keep a joined audio call alive while the app is backgrounded. It is off until you opt in.

1. In the Unity menu, choose **Tools → Stream → Toggle STREAM_VIDEO_BACKGROUND_AUDIO compiler flag**. That sets `STREAM_VIDEO_BACKGROUND_AUDIO` on the Android and iOS players. It does not set the define for Standalone. A fresh import does not have it. The iOS postprocessor reads those Player Settings defines. A define passed only through `BuildPlayerOptions.extraScriptingDefines` does not change `Info.plist`.
2. Leave `IStreamAudioConfig.SuspendAudioOnBackground` false. If that flag is true, the SDK suspends the microphone and does not hold the Android notification.

With the define set:

- Video publishing pauses while the app is backgrounded. Camera video in the background is not supported.
- The microphone and speaker keep running.
- Android shows an ongoing notification titled "Call in progress" and runs a microphone foreground service. The service stops when the call ends, when the task is removed, when the client is disposed, or while background audio is suspended.
- iOS builds add `audio` to `UIBackgroundModes`. They do not add `voip`. Modes the app already declared are kept.
- Health checks continue while Unity's player loop is paused. If the socket dies in the background, the existing reconnect runs when the player resumes. The SDK does not open a new peer connection while paused.
- The call is not left only because the app was in the background. This does not keep the call after the process is killed.

Without the define, video still pauses on mobile, the foreground service is not started, and the iOS postprocessor does not add the audio background mode. The Android package still merges `FOREGROUND_SERVICE` and `FOREGROUND_SERVICE_MICROPHONE`, so Play Console may list those permissions. The service does nothing until the define starts it.

The docs site page for this behavior is a follow-up. This note is the customer-facing description until that page exists.

Returning from background retries starting the active camera if the OS is still unlocking. If it produces no frames within 2 seconds, the same camera texture is restarted once. Only if it still produces no frames after another 2 seconds is the texture replaced. `GetSelectedDeviceWebCamTexture()` then returns the new texture without raising `SelectedDeviceChanged`. `GetLocalPreviewTexture()` is unaffected. Video still does not publish while the app is backgrounded. Audio during background still requires `STREAM_VIDEO_BACKGROUND_AUDIO`.

Returning from background or screen lock on Android and iOS restarts microphone capture and speaker playback when the call should still be publishing audio, then applies the current speaker mute again. This restart does not send a mute update. Audio while the app is still backgrounded still requires `STREAM_VIDEO_BACKGROUND_AUDIO`. Video still does not publish during background.

On iOS, the SDK also restarts capture and playback when an audio interruption is over. After each resume or interruption restart, it checks that the speaker plays and that a published microphone feeds the call. Stopped playback restarts capture and playback. A stopped microphone restarts only capture, as toggling the microphone does. The SDK retries up to five times.

A fast reconnect, returning from background on Android and iOS, or `SetEnabled(true)` on a camera or microphone that is already enabled in a joined call, now creates the video or audio track when the publisher has none. Previously the local user could show the camera as on while other participants received no video, until the camera was turned off and on or the call was joined again. `SetEnabled(true)` with a published track still does nothing.
