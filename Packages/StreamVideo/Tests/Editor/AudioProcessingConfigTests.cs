#if STREAM_TESTS_ENABLED
using System;
using System.Reflection;
using NSubstitute;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Configs;
using StreamVideo.Libs.AppInfo;
using StreamVideo.Libs.Http;
using StreamVideo.Libs.Logs;
using StreamVideo.Libs.NetworkMonitors;
using StreamVideo.Libs.Serialization;
using StreamVideo.Libs.Time;
using StreamVideo.Libs.Websockets;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="AudioProcessingConfig"/>, <see cref="NoiseSuppressionLevel"/>, and
    /// <see cref="StreamVideoClient"/> audio processing configuration APIs.
    /// </summary>
    internal sealed class AudioProcessingConfigTests
    {
        [SetUp]
        public void SetUp()
        {
            _client = CreateClient();
        }

        [TearDown]
        public void TearDown()
        {
            _client?.Dispose();
            _client = null;
        }

        [Test]
        public void When_new_config_created_expect_expected_defaults()
        {
            var config = new AudioProcessingConfig();

            Assert.That(config.Enabled, Is.True,
                "AudioProcessingConfig.Enabled must default to true.");
            Assert.That(config.EchoCancellationEnabled, Is.True,
                "AudioProcessingConfig.EchoCancellationEnabled must default to true.");
            Assert.That(config.AutoGainEnabled, Is.True,
                "AudioProcessingConfig.AutoGainEnabled must default to true.");
            Assert.That(config.NoiseSuppressionEnabled, Is.True,
                "AudioProcessingConfig.NoiseSuppressionEnabled must default to true.");
            Assert.That(config.NoiseSuppressionLevel, Is.EqualTo(NoiseSuppressionLevel.High),
                "AudioProcessingConfig.NoiseSuppressionLevel must default to High.");
        }

        [Test]
        public void When_noise_suppression_level_members_expect_native_numeric_values()
        {
            Assert.That((int)NoiseSuppressionLevel.Low, Is.EqualTo(0),
                "NoiseSuppressionLevel.Low must map to native value 0.");
            Assert.That((int)NoiseSuppressionLevel.Moderate, Is.EqualTo(1),
                "NoiseSuppressionLevel.Moderate must map to native value 1.");
            Assert.That((int)NoiseSuppressionLevel.High, Is.EqualTo(2),
                "NoiseSuppressionLevel.High must map to native value 2.");
            Assert.That((int)NoiseSuppressionLevel.VeryHigh, Is.EqualTo(3),
                "NoiseSuppressionLevel.VeryHigh must map to native value 3.");
            Assert.That(Enum.GetValues(typeof(NoiseSuppressionLevel)).Length, Is.EqualTo(4),
                "NoiseSuppressionLevel must define exactly the four native WebRTC levels (0..3).");
        }

        [Test]
        public void When_set_config_null_expect_argument_null_exception()
        {
            var ex = Assert.Throws<ArgumentNullException>(() => _client.SetAudioProcessingConfig(null),
                "SetAudioProcessingConfig must throw ArgumentNullException when config is null.");

            Assert.That(ex.ParamName, Is.EqualTo("config"),
                "ArgumentNullException must report the config parameter name.");
        }

        [TestCase(-1)]
        [TestCase(4)]
        [TestCase(99)]
        [TestCase(int.MinValue)]
        [TestCase(int.MaxValue)]
        public void When_set_undefined_noise_suppression_level_expect_argument_out_of_range(int rawLevel)
        {
            var config = new AudioProcessingConfig
            {
                NoiseSuppressionLevel = (NoiseSuppressionLevel)rawLevel,
            };

            var ex = Assert.Throws<ArgumentOutOfRangeException>(() => _client.SetAudioProcessingConfig(config),
                $"SetAudioProcessingConfig must throw ArgumentOutOfRangeException for undefined level {rawLevel}.");

            Assert.That(ex.ParamName, Is.EqualTo("config"),
                "ArgumentOutOfRangeException must report the config parameter name.");
            Assert.That(ex.ActualValue, Is.EqualTo((NoiseSuppressionLevel)rawLevel),
                "ArgumentOutOfRangeException must report the rejected NoiseSuppressionLevel value.");
        }

        [TestCase(NoiseSuppressionLevel.Low)]
        [TestCase(NoiseSuppressionLevel.Moderate)]
        [TestCase(NoiseSuppressionLevel.High)]
        [TestCase(NoiseSuppressionLevel.VeryHigh)]
        public void When_set_defined_noise_suppression_level_in_editor_expect_validation_passes_to_platform_guard(
            NoiseSuppressionLevel level)
        {
            var config = new AudioProcessingConfig
            {
                NoiseSuppressionLevel = level,
            };

            Assert.Throws<NotSupportedException>(() => _client.SetAudioProcessingConfig(config),
                $"Defined NoiseSuppressionLevel.{level} must pass validation and reach the non-mobile NotSupportedException guard in Editor.");
        }

        [Test]
        public void When_get_config_in_editor_expect_not_supported_exception()
        {
            Assert.Throws<NotSupportedException>(() => _client.GetAudioProcessingConfig(),
                "GetAudioProcessingConfig must throw NotSupportedException in Editor where native mobile audio is not compiled in.");
        }

        [Test]
        public void When_inspecting_client_audio_processing_api_expect_config_methods_only()
        {
            const BindingFlags anyMember = BindingFlags.Instance | BindingFlags.Static |
                                           BindingFlags.Public | BindingFlags.NonPublic;
            var clientInterface = typeof(IStreamVideoClient);

            Assert.That(clientInterface.GetMethod("SetAudioProcessingModule", anyMember), Is.Null,
                "IStreamVideoClient must not expose the removed SetAudioProcessingModule P/Invoke method.");
            Assert.That(clientInterface.GetMethod("GetAudioProcessingModuleConfig", anyMember), Is.Null,
                "IStreamVideoClient must not expose the removed GetAudioProcessingModuleConfig P/Invoke method.");

            var getMethod = clientInterface.GetMethod(
                nameof(IStreamVideoClient.GetAudioProcessingConfig),
                BindingFlags.Instance | BindingFlags.Public);
            Assert.That(getMethod, Is.Not.Null,
                "IStreamVideoClient must expose GetAudioProcessingConfig.");
            Assert.That(getMethod.ReturnType, Is.EqualTo(typeof(AudioProcessingConfig)),
                "GetAudioProcessingConfig must return AudioProcessingConfig.");
            Assert.That(getMethod.GetParameters(), Is.Empty,
                "GetAudioProcessingConfig must take no parameters.");

            var setMethod = clientInterface.GetMethod(
                nameof(IStreamVideoClient.SetAudioProcessingConfig),
                BindingFlags.Instance | BindingFlags.Public);
            Assert.That(setMethod, Is.Not.Null,
                "IStreamVideoClient must expose SetAudioProcessingConfig.");
            Assert.That(setMethod.ReturnType, Is.EqualTo(typeof(void)),
                "SetAudioProcessingConfig must return void.");
            var setParameters = setMethod.GetParameters();
            Assert.That(setParameters.Length, Is.EqualTo(1),
                "SetAudioProcessingConfig must take a single AudioProcessingConfig parameter.");
            Assert.That(setParameters[0].ParameterType, Is.EqualTo(typeof(AudioProcessingConfig)),
                "SetAudioProcessingConfig parameter must be typed as AudioProcessingConfig.");

            Assert.That(typeof(AudioProcessingConfig).IsPublic, Is.True,
                "AudioProcessingConfig must be public.");
            Assert.That(typeof(AudioProcessingConfig).IsSealed, Is.True,
                "AudioProcessingConfig must be sealed.");
            Assert.That(typeof(AudioProcessingConfig).Namespace, Is.EqualTo("StreamVideo.Core"),
                "AudioProcessingConfig must live in StreamVideo.Core.");
            Assert.That(typeof(NoiseSuppressionLevel).IsPublic, Is.True,
                "NoiseSuppressionLevel must be public.");
            Assert.That(typeof(NoiseSuppressionLevel).Namespace, Is.EqualTo("StreamVideo.Core"),
                "NoiseSuppressionLevel must live in StreamVideo.Core.");
        }

        private static StreamVideoClient CreateClient()
        {
            var applicationInfo = Substitute.For<IApplicationInfo>();
            applicationInfo.OperatingSystemFamily.Returns("macOS");
            applicationInfo.OperatingSystem.Returns("15");
            applicationInfo.CpuArchitecture.Returns("arm64");
            applicationInfo.DeviceName.Returns("test");
            applicationInfo.DeviceModel.Returns("test");

            return new StreamVideoClient(
                Substitute.For<IWebsocketClient>(),
                () => Substitute.For<IWebsocketClient>(),
                Substitute.For<IHttpClient>(),
                new NewtonsoftJsonSerializer(),
                Substitute.For<ITimeService>(),
                Substitute.For<INetworkMonitor>(),
                applicationInfo,
                Substitute.For<ILogs>(),
                new StreamClientConfig { LogLevel = StreamLogLevel.FailureOnly });
        }

        private StreamVideoClient _client;
    }
}
#endif
