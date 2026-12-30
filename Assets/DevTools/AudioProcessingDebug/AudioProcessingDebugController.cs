#if STREAM_DEBUG_ENABLED
using System;
using StreamVideo.Core;

namespace StreamVideo.DevTools
{
    /// <summary>
    /// Internal SDK-developer controller for inspecting and overriding native WebRTC audio processing
    /// module (APM) settings via <see cref="IInternalStreamVideoClient"/>.
    /// Single-setting updates always read the active native snapshot, change only the target setting,
    /// apply the full snapshot, and re-read so unrelated native defaults are preserved.
    /// </summary>
    internal sealed class AudioProcessingDebugController
    {
        public event Action Updated;

        public const int NoiseLevels = 4;

        public AudioProcessingConfig CurrentConfig { get; private set; }

        public AudioProcessingConfig InitialSnapshot { get; private set; }

        public bool HasInitialSnapshot => InitialSnapshot != null;

        public AudioProcessingDebugController(IStreamVideoClient client)
        {
            if (client == null)
            {
                throw new ArgumentNullException(nameof(client));
            }

            _internalClient = client as IInternalStreamVideoClient
                ?? throw new InvalidOperationException(
                    "Audio processing debug controls require a StreamVideoClient implementing IInternalStreamVideoClient.");
        }

        public void LoadCurrentConfig()
        {
            var snapshot = _internalClient.GetAudioProcessingConfig();
            CurrentConfig = snapshot;
            if (InitialSnapshot == null)
            {
                InitialSnapshot = snapshot.Clone();
            }

            Updated?.Invoke();
        }

        public void ToggleEnabled()
            => UpdateSetting(config => config.Enabled = !config.Enabled);

        public void ToggleEchoCancellation()
            => UpdateSetting(config => config.EchoCancellationEnabled = !config.EchoCancellationEnabled);

        public void ToggleAutoGain()
            => UpdateSetting(config => config.AutoGainEnabled = !config.AutoGainEnabled);

        public void ToggleNoiseSuppression()
            => UpdateSetting(config => config.NoiseSuppressionEnabled = !config.NoiseSuppressionEnabled);

        public void CycleNoiseSuppressionLevel()
            => UpdateSetting(config => config.NoiseSuppressionLevel = NextNoiseSuppressionLevel(config.NoiseSuppressionLevel));

        public void RestoreInitialSnapshot()
        {
            if (InitialSnapshot == null)
            {
                return;
            }

            _internalClient.SetAudioProcessingConfig(InitialSnapshot.Clone());
            LoadCurrentConfig();
        }

        private void UpdateSetting(Action<AudioProcessingConfig> mutate)
        {
            var snapshot = _internalClient.GetAudioProcessingConfig();
            if (InitialSnapshot == null)
            {
                InitialSnapshot = snapshot.Clone();
            }

            mutate(snapshot);
            _internalClient.SetAudioProcessingConfig(snapshot);
            LoadCurrentConfig();
        }

        private static NoiseSuppressionLevel NextNoiseSuppressionLevel(NoiseSuppressionLevel current)
        {
            var next = ((((int)current + 1) % NoiseLevels) + NoiseLevels) % NoiseLevels;
            return (NoiseSuppressionLevel)next;
        }

        private readonly IInternalStreamVideoClient _internalClient;
    }
}
#endif
