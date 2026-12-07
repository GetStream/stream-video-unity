#if STREAM_TESTS_ENABLED
using System;
using NUnit.Framework;
using Unity.WebRTC;

namespace StreamVideo.Tests.Editor
{
    /// <summary>
    /// Tests for <see cref="CandidateExtention.ParseRTCIceCandidateType"/>.
    /// </summary>
    internal sealed class ParseRtcIceCandidateTypeTests
    {
        [TestCase("local", RTCIceCandidateType.Host)]
        [TestCase("host", RTCIceCandidateType.Host)]
        [TestCase("stun", RTCIceCandidateType.Srflx)]
        [TestCase("srflx", RTCIceCandidateType.Srflx)]
        public void When_known_candidate_type_expect_mapped_enum(string value, RTCIceCandidateType expected)
        {
            Assert.That(value.ParseRTCIceCandidateType(), Is.EqualTo(expected),
                "Libraries before M145 report local and stun. M145 reports host and srflx. Both names map to the same enum.");
        }

        [Test]
        public void When_unknown_candidate_type_expect_argument_exception()
        {
            Assert.That(() => "foo".ParseRTCIceCandidateType(), Throws.TypeOf<ArgumentException>(),
                "Unknown candidate type strings should still fail.");
        }
    }
}
#endif
