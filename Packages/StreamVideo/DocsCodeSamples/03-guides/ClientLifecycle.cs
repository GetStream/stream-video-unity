using System.Threading.Tasks;
using StreamVideo.Core;
using UnityEngine;

namespace StreamVideoDocsCodeSamples._03_guides
{
    internal class StreamLifecycleController : MonoBehaviour
    {
        public async Task ShutdownAsync()
        {
            if (_client == null)
            {
                return;
            }

            if (_client.ActiveCall != null)
            {
                await _client.ActiveCall.LeaveAsync();
            }

            if (_client.IsConnected)
            {
                await _client.DisconnectAsync();
            }

            _client.Dispose();
            _client = null;
        }

        private IStreamVideoClient _client;
    }
}
