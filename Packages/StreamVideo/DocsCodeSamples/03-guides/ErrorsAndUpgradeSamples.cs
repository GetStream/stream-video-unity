using StreamVideo.Core;
using StreamVideo.Core.Exceptions;
using StreamVideo.Libs.Utils;
using UnityEngine;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class ErrorsAndUpgradeSamples
    {
        public async void HandleRateLimit()
        {
            try
            {
                var result = await _client.QueryCallsAsync();
                Debug.Log(result.Calls);
            }
            catch (StreamApiException e) when (e.IsRateLimitExceededError())
            {
                Debug.LogWarning($"Rate limit exceeded (HTTP {e.StatusCode}, code {e.Code}): {e.ErrorMessage}");
            }
            catch (StreamApiException e)
            {
                Debug.LogError($"Stream API error ({e.StatusCode}/{e.Code}): {e.ErrorMessage} (unrecoverable: {e.Unrecoverable})");
            }
        }

        public void MuteWithoutAwaiting()
        {
            var call = _client.ActiveCall;
            call.MuteSelfAsync(audio: true, video: false, screenShare: false).LogIfFailed();
            call.MuteOthersAsync(audio: true, video: false, screenShare: false).LogIfFailed();
            call.StartHLSAsync().LogIfFailed();
            call.StopHLSAsync().LogIfFailed();
        }

        private IStreamVideoClient _client;
    }
}
