using System;
using StreamVideo.Core;

namespace StreamVideo.ExampleProject
{
    internal class SampleAudioProcessingUi
    {
        public event Action Updated;

        public const int NoiseLevels = 4;

        public bool Enabled { get; set; }
        public bool EchoEnabled { get; set; }
        public bool AutoGainEnabled { get; set; }
        public bool NoiseEnabled { get; set; }

        public NoiseSuppressionLevel NoiseSuppressionLevel
        {
            get => _noiseSuppressionLevel;
            set => _noiseSuppressionLevel =
                (NoiseSuppressionLevel)((((int)value % NoiseLevels) + NoiseLevels) % NoiseLevels);
        }

        public SampleAudioProcessingUi(IStreamVideoClient client)
        {
            _client = client;
        }

        public void LoadCurrentConfig()
        {
            var config = _client.GetAudioProcessingConfig();
            Enabled = config.Enabled;
            EchoEnabled = config.EchoCancellationEnabled;
            AutoGainEnabled = config.AutoGainEnabled;
            NoiseEnabled = config.NoiseSuppressionEnabled;
            NoiseSuppressionLevel = config.NoiseSuppressionLevel;
            Updated?.Invoke();
        }

        public void Apply()
        {
            _client.SetAudioProcessingConfig(new AudioProcessingConfig
            {
                Enabled = Enabled,
                EchoCancellationEnabled = EchoEnabled,
                AutoGainEnabled = AutoGainEnabled,
                NoiseSuppressionEnabled = NoiseEnabled,
                NoiseSuppressionLevel = NoiseSuppressionLevel,
            });
        }

        private readonly IStreamVideoClient _client;
        private NoiseSuppressionLevel _noiseSuppressionLevel = NoiseSuppressionLevel.High;
    }
}
