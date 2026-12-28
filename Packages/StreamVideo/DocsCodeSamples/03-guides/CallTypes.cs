using StreamVideo.Core;
using StreamVideo.Core.Models;

namespace StreamVideoDocsCodeSamples._03_guides
{
    /// <summary>
    /// Code examples for guides/call-types/ page
    /// </summary>
    internal class CallTypes
    {
        public async void GetOrCreateCall()
        {
            var callType = StreamCallType.Default;
            var callId = "my-call-id";

            var streamCall = await _client.GetOrCreateCallAsync(callType, callId);
        }

        public async void CreateCallAndJoin()
        {
            var callType = StreamCallType.Default;
            var callId = "my-call-id";

            var streamCall = await _client.JoinCallAsync(callType, callId, new JoinCallOptions { Create = true });
        }
        
        private IStreamVideoClient _client;
    }
}