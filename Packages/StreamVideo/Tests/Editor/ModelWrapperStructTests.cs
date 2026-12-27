#if STREAM_TESTS_ENABLED
using System;
using System.Collections.Generic;
using NUnit.Framework;
using StreamVideo.Core;
using StreamVideo.Core.Models;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="StreamCallType"/> equality and null-safe hashing on wrapper structs such as <see cref="OwnCapability"/>.
    /// </summary>
    internal sealed class ModelWrapperStructTests
    {
        [Test]
        public void When_hashing_default_wrapper_structs_expect_zero_without_throwing()
        {
            AssertDefaultHashSafe(default(OwnCapability), new OwnCapability(null), OwnCapability.JoinCall);
            AssertDefaultHashSafe(default(AudioSettingsDefaultDevice), new AudioSettingsDefaultDevice(null),
                AudioSettingsDefaultDevice.Speaker);
            AssertDefaultHashSafe(default(ClosedCaptionMode), new ClosedCaptionMode(null), ClosedCaptionMode.Available);
            AssertDefaultHashSafe(default(RecordSettingsMode), new RecordSettingsMode(null),
                RecordSettingsMode.Available);
            AssertDefaultHashSafe(default(RecordSettingsQuality), new RecordSettingsQuality(null),
                RecordSettingsQuality._720p);
            AssertDefaultHashSafe(default(TranscriptionSettingsMode), new TranscriptionSettingsMode(null),
                TranscriptionSettingsMode.Available);
            AssertDefaultHashSafe(default(VideoSettingsCameraFacing), new VideoSettingsCameraFacing(null),
                VideoSettingsCameraFacing.Front);
        }

        [Test]
        public void When_comparing_stream_call_type_expect_value_equality_and_dictionary_key_support()
        {
            Assert.That(typeof(IEquatable<StreamCallType>).IsAssignableFrom(typeof(StreamCallType)), Is.True,
                "StreamCallType must implement IEquatable<StreamCallType>.");

            var createdDefault = new StreamCallType("default");
            var customA = StreamCallType.Custom("team-room");
            var customB = new StreamCallType("team-room");
            var empty = default(StreamCallType);

            Assert.That(StreamCallType.Default.Equals(createdDefault), Is.True,
                "Equal StreamCallType values must satisfy IEquatable<StreamCallType>.Equals.");
            Assert.That(StreamCallType.Default.Equals((object)createdDefault), Is.True,
                "Equal StreamCallType values must satisfy object.Equals.");
            Assert.That(StreamCallType.Default == createdDefault, Is.True,
                "Equal StreamCallType values must satisfy operator ==.");
            Assert.That(StreamCallType.Default != createdDefault, Is.False,
                "Equal StreamCallType values must return false for operator !=.");
            Assert.That(StreamCallType.Default.GetHashCode(), Is.EqualTo(createdDefault.GetHashCode()),
                "Equal StreamCallType values must produce identical hash codes.");

            Assert.That(StreamCallType.Default == StreamCallType.Livestream, Is.False,
                "Distinct StreamCallType values must return false for operator ==.");
            Assert.That(StreamCallType.Default != StreamCallType.Livestream, Is.True,
                "Distinct StreamCallType values must satisfy operator !=.");
            Assert.That(StreamCallType.Default.Equals("default"), Is.False,
                "object.Equals with a non-StreamCallType value must return false.");

            Assert.That(empty.GetHashCode(), Is.EqualTo(0),
                "default(StreamCallType).GetHashCode() must return 0 without throwing.");
            Assert.That(empty == default(StreamCallType), Is.True,
                "Two default(StreamCallType) values must compare equal.");
            Assert.That(empty == StreamCallType.Default, Is.False,
                "default(StreamCallType) must not equal a populated StreamCallType.");

            var lookup = new Dictionary<StreamCallType, string>
            {
                [StreamCallType.Default] = "default-value",
                [customA] = "custom-value",
                [empty] = "empty-value"
            };

            Assert.That(lookup[createdDefault], Is.EqualTo("default-value"),
                "Dictionary lookup by equivalent StreamCallType must match StreamCallType.Default.");
            Assert.That(lookup[customB], Is.EqualTo("custom-value"),
                "Dictionary lookup by equivalent custom StreamCallType must succeed.");
            Assert.That(lookup[default(StreamCallType)], Is.EqualTo("empty-value"),
                "Dictionary lookup by default(StreamCallType) must succeed.");
        }

        [TestCase(null)]
        [TestCase("")]
        public void When_constructing_stream_call_type_with_null_or_empty_expect_argument_exception_with_param_name(
            string invalidKey)
        {
            var error = Assert.Throws<ArgumentException>(() => new StreamCallType(invalidKey),
                "Constructing StreamCallType with a null or empty key must throw ArgumentException.");

            Assert.That(error.ParamName, Is.EqualTo("callTypeKey"),
                "ArgumentException.ParamName must be nameof(callTypeKey).");
            Assert.That(error.Message, Does.Contain("callTypeKey"),
                "ArgumentException message must include the parameter name.");
            Assert.That(error.Message, Does.Contain("call types"),
                "ArgumentException message must refer to call types.");
            Assert.That(error.Message, Does.Not.Contain("channel types"),
                "ArgumentException message must not refer to channel types.");
        }

        private static void AssertDefaultHashSafe<T>(T defaultValue, T nullValue, T populatedValue)
            where T : struct, IEquatable<T>
        {
            var typeName = typeof(T).Name;
            Assert.That(defaultValue.GetHashCode(), Is.EqualTo(0),
                $"default({typeName}).GetHashCode() must return 0 without throwing.");
            Assert.That(nullValue.GetHashCode(), Is.EqualTo(0),
                $"new {typeName}(null).GetHashCode() must return 0 without throwing.");
            Assert.That(defaultValue.Equals(nullValue), Is.True,
                $"default({typeName}) and new {typeName}(null) must compare equal.");

            var set = new HashSet<T> { defaultValue, populatedValue };
            Assert.That(set.Contains(defaultValue), Is.True,
                $"HashSet<{typeName}> must support default({typeName}) safely.");
            Assert.That(set.Contains(populatedValue), Is.True,
                $"HashSet<{typeName}> must retain populated {typeName} entries alongside default({typeName}).");
        }
    }
}
#endif
