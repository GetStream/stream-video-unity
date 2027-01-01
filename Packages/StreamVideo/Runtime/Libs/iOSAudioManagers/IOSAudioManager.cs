using System;
using System.Runtime.InteropServices;

namespace StreamVideo.Libs.iOSAudioManagers
{
    /// <summary>
    /// Manages iOS AVAudioSession configuration for WebRTC calls.
    /// Sets <c>category = PlayAndRecord</c> and <c>mode = VideoChat</c> with options
    /// <c>AllowBluetooth | AllowBluetoothA2DP | AllowAirPlay</c>, plus
    /// <c>DefaultToSpeaker</c> when the stored output route is Speaker.
    /// That engages the <b>VoiceProcessingIO</b> audio unit (hardware AEC, NS, AGC).
    ///
    /// <para>
    /// All members except <see cref="IsSupported"/> are <b>iOS-only</b> and throw
    /// <see cref="PlatformNotSupportedException"/> on every other build target.
    /// Use <see cref="IsSupported"/> to gate calls without <c>#if</c> directives.
    /// </para>
    /// </summary>
    internal static class IOSAudioManager
    {
#if UNITY_IOS && !UNITY_EDITOR
        [DllImport("__Internal")]
        private static extern void _StreamForceOutputToSpeaker();

        [DllImport("__Internal")]
        private static extern void _StreamClearOutputOverride();

        [DllImport("__Internal")]
        private static extern void _StreamMaximizeInputGain();

        [DllImport("__Internal")]
        private static extern int _StreamConfigureAudioSessionForWebRTC();

        [DllImport("__Internal")]
        private static extern void _StreamDeconfigureAudioSession();

        [DllImport("__Internal")]
        private static extern int _StreamIsHardwareNoiseCancellationActive();

        [DllImport("__Internal")]
        private static extern IntPtr _StreamGetAudioSessionInfo();

        [DllImport("__Internal")]
        private static extern int _StreamConsumeAudioDeviceRestartRequest();

        [DllImport("__Internal")]
        private static extern int _StreamConsumeAudioInterruptionPending();

        [DllImport("__Internal")]
        private static extern int _StreamIsAudioSessionReadyForWebRTC();

        [DllImport("__Internal")]
        private static extern void _StreamSetOutputRoute(int route);

        [DllImport("__Internal")]
        private static extern int _StreamGetOutputRoute();

        [DllImport("__Internal")]
        private static extern int _StreamConsumeActiveOutputRouteChange();

        [DllImport("__Internal")]
        private static extern int _StreamIsHeadsetAttached();

        [DllImport("__Internal")]
        private static extern int _StreamSupportsEarpiece();

        [DllImport("__Internal")]
        private static extern void _StreamResetOutputRoute();

        [DllImport("__Internal")]
        private static extern void _StreamSetPreferVoiceChatMode(int preferVoiceChat);

        [DllImport("__Internal")]
        private static extern int _StreamGetPreferVoiceChatMode();

        [DllImport("__Internal")]
        private static extern int _StreamSetInputGain(float gain);

        [DllImport("__Internal")]
        private static extern float _StreamGetInputGain();

        [DllImport("__Internal")]
        private static extern int _StreamIsInputGainSettable();

        [DllImport("__Internal")]
        private static extern int _StreamGetActiveMicrophoneMode();

        [DllImport("__Internal")]
        private static extern void _StreamShowMicrophoneModePicker();
#endif

        /// <summary>
        /// <c>true</c> on iOS device builds (the underlying native plugin is reachable);
        /// <c>false</c> elsewhere. When <c>false</c>, every other member throws.
        /// </summary>
        public static bool IsSupported
        {
            get
            {
#if UNITY_IOS && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Configure AVAudioSession for a WebRTC call (PlayAndRecord + VideoChat,
        /// with interruption / media-services-reset observers). Idempotent. Must be
        /// called before the native audio engine opens the VoiceProcessingIO audio
        /// unit; the SDK handles this automatically at the relevant call sites.
        /// </summary>
        /// <returns>
        /// <c>true</c> when the session ended up VPIO-compatible and was activated;
        /// <c>false</c> otherwise (details under <c>[StreamVideo iOS Audio]</c> in the
        /// device log).
        /// </returns>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static bool ConfigureForWebRTC()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamConfigureAudioSessionForWebRTC() == 1;
#else
            throw NotSupported(nameof(ConfigureForWebRTC));
#endif
        }

        /// <summary>
        /// Deactivate the AVAudioSession set up by <see cref="ConfigureForWebRTC"/> and
        /// notify other apps so background music / navigation can resume.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static void DeconfigureAudioSession()
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamDeconfigureAudioSession();
#else
            throw NotSupported(nameof(DeconfigureAudioSession));
#endif
        }

        /// <summary>
        /// Hard-override the output to the built-in loudspeaker even if a wired or
        /// Bluetooth headset is connected. Use sparingly: this overrides the user's
        /// headphone choice. The default stored Speaker route does not apply this
        /// override; an explicit Speaker selection does. Use <see cref="ClearOutputOverride"/> to undo.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static void ForceLoudspeaker()
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamForceOutputToSpeaker();
#else
            throw NotSupported(nameof(ForceLoudspeaker));
#endif
        }

        /// <summary>
        /// Removes a previous <see cref="ForceLoudspeaker"/> override so iOS picks the
        /// route normally (headphones if connected, otherwise the receiver unless
        /// DefaultToSpeaker is set for the Speaker route).
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static void ClearOutputOverride()
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamClearOutputOverride();
#else
            throw NotSupported(nameof(ClearOutputOverride));
#endif
        }

        /// <summary>
        /// Set microphone input gain to 1.0. iOS rarely allows this for the built-in
        /// mic; the call is best-effort and silently ignored when the system disallows
        /// it. <see cref="ConfigureForWebRTC"/> already invokes this.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static void MaximizeInputGain()
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamMaximizeInputGain();
#else
            throw NotSupported(nameof(MaximizeInputGain));
#endif
        }

        /// <summary>
        /// <c>true</c> when the AVAudioSession is currently configured for the
        /// VoiceProcessingIO audio unit (i.e. <c>category == PlayAndRecord</c> and
        /// <c>mode == VoiceChat</c> or <c>VideoChat</c>), which gives us hardware
        /// AEC, noise suppression and automatic gain control.
        /// </summary>
        /// <remarks>
        /// This checks the session configuration only; it does NOT verify that the
        /// IO buffer duration is small enough for VPIO AEC to actually converge. See
        /// the <c>[StreamVideo iOS Audio] Configured: ... IOBuffer=...</c> device log
        /// line for the authoritative status.
        /// </remarks>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static bool IsHardwareNoiseCancellationActive
        {
            get
            {
#if UNITY_IOS && !UNITY_EDITOR
                return _StreamIsHardwareNoiseCancellationActive() == 1;
#else
                throw NotSupported(nameof(IsHardwareNoiseCancellationActive));
#endif
            }
        }

        /// <summary>
        /// <c>true</c> once after media services reset, an interruption ends, or iOS reports
        /// a past suspension during a configured call. Reading clears the restart request.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static bool ConsumeAudioDeviceRestartRequest()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamConsumeAudioDeviceRestartRequest() == 1;
#else
            throw NotSupported(nameof(ConsumeAudioDeviceRestartRequest));
#endif
        }

        /// <summary>
        /// <c>true</c> once if an iOS audio interruption began while a call was configured
        /// and has not yet been cleared by interruption-ended, reconfigure, or deconfigure.
        /// Consume only on foreground resume (<c>OnApplicationPause(false)</c>), never during
        /// foreground <c>Update()</c>, so active foreground interruptions are not preempted.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static bool ConsumeAudioInterruptionPending()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamConsumeAudioInterruptionPending() == 1;
#else
            throw NotSupported(nameof(ConsumeAudioInterruptionPending));
#endif
        }

        /// <summary>
        /// <c>true</c> when the iOS <c>AVAudioSession</c> is currently configured and healthy
        /// for WebRTC VoiceProcessingIO (<c>PlayAndRecord</c>, <c>VideoChat</c>/<c>VoiceChat</c>,
        /// and expected I/O buffer / sample rate on non-Bluetooth-voice routes).
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static bool IsAudioSessionReadyForWebRTC
        {
            get
            {
#if UNITY_IOS && !UNITY_EDITOR
                return _StreamIsAudioSessionReadyForWebRTC() == 1;
#else
                throw NotSupported(nameof(IsAudioSessionReadyForWebRTC));
#endif
            }
        }

        /// <summary>
        /// Stores and, if the session is already configured, applies Speaker (0), Earpiece (1), or Headset (2).
        /// Interruption reapply restores this stored route.
        /// </summary>
        internal static void SetOutputRoute(int route)
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamSetOutputRoute(route);
#else
            throw NotSupported(nameof(SetOutputRoute));
#endif
        }

        internal static int GetOutputRoute()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamGetOutputRoute();
#else
            throw NotSupported(nameof(GetOutputRoute));
#endif
        }

        internal static bool TryConsumeActiveOutputRouteChange(out int route)
        {
#if UNITY_IOS && !UNITY_EDITOR
            var observed = _StreamConsumeActiveOutputRouteChange();
            if (observed >= 0)
            {
                route = observed;
                return true;
            }

            route = 0;
            return false;
#else
            throw NotSupported(nameof(TryConsumeActiveOutputRouteChange));
#endif
        }

        internal static bool IsHeadsetAttached()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamIsHeadsetAttached() == 1;
#else
            throw NotSupported(nameof(IsHeadsetAttached));
#endif
        }

        internal static bool SupportsEarpiece()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamSupportsEarpiece() == 1;
#else
            throw NotSupported(nameof(SupportsEarpiece));
#endif
        }

        internal static void ResetOutputRoute()
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamResetOutputRoute();
#else
            throw NotSupported(nameof(ResetOutputRoute));
#endif
        }

        internal static void SetPreferVoiceChatMode(bool preferVoiceChat)
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamSetPreferVoiceChatMode(preferVoiceChat ? 1 : 0);
#endif
        }

        internal static bool GetPreferVoiceChatMode()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamGetPreferVoiceChatMode() == 1;
#else
            return false;
#endif
        }

        internal static bool SetInputGain(float gain)
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamSetInputGain(gain) == 1;
#else
            return false;
#endif
        }

        internal static float GetInputGain()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamGetInputGain();
#else
            return -1f;
#endif
        }

        internal static bool IsInputGainSettable()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamIsInputGainSettable() == 1;
#else
            return false;
#endif
        }

        internal static int GetActiveMicrophoneMode()
        {
#if UNITY_IOS && !UNITY_EDITOR
            return _StreamGetActiveMicrophoneMode();
#else
            return -1;
#endif
        }

        internal static void ShowMicrophoneModePicker()
        {
#if UNITY_IOS && !UNITY_EDITOR
            _StreamShowMicrophoneModePicker();
#endif
        }

        /// <summary>
        /// Returns a human-readable dump of the current iOS audio session state
        /// (category, mode, options, route, sample rate, IO buffer, latencies).
        /// Useful for diagnostics.
        /// </summary>
        /// <exception cref="PlatformNotSupportedException">Thrown on non-iOS targets.</exception>
        public static string GetCurrentSettings()
        {
#if UNITY_IOS && !UNITY_EDITOR
            try
            {
                IntPtr ptr = _StreamGetAudioSessionInfo();
                if (ptr == IntPtr.Zero)
                    return "Failed to get audio session info";

                string info = Marshal.PtrToStringAnsi(ptr);
                Marshal.FreeHGlobal(ptr);
                return info;
            }
            catch (Exception e)
            {
                return $"Error getting audio info: {e.Message}";
            }
#else
            throw NotSupported(nameof(GetCurrentSettings));
#endif
        }

#if !(UNITY_IOS && !UNITY_EDITOR)
        private static PlatformNotSupportedException NotSupported(string member)
            => new PlatformNotSupportedException(
                $"{nameof(IOSAudioManager)}.{member} is only available on iOS device builds. "
                + $"Gate the call with `if ({nameof(IOSAudioManager)}.{nameof(IsSupported)})` "
                + "or `#if UNITY_IOS && !UNITY_EDITOR`.");
#endif
    }
}
