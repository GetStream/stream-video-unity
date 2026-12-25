#import <AVFoundation/AVFoundation.h>
#import <stdlib.h>
#import <string.h>
#import <sys/sysctl.h>

// Single source of truth for AVAudioSession. The native WebRTC plugin (miniaudio)
// is told not to touch the session. Configures PlayAndRecord + VideoChat (-> VPIO
// HW AEC/NS/AGC, loudspeaker default) on call start; deactivates on call end.
// Also installs (once) observers for interruption-ended and media-services-reset
// to reapply the session while a call is still in progress.

static BOOL s_streamSessionConfigured = NO;

// miniaudio stops the shared duplex audio unit when an interruption begins and does
// not start it again. Set on the main queue, consumed by C# on the main thread.
static BOOL s_streamAudioDeviceRestartRequested = NO;

// Matches StreamVideo.Core.DeviceManagers.AudioOutputRoute.
static const int kStreamOutputRouteSpeaker = 0;
static const int kStreamOutputRouteEarpiece = 1;
static const int kStreamOutputRouteHeadset = 2;
static int s_streamOutputRoute = kStreamOutputRouteSpeaker;
// Default Speaker keeps DefaultToSpeaker and does not override a headset.
// SelectOutputRoute(Speaker) sets this so the loudspeaker can be forced.
static BOOL s_streamOutputRouteExplicit = NO;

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

static void StreamApplyStoredOutputRoute() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;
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

static BOOL StreamApplyVideoChatCategory() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;

    AVAudioSessionCategoryOptions options =
        AVAudioSessionCategoryOptionAllowBluetooth |
        AVAudioSessionCategoryOptionAllowBluetoothA2DP |
        AVAudioSessionCategoryOptionAllowAirPlay;
    if (s_streamOutputRoute == kStreamOutputRouteSpeaker) {
        options |= AVAudioSessionCategoryOptionDefaultToSpeaker;
    }

    BOOL ok = [audioSession setCategory:AVAudioSessionCategoryPlayAndRecord
                                   mode:AVAudioSessionModeVideoChat
                                options:options
                                  error:&error];
    if (!ok || error) {
        NSLog(@"[StreamVideo iOS Audio] Failed to set PlayAndRecord/VideoChat: %@", error);
        return NO;
    }
    return YES;
}

static BOOL StreamActivateAudioSession() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;
    BOOL ok = [audioSession setActive:YES error:&error];
    if (!ok) {
        NSLog(@"[StreamVideo iOS Audio] Failed to activate audio session: %@", error);
    }
    return ok;
}

// VPIO HW AEC needs ~5-10 ms IO buffers to converge. iOS may snap to a larger
// value if another component locked the session first (see Configure log line).
static const double kStreamPreferredIOBufferDuration = 0.010;
static const double kStreamPreferredSampleRate       = 48000.0;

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

// Returns YES iff the session ended up VPIO-compatible (PlayAndRecord + VideoChat/VoiceChat).
static BOOL StreamReapplySession() {
    BOOL categoryOk = StreamApplyVideoChatCategory();
    BOOL activateOk = StreamActivateAudioSession();
    // Apply preferred I/O params AFTER activation; otherwise iOS evaluates them
    // against the wrong hardware route and silently drops them.
    StreamApplyPreferredIOParams();
    // setCategory clears overrideOutputAudioPort, so restore the stored route after every reapply.
    StreamApplyStoredOutputRoute();
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    BOOL playAndRecord = [audioSession.category isEqualToString:AVAudioSessionCategoryPlayAndRecord];
    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat];
    return categoryOk && activateOk && playAndRecord && voiceProcessing;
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

// Reapplying the session alone cannot restart the duplex unit. Request a device
// restart on the Unity thread after the notification observers finish.
static void StreamEnsureNotificationObserversInstalled() {
    static dispatch_once_t onceToken;
    dispatch_once(&onceToken, ^{
        NSNotificationCenter *center = [NSNotificationCenter defaultCenter];

        [center addObserverForName:AVAudioSessionInterruptionNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull note) {
            NSNumber *typeValue = note.userInfo[AVAudioSessionInterruptionTypeKey];
            if (typeValue == nil) return;
            AVAudioSessionInterruptionType type = (AVAudioSessionInterruptionType)typeValue.unsignedIntegerValue;

            BOOL suspended = type == AVAudioSessionInterruptionTypeBegan &&
                             StreamIsAppWasSuspendedInterruption(note.userInfo);
            NSLog(@"[StreamVideo iOS Audio] Interruption %@%@ (sessionConfigured=%@)",
                  type == AVAudioSessionInterruptionTypeEnded ? @"ended" : @"began",
                  suspended ? @" while suspended" : @"",
                  s_streamSessionConfigured ? @"YES" : @"NO");

            if ((type == AVAudioSessionInterruptionTypeEnded || suspended) && s_streamSessionConfigured) {
                BOOL ok = StreamReapplySession();
                if (!ok) {
                    NSLog(@"[StreamVideo iOS Audio] Failed to reapply session after interruption");
                }
                s_streamAudioDeviceRestartRequested = YES;
            }
        }];

        [center addObserverForName:AVAudioSessionMediaServicesWereResetNotification
                            object:nil
                             queue:[NSOperationQueue mainQueue]
                        usingBlock:^(NSNotification * _Nonnull note) {
            NSLog(@"[StreamVideo iOS Audio] mediaServicesWereReset (sessionConfigured=%@)",
                  s_streamSessionConfigured ? @"YES" : @"NO");
            if (s_streamSessionConfigured) {
                BOOL ok = StreamReapplySession();
                if (!ok) {
                    NSLog(@"[StreamVideo iOS Audio] Failed to reapply session after media services reset");
                }
                s_streamAudioDeviceRestartRequested = YES;
            }
        }];
    });
}

// Returns 1 on success (PlayAndRecord + VideoChat/VoiceChat, active), 0 on failure.
int _StreamConfigureAudioSessionForWebRTC() {
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];

    StreamEnsureNotificationObserversInstalled();

    // Mark intent BEFORE applying so observers triggered by a concurrent system
    // event reapply rather than skip.
    s_streamSessionConfigured = YES;

    BOOL ok = StreamReapplySession();

    BOOL voiceProcessing = [audioSession.mode isEqualToString:AVAudioSessionModeVideoChat] ||
                           [audioSession.mode isEqualToString:AVAudioSessionModeVoiceChat];

    double ioBufferMs = audioSession.IOBufferDuration * 1000.0;
    double preferredIoBufferMs = kStreamPreferredIOBufferDuration * 1000.0;
    BOOL ioBufferOk = ioBufferMs <= preferredIoBufferMs * 2.0;

    NSLog(@"[StreamVideo iOS Audio] Configured: category=%@ mode=%@ sampleRate=%.0f IOBuffer=%.1fms (preferred %.1fms) %@",
          audioSession.category, audioSession.mode,
          audioSession.sampleRate,
          ioBufferMs, preferredIoBufferMs,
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
    AVAudioSession *audioSession = [AVAudioSession sharedInstance];
    NSError *error = nil;

    // Clear intent first so observers don't reapply during teardown.
    s_streamSessionConfigured = NO;
    s_streamAudioDeviceRestartRequested = NO;

    BOOL ok = [audioSession setActive:NO
                          withOptions:AVAudioSessionSetActiveOptionNotifyOthersOnDeactivation
                                error:&error];
    if (!ok || error) {
        NSLog(@"[StreamVideo iOS Audio] Failed to deactivate audio session: %@", error);
    }
}

// Returns 1 once after an interruption or media services reset during a call.
int _StreamConsumeAudioDeviceRestartRequest() {
    BOOL requested = s_streamAudioDeviceRestartRequested;
    s_streamAudioDeviceRestartRequested = NO;
    return requested ? 1 : 0;
}

void _StreamSetOutputRoute(int route) {
    if (route != kStreamOutputRouteSpeaker &&
        route != kStreamOutputRouteEarpiece &&
        route != kStreamOutputRouteHeadset) {
        NSLog(@"[StreamVideo iOS Audio] Ignoring unknown output route %d", route);
        return;
    }

    s_streamOutputRoute = route;
    s_streamOutputRouteExplicit = YES;
    if (s_streamSessionConfigured) {
        // Category options depend on the stored route, and setCategory clears the port override.
        StreamApplyVideoChatCategory();
        StreamApplyStoredOutputRoute();
    }
}

int _StreamGetOutputRoute() {
    return s_streamOutputRoute;
}

int _StreamIsHeadsetAttached() {
    return StreamIsHeadsetAttached() ? 1 : 0;
}

int _StreamSupportsEarpiece() {
    return StreamSupportsEarpiece() ? 1 : 0;
}

void _StreamResetOutputRoute() {
    s_streamOutputRoute = kStreamOutputRouteSpeaker;
    s_streamOutputRouteExplicit = NO;
    if (s_streamSessionConfigured) {
        StreamApplyVideoChatCategory();
        StreamApplyStoredOutputRoute();
    }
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
