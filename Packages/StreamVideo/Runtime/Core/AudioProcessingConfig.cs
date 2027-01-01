using StreamVideo.Libs.iOSAudioManagers;
using Unity.WebRTC;

namespace StreamVideo.Core
{
    /// <summary>
    /// Internal configuration snapshot for the native WebRTC audio processing module (APM).
    /// Read the active native state via <see cref="IInternalStreamVideoClient.GetAudioProcessingConfig"/>,
    /// mutate only the target field(s), and apply via <see cref="IInternalStreamVideoClient.SetAudioProcessingConfig"/>.
    /// </summary>
    internal sealed class AudioProcessingConfig
    {
        /// <summary>
        /// Master switch for the native audio processing module. Defaults to <c>true</c>.
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Enables acoustic echo cancellation (AEC). Defaults to <c>true</c>.
        /// </summary>
        public bool EchoCancellationEnabled { get; set; } = true;

        /// <summary>
        /// Enables automatic gain control (AGC). Defaults to <c>true</c>.
        /// </summary>
        public bool AutoGainEnabled { get; set; } = true;

        /// <summary>
        /// Enables background noise suppression (NS). Defaults to <c>true</c>.
        /// </summary>
        public bool NoiseSuppressionEnabled { get; set; } = true;

        /// <summary>
        /// Aggressiveness level for noise suppression when <see cref="NoiseSuppressionEnabled"/> is <c>true</c>.
        /// Defaults to <see cref="NoiseSuppressionLevel.High"/>.
        /// </summary>
        public NoiseSuppressionLevel NoiseSuppressionLevel { get; set; } = NoiseSuppressionLevel.High;

        internal AudioProcessingConfig Clone()
        {
            return new AudioProcessingConfig
            {
                Enabled = Enabled,
                EchoCancellationEnabled = EchoCancellationEnabled,
                AutoGainEnabled = AutoGainEnabled,
                NoiseSuppressionEnabled = NoiseSuppressionEnabled,
                NoiseSuppressionLevel = NoiseSuppressionLevel,
            };
        }
    }

    internal struct AudioTuningSnapshot
    {
        public bool ApmEnabled;
        public int AecMode; // 0 = Off, 1 = AEC3, 2 = AECM
        public bool NsEnabled;
        public int NsLevel; // 0 = Low, 1 = Moderate, 2 = High, 3 = VeryHigh
        public bool HpfEnabled;

        public bool AgcEnabled;
        public float AgcHeadroomDb;
        public float AgcMaxGainDb;
        public float AgcInitialGainDb;
        public float AgcMaxOutputNoiseDbfs;
        public float AgcFixedDigitalGainDb;

        public float PreGainDb;
        public float PostGainDb;

        public bool GateEnabled;
        public float GateSpeechThreshold;
        public float GateAttenuationDb;
        public int GateHoldMs;
        public int GateReleaseMs;
        public bool SqueakGuardEnabled;
        public int HighCutHz;

        public bool IosVpioBypass;
        public bool IosVpioEnableAgc;
        public bool IosPreferVoiceChatMode;
    }

    internal struct AudioTelemetrySnapshot
    {
        public float InputRmsDbfs;
        public float OutputRmsDbfs;
        public float SpeechProbability;
        public float GateGainDb;
        public float HighBandRatio;
        public int IosVpioBypassActual;
        public int IosVpioAgcActual;
        public int IosActiveMicMode; // -1=N/A, 0=Standard, 1=WideSpectrum, 2=VoiceIsolation
        public float IosInputGain;
        public bool IosInputGainSettable;
    }

    /// <summary>
    /// Internal runtime tuning bridge for the UI Toolkit prototype audio drawer.
    /// Keeps all WebRTC/iOS native tuning symbols out of the public SDK surface.
    /// </summary>
    internal static class AudioTuningBridge
    {
        public static bool IsNativeTuningSupported
        {
            get
            {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX || ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
                return true;
#else
                return false;
#endif
            }
        }

        public static bool IsIosDevice => IOSAudioManager.IsSupported;

        public static AudioTuningSnapshot GetConfig()
        {
            var snap = new AudioTuningSnapshot
            {
                ApmEnabled = true,
                AecMode = 1,
                NsEnabled = true,
                NsLevel = 2,
                HpfEnabled = true,
                AgcEnabled = true,
                AgcHeadroomDb = 9f,
                AgcMaxGainDb = 15f,
                AgcInitialGainDb = 6f,
                AgcMaxOutputNoiseDbfs = -58f,
                AgcFixedDigitalGainDb = 0f,
                PreGainDb = 0f,
                PostGainDb = 0f,
                GateEnabled = true,
                GateSpeechThreshold = 0.45f,
                GateAttenuationDb = -30f,
                GateHoldMs = 250,
                GateReleaseMs = 150,
                SqueakGuardEnabled = true,
                HighCutHz = 7500,
                IosVpioBypass = false,
                IosVpioEnableAgc = true,
                IosPreferVoiceChatMode = IOSAudioManager.GetPreferVoiceChatMode(),
            };

#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX || ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
            var native = WebRTC.GetAudioProcessingTuning();
            snap.ApmEnabled = native.apmEnabled != 0;
            snap.AecMode = native.aecMode;
            snap.NsEnabled = native.nsEnabled != 0;
            snap.NsLevel = native.nsLevel;
            snap.HpfEnabled = native.hpfEnabled != 0;
            snap.AgcEnabled = native.agcEnabled != 0;
            snap.AgcHeadroomDb = native.agcHeadroomDb;
            snap.AgcMaxGainDb = native.agcMaxGainDb;
            snap.AgcInitialGainDb = native.agcInitialGainDb;
            snap.AgcMaxOutputNoiseDbfs = native.agcMaxOutputNoiseDbfs;
            snap.AgcFixedDigitalGainDb = native.agcFixedDigitalGainDb;
            snap.PreGainDb = native.preGainDb;
            snap.PostGainDb = native.postGainDb;
            snap.GateEnabled = native.gateEnabled != 0;
            snap.GateSpeechThreshold = native.gateSpeechThreshold;
            snap.GateAttenuationDb = native.gateAttenuationDb;
            snap.GateHoldMs = native.gateHoldMs;
            snap.GateReleaseMs = native.gateReleaseMs;
            snap.SqueakGuardEnabled = native.squeakGuardEnabled != 0;
            snap.HighCutHz = native.highCutHz;
            snap.IosVpioBypass = native.iosVpioBypass != 0;
            snap.IosVpioEnableAgc = native.iosVpioEnableAgc != 0;
#endif
            return snap;
        }

        public static void ApplyConfig(AudioTuningSnapshot snap)
        {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX || ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
            var native = new AudioProcessingTuningConfig
            {
                apmEnabled = snap.ApmEnabled ? 1 : 0,
                aecMode = snap.AecMode,
                nsEnabled = snap.NsEnabled ? 1 : 0,
                nsLevel = snap.NsLevel,
                hpfEnabled = snap.HpfEnabled ? 1 : 0,
                agcEnabled = snap.AgcEnabled ? 1 : 0,
                agcHeadroomDb = snap.AgcHeadroomDb,
                agcMaxGainDb = snap.AgcMaxGainDb,
                agcInitialGainDb = snap.AgcInitialGainDb,
                agcMaxOutputNoiseDbfs = snap.AgcMaxOutputNoiseDbfs,
                agcFixedDigitalGainDb = snap.AgcFixedDigitalGainDb,
                preGainDb = snap.PreGainDb,
                postGainDb = snap.PostGainDb,
                gateEnabled = snap.GateEnabled ? 1 : 0,
                gateSpeechThreshold = snap.GateSpeechThreshold,
                gateAttenuationDb = snap.GateAttenuationDb,
                gateHoldMs = snap.GateHoldMs,
                gateReleaseMs = snap.GateReleaseMs,
                squeakGuardEnabled = snap.SqueakGuardEnabled ? 1 : 0,
                highCutHz = snap.HighCutHz,
                iosVpioBypass = snap.IosVpioBypass ? 1 : 0,
                iosVpioEnableAgc = snap.IosVpioEnableAgc ? 1 : 0,
            };
            WebRTC.SetAudioProcessingTuning(native);
#endif
            if (IOSAudioManager.IsSupported && IOSAudioManager.GetPreferVoiceChatMode() != snap.IosPreferVoiceChatMode)
            {
                IOSAudioManager.SetPreferVoiceChatMode(snap.IosPreferVoiceChatMode);
            }
        }

        public static AudioTelemetrySnapshot GetTelemetry()
        {
            var t = new AudioTelemetrySnapshot
            {
                InputRmsDbfs = -90f,
                OutputRmsDbfs = -90f,
                SpeechProbability = 0f,
                GateGainDb = 0f,
                HighBandRatio = 0f,
                IosVpioBypassActual = -1,
                IosVpioAgcActual = -1,
                IosActiveMicMode = IOSAudioManager.GetActiveMicrophoneMode(),
                IosInputGain = IOSAudioManager.GetInputGain(),
                IosInputGainSettable = IOSAudioManager.IsInputGainSettable(),
            };
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX || ((UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR)
            var native = WebRTC.GetAudioProcessingTelemetry();
            t.InputRmsDbfs = native.inputRmsDbfs;
            t.OutputRmsDbfs = native.outputRmsDbfs;
            t.SpeechProbability = native.speechProbability;
            t.GateGainDb = native.gateGainDb;
            t.HighBandRatio = native.highBandRatio;
            t.IosVpioBypassActual = native.iosVpioBypassActual;
            t.IosVpioAgcActual = native.iosVpioAgcActual;
#endif
            return t;
        }

        public static void SetIosInputGain(float gain)
        {
            if (IOSAudioManager.IsSupported)
            {
                IOSAudioManager.SetInputGain(gain);
            }
        }

        public static void ShowIosMicModePicker()
        {
            if (IOSAudioManager.IsSupported)
            {
                IOSAudioManager.ShowMicrophoneModePicker();
            }
        }

        public static string GetIosSessionInfo()
        {
            return IOSAudioManager.IsSupported ? IOSAudioManager.GetCurrentSettings() : "Not running on iOS device.";
        }
    }
}
