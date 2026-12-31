# iOS background call audio recovery for Stream Video Unity

**Engineering specification · 31 December 2026 · Proposed**

Scope covers iOS native call audio in [Unity SDK 0.11.0 at e926131](https://github.com/GetStream/stream-video-unity/tree/e92613125caf814c95a892ca8e61893352412248). The reference implementation is [Swift at 2f4fb74](https://github.com/GetStream/stream-video-swift/tree/2f4fb749af0cafea84fa1db72b737a37e8e50413). The analysis uses source code and prior device logs. The behavior and timing targets below still require physical-device validation.

## 1. User-visible contract

While two people are talking, one backgrounds Unity, plays a YouTube video, closes YouTube and stays on the Home Screen. Both participants should still hear one another without reopening Unity or toggling the microphone.

Two independent changes address this case.

1. **Prevent avoidable interruptions.** Allow the call and media from another app to play together. This changes what users hear during the video. It does not publish device audio into the call.
2. **Recover from real interruptions.** When iOS permits resumption and the process can execute, restore the requested audio directions without waiting for a Unity frame. Apply recovery automatically to every eligible call, including calls with mixing disabled.

If iOS suspends the process or never signals the end of an interruption, a background restart cannot be guaranteed. Closing YouTube is not an event the SDK can observe directly. Preserve immediate foreground reconciliation. Do not repeatedly activate the microphone to guess whether an interruption has ended.

Exclude camera, screen capture, other platforms, changes to voice processing algorithms and automatic rejoining of disconnected calls.

## 2. Evidence and failure modes

| Evidence | Implication |
| --- | --- |
| [Prior iPhone investigation, lines 89–110](https://github.com/GetStream/stream-video-unity/blob/e92613125caf814c95a892ca8e61893352412248/docs/specs/2026-12-29-ios-resume-audio-session-and-quiet-outbound-voice.md#L89-L110) reports two YouTube cycles without an end event before resume. It also records Unity FMOD changing the category to Ambient and mode to Default. | Test missing events and competing session writes separately. These logs predate some current foreground fixes. |
| [iosAudioConfig.mm](https://github.com/GetStream/stream-video-unity/blob/e92613125caf814c95a892ca8e61893352412248/Packages/StreamVideo/Runtime/Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm#L266-L435) sets PlayAndRecord without mixing. On interruption end or media reset it reapplies the session and requests a device restart. | Session activation alone does not establish that the duplex audio unit is running. |
| [StreamVideoClient.cs](https://github.com/GetStream/stream-video-unity/blob/e92613125caf814c95a892ca8e61893352412248/Packages/StreamVideo/Runtime/Core/StreamVideoClient.cs#L442-L609) consumes restart requests during managed processing and checks outstanding interruptions on resume. | The background path cannot depend on Update, coroutines or OnApplicationPause(false). Preserve the foreground fallback. |
| [RtcSession.cs](https://github.com/GetStream/stream-video-unity/blob/e92613125caf814c95a892ca8e61893352412248/Packages/StreamVideo/Runtime/Core/LowLevelClient/RtcSession.cs#L1726-L1865) documents that closing playback detaches the microphone. Playout frames can increase while output is muted. | Reopen playback before attaching capture. Check each direction independently. |

Swift's [default policy](https://github.com/GetStream/stream-video-swift/blob/2f4fb749af0cafea84fa1db72b737a37e8e50413/Sources/StreamVideo/Utils/AudioSession/Policies/DefaultAudioSessionPolicy.swift) omits mixing. Its [interruption handler](https://github.com/GetStream/stream-video-swift/blob/2f4fb749af0cafea84fa1db72b737a37e8e50413/Sources/StreamVideo/Utils/AudioSession/RTCAudioStore/Namespace/Effects/RTCAudioStore%2BInterruptionsEffect.swift#L63-L112) checks the background resume hint and cycles recording only if it was active. Adopt those decisions while preserving Unity's shared duplex device ordering.

## 3. Configuration and compatibility

| Setting | Proposed behavior |
| --- | --- |
| New public boolean `StreamAudioConfig.IosMixWithOthers` | Allow concurrent playback on iOS. Propose default **true** for the target release after the regression gate in section 9. Explicit false preserves exclusive call audio. Other platforms ignore it. |
| Existing `SuspendAudioOnBackground` | True blocks both background capture and playback recovery. Restore only currently requested directions after returning. |
| Existing `STREAM_VIDEO_DISABLE_BACKGROUND_AUDIO` | Retain build opt-out and existing plist behavior. Never start a background recovery job in these builds. |
| Recovery | Automatic. No new public recovery switch. Respect mute, permissions, route selection and call ownership. |

Keep iOS Background Modes → Audio enabled for eligible builds. Check the generated app's UIBackgroundModes array for audio. No new background service, silent keep-alive or Run In Background setting is needed. A user who has suspended audio must remain suspended.

### Changes to the session policy

All paths below are relative to `Packages/StreamVideo/Runtime/`.

1. Add the option and its XML documentation to `Core/Configs/StreamAudioConfig.cs`. Copy it in Clone(). Snapshot the client setting when the call takes audio ownership. A runtime setter is outside scope.
2. Pass the snapshot through `Libs/iOSAudioManagers/IOSAudioManager.cs` to the native session owner before the first activation. Reset ownership on teardown.
3. In `Libs/iOSAudioManagers/Plugins/iOS/iosAudioConfig.mm`, add AVAudioSessionCategoryOptionMixWithOthers to the route-specific option mask in StreamApplyVideoChatCategory() immediately before setCategory when enabled. Preserve the existing VoiceChat or VideoChat mode, Bluetooth, speaker and AirPlay choices. Do not add ducking.
4. Use this same policy on call start, route changes, interruption recovery, foreground reconciliation and media reset. Reapply preferred I/O parameters after activation, then restore the stored output route. Preserve the existing Bluetooth exceptions for buffer and sample-rate checks.
5. Read back category, mode and effective mixing after activation. Extend _StreamIsAudioSessionReadyForWebRTC() to detect loss of requested mixing. If the mixed configuration fails, retry the original configuration once for the current route. Record degraded mixing separately so the health check cannot restart a healthy call indefinitely. Retry the preferred policy on the next genuine route change or new call. A failed activation must never be treated as success.

## 4. Native recovery ownership

Implement one native recovery coordinator per active audio owner. Keep AVAudioSession policy in iosAudioConfig.mm. Place device operations with the native WebRTC context that owns miniaudio. The coordinator must remain usable while Unity's player loop is paused.

**Native dependency check.** The bundled framework exports StartAudioCapture, StopAudioCapture, StartAudioPlayback and StopAudioPlayback. The [managed bindings](https://github.com/GetStream/stream-video-unity/blob/e92613125caf814c95a892ca8e61893352412248/Packages/StreamVideo/Runtime/Libs/io.stream.unity.webrtc/Runtime/Scripts/WebRTC.cs#L1935-L1956) require context and track pointers. Exported symbols alone establish neither lifetime nor thread safety. Before wiring a notification to these operations, inspect the matching WebRTC fork for ownership, lock ordering, callback shutdown, automatic interruption behavior and rules for starting an already-open unit.

Prefer a context-owned recovery operation in that fork if safe pinning and serialization are unavailable through the current bridge. Merge and build the fork first, then refresh the vendored Runtime directory following the repository workflow. Never cache an unowned managed track pointer across an interruption.

### State and synchronization

- Assign a monotonically increasing owner generation on context replacement, call change and teardown. Increment an interruption sequence for each new interruption. Tag asynchronous work with both values. Keep a separate revision for changes to desired audio state.
- Maintain desired state independently from observed state. Desired state includes playback requested, speaker muted, microphone requested and permitted, valid recording device, current capture target, sample rates, selected output route, background eligibility and mixing preference. Update it on every start, stop, mute, suspension, route selection and publisher migration.
- Observe actual device state, attached capture target, playout and capture callback counters, effective session configuration and the last recovery result. Store monotonic timestamps. Never infer microphone health from audio amplitude.
- Serialize device open, close, reattach and disposal through the same native control path, including operations initiated by C#. Route session work through its existing serialized owner. Never block the real-time audio callback, synchronously wait for Unity or hold a device lock across a main-queue dispatch.
- Immediately invalidate pending work on leave, disconnect that releases audio, context destruction or new interruption. Recheck ownership and desired state before each start. Drain outstanding access before freeing native objects. A stale completion cannot clear a newer interruption.
- Expose an atomic status snapshot to managed code with generation, sequence, desired-state revision, state, verified directions and failure reason. Foreground and native requests for the same sequence must join one recovery operation.

## 5. Event handling

| Event | Decision and action |
| --- | --- |
| Application backgrounds | Publish current desired state before Unity pauses. Keep eligible healthy audio running. Do not restart solely because focus changed. |
| Interruption began | Mark interrupted, cancel queued retries and invalidate old health samples. Retain the requested directions. Do not reactivate during the interruption. |
| Interruption ended while backgrounded | Require the current owner, active audio intent, background eligibility and the shouldResume hint. If eligible, queue recovery immediately. Otherwise defer until foreground or explicit user intent. |
| Interruption ended in foreground | Reconcile according to current call intent. Preserve existing foreground behavior. Ignore duplicate ends once verified. |
| End event never arrives | Keep the event pending. A route notification alone cannot prove the interruption ended. Reconcile when active again. Honor activation denial and avoid preempting ongoing calls or Siri. |
| Began with AppWasSuspended reason | Treat as a delayed deactivation report. On resumed execution reconcile without requiring a following end event. |
| Media services reset | Invalidate device references and baselines. Reconstruct the session and audio objects from current intent when permitted. Defer while another interruption is active. |
| Route changes | Resolve the latest available route, fall back safely if the device disappeared, and verify audio. Coalesce notifications caused by the SDK's own category writes. |
| User mutes, leaves or another owner takes over | Apply new intent immediately. Cancel incompatible operations. Never restore an old microphone target or turn on an explicitly muted direction. |
| Application returns | Read native status before consuming legacy flags. Join any in-flight operation. Skip a restart only if current policy and both requested directions are healthy. Recheck for a late FMOD overwrite. |

Use UIApplication lifecycle notifications for native eligibility. The managed pause callback may arrive at a different time. If either side has explicitly suspended audio, do not restart it in the background.

## 6. Recovery transaction

1. **Validate.** Re-read generation, interruption sequence, desired-state revision, eligibility and native ownership. Return idle if neither direction is requested. During SFU migration use the currently owned capture target, following RtcSession.ResumeAudioTrack semantics.
2. **Check for an existing recovery.** If the session is healthy and fresh callbacks already show that each requested direction is working, complete without closing the device. For known interruption stops, skip the initial health wait.
3. **Rebuild only the affected audio path.** Preserve the existing iOS dependency order below. An attached stale target must be detached even if capture is no longer desired.

| Requested directions | Ordered operations when rebuilding |
| --- | --- |
| Playback and capture | Stop capture → stop playback → configure and activate session → open playback with current mute state → attach capture to the current track → reapply playback state |
| Playback only | Detach any stale capture → stop playback → configure and activate → open playback with current mute state → verify capture remains detached |
| Capture only | Stop capture → configure and activate → start capture using the existing capture-only device path. Verify this path in the fork before shipping. |
| Neither | Cancel retries and release resources according to the existing call lifecycle |

4. **Preserve user choices.** Apply speaker mute before audible output is possible. Never send an SFU mute or unmute request because of recovery. Do not create a replacement peer connection. If capture is denied, keep eligible playback working and report the capture failure separately.
5. **Verify.** Take new counter baselines after the device opens. Sample after 250 ms and again by 500 ms. Require playout progress when playback is open and capture delivery to the intended track when capture is requested. Add a native per-target capture counter if missing. A silent room, DTX and muted speakers are valid. Reset baselines after device recreation.
6. **Bound retries.** Proposed budget is one immediate attempt plus two retries after 250 ms and 750 ms for transient failures. Revalidate before each attempt. Stop immediately on lost ownership, new interruption, permission denial or insufficient audio priority. After exhaustion report deferred recovery and allow one foreground reconciliation. Never run a periodic activation loop.
7. **Commit.** Publish verified state atomically. Clear only the handled event's pending flags. On partial failure retain the outstanding direction. Avoid disrupting a healthy playback path for a capture-only reattachment if the native device permits it.

### Managed reconciliation

In Core/StreamVideoClient.cs update both normal restart polling and ApplyMobileApplicationPause(false). In Core/LowLevelClient/RtcSession.cs reconcile native playback-open and capture bookkeeping against verified state before processing pending capture updates. Route foreground fallback through the same ownership gate. Preserve RestartAudioDevicesAfterResume for managed fallback where appropriate.

Retain the existing delayed foreground check for stalls or FMOD changes. A comparison of frames at pause and resume can include frames produced before YouTube started. Always use fresh samples for a pending or failed recovery. Share retry accounting so the existing managed watchdog cannot race a native restart or start a second retry loop.

## 7. Diagnostics

Emit one structured record per state transition, attempt and final outcome. Include monotonic elapsed time, numeric owner generation and sequence, app state, event and reason, resume hint, requested and effective mixing, category, mode, route type, sample rate, buffer duration, desired directions, mute flags, counter deltas, attempt, error domain and code. Record whether recovery completed before Unity resumed. Exclude audio samples, route names, call tokens and personal identifiers.

Distinguish at least these outcomes in the test report.

- No interruption occurred and both directions remained live.
- Interruption ended and native recovery succeeded before foreground.
- No end arrived, the resume hint was absent or the operating system denied activation.
- Session recovered but capture, playback or both remained stalled.
- Native recovery succeeded and the session changed again on foreground entry.

## 8. Verification plan

### Automated tests

Extend Packages/StreamVideo/Tests/Editor/ResumeAudioAfterPauseTests.cs, AudioOutputRouteTests.cs and RtcSessionMuteGenerationTests.cs. Add native tests with injected notifications, a fake clock and a device adapter whose calls are recorded in order. Run the native suite without invoking any Unity Update callback.

| Input | Required assertion |
| --- | --- |
| Configuration clone, new owner, all three routes and repeated session reapply | Mixing follows the current owner. Route-specific options remain intact. A rejected mix option falls back once. |
| Background began → ended with resume hint | Exactly one authorized transaction. Playback opens before microphone attachment. Both counters advance. |
| Duplicate end, route change and foreground during verification | One owner performs the restart. No stale completion clears a subsequent interruption. |
| Missing end, absent hint, activation denied | No background activation loop. Foreground can reconcile without stealing an active interruption. |
| User mutes during retry, disables background audio, revokes permission or leaves | No unauthorized capture, stale track access, audible speaker leak or new SFU mute request. |
| Playback progresses but capture is detached | Recovery remains incomplete until the correct target receives capture callbacks. |
| Stalled unit, counter reset, media reset, new interruption during a retry | Fresh baselines, bounded attempts, invalidated stale work and no deadlock. |
| Publisher migration or context destruction during restart | Correct current target or cancellation. Run native lifetime tests under thread and address sanitizers where supported. |
| Existing Android, editor and non-native configurations | Existing behavior and test results remain unchanged. |

### Physical iPhone reproduction

Use a second endpoint with an independent microphone and speaker. Run a release-like build without an attached debugger. Test the minimum supported iOS version and a current supported version. Keep Unity engine audio enabled for the primary test and repeat the failing scenario with it disabled to isolate FMOD.

1. Establish a two-way call. Keep network quality stable. Confirm the remote participant can hear the iPhone user and the iPhone user can hear the remote participant.
2. Background Unity for 10 seconds. Confirm both directions still work. Record the last Unity frame and native callback counts.
3. Play a YouTube video with sound for 20 seconds. Speak from each endpoint at separate intervals. Record whether the call mixes, ducks or stops and whether iOS delivered an interruption.
4. Stop playback and leave YouTube. Keep Unity backgrounded for at least 30 seconds. Check both directions again before reopening Unity. Separately test pausing playback, swiping Home and closing YouTube. Record if YouTube continues in Picture in Picture.
5. Foreground Unity and verify that healthy audio is not restarted. Confirm route, volume, microphone state and session mode after the delayed health check.
6. Repeat with mixing on and off. Compare against an unmodified build. Run ten consecutive primary cycles per tested OS version with mixing enabled. Capture at least one real interruption with an eligible end event separately, since successful mixing may prevent that path from running.

Repeat the critical cases on speaker, earpiece and Bluetooth HFP. Include Bluetooth removal during interruption, phone call accepted and declined, Siri, screen lock, user-muted mic, paused speaker, receive-only call, build opt-out, runtime suspension, call termination and immediate rejoin. For true interruptions, record the actual resume hint before assessing the result.

## 9. Delivery and release gates

1. **Baseline and instrumentation.** Reproduce the original issue with timestamps and both endpoints. Confirm native ownership rules, capture health visibility and the miniaudio stop path. Keep historical logs separate from measurements of the target build.
2. **Mixing policy.** Ship the configuration and route-preserving session changes as an independently reviewable change. Compare both values on device. Document that enabling mixing changes what other media can play during a call.
3. **Native recovery.** Implement device ownership, recovery, cancellation and verification. Integrate the managed fallback only after native ordering and lifetime tests pass. If a fork change is required, pin the rebuilt revision in the integration review.
4. **Acceptance.** Proposed targets below are engineering criteria for a stable test network. They are not platform guarantees.

| Gate | Pass criterion |
| --- | --- |
| YouTube with mixing enabled | All ten primary cycles per OS retain two-way audio or recover in the background without user intervention. Report any interruption separately. A foreground-only recovery fails this scenario even if no end arrived. |
| Authorized interruption end | First attempt starts within 250 ms of native receipt while executable. Both requested directions recover within 2 seconds in the normal case and within 3 seconds with transient retries. Measure from notification receipt. |
| Missing end or activation denied | No repeated audio takeover. Reconcile on foreground when permitted. Record as an OS limitation if background recovery was impossible. |
| State integrity | Zero unintended microphone starts, speaker leaks, duplicate device restarts, invalid pointer access or server mute changes. No restart on a healthy Home → Unity cycle. |
| Compatibility | Confirm routing, echo cancellation, voice levels, media coexistence, battery behavior and call teardown against baseline. Verify the opt-out still suspends audio. |

If mixing changes routing or call quality unacceptably, retain the previous exclusive default and make mixing opt-in until resolved. If native recovery fails lifecycle tests, retain the existing foreground fallback and block release of the native change. Do not mark the original background issue resolved on the strength of a foreground test alone.

### Platform references

- [Apple AVAudioSession mixWithOthers](https://developer.apple.com/documentation/avfaudio/avaudiosession/categoryoptions-swift.struct/mixwithothers)
- [Apple interruption notifications and delayed delivery after suspension](https://developer.apple.com/documentation/avfaudio/avaudiosession/interruptionnotification)
- [Apple shouldResume hint](https://developer.apple.com/documentation/avfaudio/avaudiosession/interruptionoptions/shouldresume)
- [Unity Application.runInBackground on iOS](https://docs.unity3d.com/ScriptReference/Application-runInBackground.html)
