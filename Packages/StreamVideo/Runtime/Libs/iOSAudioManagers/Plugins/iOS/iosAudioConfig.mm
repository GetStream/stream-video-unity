#ifndef STREAM_IOS_AUDIO_UNIT_TEST
#import <AVFoundation/AVFoundation.h>
#import <UIKit/UIKit.h>
#endif
#import <dlfcn.h>
#import <stdint.h>
#import <stdlib.h>
#import <string.h>
#import <sys/sysctl.h>
#import <time.h>
#include <atomic>
#include <mutex>

// Single source of truth for AVAudioSession. The native WebRTC plugin (miniaudio)
// is told not to touch the session. Configures PlayAndRecord + VideoChat (-> VPIO
// HW AEC/NS/AGC, loudspeaker default) on call start; deactivates on call end.
// Also installs (once) observers for interruption, media-services-reset, route change,
// and UIApplication background/foreground lifecycle, forwarding events into the
// WebRTC native AudioRecoveryRegistry without caching raw Context or track pointers.

static std::recursive_mutex s_streamSessionMutex;
static std::atomic<bool> s_streamAppInBackground { false };

// Matches unity::webrtc::AudioSessionConfigureResult.
static const int32_t kStreamSessionConfigureSucceeded = 0;
static const int32_t kStreamSessionConfigureTransientFailure = 1;
static const int32_t kStreamSessionConfigureActivationDenied = 2;

typedef int32_t (*StreamSessionConfigureCbFn)(int32_t outputRoute, int32_t mixWithOthersRequested, void* userData);
typedef int32_t (*StreamSessionHealthCbFn)(void* userData);
typedef void (*StreamRegisterRecoveryCbsFn)(StreamSessionConfigureCbFn, StreamSessionHealthCbFn, void*);
typedef void (*StreamClearRecoveryCbsFn)(void);
typedef void (*StreamNotifyIntFn)(int32_t);
typedef void (*StreamNotifyVoidFn)(void);
typedef void (*StreamNotifyRouteFn)(int32_t, int32_t);

struct StreamWebRTCRecoveryBridge {
    StreamRegisterRecoveryCbsFn registerCallbacks = nullptr;
    StreamClearRecoveryCbsFn clearCallbacks = nullptr;
    StreamNotifyIntFn notifyAppBackgrounded = nullptr;
    StreamNotifyIntFn notifyInterruptionBegan = nullptr;
    StreamNotifyIntFn notifyInterruptionEnded = nullptr;
    StreamNotifyVoidFn notifyMediaServicesReset = nullptr;
    StreamNotifyRouteFn notifyRouteChanged = nullptr;
};

static const StreamWebRTCRecoveryBridge& StreamGetRecoveryBridge() {
    static StreamWebRTCRecoveryBridge s_bridge;
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        s_bridge.registerCallbacks =
            (StreamRegisterRecoveryCbsFn)dlsym(RTLD_DEFAULT, "RegisterAudioRecoverySessionCallbacks");
        s_bridge.clearCallbacks =
            (StreamClearRecoveryCbsFn)dlsym(RTLD_DEFAULT, "ClearAudioRecoverySessionCallbacks");
        s_bridge.notifyAppBackgrounded =
            (StreamNotifyIntFn)dlsym(RTLD_DEFAULT, "NotifyAudioRecoveryAppBackgrounded");
        s_bridge.notifyInterruptionBegan =
            (StreamNotifyIntFn)dlsym(RTLD_DEFAULT, "NotifyAudioRecoveryInterruptionBegan");
        s_bridge.notifyInterruptionEnded =
            (StreamNotifyIntFn)dlsym(RTLD_DEFAULT, "NotifyAudioRecoveryInterruptionEnded");
        s_bridge.notifyMediaServicesReset =
            (StreamNotifyVoidFn)dlsym(RTLD_DEFAULT, "NotifyAudioRecoveryMediaServicesReset");
        s_bridge.notifyRouteChanged =
            (StreamNotifyRouteFn)dlsym(RTLD_DEFAULT, "NotifyAudioRecoveryRouteChanged");
    });
    return s_bridge;
}

static BOOL s_streamSessionConfigured = NO;

// Monotonic owner generation incremented when a call takes or releases audio ownership.
static uint64_t s_streamOwnerGeneration = 0;
static uint64_t s_streamSessionStartMonotonicNs = 0;

// Mixing policy snapshotted from StreamAudioConfig.IosMixWithOthers before first activation
// and reset on teardown. When mixed setCategory fails (or iOS strips MixWithOthers on a route),
// s_streamMixWithOthersDegraded records the one-shot fallback so health checks do not loop
// restarts on that route; genuine route changes or a new call retry the preferred policy.
static BOOL s_streamMixWithOthersRequested = NO;
static BOOL s_streamMixWithOthersDegraded = NO;
static BOOL s_streamMixWithOthersEffective = NO;

// miniaudio stops the shared duplex audio unit when an interruption begins and does
// not start it again. Set on the main queue, consumed by C# on the main thread.
static BOOL s_streamAudioDeviceRestartRequested = NO;

// iOS frequently posts InterruptionBegan when another app (e.g. YouTube) takes audio
// while backgrounded, then omits InterruptionEnded when the user returns. Tracked
// separately from s_streamAudioDeviceRestartRequested and consumed only on
// OnApplicationPause(false) so Update() never steals audio during a foreground
// interruption (such as Siri or an incoming phone call banner).
static BOOL s_streamAudioInterrupted = NO;

// Actual I/O buffer duration and sample rate observed right after Configure succeeded.
// Used to detect regression (e.g. 10 ms / 48 kHz -> 43 ms / 24 kHz) without falsely
// flagging projects whose Unity engine permanently locks a >20 ms buffer.
static double s_streamConfiguredIOBufferDuration = 0.0;
static double s_streamConfiguredSampleRate = 0.0;

// Matches StreamVideo.Core.DeviceManagers.AudioOutputRoute.
static const int kStreamOutputRouteSpeaker = 0;
static const int kStreamOutputRouteEarpiece = 1;
static const int kStreamOutputRouteHeadset = 2;
static int s_streamOutputRoute = kStreamOutputRouteSpeaker;
// Default Speaker keeps DefaultToSpeaker and does not override a headset.
// SelectOutputRoute(Speaker) sets this so the loudspeaker can be forced.
static BOOL s_streamOutputRouteExplicit = NO;
// Latest route observed from AVAudioSession.currentRoute after configure or a real
// hardware/system route transition. Consumed by C# on the Unity main thread so
// SelectedOutputRoute stays aligned with actual iOS hardware output.
static int s_streamObservedOutputRoute = -1;
static BOOL s_streamActiveOutputRouteChanged = NO;

extern "C" {

// Hard-override the output to the built-in loudspeaker even if a wired/Bluetooth
// headset is connected. Not called from Configure; invoke explicitly for an
// explicit speakerphone toggle.
void _StreamForceOutputToSpeaker() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;
    BOOL success = [audioSession overrideOutputAudioPort:AVAudioSessionPortOverrideSpeaker error:&error];
    if (!success || error) {
        NSLog(@"[StreamVideo iOS Audio] Error forcing speaker: success=%d, error=%@", success, error);
    }
}

void _StreamClearOutputOverride() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;
    BOOL success = [audioSession overrideOutputAudioPort:AVAudioSessionPortOverrideNone error:&error];
    if (!success || error) {
        NSLog(@"[StreamVideo iOS Audio] Failed to clear speaker override: success=%d, error=%@", success, error);
    }
}

void _StreamMaximizeInputGain() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;
    if (audioSession.isInputGainSettable) {
        [audioSession setInputGain:1.0 error:&error];
        if (error) {
            NSLog(@"[StreamVideo iOS Audio] Could not set input gain: %@", error);
        }
    }
}

static BOOL StreamPortIsHeadset(NSString *portType) {
    if (portType == nil) {
        return NO;
    }
    return [portType isEqualToString:AVAudioSessionPortHeadphones]
        || [portType isEqualToString:AVAudioSessionPortHeadsetMic]
        || [portType isEqualToString:AVAudioSessionPortBluetoothA2DP]
        || [portType isEqualToString:AVAudioSessionPortBluetoothHFP]
        || [portType isEqualToString:AVAudioSessionPortBluetoothLE]
        || [portType isEqualToString:AVAudioSessionPortUSBAudio];
}

static BOOL StreamPortIsBluetoothVoice(NSString *portType) {
    if (portType == nil) {
        return NO;
    }
    return [portType isEqualToString:AVAudioSessionPortBluetoothHFP]
        || [portType isEqualToString:AVAudioSessionPortBluetoothLE];
}

static BOOL StreamIsCurrentRouteBluetoothVoice(AVAudioSession *audioSession) {
    AVAudioSessionRouteDescription *route = audioSession.currentRoute;
    for (AVAudioSessionPortDescription *output in route.outputs) {
        if (StreamPortIsBluetoothVoice(output.portType)) {
            return YES;
        }
    }
    for (AVAudioSessionPortDescription *input in route.inputs) {
        if (StreamPortIsBluetoothVoice(input.portType)) {
            return YES;
        }
    }
    return NO;
}

static BOOL StreamIsHeadsetAttached() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    for (AVAudioSessionPortDescription *output in audioSession.currentRoute.outputs) {
        if (StreamPortIsHeadset(output.portType)) {
            return YES;
        }
    }
    // Speaker override can hide the accessory from currentRoute. availableInputs still lists it.
    for (AVAudioSessionPortDescription *input in audioSession.availableInputs) {
        if (StreamPortIsHeadset(input.portType)) {
            return YES;
        }
    }
    return NO;
}

static BOOL StreamSupportsEarpiece() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    for (AVAudioSessionPortDescription *output in audioSession.currentRoute.outputs) {
        if ([output.portType isEqualToString:AVAudioSessionPortBuiltInReceiver]) {
            return YES;
        }
    }

    // AVAudioSession does not expose available outputs; hw.machine stays accurate
    // even for iPhone-only apps running in iPad compatibility mode.
    size_t size = 0;
    if (sysctlbyname("hw.machine", NULL, &size, NULL, 0) == 0 && size > 0) {
        char *machine = (char *)malloc(size);
        if (machine != NULL) {
            BOOL isPhone = sysctlbyname("hw.machine", machine, &size, NULL, 0) == 0
                && size >= 6
                && strncmp(machine, "iPhone", 6) == 0;
            free(machine);
            return isPhone;
        }
    }

    return NO;
}

static int StreamDetectCurrentOutputRoute() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    for (AVAudioSessionPortDescription *output in audioSession.currentRoute.outputs) {
        if (StreamPortIsHeadset(output.portType)) {
            return kStreamOutputRouteHeadset;
        }
    }
    for (AVAudioSessionPortDescription *output in audioSession.currentRoute.outputs) {
        if ([output.portType isEqualToString:AVAudioSessionPortBuiltInSpeaker]) {
            return kStreamOutputRouteSpeaker;
        }
        if ([output.portType isEqualToString:AVAudioSessionPortBuiltInReceiver]) {
            return kStreamOutputRouteEarpiece;
        }
    }
    return -1;
}

static AVAudioSessionPortDescription *StreamFindBuiltInMicInput(AVAudioSession *audioSession) {
    for (AVAudioSessionPortDescription *input in audioSession.availableInputs) {
        if ([input.portType isEqualToString:AVAudioSessionPortBuiltInMic]) {
            return input;
        }
    }
    return nil;
}

static AVAudioSessionPortDescription *StreamFindPreferredHeadsetInput(AVAudioSession *audioSession) {
    AVAudioSessionPortDescription *bluetoothInput = nil;
    for (AVAudioSessionPortDescription *input in audioSession.availableInputs) {
        if ([input.portType isEqualToString:AVAudioSessionPortHeadsetMic]
            || [input.portType isEqualToString:AVAudioSessionPortUSBAudio]) {
            return input;
        }
        if (bluetoothInput == nil
            && ([input.portType isEqualToString:AVAudioSessionPortBluetoothHFP]
                || [input.portType isEqualToString:AVAudioSessionPortBluetoothLE])) {
            bluetoothInput = input;
        }
    }
    return bluetoothInput;
}

static void StreamRecordObservedOutputRoute(int route) {
    if (route != kStreamOutputRouteSpeaker &&
        route != kStreamOutputRouteEarpiece &&
        route != kStreamOutputRouteHeadset) {
        return;
    }
    s_streamObservedOutputRoute = route;
    s_streamActiveOutputRouteChanged = YES;
}

static void StreamApplyStoredOutputRoute() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;

    if (s_streamOutputRoute == kStreamOutputRouteEarpiece) {
        // Clear any speaker override BEFORE setting preferredInput: calling
        // overrideOutputAudioPort(None) after setPreferredInput resets preferredInput to nil
        // and hands routing back to BluetoothHFP on iOS.
        if (![audioSession overrideOutputAudioPort:AVAudioSessionPortOverrideNone error:&error] || error) {
            NSLog(@"[StreamVideo iOS Audio] Failed to clear speaker override for earpiece: %@", error);
        }
        error = nil;
        // Force BuiltInMic so iOS decouples Bluetooth HFP (AirPods) and routes
        // both capture and playback to BuiltInMic + BuiltInReceiver.
        AVAudioSessionPortDescription *builtInMic = StreamFindBuiltInMicInput(audioSession);
        if (builtInMic != nil) {
            if (![audioSession setPreferredInput:builtInMic error:&error] || error) {
                NSLog(@"[StreamVideo iOS Audio] Failed to set preferredInput BuiltInMic for earpiece: %@", error);
            }
        } else {
            NSLog(@"[StreamVideo iOS Audio] BuiltInMic not found in availableInputs (count=%lu)",
                  (unsigned long)audioSession.availableInputs.count);
        }
        return;
    }

    if (s_streamOutputRoute == kStreamOutputRouteHeadset) {
        if (![audioSession overrideOutputAudioPort:AVAudioSessionPortOverrideNone error:&error] || error) {
            NSLog(@"[StreamVideo iOS Audio] Failed to clear speaker override for headset: %@", error);
        }
        error = nil;
        AVAudioSessionPortDescription *headsetInput = StreamFindPreferredHeadsetInput(audioSession);
        if (![audioSession setPreferredInput:headsetInput error:&error] || error) {
            NSLog(@"[StreamVideo iOS Audio] Failed to set preferredInput for headset: %@", error);
        }
        return;
    }

    // Speaker (default or explicit): clear any previous BuiltInMic/headset preferredInput
    // before applying the port override so Speaker override is the final authoritative call.
    if (audioSession.preferredInput != nil) {
        if (![audioSession setPreferredInput:nil error:&error] || error) {
            NSLog(@"[StreamVideo iOS Audio] Failed to clear preferredInput for speaker: %@", error);
        }
    }

    error = nil;
    BOOL forceSpeaker = s_streamOutputRouteExplicit && s_streamOutputRoute == kStreamOutputRouteSpeaker;
    AVAudioSessionPortOverride overridePort = forceSpeaker
        ? AVAudioSessionPortOverrideSpeaker
        : AVAudioSessionPortOverrideNone;
    BOOL success = [audioSession overrideOutputAudioPort:overridePort error:&error];
    if (!success || error) {
        NSLog(@"[StreamVideo iOS Audio] Failed to apply output route %d: success=%d, error=%@",
              s_streamOutputRoute, success, error);
    }
}

static uint64_t StreamMonotonicNowNs() {
#if defined(CLOCK_UPTIME_RAW)
    return clock_gettime_nsec_np(CLOCK_UPTIME_RAW);
#else
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000000ULL + (uint64_t)ts.tv_nsec;
#endif
}

static unsigned long long StreamElapsedMs() {
    if (s_streamSessionStartMonotonicNs == 0) {
        return 0ULL;
    }
    uint64_t now = StreamMonotonicNowNs();
    return now > s_streamSessionStartMonotonicNs
        ? (unsigned long long)((now - s_streamSessionStartMonotonicNs) / 1000000ULL)
        : 0ULL;
}

static BOOL StreamEffectiveMixWithOthers(AVAudioSession *audioSession) {
    return (audioSession.categoryOptions & AVAudioSessionCategoryOptionMixWithOthers) != 0;
}

static void StreamSyncEffectiveMixingAfterApply(AVAudioSession *audioSession) {
    BOOL effectiveMix = StreamEffectiveMixWithOthers(audioSession);
    s_streamMixWithOthersEffective = effectiveMix;
    if (s_streamMixWithOthersRequested && !s_streamMixWithOthersDegraded && !effectiveMix) {
        // iOS accepted the category without error but stripped MixWithOthers on this route.
        // Mark degraded for this route so readiness checks do not restart a healthy call forever.
        s_streamMixWithOthersDegraded = YES;
        NSLog(@"[StreamVideo iOS Audio] MixWithOthers dropped by OS on current route "
              "(elapsedMs=%llu gen=%llu category=%@ mode=%@ input=%@ output=%@); "
              "marking mixing degraded until route change or new call",
              StreamElapsedMs(),
              (unsigned long long)s_streamOwnerGeneration,
              audioSession.category,
              audioSession.mode,
              audioSession.currentRoute.inputs.firstObject.portType,
              audioSession.currentRoute.outputs.firstObject.portType);
    }
}

static BOOL StreamApplyVideoChatCategory() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;

    AVAudioSessionMode mode;
    AVAudioSessionCategoryOptions baseOptions;
    if (s_streamOutputRoute == kStreamOutputRouteEarpiece) {
        // VoiceChat engages VPIO (HW AEC/NS/AGC) without VideoChat's implicit
        // DefaultToSpeaker. Keep AllowBluetooth so Bluetooth HFP headsets stay
        // listed in availableInputs, while omitting AllowBluetoothA2DP and AllowAirPlay
        // so iOS cannot split-route playback to AirPods when input is BuiltInMic.
        mode = AVAudioSessionModeVoiceChat;
        baseOptions = AVAudioSessionCategoryOptionAllowBluetooth;
    } else if (s_streamOutputRoute == kStreamOutputRouteHeadset) {
        mode = AVAudioSessionModeVoiceChat;
        baseOptions = AVAudioSessionCategoryOptionAllowBluetooth |
                      AVAudioSessionCategoryOptionAllowBluetoothA2DP |
                      AVAudioSessionCategoryOptionAllowAirPlay;
    } else {
        mode = AVAudioSessionModeVideoChat;
        baseOptions = AVAudioSessionCategoryOptionAllowBluetooth |
                      AVAudioSessionCategoryOptionAllowBluetoothA2DP |
                      AVAudioSessionCategoryOptionAllowAirPlay |
                      AVAudioSessionCategoryOptionDefaultToSpeaker;
    }

    BOOL tryMix = s_streamMixWithOthersRequested && !s_streamMixWithOthersDegraded;
    AVAudioSessionCategoryOptions options = tryMix
        ? (baseOptions | AVAudioSessionCategoryOptionMixWithOthers)
        : baseOptions;

    BOOL ok = [audioSession setCategory:AVAudioSessionCategoryPlayAndRecord
                                   mode:mode
                                options:options
                                  error:&error];
    if ((!ok || error) && tryMix) {
        NSLog(@"[StreamVideo iOS Audio] Mixed setCategory failed "
              "(elapsedMs=%llu gen=%llu route=%d mode=%@ domain=%@ code=%ld); "
              "falling back once to unmixed route options",
              StreamElapsedMs(),
              (unsigned long long)s_streamOwnerGeneration,
              s_streamOutputRoute,
              mode,
              error.domain,
              (long)error.code);
        s_streamMixWithOthersDegraded = YES;

        NSError *fallbackError = nil;
        BOOL fallbackOk = [audioSession setCategory:AVAudioSessionCategoryPlayAndRecord
                                               mode:mode
                                            options:baseOptions
                                              error:&fallbackError];
        if (!fallbackOk || fallbackError) {
            NSLog(@"[StreamVideo iOS Audio] Fallback setCategory failed "
                  "(elapsedMs=%llu gen=%llu route=%d mode=%@ domain=%@ code=%ld)",
                  StreamElapsedMs(),
                  (unsigned long long)s_streamOwnerGeneration,
                  s_streamOutputRoute,
                  mode,
                  fallbackError.domain,
                  (long)fallbackError.code);
            return NO;
        }
        return YES;
    }

    if (!ok || error) {
        NSLog(@"[StreamVideo iOS Audio] Failed to set PlayAndRecord/%@ "
              "(elapsedMs=%llu gen=%llu route=%d domain=%@ code=%ld)",
              mode,
              StreamElapsedMs(),
              (unsigned long long)s_streamOwnerGeneration,
              s_streamOutputRoute,
              error.domain,
              (long)error.code);
        return NO;
    }
    return YES;
}

static BOOL StreamIsActivationDeniedError(NSError *error) {
    if (error == nil) {
        return NO;
    }
    NSInteger code = error.code;
    return code == AVAudioSessionErrorCodeInsufficientPriority
        || code == AVAudioSessionErrorCodeCannotInterruptOthers
        || code == AVAudioSessionErrorCodeSiriIsRecording
        || code == AVAudioSessionErrorCodeMissingEntitlement;
}

static int32_t StreamActivateAudioSessionWithResult() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;
    BOOL ok = [audioSession setActive:YES error:&error];
    if (!ok || error) {
        BOOL denied = StreamIsActivationDeniedError(error);
        NSLog(@"[StreamVideo iOS Audio] Failed to activate audio session "
              "(elapsedMs=%llu gen=%llu ok=%d denied=%d domain=%@ code=%ld)",
              StreamElapsedMs(),
              (unsigned long long)s_streamOwnerGeneration,
              ok ? 1 : 0,
              denied ? 1 : 0,
              error.domain,
              (long)error.code);
        return denied ? kStreamSessionConfigureActivationDenied : kStreamSessionConfigureTransientFailure;
    }
    return kStreamSessionConfigureSucceeded;
}

// VPIO HW AEC needs ~5-10 ms IO buffers to converge. iOS may snap to a larger
// value if another component locked the session first (see Configure log line).
static const double kStreamPreferredIOBufferDuration = 0.010;
static const double kStreamPreferredSampleRate       = 48000.0;
static const double kStreamMinBuiltInSampleRate      = 44100.0;

static void StreamApplyPreferredIOParams() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;

    if (![audioSession setPreferredSampleRate:kStreamPreferredSampleRate error:&error]) {
        NSLog(@"[StreamVideo iOS Audio] setPreferredSampleRate(%.0f) failed: %@",
              kStreamPreferredSampleRate, error);
    }

    error = nil;
    if (![audioSession setPreferredIOBufferDuration:kStreamPreferredIOBufferDuration error:&error]) {
        NSLog(@"[StreamVideo iOS Audio] setPreferredIOBufferDuration(%.3f) failed: %@",
              kStreamPreferredIOBufferDuration, error);
    }
}

static void StreamRestorePreferredIOParamsIfDrifted(AVAudioSession *audioSession) {
    if (StreamIsCurrentRouteBluetoothVoice(audioSession)) {
        return;
    }
    if (audioSession.IOBufferDuration > kStreamPreferredIOBufferDuration * 2.0 ||
        audioSession.sampleRate < kStreamMinBuiltInSampleRate) {
        StreamApplyPreferredIOParams();
    }
}

// Returns kStreamSessionConfigureSucceeded iff the session ended up VPIO-compatible
// (PlayAndRecord + VideoChat/VoiceChat) and active. Distinguishes ActivationDenied
// (e.g., InsufficientPriority / SiriIsRecording) from transient failures.
static int32_t StreamReapplySessionWithResult() {
    BOOL categoryOk = StreamApplyVideoChatCategory();
    int32_t activateResult = StreamActivateAudioSessionWithResult();
    BOOL activateOk = (activateResult == kStreamSessionConfigureSucceeded);
    // Apply preferred I/O params AFTER activation; otherwise iOS evaluates them
    // against the wrong hardware route and silently drops them.
    StreamApplyPreferredIOParams();
    // setCategory clears overrideOutputAudioPort, so restore the stored route after every reapply.
    StreamApplyStoredOutputRoute();
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    BOOL playAndRecord = [audioSession.category isEqualToString:AVAudioSessionCategoryPlayAndRecord];
    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat];
    BOOL ok = categoryOk && activateOk && playAndRecord && voiceProcessing;
    if (ok) {
        s_streamConfiguredIOBufferDuration = audioSession.IOBufferDuration;
        s_streamConfiguredSampleRate = audioSession.sampleRate;
        StreamSyncEffectiveMixingAfterApply(audioSession);
    } else {
        s_streamMixWithOthersEffective = StreamEffectiveMixWithOthers(audioSession);
    }
    NSLog(@"[StreamVideo iOS Audio] ReapplySession: elapsedMs=%llu gen=%llu ok=%d "
          "categoryOk=%d activateResult=%d bg=%d reqMix=%d effMix=%d degMix=%d "
          "category=%@ mode=%@ sampleRate=%.0f IOBuffer=%.1fms input=%@ output=%@",
          StreamElapsedMs(),
          (unsigned long long)s_streamOwnerGeneration,
          ok ? 1 : 0,
          categoryOk ? 1 : 0,
          (int)activateResult,
          s_streamAppInBackground.load(std::memory_order_acquire) ? 1 : 0,
          s_streamMixWithOthersRequested ? 1 : 0,
          s_streamMixWithOthersEffective ? 1 : 0,
          s_streamMixWithOthersDegraded ? 1 : 0,
          audioSession.category,
          audioSession.mode,
          audioSession.sampleRate,
          audioSession.IOBufferDuration * 1000.0,
          audioSession.currentRoute.inputs.firstObject.portType,
          audioSession.currentRoute.outputs.firstObject.portType);
    if (ok) {
        return kStreamSessionConfigureSucceeded;
    }
    return activateResult == kStreamSessionConfigureActivationDenied
        ? kStreamSessionConfigureActivationDenied
        : kStreamSessionConfigureTransientFailure;
}

static BOOL StreamReapplySession() {
    return StreamReapplySessionWithResult() == kStreamSessionConfigureSucceeded;
}

static int32_t StreamNativeRecoveryConfigureSessionCallback(
    int32_t outputRoute, int32_t mixWithOthersRequested, void* /*userData*/) {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    if (!s_streamSessionConfigured) {
        return kStreamSessionConfigureTransientFailure;
    }
    if (outputRoute == kStreamOutputRouteSpeaker ||
        outputRoute == kStreamOutputRouteEarpiece ||
        outputRoute == kStreamOutputRouteHeadset) {
        if (s_streamOutputRoute != outputRoute) {
            s_streamOutputRoute = outputRoute;
            s_streamMixWithOthersDegraded = NO;
        }
    }
    BOOL requestedMix = (mixWithOthersRequested != 0);
    if (s_streamMixWithOthersRequested != requestedMix) {
        s_streamMixWithOthersRequested = requestedMix;
        s_streamMixWithOthersDegraded = NO;
    }
    int32_t result = StreamReapplySessionWithResult();
    if (result == kStreamSessionConfigureSucceeded) {
        s_streamAudioInterrupted = NO;
        _StreamMaximizeInputGain();
    }
    return result;
}

int _StreamIsAudioSessionReadyForWebRTC();

static int32_t StreamNativeRecoverySessionHealthCallback(void* /*userData*/) {
    return _StreamIsAudioSessionReadyForWebRTC();
}

static void StreamEnsureNativeRecoveryBridgeRegistered() {
    const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
    if (bridge.registerCallbacks != nullptr) {
        bridge.registerCallbacks(
            &StreamNativeRecoveryConfigureSessionCallback,
            &StreamNativeRecoverySessionHealthCallback,
            nullptr);
    }
}

static void StreamSnapshotAppStateOnMainThread() {
#ifndef STREAM_IOS_AUDIO_UNIT_TEST
    if ([NSThread isMainThread]) {
        UIApplicationState appState = [UIApplication sharedApplication].applicationState;
        s_streamAppInBackground.store(appState == UIApplicationStateBackground, std::memory_order_release);
    }
#endif
}

// A suspended app gets the interruption only on resume, and no end follows it.
static BOOL StreamIsAppWasSuspendedInterruption(NSDictionary *userInfo) {
    if (@available(iOS 14.5, *)) {
        NSNumber *reason = userInfo[AVAudioSessionInterruptionReasonKey];
        return reason != nil &&
               reason.unsignedIntegerValue == AVAudioSessionInterruptionReasonAppWasSuspended;
    }
#pragma clang diagnostic push
#pragma clang diagnostic ignored "-Wdeprecated-declarations"
    return [userInfo[AVAudioSessionInterruptionWasSuspendedKey] boolValue];
#pragma clang diagnostic pop
}

// Installs AVAudioSession and UIApplication observers once. Forwards events into
// the WebRTC native AudioRecoveryRegistry (safe while Unity's player loop is paused)
// and retains legacy fallback flags if the recovery bridge is absent.
static void StreamEnsureNotificationObserversInstalled() {
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        NSNotificationCenter *center = [NSNotificationCenter defaultCenter];

        [center addObserverForName:UIApplicationDidEnterBackgroundNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull /*note*/) {
            s_streamAppInBackground.store(true, std::memory_order_release);
            NSLog(@"[StreamVideo iOS Audio] UIApplicationDidEnterBackground (elapsedMs=%llu gen=%llu)",
                  StreamElapsedMs(), (unsigned long long)s_streamOwnerGeneration);
            const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
            if (bridge.notifyAppBackgrounded != nullptr) {
                bridge.notifyAppBackgrounded(1);
            }
        }];

        [center addObserverForName:UIApplicationWillEnterForegroundNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull /*note*/) {
            s_streamAppInBackground.store(false, std::memory_order_release);
            NSLog(@"[StreamVideo iOS Audio] UIApplicationWillEnterForeground (elapsedMs=%llu gen=%llu)",
                  StreamElapsedMs(), (unsigned long long)s_streamOwnerGeneration);
            const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
            if (bridge.notifyAppBackgrounded != nullptr) {
                bridge.notifyAppBackgrounded(0);
            }
        }];

        [center addObserverForName:UIApplicationDidBecomeActiveNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull /*note*/) {
            s_streamAppInBackground.store(false, std::memory_order_release);
            const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
            if (bridge.notifyAppBackgrounded != nullptr) {
                bridge.notifyAppBackgrounded(0);
            }
        }];

        [center addObserverForName:AVAudioSessionInterruptionNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull note) {
            NSNumber *typeValue = note.userInfo[AVAudioSessionInterruptionTypeKey];
            if (typeValue == nil) return;
            AVAudioSessionInterruptionType type = (AVAudioSessionInterruptionType)typeValue.unsignedIntegerValue;

            BOOL suspended = type == AVAudioSessionInterruptionTypeBegan &&
                             StreamIsAppWasSuspendedInterruption(note.userInfo);
            BOOL shouldResume = NO;
            if (type == AVAudioSessionInterruptionTypeEnded) {
                NSNumber *optValue = note.userInfo[AVAudioSessionInterruptionOptionKey];
                if (optValue != nil) {
                    shouldResume = (optValue.unsignedIntegerValue & AVAudioSessionInterruptionOptionShouldResume) != 0;
                }
            }
            BOOL inBg = s_streamAppInBackground.load(std::memory_order_acquire);
            const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
            BOOL hasNativeRecovery = (bridge.notifyInterruptionBegan != nullptr &&
                                      bridge.notifyInterruptionEnded != nullptr);

            BOOL configured = NO;
            {
                std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
                configured = s_streamSessionConfigured;
                NSLog(@"[StreamVideo iOS Audio] Interruption %@%@ (elapsedMs=%llu gen=%llu bg=%d "
                      "shouldResume=%d sessionConfigured=%d nativeBridge=%d)",
                      type == AVAudioSessionInterruptionTypeEnded ? @"ended" : @"began",
                      suspended ? @" while suspended" : @"",
                      StreamElapsedMs(),
                      (unsigned long long)s_streamOwnerGeneration,
                      inBg ? 1 : 0,
                      shouldResume ? 1 : 0,
                      configured ? 1 : 0,
                      hasNativeRecovery ? 1 : 0);

                if (!configured) {
                    return;
                }

                if (type == AVAudioSessionInterruptionTypeBegan && !suspended) {
                    s_streamAudioInterrupted = YES;
                    s_streamAudioDeviceRestartRequested = NO;
                } else if (type == AVAudioSessionInterruptionTypeEnded) {
                    if (shouldResume || !inBg) {
                        s_streamAudioInterrupted = NO;
                    }
                    if (!hasNativeRecovery) {
                        BOOL ok = StreamReapplySession();
                        if (!ok) {
                            NSLog(@"[StreamVideo iOS Audio] Failed to reapply session after interruption");
                        }
                        s_streamAudioDeviceRestartRequested = YES;
                    }
                } else if (suspended) {
                    if (!hasNativeRecovery) {
                        s_streamAudioInterrupted = NO;
                        BOOL ok = StreamReapplySession();
                        if (!ok) {
                            NSLog(@"[StreamVideo iOS Audio] Failed to reapply session after suspended interruption");
                        }
                        s_streamAudioDeviceRestartRequested = YES;
                    }
                }
            }

            if (hasNativeRecovery) {
                if (type == AVAudioSessionInterruptionTypeBegan) {
                    bridge.notifyInterruptionBegan(suspended ? 1 : 0);
                } else if (type == AVAudioSessionInterruptionTypeEnded) {
                    bridge.notifyInterruptionEnded(shouldResume ? 1 : 0);
                }
            }
        }];

        [center addObserverForName:AVAudioSessionMediaServicesWereResetNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull /*note*/) {
            const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
            BOOL hasNativeRecovery = (bridge.notifyMediaServicesReset != nullptr);
            BOOL configured = NO;
            {
                std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
                configured = s_streamSessionConfigured;
                NSLog(@"[StreamVideo iOS Audio] mediaServicesWereReset (elapsedMs=%llu gen=%llu "
                      "sessionConfigured=%d nativeBridge=%d)",
                      StreamElapsedMs(),
                      (unsigned long long)s_streamOwnerGeneration,
                      configured ? 1 : 0,
                      hasNativeRecovery ? 1 : 0);
                if (!configured) {
                    return;
                }
                if (!hasNativeRecovery) {
                    s_streamAudioInterrupted = NO;
                    BOOL ok = StreamReapplySession();
                    if (!ok) {
                        NSLog(@"[StreamVideo iOS Audio] Failed to reapply session after media services reset");
                    }
                    s_streamAudioDeviceRestartRequested = YES;
                }
            }
            if (hasNativeRecovery) {
                bridge.notifyMediaServicesReset();
            }
        }];

        [center addObserverForName:AVAudioSessionRouteChangeNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull note) {
            NSNumber *reasonValue = note.userInfo[AVAudioSessionRouteChangeReasonKey];
            if (reasonValue == nil) {
                return;
            }
            AVAudioSessionRouteChangeReason reason =
                (AVAudioSessionRouteChangeReason)reasonValue.unsignedIntegerValue;

            // Ignore CategoryChange and other non-hardware transitions: our own setCategory calls
            // emit transient CategoryChange notifications before override/preferredInput settles.
            BOOL isHardwareOrOverride =
                reason == AVAudioSessionRouteChangeReasonNewDeviceAvailable ||
                reason == AVAudioSessionRouteChangeReasonOldDeviceUnavailable ||
                reason == AVAudioSessionRouteChangeReasonOverride ||
                reason == AVAudioSessionRouteChangeReasonWakeFromSleep;
            if (!isHardwareOrOverride) {
                return;
            }

            int notifiedRoute = -1;
            {
                std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
                if (!s_streamSessionConfigured) {
                    return;
                }

                int liveRoute = StreamDetectCurrentOutputRoute();
                AVAudioSession *audioSession = [AVAudioSession sharedInstance];
                NSLog(@"[StreamVideo iOS Audio] RouteChange reason=%lu stored=%d explicit=%d live=%d input=%@ output=%@",
                      (unsigned long)reason,
                      s_streamOutputRoute,
                      s_streamOutputRouteExplicit,
                      liveRoute,
                      audioSession.currentRoute.inputs.firstObject.portType,
                      audioSession.currentRoute.outputs.firstObject.portType);

                if (reason == AVAudioSessionRouteChangeReasonOldDeviceUnavailable &&
                    s_streamOutputRoute == kStreamOutputRouteHeadset &&
                    !StreamIsHeadsetAttached()) {
                    s_streamOutputRoute = kStreamOutputRouteSpeaker;
                    s_streamOutputRouteExplicit = NO;
                    // Genuine route transition: retry preferred mixing policy on the new route.
                    s_streamMixWithOthersDegraded = NO;
                    if (StreamApplyVideoChatCategory()) {
                        StreamApplyStoredOutputRoute();
                        StreamRestorePreferredIOParamsIfDrifted(audioSession);
                        StreamSyncEffectiveMixingAfterApply(audioSession);
                    } else {
                        StreamApplyStoredOutputRoute();
                    }
                    StreamRecordObservedOutputRoute(kStreamOutputRouteSpeaker);
                    notifiedRoute = kStreamOutputRouteSpeaker;
                } else {
                    if (liveRoute >= 0 && liveRoute != s_streamOutputRoute) {
                        s_streamOutputRoute = liveRoute;
                        s_streamOutputRouteExplicit = NO;
                        StreamRecordObservedOutputRoute(liveRoute);
                    }

                    if (s_streamMixWithOthersRequested && s_streamMixWithOthersDegraded) {
                        // Retry preferred mixing policy on a genuine hardware/override route change.
                        s_streamMixWithOthersDegraded = NO;
                        if (StreamApplyVideoChatCategory()) {
                            StreamApplyStoredOutputRoute();
                            StreamRestorePreferredIOParamsIfDrifted(audioSession);
                            StreamSyncEffectiveMixingAfterApply(audioSession);
                        }
                    }
                    notifiedRoute = s_streamOutputRoute;
                }
            }

            if (notifiedRoute >= 0) {
                const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
                if (bridge.notifyRouteChanged != nullptr) {
                    bridge.notifyRouteChanged(1, notifiedRoute);
                }
            }
        }];
    });
}

// Returns 1 on success (PlayAndRecord + VideoChat/VoiceChat, active), 0 on failure.
int _StreamConfigureAudioSessionForWebRTC() {
    StreamEnsureNotificationObserversInstalled();
    StreamSnapshotAppStateOnMainThread();
    StreamEnsureNativeRecoveryBridgeRegistered();

    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];

    if (!s_streamSessionConfigured) {
        s_streamOwnerGeneration++;
        s_streamSessionStartMonotonicNs = StreamMonotonicNowNs();
    }

    // Mark intent BEFORE applying so observers triggered by a concurrent system
    // event reapply rather than skip.
    s_streamSessionConfigured = YES;
    s_streamAudioInterrupted = NO;

    BOOL ok = StreamReapplySession();

    int liveRoute = StreamDetectCurrentOutputRoute();
    if (!s_streamOutputRouteExplicit && liveRoute >= 0 && liveRoute != s_streamOutputRoute) {
        s_streamOutputRoute = liveRoute;
        StreamRecordObservedOutputRoute(liveRoute);
    }

    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat];

    double ioBufferMs = audioSession.IOBufferDuration * 1000.0;
    double preferredIoBufferMs = kStreamPreferredIOBufferDuration * 1000.0;
    BOOL ioBufferOk = ioBufferMs <= preferredIoBufferMs * 2.0;

    NSLog(@"[StreamVideo iOS Audio] Configured: elapsedMs=%llu gen=%llu ok=%d "
          "reqMix=%d effMix=%d degMix=%d category=%@ mode=%@ sampleRate=%.0f "
          "IOBuffer=%.1fms (preferred %.1fms) input=%@ output=%@ %@",
          StreamElapsedMs(),
          (unsigned long long)s_streamOwnerGeneration,
          ok ? 1 : 0,
          s_streamMixWithOthersRequested ? 1 : 0,
          s_streamMixWithOthersEffective ? 1 : 0,
          s_streamMixWithOthersDegraded ? 1 : 0,
          audioSession.category, audioSession.mode,
          audioSession.sampleRate,
          ioBufferMs, preferredIoBufferMs,
          audioSession.currentRoute.inputs.firstObject.portType,
          audioSession.currentRoute.outputs.firstObject.portType,
          ioBufferOk ? @"OK" : @"TOO LARGE - VPIO AEC will be ineffective");

    if (!voiceProcessing) {
        NSLog(@"[StreamVideo iOS Audio] WARNING: hardware noise cancellation is NOT active. "
              "AVAudioSession.mode must be VideoChat or VoiceChat. Current mode=%@", audioSession.mode);
    }

    if (!ioBufferOk) {
        // Most common cause on Unity: the engine locked the session with a 2048-frame
        // buffer before the call started; iOS won't shrink it for our secondary client.
        NSLog(@"[StreamVideo iOS Audio] WARNING: IOBufferDuration is %.1f ms, exceeds the %.1f ms "
              "preferred for VPIO AEC. Hardware echo cancellation will likely be ineffective. "
              "Try Unity Project Settings -> Audio -> DSP Buffer Size = 'Best Latency' or 'Good Latency'.",
              ioBufferMs, preferredIoBufferMs);
    }

    _StreamMaximizeInputGain();

    return ok ? 1 : 0;
}

// Tear down the session so other apps can resume audio. Safe to call when no
// session was configured.
void _StreamDeconfigureAudioSession() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;

    // Clear intent first so observers don't reapply during teardown.
    s_streamSessionConfigured = NO;
    s_streamOwnerGeneration++;
    s_streamSessionStartMonotonicNs = 0;
    s_streamMixWithOthersRequested = NO;
    s_streamMixWithOthersDegraded = NO;
    s_streamMixWithOthersEffective = NO;
    s_streamAudioDeviceRestartRequested = NO;
    s_streamAudioInterrupted = NO;
    s_streamConfiguredIOBufferDuration = 0.0;
    s_streamConfiguredSampleRate = 0.0;
    s_streamObservedOutputRoute = -1;
    s_streamActiveOutputRouteChanged = NO;
    if (!s_streamOutputRouteExplicit) {
        s_streamOutputRoute = kStreamOutputRouteSpeaker;
    }

    BOOL ok = [audioSession setActive:NO
                          withOptions:AVAudioSessionSetActiveOptionNotifyOthersOnDeactivation
                                error:&error];
    if (!ok || error) {
        NSLog(@"[StreamVideo iOS Audio] Failed to deactivate audio session: %@", error);
    }
}

// Returns 1 once after an interruption or media services reset during a call.
int _StreamConsumeAudioDeviceRestartRequest() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    BOOL requested = s_streamAudioDeviceRestartRequested;
    s_streamAudioDeviceRestartRequested = NO;
    return requested ? 1 : 0;
}

// Returns 1 once if an audio interruption began while a call was configured and has
// not yet been cleared by interruption-ended, reconfigure, or deconfigure.
// Consume ONLY on OnApplicationPause(false), never during foreground Update(), so
// active foreground interruptions (Siri, incoming phone call banner) are not preempted.
int _StreamConsumeAudioInterruptionPending() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    BOOL interrupted = s_streamAudioInterrupted;
    s_streamAudioInterrupted = NO;
    return interrupted ? 1 : 0;
}

void _StreamSetOutputRoute(int route) {
    if (route != kStreamOutputRouteSpeaker &&
        route != kStreamOutputRouteEarpiece &&
        route != kStreamOutputRouteHeadset) {
        NSLog(@"[StreamVideo iOS Audio] Ignoring unknown output route %d", route);
        return;
    }

    {
        std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
        s_streamOutputRoute = route;
        s_streamOutputRouteExplicit = YES;
        s_streamActiveOutputRouteChanged = NO;
        s_streamObservedOutputRoute = -1;
        // Genuine route selection retries preferred mixing policy on the new route.
        s_streamMixWithOthersDegraded = NO;
        if (s_streamSessionConfigured) {
            // Category options/mode depend on the stored route, and setCategory clears the port override.
            BOOL categoryOk = StreamApplyVideoChatCategory();
            StreamApplyStoredOutputRoute();
            AVAudioSession *audioSession = [AVAudioSession sharedInstance];
            StreamRestorePreferredIOParamsIfDrifted(audioSession);
            if (categoryOk) {
                StreamSyncEffectiveMixingAfterApply(audioSession);
            } else {
                s_streamMixWithOthersEffective = StreamEffectiveMixWithOthers(audioSession);
            }
            NSLog(@"[StreamVideo iOS Audio] SetOutputRoute(%d): elapsedMs=%llu gen=%llu "
                  "reqMix=%d effMix=%d degMix=%d mode=%@ sampleRate=%.0f IOBuffer=%.1fms "
                  "input=%@ output=%@ preferredInput=%@",
                  route,
                  StreamElapsedMs(),
                  (unsigned long long)s_streamOwnerGeneration,
                  s_streamMixWithOthersRequested ? 1 : 0,
                  s_streamMixWithOthersEffective ? 1 : 0,
                  s_streamMixWithOthersDegraded ? 1 : 0,
                  audioSession.mode,
                  audioSession.sampleRate,
                  audioSession.IOBufferDuration * 1000.0,
                  audioSession.currentRoute.inputs.firstObject.portType,
                  audioSession.currentRoute.outputs.firstObject.portType,
                  audioSession.preferredInput.portType);
        }
    }

    const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
    if (bridge.notifyRouteChanged != nullptr) {
        bridge.notifyRouteChanged(1, route);
    }
}

int _StreamGetOutputRoute() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    return s_streamOutputRoute;
}

int _StreamConsumeActiveOutputRouteChange() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    if (!s_streamActiveOutputRouteChanged) {
        return -1;
    }
    s_streamActiveOutputRouteChanged = NO;
    int route = s_streamObservedOutputRoute;
    s_streamObservedOutputRoute = -1;
    return route;
}

int _StreamIsHeadsetAttached() {
    return StreamIsHeadsetAttached() ? 1 : 0;
}

int _StreamSupportsEarpiece() {
    return StreamSupportsEarpiece() ? 1 : 0;
}

void _StreamResetOutputRoute() {
    {
        std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
        s_streamOutputRoute = kStreamOutputRouteSpeaker;
        s_streamOutputRouteExplicit = NO;
        s_streamObservedOutputRoute = -1;
        s_streamActiveOutputRouteChanged = NO;
        s_streamMixWithOthersDegraded = NO;
        if (s_streamSessionConfigured) {
            BOOL categoryOk = StreamApplyVideoChatCategory();
            StreamApplyStoredOutputRoute();
            AVAudioSession *audioSession = [AVAudioSession sharedInstance];
            StreamRestorePreferredIOParamsIfDrifted(audioSession);
            if (categoryOk) {
                StreamSyncEffectiveMixingAfterApply(audioSession);
            } else {
                s_streamMixWithOthersEffective = StreamEffectiveMixWithOthers(audioSession);
            }
        }
    }

    const StreamWebRTCRecoveryBridge& bridge = StreamGetRecoveryBridge();
    if (bridge.notifyRouteChanged != nullptr) {
        bridge.notifyRouteChanged(1, kStreamOutputRouteSpeaker);
    }
}

void _StreamSetMixWithOthers(int enabled) {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    s_streamMixWithOthersRequested = (enabled != 0);
    s_streamMixWithOthersDegraded = NO;
    s_streamMixWithOthersEffective = NO;
    if (!s_streamSessionConfigured) {
        s_streamOwnerGeneration++;
    }
}

int _StreamIsMixWithOthersEffective() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    return s_streamMixWithOthersEffective ? 1 : 0;
}

int _StreamIsMixWithOthersDegraded() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    return s_streamMixWithOthersDegraded ? 1 : 0;
}

void _StreamEnsureNativeRecoveryBridgeReady() {
    StreamEnsureNotificationObserversInstalled();
    StreamSnapshotAppStateOnMainThread();
    StreamEnsureNativeRecoveryBridgeRegistered();
}

int _StreamIsAppInBackground() {
    return s_streamAppInBackground.load(std::memory_order_acquire) ? 1 : 0;
}

// Returns 1 if the session is configured for VoiceProcessingIO
// (PlayAndRecord + VideoChat/VoiceChat), 0 otherwise. Configuration only;
// does not verify IOBufferDuration is small enough for AEC to converge.
int _StreamIsHardwareNoiseCancellationActive() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat];
    BOOL playAndRecord = [audioSession.category isEqualToString:AVAudioSessionCategoryPlayAndRecord];
    return (voiceProcessing && playAndRecord) ? 1 : 0;
}

// Returns 1 if AVAudioSession is currently healthy for VoiceProcessingIO WebRTC calls:
// PlayAndRecord + VideoChat/VoiceChat, requested MixWithOthers intact (unless degraded by
// an OS fallback for the current route), plus no regression of IOBufferDuration (> 20 ms)
// or sampleRate (< 44.1 kHz) relative to what Configure achieved on non-Bluetooth-voice
// routes (catching Unity FMOD's AmbientSound / 24 kHz / 43 ms clobber on foreground
// resume without false-positiving on Bluetooth HFP headsets or projects where Unity
// permanently locked a >20 ms DSP buffer).
int _StreamIsAudioSessionReadyForWebRTC() {
    std::lock_guard<std::recursive_mutex> lock(s_streamSessionMutex);
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    BOOL playAndRecord = [audioSession.category isEqualToString:AVAudioSessionCategoryPlayAndRecord];
    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat];
    BOOL isBluetoothVoice = StreamIsCurrentRouteBluetoothVoice(audioSession);
    double maxPreferredIOBuffer = kStreamPreferredIOBufferDuration * 2.0;
    BOOL ioBufferRegressed = !isBluetoothVoice &&
                             s_streamConfiguredIOBufferDuration > 0.0 &&
                             s_streamConfiguredIOBufferDuration <= maxPreferredIOBuffer &&
                             audioSession.IOBufferDuration > maxPreferredIOBuffer;
    BOOL sampleRateRegressed = !isBluetoothVoice &&
                               s_streamConfiguredSampleRate >= kStreamMinBuiltInSampleRate &&
                               audioSession.sampleRate < kStreamMinBuiltInSampleRate;
    BOOL effectiveMix = StreamEffectiveMixWithOthers(audioSession);
    BOOL mixingLost = s_streamMixWithOthersRequested && !s_streamMixWithOthersDegraded && !effectiveMix;

    BOOL ready = playAndRecord && voiceProcessing && !ioBufferRegressed && !sampleRateRegressed && !mixingLost;
    if (!ready) {
        NSLog(@"[StreamVideo iOS Audio] Session not ready for WebRTC: elapsedMs=%llu gen=%llu "
              "category=%@ mode=%@ reqMix=%d effMix=%d degMix=%d mixingLost=%d "
              "sampleRate=%.0f (configured=%.0f) IOBuffer=%.1fms (configured=%.1fms) "
              "btVoice=%@ input=%@ output=%@",
              StreamElapsedMs(),
              (unsigned long long)s_streamOwnerGeneration,
              audioSession.category,
              audioSession.mode,
              s_streamMixWithOthersRequested ? 1 : 0,
              effectiveMix ? 1 : 0,
              s_streamMixWithOthersDegraded ? 1 : 0,
              mixingLost ? 1 : 0,
              audioSession.sampleRate,
              s_streamConfiguredSampleRate,
              audioSession.IOBufferDuration * 1000.0,
              s_streamConfiguredIOBufferDuration * 1000.0,
              isBluetoothVoice ? @"YES" : @"NO",
              audioSession.currentRoute.inputs.firstObject.portType,
              audioSession.currentRoute.outputs.firstObject.portType);
    }
    return ready ? 1 : 0;
}

const char* _StreamGetAudioSessionInfo() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    AVAudioSessionRouteDescription *route = audioSession.currentRoute;
    AVAudioSessionCategoryOptions options = audioSession.categoryOptions;

    NSMutableString *info = [NSMutableString string];
    [info appendString:@"=== iOS Audio Session ===\n"];
    [info appendFormat:@"Category: %@\n", audioSession.category];
    [info appendFormat:@"Mode: %@\n", audioSession.mode];

    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat];
    [info appendFormat:@"Hardware AEC/NS/AGC (VoiceProcessingIO): %@\n", voiceProcessing ? @"ENABLED" : @"DISABLED"];

    [info appendString:@"Options:"];
    if (options & AVAudioSessionCategoryOptionMixWithOthers) [info appendString:@" MixWithOthers"];
    if (options & AVAudioSessionCategoryOptionDuckOthers) [info appendString:@" DuckOthers"];
    if (options & AVAudioSessionCategoryOptionAllowBluetooth) [info appendString:@" AllowBluetooth"];
    if (options & AVAudioSessionCategoryOptionDefaultToSpeaker) [info appendString:@" DefaultToSpeaker"];
    if (options & AVAudioSessionCategoryOptionAllowBluetoothA2DP) [info appendString:@" AllowBluetoothA2DP"];
    if (options & AVAudioSessionCategoryOptionAllowAirPlay) [info appendString:@" AllowAirPlay"];
    if (options == 0) [info appendString:@" (None)"];
    [info appendString:@"\n"];

    for (AVAudioSessionPortDescription *output in route.outputs) {
        [info appendFormat:@"Output: %@ (%@)\n", output.portName, output.portType];
    }
    for (AVAudioSessionPortDescription *input in route.inputs) {
        [info appendFormat:@"Input: %@ (%@)\n", input.portName, input.portType];
    }

    [info appendFormat:@"Volume: %.0f%%\n", audioSession.outputVolume * 100.0];
    if (audioSession.isInputGainSettable) {
        [info appendFormat:@"Input Gain: %.0f%% (settable)\n", audioSession.inputGain * 100.0];
    } else {
        [info appendFormat:@"Input Gain: %.0f%% (not settable)\n", audioSession.inputGain * 100.0];
    }
    [info appendFormat:@"Sample Rate: %.0f Hz\n", audioSession.sampleRate];
    [info appendFormat:@"IO Buffer: %.1f ms\n", audioSession.IOBufferDuration * 1000.0];
    [info appendFormat:@"Input Latency: %.1f ms\n", audioSession.inputLatency * 1000.0];
    [info appendFormat:@"Output Latency: %.1f ms\n", audioSession.outputLatency * 1000.0];

    return strdup([info UTF8String]);
}

}
