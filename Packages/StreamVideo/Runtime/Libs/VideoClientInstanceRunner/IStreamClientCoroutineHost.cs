using System.Collections;
using UnityEngine;

namespace StreamVideo.Libs.VideoClientInstanceRunner
{
    /// <summary>
    /// Runner hooks that are not part of the public client API.
    /// </summary>
    internal interface IStreamClientCoroutineHost
    {
        /// <summary>
        /// Receives the client runner so iOS permission requests can yield on that behaviour.
        /// </summary>
        void AttachCoroutineRunner(MonoBehaviour runner);

        /// <summary>
        /// WebRTC per-frame update. The runner starts it once.
        /// </summary>
        IEnumerator WebRTCUpdateCoroutine();
    }
}
